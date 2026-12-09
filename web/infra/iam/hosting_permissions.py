"""Terraform service permissions for website hosting. The apply list supplements the plan list."""
import re


def policies(config):
    account = config["account"]
    prefix = config["prefix"]
    region = config["region"]
    if not re.fullmatch(r"[0-9]{12}", account) or not re.fullmatch(r"[a-z][a-z0-9-]{3,35}[a-z0-9]", prefix) or region != "eu-west-2":
        raise ValueError("Invalid website account, prefix or storage region")
    ids = config.get("edge_ids", {})
    uuid = r"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}"
    patterns = {"distribution": r"E[A-Z0-9]{5,31}", "origin_access_control": r"[A-Z0-9]{5,64}",
                "cache_policy": uuid, "headers_policy": uuid, "certificate": uuid,
                "delivery": r"[a-zA-Z0-9_-]{1,64}"}
    if not isinstance(ids, dict) or ids.keys() - patterns.keys() or any(
            not isinstance(value, str) or not re.fullmatch(patterns[key], value) for key, value in ids.items()):
        raise ValueError("Supply only exact website resource IDs from reviewed state")
    email = config.get("notification_email")
    if email is not None and not re.fullmatch(r"[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,63}", email):
        raise ValueError("Supply the privately approved notification mailbox")

    result = {"plan": [], "apply": [], "audit": []}

    def grant(phase, service, actions, resources, requested_region=None, conditions=None):
        condition = {k: dict(v) for k, v in (conditions or {}).items()}
        if requested_region:
            condition.setdefault("StringEquals", {})["aws:RequestedRegion"] = requested_region
        statement = {"Effect": "Allow", "Action": [f"{service}:{action}" for action in actions.split()],
                     "Resource": resources}
        if condition:
            statement["Condition"] = condition
        result[phase].append(statement)

    edge = "us-east-1"
    cf = f"arn:aws:cloudfront::{account}:"
    distribution = cf + "distribution/" + ids.get("distribution", "*")
    function = cf + f"function/{prefix}-routes"
    certificate = f"arn:aws:acm:{edge}:{account}:certificate/" + ids.get("certificate", "*")
    acl = f"arn:aws:wafv2:{edge}:{account}:global/webacl/{prefix}-edge/*"

    # These create actions have no resource-level authorization. OAC and the two
    # policies have untaggable generated IDs. Exact update grants follow enrolment.
    pending = {"distribution": "CreateDistribution CreateFunction", "cache_policy": "CreateCachePolicy",
               "headers_policy": "CreateResponseHeadersPolicy", "origin_access_control": "CreateOriginAccessControl"}
    creates = " ".join(actions for key, actions in pending.items() if key not in ids)
    if creates:
        grant("apply", "cloudfront", creates, "*", edge)
    grant("plan", "cloudfront", "GetDistribution ListTagsForResource", distribution, edge)
    grant("plan", "cloudfront", "GetFunction DescribeFunction", function, edge)
    grant("apply", "cloudfront", "UpdateFunction PublishFunction", function, edge)
    # The provider sends CreateDistributionWithTags even for its empty tag set.
    # Its dependent tag check may succeed only without tag keys; the role cannot label other distributions.
    if "distribution" not in ids:
        grant("apply", "cloudfront", "TagResource", distribution, edge, {"Null": {"aws:TagKeys": "true"}})
    for key, resource_type, api in [
        ("origin_access_control", "origin-access-control", "OriginAccessControl"),
        ("cache_policy", "cache-policy", "CachePolicy"),
        ("headers_policy", "response-headers-policy", "ResponseHeadersPolicy"),
    ]:
        resource = cf + resource_type + "/" + ids.get(key, "*")
        grant("plan", "cloudfront", "Get" + api, resource, edge)
        if key in ids:
            grant("apply", "cloudfront", "Update" + api, resource, edge)
    if "distribution" in ids:
        grant("apply", "cloudfront", "UpdateDistribution AllowVendedLogDeliveryForResource", distribution, edge)

    grant("plan", "acm", "DescribeCertificate ListTagsForCertificate", certificate, edge)
    if "certificate" not in ids:
        grant("apply", "acm", "RequestCertificate", "*", edge, {
            "ForAllValues:StringEquals": {"acm:DomainNames": ["confluxor.io", "www.confluxor.io"]},
            "Null": {"acm:DomainNames": "false"}, "StringEquals": {"acm:ValidationMethod": "DNS"},
            "StringEqualsIfExists": {"acm:Export": "DISABLED"},
        })
    grant("plan", "wafv2", "GetWebACL ListTagsForResource", acl, edge)
    grant("apply", "wafv2", "CreateWebACL UpdateWebACL", acl, edge)

    logs = f"arn:aws:logs:{edge}:{account}:"
    source = logs + f"delivery-source:{prefix}-access"
    destination = logs + f"delivery-destination:{prefix}-logs"
    delivery = logs + "delivery:" + ids.get("delivery", "*")
    grant("plan", "logs", "GetDeliverySource", source, edge)
    grant("plan", "logs", "GetDeliveryDestination", destination, edge)
    grant("plan", "logs", "GetDelivery", delivery, edge)
    grant("plan", "logs", "ListTagsForResource", [source, destination, delivery], edge)
    if "distribution" in ids:
        grant("apply", "logs", "PutDeliverySource", source, edge, {
            "ForAllValues:ArnEquals": {"logs:LogGeneratingResourceArns": distribution},
            "Null": {"logs:LogGeneratingResourceArns": "false"},
        })
    grant("apply", "logs", "PutDeliveryDestination", destination, edge, {
        "ArnEquals": {"logs:DeliveryDestinationResourceArn": f"arn:aws:s3:::{prefix}-evidence"},
    })
    if "delivery" not in ids:
        grant("apply", "logs", "CreateDelivery", [source, destination, delivery], edge)
    else:
        grant("apply", "logs", "UpdateDeliveryConfiguration", [source, destination, delivery], edge)

    evidence_topic = f"arn:aws:sns:{region}:{account}:{prefix}-evidence-access"
    alarms_topic = f"arn:aws:sns:{edge}:{account}:{prefix}-alerts"
    topics = [evidence_topic, alarms_topic]
    grant("plan", "sns", "GetTopicAttributes ListTagsForResource ListSubscriptionsByTopic GetSubscriptionAttributes", topics)
    grant("apply", "sns", "CreateTopic SetTopicAttributes", topics)
    if email:
        grant("apply", "sns", "Subscribe", topics, conditions={
            "StringEquals": {"sns:Protocol": "email", "sns:Endpoint": email},
        })

    rule = f"arn:aws:events:{region}:{account}:rule/{prefix}-evidence-access"
    grant("plan", "events", "DescribeRule ListTargetsByRule ListTagsForResource", rule, region)
    grant("apply", "events", "PutRule", rule, region)
    grant("apply", "events", "PutTargets", rule, region, {
        "ForAllValues:ArnEquals": {"events:TargetArn": evidence_topic}, "Null": {"events:TargetArn": "false"},
    })
    alarm = f"arn:aws:cloudwatch:{edge}:{account}:alarm:{prefix}-edge-5xx"
    grant("plan", "cloudwatch", "DescribeAlarms ListTagsForResource", alarm, edge)
    grant("apply", "cloudwatch", "PutMetricAlarm", alarm, edge, {
        "ForAllValues:StringEquals": {"cloudwatch:AlarmActions": alarms_topic},
        "Null": {"cloudwatch:AlarmActions": "false"},
    })
    budget = f"arn:aws:budgets::{account}:budget/{prefix}-account-monthly"
    grant("plan", "budgets", "ViewBudget ListTagsForResource", budget)
    grant("apply", "budgets", "ModifyBudget", budget)
    trail = f"arn:aws:cloudtrail:{region}:{account}:trail/{prefix}-log-access"
    grant("plan", "cloudtrail", "DescribeTrails ListTrails", "*", region)
    # The coverage probe checks each discovered trail in its home region.
    grant("plan", "cloudtrail", "GetTrailStatus GetEventSelectors", f"arn:aws:cloudtrail:*:{account}:trail/*")
    grant("plan", "cloudtrail", "GetInsightSelectors ListTags", trail, region)
    grant("apply", "cloudtrail", "CreateTrail UpdateTrail StartLogging PutEventSelectors", trail, region)
    # validate-logs uses the explicit trail bucket/prefix, obtains its region and
    # downloads CloudTrail's regional public signing keys (no resource-level ARN).
    grant("audit", "cloudtrail", "ListPublicKeys", "*", region)
    grant("audit", "s3", "GetBucketLocation", f"arn:aws:s3:::{prefix}-evidence", region)
    # Object/version and KMS reads for the probe are separate storage grants.
    if "distribution" in ids and "delivery" in ids:
        grant("audit", "cloudfront", "GetDistribution", distribution, edge)
        grant("audit", "logs", "GetDelivery", delivery, edge)
        grant("audit", "logs", "GetDeliverySource", source, edge)
        grant("audit", "logs", "GetDeliveryDestination", destination, edge)
    return result
