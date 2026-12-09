"""Permissions for reading owner-managed identities and delegating alert delivery."""


def policies(config):
    iam = f"arn:aws:iam::{config['account']}"
    alert = f"{iam}:role/{config['prefix']}-evidence-access"
    deploy = f"{iam}:role/{config['prefix']}-deployment-role"
    return {
        "plan": [
            {"Sid": "InspectWebsiteServiceRoles", "Effect": "Allow",
             "Action": ["iam:GetRole", "iam:GetRolePolicy", "iam:ListRolePolicies", "iam:ListAttachedRolePolicies",
                        "iam:ListRoleTags"], "Resource": [alert, deploy]},
            {"Sid": "InspectGitHubProvider", "Effect": "Allow", "Action": "iam:GetOpenIDConnectProvider",
             "Resource": f"{iam}:oidc-provider/token.actions.githubusercontent.com"},
            {"Sid": "VerifyWebsiteDeploymentRole", "Effect": "Allow", "Action": "iam:SimulatePrincipalPolicy",
             "Resource": deploy},
        ],
        "apply": [
            {"Sid": "DelegateEvidenceAlerts", "Effect": "Allow", "Action": "iam:PassRole", "Resource": alert,
             "Condition": {"StringEquals": {"iam:PassedToService": "events.amazonaws.com"}}},
        ],
    }


def boundaries(config):
    # IAM trust and inline policy changes stay with the account owner's separate administrator.
    return {}
