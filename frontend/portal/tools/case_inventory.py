"""Compare independent acceptance identities including parameterized case multiplicities."""
from collections import Counter
import re
import xml.etree.ElementTree as etree


def unit_identities(junit):
    return Counter(f"{case.attrib['classname']} :: {case.attrib['name']}"
                   for case in etree.parse(junit).getroot().iter("testcase"))


def browser_list(output):
    pattern = r"^\s*\[([^]]+)\] › ([^\n]+?):\d+:\d+ › (.+)$"
    return Counter(f"{project} :: {source} :: {case}" for project, source, case in
                   re.findall(pattern, output, re.MULTILINE))


def browser_junit(path):
    return Counter(f"{suite.attrib['hostname']} :: {case.attrib['classname']} :: {case.attrib['name']}"
                   for suite in etree.parse(path).getroot().iter("testsuite") for case in suite.findall("testcase"))


def python_passes(output):
    return Counter(re.findall(r"^(test_[A-Za-z0-9_]+) \([^)]+\) \.\.\. ok$", output, re.MULTILINE))


def require_exact(expected, actual):
    expected = Counter(expected)
    if expected != actual or not expected:
        raise ValueError(f"Acceptance case identities differ ({sum((expected-actual).values())} missing, "
                         f"{sum((actual-expected).values())} unexpected).")
