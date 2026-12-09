"""Authorised post-provision administration check; requires iam:SimulatePrincipalPolicy."""

import argparse
import json
import re
import subprocess

from artifact import require


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--role", required=True)
    parser.add_argument("--bucket", required=True)
    parser.add_argument("--archive", required=True)
    parser.add_argument("--distribution", required=True)
    args = parser.parse_args()
    match = re.fullmatch(r"arn:aws:iam::([0-9]{12}):role/[A-Za-z0-9_/+=,.@-]+", args.role)
    require(match, "Supply the Terraform deployment role ARN")
    account = match[1]
    cf = f"arn:aws:cloudfront::{account}:distribution/"
    cases = [
        ("s3:ListBucket", f"arn:aws:s3:::{args.bucket}", True),
        ("s3:ListBucket", f"arn:aws:s3:::{args.archive}", True),
        ("s3:ListBucket", "arn:aws:s3:::unrelated-simulation-only", False),
        ("s3:PutObject", f"arn:aws:s3:::{args.bucket}/index.html", True),
        ("s3:PutObject", f"arn:aws:s3:::{args.archive}/control/current.json", True),
        ("cloudfront:CreateInvalidation", cf + args.distribution, True),
        ("cloudfront:GetDistribution", cf + args.distribution, True),
        ("cloudfront:GetDistribution", cf + "EUNRELATED12345", False),
        ("cloudfront:UpdateDistribution", cf + args.distribution, False),
        ("cloudfront:CreateInvalidation", cf + "EUNRELATED12345", False),
        ("s3:PutObject", "arn:aws:s3:::unrelated-simulation-only/example", False),
        ("s3:GetObject", "arn:aws:s3:::unrelated-simulation-only/example", False),
        ("s3:DeleteObject", f"arn:aws:s3:::{args.archive}/releases/test.zip", False),
        ("iam:PutRolePolicy", args.role, False),
        ("route53:ChangeResourceRecordSets", "arn:aws:route53:::hostedzone/ZUNRELATED", False),
        ("secretsmanager:GetSecretValue", f"arn:aws:secretsmanager:eu-west-2:{account}:secret:example-ABCDEF", False),
    ]
    for action, resource, expected in cases:
        result = subprocess.run(["aws", "iam", "simulate-principal-policy", "--policy-source-arn", args.role,
                                 "--action-names", action, "--resource-arns", resource, "--output", "json",
                                 "--no-cli-pager"], capture_output=True)
        require(result.returncode == 0, "IAM simulator failed")
        evaluations = json.loads(result.stdout)["EvaluationResults"]
        require(len(evaluations) == 1 and (evaluations[0]["EvalDecision"] == "allowed") == expected,
                f"Unexpected effective identity policy decision for {action}")
    print(f"{len(cases)} representative identity policy checks passed")


if __name__ == "__main__":
    main()
