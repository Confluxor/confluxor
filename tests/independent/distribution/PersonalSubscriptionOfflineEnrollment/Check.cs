#:project ../../../../tools/ConfluxorHost/projects/PortableEntryPoint.csproj
#:property PublishAot=false

// Run only against a stopped disposable PostgreSQL fixture and its private exact backup.
using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

if (!OperatingSystem.IsMacOS() || args.Length != 6 || args[5] is not ("pass" or "refuse"))
    return 2;
var type = Assembly.Load("ConfluxorHost").GetType("Confluxor.Host.MacLocalPostgreSql")
    ?? throw new InvalidOperationException("Mac PostgreSQL setup is unavailable.");
var method = type.GetMethod("EnrollDisabledSubscriptionSender", BindingFlags.Static | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Offline enrollment is unavailable.");
try
{
    var enrollment = method.Invoke(null, new object[] { args[0], args[1], args[2], Guid.Parse(args[3]),
        Guid.Parse(args[4]), "fixture-subscription", new string('A', 64),
        Guid.Parse("00000000-0000-4000-8000-000000000006"), false, CancellationToken.None }) as Task
        ?? throw new InvalidOperationException("Expected an enrollment task.");
    await enrollment;
    if (args[5] != "pass") return 1;
    Console.WriteLine("PASS exact disabled enrollment");
    return 0;
}
catch (Exception error) when (args[5] == "refuse" && error.GetType().Name == "LocalSetupException")
{
    Console.WriteLine("PASS enrollment refused");
    return 0;
}
