"""Build the isolated, owner-operated Terraform JSON root for the website IAM identities."""
import json

from website_profile import USER


def policy_text(statements):
    return document_text({"Version": "2012-10-17", "Statement": statements})


def document_text(document):
    # A Terraform JSON string is a template expression. Keep any IAM policy
    # variables as literal AWS syntax in the JSON that reaches the provider.
    return json.dumps(document, separators=(",", ":")).replace("${", "$${").replace("%{", "%%{")


def configuration(c, *, documents, role_names, until, key_creation):
    account = c["account"]
    iam = f"arn:aws:iam::{account}:"
    user_arn = iam + "user/" + USER
    user_ref = "aws_iam_user.operator"
    assume = {"Effect": "Allow", "Action": "sts:AssumeRole",
              "Resource": iam + "role/" + role_names["plan"],
              "Condition": {"Bool": {"aws:MultiFactorAuthPresent": "true"}}}
    resources = {
        "aws_iam_user": {"operator": {"name": USER}},
        "aws_iam_user_policy_attachment": {"login": {
            "user": USER, "policy_arn": "arn:aws:iam::aws:policy/SignInLocalDevelopmentAccess",
            "depends_on": [user_ref]}},
        "aws_iam_user_policy": {
            "password": {"name": "ChangeOwnConsolePassword", "user": USER,
                         "policy": policy_text([
                             {"Effect": "Allow", "Action": "iam:ChangePassword", "Resource": user_arn},
                             {"Effect": "Allow", "Action": "iam:GetAccountPasswordPolicy", "Resource": "*"}]),
                         "depends_on": [user_ref]},
            "assume": {"name": "AssumeWebsiteInfrastructureOnly", "user": USER,
                       "policy": policy_text([assume]), "depends_on": [user_ref, "aws_iam_role.plan"]},
        },
        "aws_iam_role": {},
        "aws_iam_policy": {},
        "aws_iam_role_policy_attachment": {},
    }
    for group, role_name in role_names.items():
        operator = group == "plan"
        principal = user_arn if operator else c["trustees"][group]
        stmt = {"Effect": "Allow", "Principal": {"AWS": principal}, "Action": "sts:AssumeRole"}
        if operator or ":user/" in principal:
            stmt["Condition"] = {"Bool": {"aws:MultiFactorAuthPresent": "true"}}
        role = {"name": role_name, "max_session_duration": 3600, "assume_role_policy": policy_text([stmt])}
        if operator:
            role["depends_on"] = [user_ref]
        resources["aws_iam_role"][group] = role

    for group, group_documents in documents.items():
        role = {"apply": "plan", "custodian_create": "custodian"}.get(group, group)
        for index, document in enumerate(group_documents, start=1):
            label = f"{group}_{index}"
            name = "confluxor-website-" + group.replace("_", "-") + f"-{index}"
            resources["aws_iam_policy"][label] = {"name": name, "policy": document_text(document)}
            if group == "apply" and not until or group == "custodian_create" and not (until and key_creation):
                continue
            resources["aws_iam_role_policy_attachment"][label] = {
                "role": role_names[role], "policy_arn": iam + "policy/" + name,
                "depends_on": [f"aws_iam_role.{role}", f"aws_iam_policy.{label}"],
            }
    return {
        "terraform": {"required_version": "= 1.13.5", "required_providers": {
            "aws": {"source": "hashicorp/aws", "version": "= 6.30.0"}}},
        "provider": {"aws": {"region": c["region"], "allowed_account_ids": [account]}},
        "resource": resources,
    }
