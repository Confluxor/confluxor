"""Independent read-only gate for the exact first release, before and after DNS cutover."""

import argparse
import json
import re
from datetime import datetime, timezone

import smoke
from artifact import ASSET, CSS, DIGEST, DOMAIN, HASHED_ASSET, REVISION, inspect, require
from publish import AWS, require_activated, require_staged


def origin_controls(api, region, account):
    distribution = api.distribution_info()
    arn = f"arn:aws:cloudfront::{account}:distribution/{api.distribution}"
    config = distribution["DistributionConfig"]
    require(distribution["ARN"] == arn and set(config["Aliases"]["Items"]) == {DOMAIN, "www." + DOMAIN},
            "Distribution account or production aliases differ")
    origin_host = f"{api.site}.s3.{region}.amazonaws.com"
    origins = config["Origins"]["Items"]
    require(len(origins) == 1 and origins[0]["DomainName"] == origin_host
            and not origins[0].get("OriginPath")
            and origins[0]["S3OriginConfig"]["OriginAccessIdentity"] == ""
            and config["DefaultCacheBehavior"]["TargetOriginId"] == origins[0]["Id"]
            and config["DefaultCacheBehavior"]["ViewerProtocolPolicy"] == "redirect-to-https"
            and not config["CacheBehaviors"].get("Items"), "Expected one private HTTPS-controlled S3 REST origin")
    control = origins[0]["OriginAccessControlId"]
    require(control, "A signed origin access control is required")
    oac = api.cli("cloudfront", "get-origin-access-control", "--id", control)["OriginAccessControl"]
    signing = oac["OriginAccessControlConfig"]
    require(oac["Id"] == control and signing["OriginAccessControlOriginType"] == "s3"
            and signing["SigningProtocol"] == "sigv4" and signing["SigningBehavior"] == "always",
            "Expected SigV4 on every origin request")
    owner_args = ("--bucket", api.site, "--region", region, "--expected-bucket-owner", account)
    block = api.cli("s3api", "get-public-access-block", *owner_args)["PublicAccessBlockConfiguration"]
    require(all(block.get(k) is True for k in ("BlockPublicAcls", "IgnorePublicAcls", "BlockPublicPolicy",
                                               "RestrictPublicBuckets")), "Content bucket lacks public-access controls")
    status = api.cli("s3api", "get-bucket-policy-status", *owner_args)["PolicyStatus"]
    require(status["IsPublic"] is False, "Content bucket policy is public")
    policy = json.loads(api.cli("s3api", "get-bucket-policy", *owner_args)["Policy"])
    grants = [{k: v for k, v in statement.items() if k != "Sid"}
              for statement in policy["Statement"] if statement["Effect"] == "Allow"]
    require(grants == [{"Effect": "Allow", "Principal": {"Service": "cloudfront.amazonaws.com"},
                         "Action": "s3:GetObject", "Resource": f"arn:aws:s3:::{api.site}/*",
                         "Condition": {"StringEquals": {"AWS:SourceArn": arn}}}],
            "Content bucket read grant must be exclusive to this distribution")
    return distribution["DomainName"], origin_host


def readiness(api, phase, revision, digest, region, account, *, check_endpoint=smoke.check_endpoint):
    require(phase in {"pre-cutover", "post-cutover", "live"}, "Unknown phase")
    require(REVISION.fullmatch(revision) and DIGEST.fullmatch(digest), "Exact revision and ZIP digest required")
    require(re.fullmatch(r"[0-9]{12}", account) and re.fullmatch(r"[a-z]{2}-[a-z]+-[0-9]+", region),
            "Invalid account or storage region")
    require(api.cli("sts", "get-caller-identity")["Account"] == account, "Wrong operator account")
    # Verify private archive ownership separately before trusting journal or artifact data.
    api.cli("s3api", "head-bucket", "--bucket", api.archive, "--region", region, "--expected-bucket-owner", account)
    state, etag = api.journal()
    if phase == "live":
        require(state.get("current") == digest and "pending" not in state and "staged" not in state,
                "Expected the exact committed live website artifact")
    elif phase == "post-cutover" and "activation_record" in state:
        require_activated(api, state, revision, digest)
    else:
        require_staged(state, revision, digest)
    require(etag, "Missing versioned stage pointer")
    doc, files = inspect(api.load_artifact(digest), digest, revision)
    edge, origin = origin_controls(api, region, account)
    listing = api.cli("s3api", "list-objects-v2", "--bucket", api.site, "--region", region,
                      "--expected-bucket-owner", account)
    objects = {obj["Key"] for obj in listing.get("Contents", [])}
    older_assets = objects - files.keys()
    if phase == "live":
        require(all(CSS.fullmatch(key) or
                    ((match := HASHED_ASSET.fullmatch(key)) and ASSET.fullmatch(match[2]))
                    for key in older_assets), "Unexpected non-asset object in the live origin")
    else:
        require(not older_assets, "Initial origin inventory has objects outside the exact staged artifact")
    require(files.keys() <= objects, "Origin is missing approved artifact objects")
    for name, expected in files.items():
        require(api.read(api.site, name)[0] == expected, f"Origin bytes differ: {name}")
    # Every artifact member is checked again over HTTP(S) with normal visitor
    # behavior, including the expected redirects, 404, origin denial and headers.
    check_endpoint(doc, origin, edge=edge if phase == "pre-cutover" else None)
    require(api.journal() == (state, etag), "The staged journal changed during verification")
    return {"phase": phase, "revision": revision, "digest": digest, "distribution": api.distribution,
            "edge": edge, "bucket": api.site, "archive": api.archive, "origin": origin, "domain": DOMAIN,
            "publication_state": doc["mode"], "objects_verified": len(files),
            "checked_at": datetime.now(timezone.utc).isoformat()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("phase", choices=["pre-cutover", "post-cutover", "live"])
    for arg in ("revision", "digest", "bucket", "archive", "distribution", "region", "account"):
        parser.add_argument("--" + arg, required=True)
    args = parser.parse_args()
    api = AWS(args.bucket, args.archive, args.distribution)
    result = readiness(api, args.phase, args.revision, args.digest, args.region, args.account)
    print(json.dumps(result, sort_keys=True))


if __name__ == "__main__":
    main()
