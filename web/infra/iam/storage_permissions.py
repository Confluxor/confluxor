"""Policies for the actual S3 resources, three backend keys and three CMKs."""
import re


def statement(sid, actions, resources, condition=None):
    result = {"Sid": sid, "Effect": "Allow", "Action": actions, "Resource": resources}
    if condition:
        result["Condition"] = condition
    return result


def policies(config):
    account, region, prefix, bucket = (config[key] for key in ("account", "region", "prefix", "state_bucket"))
    arns = config.get("key_arns", {})
    regions = {"state": region, "evidence": region, "alerts": "us-east-1"}
    if not isinstance(arns, dict) or set(arns) - regions.keys():
        raise ValueError("key_arns must contain only the website state, evidence or alerts key.")
    for name, arn in arns.items():
        pattern = rf"arn:aws:kms:{regions[name]}:{account}:key/[0-9a-f]{{8}}(?:-[0-9a-f]{{4}}){{3}}-[0-9a-f]{{12}}"
        if not isinstance(arn, str) or not re.fullmatch(pattern, arn):
            raise ValueError("Bind each website KMS key to its actual regional key ARN.")
    if len(set(arns.values())) != len(arns):
        raise ValueError("The website requires separate keys for state, evidence and alarms.")

    state = f"arn:aws:s3:::{bucket}"
    state_logs = state + "-audit"
    content, archive, logs, evidence = [f"arn:aws:s3:::{prefix}-{suffix}" for suffix in
                                       ("content", "archive", "logs", "evidence")]
    buckets = [state, state_logs, content, archive, logs, evidence]
    state_paths = [f"website/{name}.tfstate" for name in ("bootstrap", "zone", "production")]
    states = [f"{state}/{path}" for path in state_paths]
    locks = [path + ".tflock" for path in states]
    regional = {"StringEquals": {"aws:RequestedRegion": region, "s3:ResourceAccount": account}}
    plan = [
        # v6.30.0 refreshes embedded legacy settings on aws_s3_bucket even when separately managed.
        statement("RefreshSixWebsiteBuckets", [
            "s3:GetBucketAcl", "s3:GetBucketCORS", "s3:GetBucketLocation", "s3:GetBucketLogging",
            "s3:GetBucketObjectLockConfiguration", "s3:GetBucketOwnershipControls", "s3:GetBucketPolicy",
            "s3:GetBucketPublicAccessBlock", "s3:GetBucketRequestPayment", "s3:GetBucketTagging",
            "s3:GetBucketVersioning", "s3:GetBucketWebsite", "s3:GetAccelerateConfiguration",
            "s3:GetEncryptionConfiguration", "s3:GetLifecycleConfiguration", "s3:GetReplicationConfiguration",
            "s3:ListBucket",
        ], buckets, regional),
        statement("CheckPublicOriginPolicy", ["s3:GetBucketPolicyStatus"], [content], regional),
        statement("VerifyStagedOriginAndDeploymentEvidence", ["s3:GetObject"],
                  [content + "/*", archive + "/control/current.json",
                   archive + "/records/*.json", archive + "/releases/*.zip"], regional),
        statement("ReadCurrentState", ["s3:GetObject"], states, regional),
        statement("AcquireReleaseNativeBackendLocks", ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"], locks, regional),
    ]
    # Identity-level denies also apply if a website resource policy later grants this session access.
    plan.extend([
        {"Effect":"Deny", "Action":["s3:PutObject", "s3:DeleteObject", "s3:DeleteObjectVersion"],
         "Resource":[content + "/*", archive + "/*"]},
        {"Effect":"Deny", "Action":["s3:GetObject", "s3:GetObjectVersion"],
         "Resource":[container + "/*" for container in (logs, state_logs, evidence)]},
    ])
    apply = [
        statement("CreateSixWebsiteBuckets", ["s3:CreateBucket"], buckets,
                  {"StringEquals": {"s3:LocationConstraint": region, "aws:RequestedRegion": region}}),
        statement("ConfigureSixWebsiteBuckets", [
            "s3:PutBucketPublicAccessBlock", "s3:PutBucketOwnershipControls", "s3:PutBucketVersioning",
            "s3:PutEncryptionConfiguration", "s3:PutBucketPolicy",
        ], buckets, regional),
        statement("EnableNativeS3Delivery", ["s3:PutBucketLogging"], [state, content, archive], regional),
        statement("MaintainLogRetention", ["s3:PutLifecycleConfiguration"], [logs, state_logs, evidence], regional),
        statement("PersistCurrentState", ["s3:PutObject"], states, regional),
    ]
    audit = []
    for name, container, keys in (
        ("StateLogs", state_logs, ["state/"]),
        ("OriginLogs", logs, ["s3/content/", "s3/archive/"]),
        ("Evidence", evidence, [f"AWSLogs/{account}/CloudFront/", f"trail/AWSLogs/{account}/"]),
    ):
        audit.append(statement("List" + name, ["s3:ListBucket", "s3:ListBucketVersions"], [container],
                               {"StringEquals": regional["StringEquals"], "StringLike": {"s3:prefix": [k + "*" for k in keys]}}))
        audit.append(statement("Read" + name, ["s3:GetObject", "s3:GetObjectVersion"], [container + "/" + k + "*" for k in keys], regional))
    recovery = [
        statement("InventoryStateVersions", ["s3:ListBucket", "s3:ListBucketVersions"], [state],
                  {"StringEquals": dict(regional["StringEquals"], **{"s3:prefix": state_paths + [p + ".tflock" for p in state_paths]})}),
        statement("RestoreStateVersion", ["s3:GetObject", "s3:GetObjectVersion", "s3:PutObject"], states, regional),
        statement("InspectAndClearStaleStateLocks", ["s3:GetObject", "s3:DeleteObject"], locks, regional),
    ]
    # CreateKey cannot be resource-scoped. No tag, grant, import, disable or delete authority.
    custodian = []
    create = [statement("CreateWebsiteSymmetricKeys", ["kms:CreateKey"], ["*"],
                           {"StringEquals": {"aws:RequestedRegion": [region, "us-east-1"],
                                             "kms:KeySpec": "SYMMETRIC_DEFAULT", "kms:KeyUsage": "ENCRYPT_DECRYPT",
                                             "kms:KeyOrigin": "AWS_KMS"}, "Bool": {"kms:MultiRegion": "false"},
                            "BoolIfExists": {"kms:BypassPolicyLockoutSafetyCheck": "false"}})]
    if arns:
        read = ["kms:DescribeKey", "kms:GetKeyPolicy", "kms:GetKeyRotationStatus", "kms:ListResourceTags"]
        plan.append(statement("RefreshExactWebsiteKeys", read, list(arns.values())))
        custodian.append(statement("MaintainWebsiteKeys", [*read, "kms:PutKeyPolicy", "kms:EnableKeyRotation",
                                                          "kms:UpdateKeyDescription"], list(arns.values())))
    if "state" in arns:
        state_crypto = statement("BackendCryptographyThroughS3", ["kms:Decrypt", "kms:Encrypt", "kms:GenerateDataKey"],
                                 [arns["state"]], {"StringEquals": {"kms:ViaService": f"s3.{region}.amazonaws.com",
                                                                   "kms:EncryptionContext:aws:s3:arn": state}})
        plan.append(state_crypto)
        recovery.append(state_crypto)
    if "evidence" in arns:
        audit.append(statement("ReadEvidenceThroughS3", ["kms:Decrypt"], [arns["evidence"]],
                               {"StringEquals": {"kms:ViaService": f"s3.{region}.amazonaws.com"},
                                "StringLike": {"kms:EncryptionContext:aws:s3:arn": f"{evidence}/*"}}))
    return {"plan": plan, "apply": apply, "audit": audit, "recovery": recovery, "custodian": custodian, "custodian_create": create}
