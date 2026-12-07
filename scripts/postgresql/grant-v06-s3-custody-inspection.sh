#!/bin/bash
set -euo pipefail
umask 077
export AWS_IGNORE_CONFIGURED_ENDPOINT_URLS=true AWS_MAX_ATTEMPTS=1 AWS_PAGER=
unset AWS_ENDPOINT_URL AWS_ENDPOINT_URL_STS AWS_ENDPOINT_URL_IAM
read -r -p 'Existing non-root IAM administrator CLI profile: ' admin
[[ "$admin" =~ ^[A-Za-z0-9_.-]+$ && "$admin" != default && "$admin" != orchestrix-operator && "$admin" != orchestrix-upload && "$admin" != orchestrix-verify && "$admin" != orchestrix-retention && "$admin" != orchestrix-app ]] || exit 2
retention_arn=$(aws --profile orchestrix-retention configure get role_arn 2>/dev/null)
[[ "$retention_arn" =~ ^arn:aws:iam::([0-9]{12}):role/[A-Za-z0-9_+=,.@/-]+$ ]] || exit 2
account=${BASH_REMATCH[1]}
aws_for() {
    aws --profile "$1" --region us-east-1 --no-cli-pager "${@:2}"
}
identity() {
    aws_for "$1" sts get-caller-identity --query Arn --output text 2>/dev/null
}
admin_arn=$(identity "$admin")
[[ "$admin_arn" =~ ^arn:aws:(iam::${account}:user/|sts::${account}:assumed-role/)[A-Za-z0-9_+=,.@/-]+$ ]] || exit 2
retention_session=$(identity orchestrix-retention)
verifier_session=$(identity orchestrix-verify)
[[ "$retention_session" == "arn:aws:sts::$account:assumed-role/${retention_arn##*/}/"* &&
   "$verifier_session" == "arn:aws:sts::$account:assumed-role/orchestrix-custody-verifier/"* &&
   "${retention_arn##*/}" != orchestrix-custody-verifier ]] || exit 2
policy_file=$(mktemp -t orchestrix-custody-policy)
trap 'rm -f "$policy_file"' EXIT
cat > "$policy_file" <<JSON
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": [
        "s3:GetBucketVersioning",
        "s3:GetBucketObjectLockConfiguration",
        "s3:GetEncryptionConfiguration",
        "s3:GetBucketPublicAccessBlock",
        "s3:GetBucketOwnershipControls"
      ],
      "Resource": "arn:aws:s3:::orchestrix-v06-custody-test"
    },
    {
      "Effect": "Allow",
      "Action": "s3:ListBucketVersions",
      "Resource": "arn:aws:s3:::orchestrix-v06-custody-test",
      "Condition": {"StringEquals": {"s3:prefix": "governance/v06-custody-verification.cms"}}
    },
    {
      "Effect": "Allow",
      "Action": "iam:SimulatePrincipalPolicy",
      "Resource": "$retention_arn"
    }
  ]
}
JSON
if ! aws_for "$admin" iam put-role-policy --role-name orchestrix-custody-verifier \
    --policy-name V06SyntheticCustodyInspection --policy-document "file://$policy_file" >/dev/null 2>&1; then
    echo 'Verifier policy update failed. Check the selected administrator permissions.' >&2
    exit 2
fi
echo 'Applied V06SyntheticCustodyInspection to orchestrix-custody-verifier.'
