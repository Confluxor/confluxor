"""Check for direct dependencies on concrete adapters and host APIs in Core."""

from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

ADAPTER = re.compile(
    r"\b(?:Orchestrator|Orchestrix|Confluxor)\.(?:Providers|Persistence|Worker)\b"
    r"|\b(?:Npgsql|OpenAI|Microsoft\.Win32\.Registry|Microsoft\.VisualBasic\.Devices"
    r"|System\.Management|AWSSDK|Azure\.AI|Amazon\.Bedrock)\b",
    re.IGNORECASE,
)
HOST_API = re.compile(r"\b(?:DllImport|LibraryImport|SupportedOSPlatform)\s*\(")


def violations(project):
    root = ET.parse(project).getroot()
    findings = []
    for element in root.iter():
        name = element.tag.rsplit("}", 1)[-1]
        if name in {"COMReference", "NativeReference"} or (
            name in {"ProjectReference", "PackageReference", "Reference", "FrameworkReference"}
            and ADAPTER.search(element.attrib.get("Include", ""))
        ):
            findings.append(f"Core declares a concrete dependency via {name}")
        if name == "TargetFramework" and element.text != "net10.0":
            findings.append("Core must target portable net10.0")
    if not root.findall(".//TargetFramework") or root.attrib.get("Sdk") != "Microsoft.NET.Sdk":
        findings.append("Core must explicitly use the portable .NET SDK")
    for path in sorted(project.parent.glob("**/*.cs")):
        if {"bin", "obj"}.intersection(path.relative_to(project.parent).parts):
            continue
        source = path.read_text(encoding="utf-8-sig")
        if ADAPTER.search(source) or HOST_API.search(source):
            findings.append(f"Core contains an adapter or platform dependency in {path.name}")
    return findings


if __name__ == "__main__":
    project = Path(sys.argv[1])
    errors = violations(project)
    print("\n".join(errors) if errors else "Core architecture dependency check passed.")
    sys.exit(bool(errors))
