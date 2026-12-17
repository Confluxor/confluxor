using Confluxor.Worker.Management;

if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
    return 77;

const string config = "/fixture/engine/sender";
Check(config, config, true);
Check(config, config + "/ledger", true);
Check(config + "/child", config, true);
Check(config, config + "-ledger", false);
Check(config, "/fixture/engine/dispatch/ledger", false);
Check("/fixture/engine/caf\u00e9", "/fixture/engine/CAFE\u0301/ledger", OperatingSystem.IsMacOS());
return 0;

static void Check(string left, string right, bool expected)
{
    if (PosixPrivateStorage.DirectoryTreesOverlap(left, right) != expected)
        throw new InvalidOperationException($"Unexpected ledger overlap for {left} and {right}.");
    Console.WriteLine($"PASS ledger topology expected overlap {expected}: {left} and {right}");
}
