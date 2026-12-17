#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../../../src/Confluxor.Worker/Workflows/GitTreePaths.cs

using Confluxor.Worker.Workflows;

const string root = "tests/independent";
const string oid = "ab1234567890ab1234567890ab1234567890ab12";
var tree = $"040000 tree {oid}\ttests\0" +
    $"040000 tree {oid}\t{root}\0" +
    $"100644 blob {oid}\t{root}/blocked\0" +
    $"040000 tree {oid}\t{root}/registered\0" +
    $"100644 blob {oid}\t{root}/registered/test_existing.py\0" +
    $"120000 blob {oid}\t{root}/linked\0" +
    $"160000 commit {oid}\t{root}/module\0";
var passed = 0;

Check(Allowed(tree, "registered/test_new.py"), "additive file in a correctly spelled tracked directory");
Check(Allowed(tree, "new_suite/test_new.py"), "additive file in a wholly new directory");
Check(!Allowed(tree, "registered/test_existing.py"), "tracked test refuses an absent-path grant");
Check(!Allowed(tree, "registered/TEST_EXISTING.py"), "case alias of an uncaptured test refuses an absent-path grant");
Check(!Allowed(tree, "REGISTERED/test_new.py"), "case alias of a tracked directory refuses an absent-path grant");
Check(!Allowed(tree, "blocked/test_new.py"), "tracked ordinary file cannot be an ancestor of an additive file");
Check(!Allowed(tree, "linked/test_new.py"), "tracked symlink cannot be an ancestor of an additive file");
Check(!Allowed(tree, "module/test_new.py"), "tracked Git submodule cannot be an ancestor of an additive file");
Check(!Allowed(tree + $"040000 tree {oid}\t{root}/REGISTERED\0", "registered/test_new.py"),
    "ambiguous directory spelling refuses an absent-path grant");
Check(!Allowed(tree[..^1], "new_suite/test_new.py"), "truncated listing cannot prove absence");

if (args is [var path])
{
    var gitOutput = File.ReadAllText(path);
    Check(Allowed(gitOutput, "registered/test_new.py"), "real Git tree permits a clean addition");
    Check(!Allowed(gitOutput, "blocked/test_new.py"), "real Git tree refuses a regular-file ancestor");
    Check(!Allowed(gitOutput, "registered/TEST_REGISTERED.py"), "real Git tree refuses a tracked case alias");
}
else if (args.Length != 0)
{
    throw new ArgumentException("Provide at most one synthetic Git tree listing.");
}

Console.WriteLine($"Remote creation paths: {passed} passed, 0 failed, 0 skipped.");

static bool Allowed(string listing, string relative) => GitTreePaths.AllowsCreations(listing, [$"{root}/{relative}"]);

void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    passed++;
    Console.WriteLine("PASS " + description);
}
