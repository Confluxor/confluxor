"""Capture a clean, SDK-resolved compiler and managed distribution inventory for independent review."""
import argparse
from graphlib import TopologicalSorter
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from xml.etree import ElementTree


ROOT = Path(__file__).resolve().parents[1]
PROPERTIES = ("AssemblyName", "OutputType", "LangVersion", "Nullable", "AllowUnsafeBlocks",
              "CheckForOverflowUnderflow", "DefineConstants", "TargetPath", "ProjectAssetsFile")
CLI = Path("tools/OrchestrixCli/OrchestrixCli.csproj")


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def invoke(*arguments):
    result = subprocess.run(arguments, cwd=ROOT, capture_output=True, text=True, timeout=180)
    if result.returncode:
        raise ValueError("SDK compilation metadata could not be collected")
    return result.stdout


def dependency_order(projects):
    graph = {}
    known = set(projects)
    for project in projects:
        raw = invoke("dotnet", "msbuild", str(project), "-nologo", "-maxcpucount:1",
                     "-property:Configuration=Release", "-getItem:ProjectReference")
        resolved = json.loads(raw[raw.index("{"):])["Items"]["ProjectReference"]
        dependencies = [Path(item["FullPath"]).relative_to(ROOT) for item in resolved]
        if not set(dependencies) <= known:
            raise ValueError("A resolved production project is missing from the inventory")
        graph[project] = dependencies
    return TopologicalSorter(graph).static_order()


