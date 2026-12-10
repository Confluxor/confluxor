"""Exercise public custody selections against a stock Worker, PostgreSQL, CLI and browser."""
import hashlib
import importlib.util
import json
import os
import secrets
import subprocess
import uuid
from datetime import datetime, timedelta, timezone
from pathlib import Path

from provider_evidence_acceptance import GRANTS, SCOPES, ProviderEvidence


def exercise(app):
    module = Path(__file__).resolve().parents[3] / "tests/independent/engineering/qualified_runtime.py"
    spec = importlib.util.spec_from_file_location("portal_fixture_gateway", module)
    wire = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(wire)
    root = app.root / "reference-custody"
    root.mkdir(mode=0o700)
    worker = str(app.root / "worker/Orchestrix.Worker.dll")
    provider, model, deployment, version = "fixture-local", "fixture-model-v1", str(uuid.uuid4()), str(uuid.uuid4())
    calls, errors = [], []
    endpoint, cert = wire.start_recipient(app, "local", "synthetic", calls, errors)
    key, anchor = root / "qualifier.pem", root / "qualifier.der"
    app.openssl("genpkey", "-algorithm", "EC", "-pkeyopt", "ec_paramgen_curve:P-256", "-out", str(key))
    anchor.write_bytes(app.openssl("pkey", "-in", str(key), "-pubout", "-outform", "DER"))
    now = datetime.now(timezone.utc)

    def stamp(seconds):
        return (now + timedelta(seconds=seconds)).isoformat()

    def private(name, value):
        path = root / name
        with path.open("xb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(json.dumps(value).encode("utf-8"))
        return path, hashlib.sha256(path.read_bytes()).hexdigest()

    def operator(*args, data=None):
        result = subprocess.run([app.tools["dotnet"], worker, *args], capture_output=True,
            input=data or b"", cwd=app.root, timeout=20,
            env={"HOME":str(app.root),"PATH":os.defpath,"DOTNET_CLI_TELEMETRY_OPTOUT":"1"})
        app.assertEqual(0,result.returncode,"Disposable custody operator rejected fixture")
        return result.stdout.decode("ascii").strip()

    pin = wire.digest(cert)
    evidence = dict(version=1,contract="orchestrix-inference-v1",provider=provider,model=model,
        modelRevision="synthetic-revision",funding="local",endpoint=endpoint,certificateSha256=pin,
        tlsRootDer=wire.encode(cert),recipient=provider,location="inside",enforcement="contained-offline-v1",
        healthy=True,modelReady=True,assessmentSha256=wire.digest(b"synthetic-reference"),localMemoryMiB=256,
        maximumConcurrent=1,priceVersion="fixture-v1",currency="USD",maximumUsd=0,prepaidBalanceUsd=None,
        inputBytes=65536,inputTokens=32000,outputTokens=4096,outputBytes=16000,verifiedAt=stamp(-1),
        statusExpiresAt=stamp(240),expiresAt=stamp(600),observations=[dict(fixture=f,reviewVersion="fixture-v1",
        reviewedAt=stamp(-2),latencyMs=1,totalTokens=5,passed=True) for f in ("first","second")])
    payload = json.dumps(evidence).encode()
    signature = wire.p1363(app.openssl("dgst","-sha256","-sign",str(key),data=payload))
    signed, _ = private("route.json", dict(version=1,algorithm="ES256",payload=wire.encode(payload),signature=wire.encode(signature)))
    catalog = dict(app.base_catalog,profile="qualified-inference",version=2,readPaths=[app.source_path],
        writablePaths=[app.source_path],checks=["source-sha256"],expectedSourceSha256={app.source_path:wire.digest(app.after.encode())})
    for field in ("jsonCheckPath","jsonCheckProperty","jsonCheckExpected","context"):
        catalog.pop(field,None)
    # No enrolled run is submitted. Execution remains administratively disabled.
    catalog["gateways"] = dict(evidenceFiles=[str(signed)],runs=[dict(run=str(uuid.uuid4()),member=app.owner,
        task=app.source_task,revision="synthetic",mode="Analyze",provider=provider,model=model,recipient=provider,
        qualificationSha256=wire.digest(payload),funding="Local",maximumRunUsd=0,expiresAt=stamp(590))])
    installed, _ = private("catalog.json",catalog)
    binding = "ORCHESTRIX_GATEWAY_TOKEN_"+wire.digest((provider+"\n"+endpoint+"\n"+pin).encode())
    secret = secrets.token_hex(24)
    commitment = operator("provider-credential-version","stage",str(root),version,
        data=json.dumps(dict(provider=provider,endpoint=endpoint,certificateSha256=pin,token=secret)).encode())
    app.assertRegex(commitment,r"^[0-9a-f]{64}$")
    manifest, digest = private("versions.json",dict(version=1,routes=[dict(provider=provider,model=model,
        binding=binding,credentialVersion=version,commitment=commitment)]))
    with (root/"rotation.lock").open("xb") as gate:
        os.fchmod(gate.fileno(),0o600)
    epoch, epoch_pin = private("credential-epoch.json",dict(version=1,generation=1,phase="active",artifacts={"provider":digest}))
    provider_evidence = ProviderEvidence(private, deployment, evidence, payload)
    operations = ["installation.providers.read","installation.credentials.read","installation.credentials.validate", *GRANTS]
    grants, grant_pin = private("grants.json",dict(version=1,deployment=deployment,
        grants=[dict(principal=app.owner,operation=action) for action in operations]))
    activation = str(uuid.UUID(operator("installation-grants","activate",str(grants),deployment,"uninitialized",grant_pin)))
    app.credential_environment={"ORCHESTRIX_MANAGEMENT_"+name:value for name,value in dict(
        GOVERNANCE_DEPLOYMENT_ID=deployment,INSTALLATION_GRANTS_FILE=str(grants),ENGINEERING_FILE=str(installed),
        CREDENTIAL_EPOCH_FILE=str(epoch),CREDENTIAL_EPOCH_SHA256=epoch_pin,PROVIDER_CREDENTIAL_VERSIONS=str(manifest),
        PROVIDER_CREDENTIAL_DIRECTORY=str(root),ADMISSION="disabled",DISPATCH="disabled",PUBLICATION="disabled").items()}
    app.credential_environment["ORCHESTRIX_ENGINEERING_GATEWAY_TRUST_KEY"]=str(anchor)
    app.credential_environment.update(provider_evidence.settings)
    app.portal_scopes += " platform:providers:read platform:credentials:read platform:credentials:validate " + " ".join(SCOPES)
    observed = app.browser_journey("credentials","auth0")
    digest_text = lambda s: hashlib.sha256(s.encode()).hexdigest()
    ref = digest_text("provider-reference-v1\n"+deployment+"\n"+provider)
    recipient = digest_text("provider-recipient-v1\n"+deployment+"\n"+provider+"\n"+provider)
    app.assertEqual((ref,version,recipient),(observed["ref"],observed["version"],observed["recipient"]))
    operation = str(uuid.UUID(observed["operation"]))

    def cli(*args):
        result = subprocess.run([app.tools["dotnet"],str(app.root/"cli/OrchestrixCli.dll"),"--loopback-ca",str(app.tls_cert),
            "--origin",f"https://127.0.0.1:{app.web_port}","--token-stdin","--json","platform",*args],input=app.jwt("owner")+"\n",
            text=True,capture_output=True,cwd=app.root,timeout=15,env={"HOME":str(app.root),"PATH":os.defpath})
        app.assertEqual(0,result.returncode,"Headless credential metadata operation failed")
        return json.loads(result.stdout)["data"]

    detail = cli("credential",ref)
    app.assertEqual(cli("credentials")["references"],[detail])
    for field in ("ref","recipient","version","receipt"):
        app.assertEqual(detail[field],observed[field])
    app.assertEqual(("unknown",None,None),(detail["upstreamValidity"],detail["expiresAtUtc"],detail["qualifiedAtUtc"]))
    app.assertTrue(all(s not in json.dumps(detail) for s in (binding,secret,commitment,endpoint)))
    replay = cli("validate-credential",operation,ref,version,detail["receipt"])
    app.assertEqual("selection-validated",replay["state"])
    verified = app.sql("orchestrix_test",f"""SELECT count(*) FROM observability.governance_archive
        WHERE governance->>'deployment'='{deployment}' AND governance->>'request'='{operation}'
          AND governance->>'actor'='{app.owner}' AND governance->>'outcome'='5'""").stdout.strip()
    app.assertGreaterEqual(int(verified),1,"Missing authoritative completed disclosure")
    provider_evidence.check(app, cli, detail, observed,
        (binding, secret, commitment, endpoint, pin, digest, wire.digest(payload), str(root), str(key)))
    empty, empty_hash = private("withdrawn.json",dict(version=1,deployment=deployment,grants=[]))
    os.replace(empty,grants)
    uuid.UUID(operator("installation-grants","activate",str(grants),deployment,activation,empty_hash))
    app.assertEqual(403,app.api("GET","/api/v1/platform/credential-references/"+ref)[0])
    provider_evidence.check_withdrawn_grant(app)
    app.assertEqual([],calls)
    app.assertEqual([],errors)
