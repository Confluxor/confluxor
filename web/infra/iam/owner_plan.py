"""Plan or apply the separately approved, locally generated website IAM root."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
USER = "confluxor-website-operator"
ROLES = {key: "confluxor-website-" + suffix + "-role" for key, suffix in
         (("plan", "infrastructure"), ("recovery", "recovery"), ("audit", "audit"), ("custodian", "key-custodian"))}
LOGIN = "arn:aws:iam::aws:policy/SignInLocalDevelopmentAccess"
TF = {"required_version": "= 1.13.5", "required_providers": {"aws": {"source": "hashicorp/aws", "version": "= 6.30.0"}}}
SOURCE = "owner-iam.tf.json"


def need(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1048576), b""):
            h.update(chunk)
    return h.hexdigest()


def policy_shard(name):
    matched = re.fullmatch(r"(plan|apply|recovery|audit|custodian|custodian_create)_([1-9][0-9]*)", name)
    need(matched, "Unrecognised managed policy shard.")
    group, index = matched.groups()
    physical = f"confluxor-website-{group.replace('_', '-')}-{index}"
    role = ROLES[{"apply": "plan", "custodian_create": "custodian"}.get(group, group)]
    return group, physical, role


def validate_object(kind, name, data, account):
    need(isinstance(data, dict), "Missing physical IAM identifiers.")
    arn_base = f"arn:aws:iam::{account}:"
    if kind == "aws_iam_user" and name == "operator":
        fields = {"name": USER}
        arn = arn_base + "user/" + USER
    elif kind == "aws_iam_role" and name in ROLES:
        fields = {"name": ROLES[name]}
        arn = arn_base + "role/" + ROLES[name]
    elif kind == "aws_iam_user_policy_attachment" and name == "login":
        fields, arn = {"user": USER, "policy_arn": LOGIN}, None
    elif kind == "aws_iam_user_policy" and name in ("password", "assume"):
        fields, arn = {"user": USER, "name": {"password": "ChangeOwnConsolePassword", "assume": "AssumeWebsiteInfrastructureOnly"}[name]}, None
    elif kind in ("aws_iam_policy", "aws_iam_role_policy_attachment"):
        _, policy, role = policy_shard(name)
        if kind == "aws_iam_policy":
            fields, arn = {"name": policy}, arn_base + "policy/" + policy
        else:
            fields, arn = {"role": role, "policy_arn": arn_base + "policy/" + policy}, None
    else:
        raise ValueError("Unexpected resource in private IAM root or state.")
    need(all(data.get(k) == v for k, v in fields.items()), "IAM operation has an unexpected physical identity or delegation.")
    if arn:
        need(data.get("arn") in (None, arn) and data.get("path") in (None, "/"), "Wrong IAM ARN or path.")


def source_inventory(source, account):
    need(set(source) == {"terraform", "provider", "resource"} and source["terraform"] == TF
         and source["provider"] == {"aws": {"region": "eu-west-2", "allowed_account_ids": [account]}},
         "Owner root must contain only the pinned reviewed AWS provider in the approved account.")
    allowed = {"aws_iam_user": {"name"}, "aws_iam_role": {"name", "assume_role_policy", "max_session_duration"},
               "aws_iam_policy": {"name", "policy"}, "aws_iam_user_policy": {"name","user","policy"},
               "aws_iam_user_policy_attachment": {"user","policy_arn"}, "aws_iam_role_policy_attachment": {"role","policy_arn"}}
    result = {}
    for kind, instances in source["resource"].items():
        need(kind in allowed, "Unapproved AWS resource class.")
        for name, data in instances.items():
            need(set(data) <= allowed[kind] | {"depends_on"}, "Unexpected owner root resource setting.")
            for field in ("policy", "assume_role_policy"):
                if field in data:
                    literal = data[field]
                    need(isinstance(literal, str) and not re.search(r"(?<!\$)\$\{|(?<!%)%\{", literal),
                         "Owner IAM policies must be literal JSON from the reviewed generator.")
                    need(isinstance(json.loads(literal), dict), "Invalid generated IAM policy document.")
            validate_object(kind, name, data, account)
            result[f"{kind}.{name}"] = data
    required = {"aws_iam_user.operator", "aws_iam_user_policy_attachment.login", "aws_iam_user_policy.password",
                "aws_iam_user_policy.assume", *(f"aws_iam_role.{key}" for key in ROLES)}
    need(required <= result.keys(), "Required website ownership resources missing.")
    return result


def check_plan(plan, wanted, account):
    need(plan.get("format_version", "").startswith("1.") and plan.get("terraform_version") == "1.13.5"
         and not plan.get("errored") and plan.get("complete", True) and not plan.get("deferred_changes"),
         "Unsupported or incomplete Terraform plan.")
    changes = plan.get("resource_changes", [])
    deleted_policies = {r["name"] for r in changes if r["type"] == "aws_iam_policy" and r["change"]["actions"] == ["delete"]}
    seen = set()
    for resource in changes:
        kind, name = resource["type"], resource["name"]
        address = f"{kind}.{name}"
        need(resource.get("mode") == "managed" and resource["address"] == address and address not in seen
             and resource.get("provider_name") == "registry.terraform.io/hashicorp/aws"
             and not any(key in resource for key in ("previous_address", "deposed", "module_address", "index")),
             "Unexpected Terraform resource identity, move or provider.")
        seen.add(address)
        change = resource["change"]
        need(not change.get("importing"), "Imports require separate existing-resource ownership review.")
        for value in (change.get("before"), change.get("after")):
            if value is not None:
                validate_object(kind, name, value, account)
        actions = change["actions"]
        if actions in (["create"], ["no-op"], ["update"]):
            need(address in wanted and change.get("after") is not None, "Saved plan differs from selected source.")
            continue
        need(actions == ["delete"] and address not in wanted and change.get("before") is not None
             and change.get("after") is None, "Destruction, replacement or unsupported IAM action.")
        if kind == "aws_iam_role_policy_attachment":
            group, _, _ = policy_shard(name)
            need(group in ("apply", "custodian_create") or name in deleted_policies,
                 "Permanent website policy detachment requires a separate review.")
        else:
            need(kind == "aws_iam_policy", "Deletion is restricted to retired website policy shards.")
            policy_shard(name)
    need(wanted.keys() <= seen, "Terraform omitted a configured resource from the saved plan.")


def private(path, *, directory=False):
    info = path.lstat()
    valid = stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode)
    need(valid and info.st_uid == os.getuid() and not info.st_mode & 0o077,
         "Private owner-controlled directory or regular file with owner-only permissions required.")


def verify_root(root, account, source_hash):
    private(root, directory=True)
    allowed = {SOURCE, ".terraform.lock.hcl", ".terraform", "terraform.tfstate", "terraform.tfstate.backup"}
    need({p.name for p in root.iterdir()} <= allowed, "Foreign files, overrides or an active lock in owner root.")
    for name in (SOURCE, ".terraform.lock.hcl"):
        private(root/name)
    need(re.fullmatch(r"[a-f0-9]{64}", source_hash) and digest(root/SOURCE) == source_hash, "Reviewed source SHA-256 mismatch.")
    need((root/".terraform.lock.hcl").read_bytes() == (HERE.parent/"bootstrap/.terraform.lock.hcl").read_bytes(),
         "Lock differs from the trusted AWS-only provider lock.")
    source = json.loads((root/SOURCE).read_text())
    wanted = source_inventory(source, account)
    for name in ("terraform.tfstate", "terraform.tfstate.backup"):
        p = root/name
        if p.exists():
            private(p)
            data = json.loads(p.read_text())
            need(data.get("version") == 4, "Unsupported private state.")
            for r in data.get("resources", []):
                need(r["mode"]=="managed" and "module" not in r and r["provider"] == 'provider["registry.terraform.io/hashicorp/aws"]',
                     "External resources or providers in private state.")
                for item in r["instances"]:
                    need("index_key" not in item and "deposed" not in item, "Indexed or deposed resources in private state.")
                    validate_object(r["type"], r["name"], item["attributes"], account)
    cache = root/".terraform"
    if cache.exists():
        private(cache, directory=True)
        need({p.name for p in cache.iterdir()} <= {"providers", "terraform.tfstate", "environment"},
             "Unexpected backend, module or data directory.")
        envfile = cache/"environment"
        if envfile.exists():
            need(not envfile.is_symlink() and envfile.read_text().strip()=="default", "Select the default Terraform workspace.")
        backend = cache/"terraform.tfstate"
        if backend.exists():
            private(backend)
            cfg = json.loads(backend.read_text()).get("backend") or {}
            need(cfg.get("type") in (None,"local") and not any((cfg.get("config") or {}).values()),
                 "Foreign cached Terraform backend configuration.")
    return wanted


def reserved(name):
    n=name.lower()
    return n in {"default", "orchestrix-operator","orchestrix-app","orchestrix-upload","orchestrix-verify","orchestrix-retention"} or n.startswith(("confluxor-website-", "orchestrix-website-", "orchestrix-verification"))


def environment(profile, root_flag, admin_arn, account):
    need(re.fullmatch("[0-9]{12}", account) and re.fullmatch(r"[A-Za-z0-9_.-]+", profile), "Explicit owner account and profile required.")
    if root_flag:
        need(profile == "default" and not admin_arn, "Explicit owner-root operation requires the default profile alone.")
    else:
        role = re.fullmatch(rf"arn:aws:iam::{account}:role/([A-Za-z0-9_+=,.@/-]+)", admin_arn or "")
        need(not reserved(profile) and role and not reserved(role[1].split("/")[-1]), "Use the dedicated non-website owner administrator profile and role ARN.")
    need(not any(k.startswith(("AWS_", "TF_")) and v and
                 not (k in ("AWS_PROFILE", "AWS_DEFAULT_PROFILE") and v == profile)
                 for k,v in os.environ.items()), "Start in a clean shell with AWS and Terraform overrides unset.")
    env = {k: os.environ[k] for k in ("PATH","HOME","TMPDIR","LANG","LC_ALL") if k in os.environ}
    env.update(AWS_PROFILE=profile,AWS_DEFAULT_REGION="eu-west-2",AWS_REGION="eu-west-2",
               AWS_EC2_METADATA_DISABLED="true",AWS_IGNORE_CONFIGURED_ENDPOINT_URLS="true",
               TF_IN_AUTOMATION="1",TF_INPUT="0",CHECKPOINT_DISABLE="1")
    return env


def identity(result, account, admin, root):
    arn=result.get("Arn","")
    need(result.get("Account")==account and (arn == f"arn:aws:iam::{account}:root" if root else
         re.fullmatch(rf"arn:aws:sts::{account}:assumed-role/{re.escape(admin.split('/')[-1])}/[^/]+", arn)),
         "Authenticated principal is not the approved owner administrator.")


def session_environment(env, process):
    """Pass the exact expiring CLI session to STS and the legacy provider SDK in memory."""
    fields = ("AccessKeyId", "SecretAccessKey", "SessionToken", "Expiration")
    need(process.get("Version") == 1 and all(isinstance(process.get(k), str) and process[k] for k in fields),
         "Explicit owner profile must yield temporary session credentials with an expiration.")
    try:
        expiry = datetime.fromisoformat(process["Expiration"].replace("Z", "+00:00"))
        need(expiry.tzinfo is not None and expiry > datetime.now(timezone.utc), "Owner session has expired.")
    except (TypeError, ValueError):
        raise ValueError("Owner session has an invalid or expired credential lifetime.") from None
    exact = dict(env)
    exact.pop("AWS_PROFILE", None)
    exact.pop("AWS_DEFAULT_PROFILE", None)
    exact.update(AWS_ACCESS_KEY_ID=process["AccessKeyId"], AWS_SECRET_ACCESS_KEY=process["SecretAccessKey"],
                 AWS_SESSION_TOKEN=process["SessionToken"], AWS_SHARED_CREDENTIALS_FILE=os.devnull,
                 AWS_CONFIG_FILE=os.devnull, AWS_EC2_METADATA_DISABLED="true")
    return exact


def run(args):
    os.umask(0o077)
    root=args.root.absolute()
    env=environment(args.profile, args.owner_root_console_profile, args.admin_role_arn, args.account)
    wanted=verify_root(root, args.account, args.source_sha256)
    plan=args.plan.absolute()
    private(plan.parent,directory=True)
    need(root.resolve() != plan.resolve() and root.resolve() not in plan.resolve().parents, "Keep the saved plan in a separate private directory.")
    if args.operation=="plan":
        need(not plan.exists() and not plan.is_symlink() and not args.approved_sha256, "Use a fresh private plan path.")
    else:
        private(plan)
        need(re.fullmatch("[a-f0-9]{64}", args.approved_sha256 or "") and digest(plan)==args.approved_sha256, "Exact separately approved saved-plan SHA-256 required.")

    def command(argv):
        proc=subprocess.run(argv,cwd=root,env=env,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
        if proc.returncode:
            # Preserve diagnostics privately. A provider error can contain sensitive configuration.
            with tempfile.NamedTemporaryFile(dir=plan.parent,prefix="owner-iam-error-",suffix=".log",delete=False) as f:
                message = proc.stderr
                for field in ("AWS_ACCESS_KEY_ID", "AWS_SECRET_ACCESS_KEY", "AWS_SESSION_TOKEN"):
                    secret = env.get(field)
                    if secret:
                        message = message.replace(secret.encode(), b"[redacted]")
                f.write(message)
                print("Private diagnostic file:", f.name, file=sys.stderr)
            raise ValueError("Owner IAM operation failed. Inspect the private diagnostic.")
        return proc.stdout

    with tempfile.TemporaryDirectory(prefix="website-iam-cli-") as temp:
        config=Path(temp)/"terraform.rc"
        config.write_text("provider_installation { direct {} }\n")
        env["TF_CLI_CONFIG_FILE"]=str(config)
        need(json.loads(command(["terraform","version","-json"]))["terraform_version"]=="1.13.5", "Use Terraform 1.13.5.")
        # AWS CLI understands login_session profiles even if the pinned provider SDK does not.
        # Export only in memory and inspect the same credentials that serve Terraform. Keep
        # stdout and stderr from this credential operation out of all diagnostics and files.
        proc = subprocess.run(["aws", "--profile", args.profile, "--no-cli-pager", "configure",
                               "export-credentials", "--format", "process"], env=env, cwd=root, capture_output=True)
        need(proc.returncode == 0, "Unable to export a temporary session from the exact owner profile.")
        env = session_environment(env, json.loads(proc.stdout))
        del proc
        identity(json.loads(command(["aws","--region","eu-west-2","--no-cli-pager",
                                     "sts","get-caller-identity","--output","json"])),
                 args.account,args.admin_role_arn,args.owner_root_console_profile)
        command(["terraform","init","-input=false","-lockfile=readonly","-no-color"])
        if args.operation=="plan":
            command(["terraform","plan","-input=false","-no-color","-lock-timeout=2m",f"-out={plan}"])
        private(plan)
        with zipfile.ZipFile(plan) as saved:
            members = sorted(n for n in saved.namelist() if n.startswith("tfconfig/") and n != "tfconfig/modules.json")
            need(members==["tfconfig/m-/"+SOURCE] and hashlib.sha256(saved.read(members[0])).hexdigest()==args.source_sha256
                 and digest(root/SOURCE)==args.source_sha256
                 and saved.read(".terraform.lock.hcl")==(root/".terraform.lock.hcl").read_bytes(),
                 "Saved plan does not contain the exact reviewed sole Terraform source.")
        document=json.loads(command(["terraform","show","-json",str(plan)]))
        check_plan(document,wanted,args.account)
        if args.operation=="apply":
            need(digest(plan)==args.approved_sha256, "Saved plan changed since owner approval.")
            command(["terraform","apply","-input=false","-no-color","-lock-timeout=2m",str(plan)])
            print("Applied the reviewed website IAM plan.")
        else:
            print("Inspect the saved plan privately. SHA-256",digest(plan))


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("operation",choices=("plan","apply"))
    parser.add_argument("--root",type=Path,required=True)
    parser.add_argument("--account",required=True)
    parser.add_argument("--profile",required=True)
    parser.add_argument("--admin-role-arn")
    parser.add_argument("--owner-root-console-profile",action="store_true")
    parser.add_argument("--source-sha256",required=True)
    parser.add_argument("--plan",type=Path,required=True)
    parser.add_argument("--approved-sha256")
    try:
        run(parser.parse_args())
    except (KeyError,OSError,ValueError,zipfile.BadZipFile) as err:
        sys.exit(str(err))