def project_inventory(project, output, scanner, policy, pin):
    name = project.stem
    stage = output / name
    stage.mkdir()
    # Roslyn's deterministic output includes compiler path options. Use one
    # reserved build-local location and copy generated source to each receipt.
    build_objects = ROOT / project.parent / "obj"
    if build_objects.resolve(strict=True) != build_objects:
        raise ValueError("The build object directory is redirected")
    output_path = build_objects / ".orchestrix-crypto-inventory-generated"
    args = ("dotnet", "msbuild", str(project), "-maxcpucount:1", "-nologo",
            "-property:Configuration=Release", "-property:BuildProjectReferences=false",
            "-property:EmitCompilerGeneratedFiles=true", f"-property:CompilerGeneratedFilesOutputPath={output_path}",
            f"-property:PathMap={output_path}=/_/orchestrix-crypto-generated",
            "-target:Rebuild", "-getProperty:" + ",".join(PROPERTIES),
            "-getItem:Compile,ReferencePathWithRefAssemblies,IntermediateAssembly")
    output_path.mkdir(mode=0o700)
    try:
        raw = invoke(*args)
        shutil.copytree(output_path, stage / "generated")
    finally:
        shutil.rmtree(output_path)
    # SDK warnings may precede the JSON output. Never persist their contents here.
    data = json.loads(raw[raw.index("{"):])
    properties = data["Properties"]
    items = data["Items"]
    target = Path(properties["TargetPath"])
    intermediate, = (Path(item["FullPath"]) for item in items["IntermediateAssembly"])
    if digest(target) != digest(intermediate):
        raise ValueError("Rebuilt compiler artifact differs from its distribution copy")

    def stage_files(paths, prefix):
        result = []
        for index, path in enumerate(paths):
            relative = f"{prefix}/{index:04d}/{path.name}"
            copy = stage / relative
            copy.parent.mkdir(parents=True)
            shutil.copyfile(path, copy)
            if digest(copy) != digest(path):
                raise ValueError("A staged compiler or artifact input changed")
            result.append(relative)
        return result

    compile_items = [Path(item["FullPath"]) for item in items["Compile"]]
    generated = sorted((stage / "generated").rglob("*.cs"))
    # Staging lives outside the checkout. Preserve generator-relative order and
    # keep project and generated files distinct for reviewer cross-checks.
    sources = stage_files(compile_items, "source") + [
        path.relative_to(stage).as_posix() for path in generated]
    if not sources or len(set(sources)) != len(sources):
        raise ValueError("Compiler source inventory is empty or ambiguous")
    references = items["ReferencePathWithRefAssemblies"]
    if any(item.get("Aliases") not in (None, "", "global") for item in references):
        raise ValueError("Compiler reference aliases require explicit inventory support")
    refs = stage_files((Path(item["FullPath"]) for item in references), "reference")
    artifact_paths = sorted(target.parent.glob("*.dll"))
    if target not in artifact_paths:
        raise ValueError("Expected managed distribution artifact is missing")
    artifacts = stage_files(artifact_paths, "artifact")
    distribution = {
        path.name: digest(path) for path in sorted(target.parent.iterdir()) if path.is_file()
    }
    distribution_path = stage / "distribution.json"
    distribution_path.write_text(json.dumps(distribution, sort_keys=True) + "\n")
    manifests = stage_files([Path(properties["ProjectAssetsFile"]), *sorted(target.parent.glob("*.deps.json"))], "dependency")
    manifest = stage / "compiler.json"
    manifest.write_text(json.dumps({
        "version": 1, "assemblyName": properties["AssemblyName"], "outputType": properties["OutputType"],
        "languageVersion": properties["LangVersion"], "nullable": properties["Nullable"] or "disable",
        "allowUnsafe": properties["AllowUnsafeBlocks"].lower() == "true",
        "checkOverflow": properties["CheckForOverflowUnderflow"].lower() == "true",
        "define": list(filter(None, properties["DefineConstants"].split(";"))), "references": refs,
    }, sort_keys=True) + "\n")
    result = subprocess.run(["dotnet", str(scanner), str(stage), str(policy), pin,
                             "--compiler-manifest", manifest.name, *sources, *artifacts, *manifests],
                            capture_output=True, text=True, timeout=180)
    if result.returncode not in (0, 1):
        raise ValueError("Scanner denied source, artifact or policy inputs")
    report = json.loads(result.stdout)
    if len(report["inputs"]) != len(sources) + len(refs) + len(artifacts) + len(manifests) + 1:
        raise ValueError("Scanner did not account for each submitted compiler input")
    (stage / "scan.json").write_text(result.stdout)
    return {"project": project.as_posix(), "sources": len(sources), "generated": len(generated),
            "references": len(refs), "managedArtifacts": len(artifacts), "dependencyManifests": len(manifests),
            "primaryArtifactSha256": digest(target), "compilerManifestSha256": digest(manifest),
            "distributionFiles": len(distribution), "distributionManifestSha256": digest(distribution_path),
            "scanSha256": digest(stage / "scan.json"), "scanExit": result.returncode,
            "unresolvedCompilerErrors": report["unresolvedCompilerErrors"],
            "findingsAwaitingApproval": sum(not row["approved"] for row in report["findings"])}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("revision")
    parser.add_argument("destination", type=Path, help="new private directory outside the checkout")
    parser.add_argument("scanner", type=Path, help="independently selected built scanner DLL")
    parser.add_argument("policy", type=Path)
    parser.add_argument("policy_sha256")
    args = parser.parse_args()
    os.umask(0o077)
    destination = args.destination.resolve()
    scanner = args.scanner.resolve(strict=True)
    policy = args.policy.resolve(strict=True)
    scanner_sha = digest(scanner)
    if destination == ROOT or ROOT in destination.parents or digest(policy) != args.policy_sha256:
        raise ValueError("Select an external evidence directory and independently pinned policy")
    if (invoke("git", "rev-parse", "HEAD").strip() != args.revision or
            invoke("git", "status", "--porcelain=v1", "--untracked-files=all")):
        raise ValueError("A clean exact source revision is required")
    destination.mkdir(mode=0o700)
    solution = ElementTree.parse(ROOT / "Orchestrix.slnx")
    projects = [Path(element.attrib["Path"]) for element in solution.findall(".//Project")
                if element.attrib["Path"].startswith("src/")] + [CLI]
    rows = []
    for project in dependency_order(projects):
        try:
            rows.append(project_inventory(project, destination, scanner, policy, args.policy_sha256))
        except (OSError, ValueError, KeyError, subprocess.SubprocessError):
            rows.append({"project": project.as_posix(), "scanExit": 2, "status": "compiler-input-or-scan-denied"})
    if (digest(scanner) != scanner_sha or digest(policy) != args.policy_sha256 or
            invoke("git", "rev-parse", "HEAD").strip() != args.revision or
            invoke("git", "status", "--porcelain=v1", "--untracked-files=all")):
        raise ValueError("Scanner, policy or checkout changed")
    receipt = {"revision": args.revision, "sdk": invoke("dotnet", "--version").strip(),
               "scannerSha256": scanner_sha, "policySha256": args.policy_sha256, "projects": rows}
    (destination / "inventory.json").write_text(json.dumps(receipt, indent=2) + "\n")
    print(json.dumps(receipt))
    return max(row["scanExit"] for row in rows)


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, subprocess.SubprocessError):
        print("Cryptographic inventory collection refused", file=sys.stderr)
        sys.exit(2)
