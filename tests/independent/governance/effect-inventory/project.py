"""Group metadata-resolved boundaries for independent semantic review."""
import argparse
import collections
import hashlib
import json
from pathlib import Path


def surface(api):
    typ, _, name = api.partition("::")
    if typ == "Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions" and name.startswith("Map"):
        return "route registration"
    if typ == "Microsoft.AspNetCore.Http.Results" and name in {"Json", "Text", "File", "Content", "Ok", "Redirect", "Bytes"}:
        return "deferred HTTP response"
    if typ in {"System.IO.Stream","System.IO.BufferedStream","System.IO.FileStream","System.Net.Security.SslStream"} and name in {"Write","WriteAsync","Flush","FlushAsync"}:
        return "stream handoff"
    if typ == "System.IO.Pipelines.PipeWriter" and name in {"Advance", "WriteAsync", "FlushAsync"}:
        return "HTTP or stream handoff"
    if typ.startswith("System.Net.Http.") and name in {"SendAsync", "Send", "GetAsync", "PostAsync", "GetStreamAsync"}:
        return "outbound HTTP"
    if typ == "System.Diagnostics.Process" and name in {"Start", "Kill", "CloseMainWindow"}:
        return "native process"
    if (typ.startswith("Npgsql.") or typ.startswith("System.Data.Common.Db")) and name.startswith(("Execute", "Commit", "Rollback", "BeginBinary", "BeginRaw", "Copy", "Open")):
        return "database access or transaction"
    if typ in {"System.IO.File", "System.IO.Directory", "System.IO.FileStream", "System.IO.RandomAccess"}:
        return "filesystem access"
    if typ.startswith(("System.Net.Sockets.", "System.Net.Security.", "System.Net.WebSockets.")):
        return "network transport"
    if typ.startswith("System.Security.Cryptography.") and name.startswith(("Sign", "Decrypt", "Encrypt", "Export", "Import", "Derive", "Verify")):
        return "cryptographic boundary"
    if typ.startswith(("System.Reflection.MethodBase", "System.Reflection.MethodInfo", "System.Reflection.ConstructorInfo")) and name == "Invoke":
        return "reflection dispatch"
    return None


def project(source, journal, output):
    graph = json.loads(journal.read_bytes())
    docs = {d["path"]: d for d in graph["documents"]}
    methods = {m["id"]: m for m in graph["methods"]}
    calls = collections.defaultdict(set)
    locations = collections.defaultdict(list)
    dispatch = graph["dispatchCandidates"]
    for method in methods.values():
        mid = method["id"]
        if method["asyncKickoff"]:
            calls[method["asyncKickoff"]].add(mid)
        if method["nativeImport"]:
            locations[mid].append(dict(boundary="native import", api=method["name"], line=method["line"]))
        bindings = []
        for edge in method["edges"]:
            if edge["target"] in methods:
                calls[mid].add(edge["target"])
            if edge["kind"] in {"interface-dispatch", "virtual-dispatch"}:
                calls[mid].update(dispatch.get(edge["target"], ()))
            if edge["kind"] == "delegate-binding":
                bindings.append(edge)
            kind = surface(edge["api"])
            if not kind:
                continue
            row = dict(boundary=kind, api=edge["api"], il=edge["il"], line=edge["line"])
            if kind == "route registration":
                line = edge["line"]
                if method["file"] and line > 0:
                    raw = (source / method["file"]).read_bytes()
                    # Bind displayed source to the matching PDB, even when used separately.
                    expected = docs[method["file"]]["sha256"]
                    if hashlib.sha256(raw).hexdigest() != expected:
                        raise ValueError(f"Changed route source: {method['file']}")
                    row["source"] = raw.decode("utf-8-sig").splitlines()[line-1].strip()
                row["bindingsSincePriorRegistration"] = [b["target"] for b in bindings]
                bindings = []
            locations[mid].append(row)

    def reachable(roots):
        seen = set()
        queue = list(roots)
        while queue:
            mid = queue.pop()
            if mid in seen:
                continue
            seen.add(mid)
            queue.extend(calls[mid] - seen)
        return seen

    entries = {}
    for assembly in graph["assemblies"]:
        if assembly["entrypoint"]:
            entries[assembly["assembly"]] = reachable([assembly["entrypoint"]])
    rows = []
    for mid, boundaries in sorted(locations.items()):
        method = methods[mid]
        for point in boundaries:
            if point["boundary"] == "route registration":
                candidates = reachable(point["bindingsSincePriorRegistration"])
                point["potentialEffectMethods"] = sorted(key for key in candidates if any(
                    target["boundary"] != "route registration" for target in locations.get(key, ())))
                point["potentialProjectMethods"] = len(candidates)
                point["dynamicDelegateSites"] = sum(
                    edge["kind"] == "delegate-invocation" for key in candidates if key in methods for edge in methods[key]["edges"])
            rows.append(dict(method=method["name"], id=mid, file=method["file"],
                potentialEntryPoints=[k for k, v in entries.items() if mid in v], **point))
    result = dict(assemblies=graph["assemblies"], methodCount=len(methods), typedCallSites=graph["callSites"],
                  unresolvedIL=graph["unresolved"], graphSha256=hashlib.sha256(journal.read_bytes()).hexdigest(),
                  coverage=dict(collections.Counter(r["boundary"] for r in rows)), boundaries=rows)
    output.write_text(json.dumps(result, indent=2)+"\n")
    print(json.dumps(result["coverage"], sort_keys=True))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ["source", "journal", "output"]:
        parser.add_argument(key, type=Path)
    args = parser.parse_args()
    project(args.source, args.journal, args.output)
