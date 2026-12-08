"""A polling fault must leave the sibling iteration its normal drain window."""
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
DRIVER = """
using Microsoft.Extensions.Hosting;
using Orchestrix.Core.Scheduling;
using Orchestrix.Core.Workflows;
using Orchestrix.Worker.Management;

using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
var store = new FaultingProbe();
var workflow = new EngineeringWorkflowService(store, null!, null!, null!, null!, TimeProvider.System);
var type = typeof(ManagementHost).Assembly.GetType("Orchestrix.Worker.Management.EngineeringPump", true)!;
using var pump = (BackgroundService)Activator.CreateInstance(type, workflow, TimeSpan.FromMilliseconds(1), 2, null)!;
var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
type.GetProperty("StopHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
    .SetValue(pump, (Action)(() => requested.SetResult()));
await pump.StartAsync(limit.Token);
await requested.Task.WaitAsync(limit.Token);
Require(!workflow.Controls.AdmissionEnabled && !workflow.Controls.DispatchEnabled &&
    !workflow.Controls.PublicationEnabled && !pump.ExecuteTask!.IsCompleted && store.Canceled == 0);
if (args[0] == "drain") store.Release.SetResult();
try
{
    await pump.ExecuteTask!.WaitAsync(limit.Token);
    throw new Exception("The polling failure was lost.");
}
catch (IterationFault) { }
Require(store.Calls == 2 && store.Canceled == (args[0] == "drain" ? 0 : 1));
Console.WriteLine("pass");

static void Require(bool condition)
{
    if (!condition) throw new Exception("The sibling did not receive the expected drain window.");
}

sealed class IterationFault : Exception;

sealed class FaultingProbe : IAtomicSchedulingStorage, IEngineeringPollReader
{
    private int calls, canceled;
    private readonly TaskCompletionSource both = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Calls => Volatile.Read(ref calls);
    public int Canceled => Volatile.Read(ref canceled);

    public async Task<(bool Expired, bool Eligible)> ProbeEngineeringPollAsync(CancellationToken token)
    {
        if (Interlocked.Increment(ref calls) == 1)
        {
            await both.Task.WaitAsync(token);
            throw new IterationFault();
        }
        both.SetResult();
        try { await Release.Task.WaitAsync(token); }
        catch (OperationCanceledException) { Interlocked.Increment(ref canceled); throw; }
        return (false, false);
    }

    public Task<T> TransactAsync<T>(Func<SchedulingTransaction, T> transition, CancellationToken token) =>
        throw new InvalidOperationException();

    public Task<SchedulingSnapshot> ReadAsync(CancellationToken token) => throw new InvalidOperationException();
}
"""


class DrainFailure(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.dotnet = shutil.which("dotnet")
        if not cls.dotnet:
            raise RuntimeError(".NET 10 is required")
        build = tempfile.TemporaryDirectory()
        cls.addClassCleanup(build.cleanup)
        project = Path(build.name).resolve()
        reference = ROOT / "src/Orchestrix.Worker/Orchestrix.Worker.csproj"
        (project / "Drain.csproj").write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
            '<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>'
            f'</PropertyGroup><ItemGroup><ProjectReference Include="{reference}" /></ItemGroup></Project>')
        (project / "Program.cs").write_text(DRIVER)
        build_result = subprocess.run([cls.dotnet, "build", str(project / "Drain.csproj"), "-m:1",
                                       "--disable-build-servers"], cwd=ROOT, capture_output=True, timeout=120)
        if build_result.returncode != 0:
            raise RuntimeError("Drain driver failed to build")
        cls.driver = project / "bin/Debug/net10.0/Drain.dll"

    def verify(self, variant):
        result = subprocess.run([self.dotnet, self.driver, variant], capture_output=True, text=True, timeout=25)
        self.assertEqual(0, result.returncode, "Drain driver exited unexpectedly")
        self.assertEqual("pass", result.stdout.strip())

    def test_sibling_finishes_when_another_iteration_faults(self):
        self.verify("drain")

    def test_stuck_sibling_is_canceled_after_the_normal_drain_window(self):
        self.verify("bound")


if __name__ == "__main__":
    unittest.main()
