"""Discover applicable management-event trails with the current short-lived AWS identity."""
import argparse
from datetime import datetime, timedelta, timezone
import json
import re
import subprocess
import sys


def aws(region, *arguments):
    result = subprocess.run(["aws", *arguments, "--region", region, "--output", "json", "--no-cli-pager"],
                            capture_output=True, check=False, text=True)
    if result.returncode:
        raise ValueError("AWS read failed. Check the selected profile and CloudTrail read permissions.")
    return json.loads(result.stdout)


def unrestricted(selectors):
    """Only recognise demonstrable, unrestricted read and write management coverage."""
    modes = set()
    for selector in selectors.get("EventSelectors", []):
        if selector.get("IncludeManagementEvents") is True and not selector.get("ExcludeManagementEventSources"):
            mode = selector.get("ReadWriteType")
            if mode == "All":
                return True
            modes.add(mode)
    for selector in selectors.get("AdvancedEventSelectors", []):
        fields = selector.get("FieldSelectors", [])
        categories = [f for f in fields if f.get("Field") == "eventCategory"]
        if categories != [{"Field": "eventCategory", "Equals": ["Management"]}]:
            continue
        extra = [f for f in fields if f.get("Field") != "eventCategory"]
        if not extra:
            return True
        for flag, mode in (("true", "ReadOnly"), ("false", "WriteOnly")):
            if extra == [{"Field": "readOnly", "Equals": [flag]}]:
                modes.add(mode)
    return {"ReadOnly", "WriteOnly"} <= modes


def recent_delivery(status):
    timestamp = status.get("LatestDeliveryTime")
    if not timestamp or status.get("LatestDeliveryError"):
        return False
    try:
        if isinstance(timestamp, (int, float)):
            latest = datetime.fromtimestamp(timestamp, timezone.utc)
        else:
            latest = datetime.fromisoformat(timestamp.replace("Z", "+00:00"))
        return timedelta(0) <= datetime.now(timezone.utc) - latest <= timedelta(days=1)
    except (ValueError, TypeError, OverflowError):
        return False


def discover(account, region):
    if not re.fullmatch("[0-9]{12}", account) or not re.fullmatch(r"[a-z]{2}-[a-z]+-[0-9]+", region):
        raise ValueError("Supply the approved AWS account and region.")
    if aws(region, "sts", "get-caller-identity")["Account"] != account:
        raise ValueError("Current identity differs from the approved website account.")
    trails = aws(region, "cloudtrail", "describe-trails", "--include-shadow-trails")["trailList"]
    covered = False
    for index, trail in enumerate(trails, start=1):
        # Inspect only trails visible to this account, including organisation shadow trails.
        home, arn = trail["HomeRegion"], trail["TrailARN"]
        org = trail.get("IsOrganizationTrail") is True
        try:
            status = aws(home, "cloudtrail", "get-trail-status", "--name", arn)
            selectors = aws(home, "cloudtrail", "get-event-selectors", "--trail-name", arn)
        except ValueError:
            print(f"Trail {index}: details unavailable to the current principal.")
            continue
        running = status.get("IsLogging") is True
        delivered = recent_delivery(status)
        both = unrestricted(selectors)
        multi = trail.get("IsMultiRegionTrail") is True
        global_events = trail.get("IncludeGlobalServiceEvents") is True
        print(f"Trail {index}: home={home} organisation={org} logging={running} "
              f"delivery_within_24h={delivered} multi_region={multi} global_events={global_events} "
              f"unrestricted_management_reads_and_writes={both}")
        covered |= all((running, delivered, both, multi, global_events))
    return covered


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--aws-account", required=True)
    parser.add_argument("--region", default="eu-west-2")
    args = parser.parse_args()
    try:
        if not discover(args.aws_account, args.region):
            sys.exit("Account-wide management coverage unverified. Obtain the account audit owner's evidence.")
        print("Active multi-region management coverage observed for this account.")
    except (KeyError, ValueError, OSError) as err:
        sys.exit(str(err))
