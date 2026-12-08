using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Orchestrix.Worker.Management;

/// <summary>Supervises trusted native helpers. The job controls lifetime and resources, not filesystem or network access.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsTrustedProcess : IDisposable
{
    private readonly SafeFileHandle job;
    private readonly SafeFileHandle process;
    private readonly AnonymousPipeServerStream input;
    private readonly AnonymousPipeServerStream output;
    private readonly AnonymousPipeServerStream error;
    private readonly Task<int> completion;

    private WindowsTrustedProcess(SafeFileHandle job, SafeFileHandle process, AnonymousPipeServerStream input,
        AnonymousPipeServerStream output, AnonymousPipeServerStream error)
    {
        this.job = job;
        this.process = process;
        this.input = input;
        this.output = output;
        this.error = error;
        completion = Task.Run(() =>
        {
            if (WaitForSingleObject(process, uint.MaxValue) != 0 || !GetExitCodeProcess(process, out var code))
                throw Refused();
            return unchecked((int)code);
        });
    }

    internal Stream Input => input;
    internal Stream Output => output;
    internal Stream Error => error;
    internal Task<int> Completion => completion;

    internal static WindowsTrustedProcess Start(ProcessStartInfo start, string? jobName = null)
    {
        // Only explicitly selected standard pipes are inherited. Assign the suspended helper to
        // the job during creation so no code, loader or descendant can run outside the boundary.
        using var attributes = new ProcessAttributes();
        var job = CreateJobObject(IntPtr.Zero, jobName);
        var existingJob = Marshal.GetLastPInvokeError() == 183; // ERROR_ALREADY_EXISTS
        AnonymousPipeServerStream? input = null, output = null, error = null;
        SafeFileHandle? process = null;
        try
        {
            var limits = new JobLimits
            {
                Basic = new()
                {
                    // ACTIVE_PROCESS, PROCESS_MEMORY, JOB_MEMORY, KILL_ON_JOB_CLOSE. No breakaway.
                    Flags = 0x00000108 | 0x00000200 | 0x00002000,
                    ActiveProcesses = 8
                },
                PerProcessMemory = (nuint)1 << 30,
                PerJobMemory = (nuint)2 << 30
            };
            if (job.IsInvalid || jobName is not null && existingJob || !SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobLimits>()))
                throw Refused();

            input = new(PipeDirection.Out, HandleInheritability.Inheritable);
            output = new(PipeDirection.In, HandleInheritability.Inheritable);
            error = new(PipeDirection.In, HandleInheritability.Inheritable);
            var stdin = input.ClientSafePipeHandle.DangerousGetHandle();
            var stdout = output.ClientSafePipeHandle.DangerousGetHandle();
            var stderr = error.ClientSafePipeHandle.DangerousGetHandle();
            attributes.Add(0x00020002, stdin, stdout, stderr); // PROC_THREAD_ATTRIBUTE_HANDLE_LIST
            attributes.Add(0x0002000D, job.DangerousGetHandle()); // PROC_THREAD_ATTRIBUTE_JOB_LIST

            var startup = new StartupInformation
            {
                Size = (uint)Marshal.SizeOf<StartupInformation>(),
                Flags = 0x00000100, // STARTF_USESTDHANDLES
                Input = stdin, Output = stdout, Error = stderr,
                Attributes = attributes.Pointer
            };
            var line = new StringBuilder(string.Join(' ', start.ArgumentList.Prepend(start.FileName).Select(Quote)));
            var variables = string.Concat(start.Environment.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .Select(item => $"{item.Key}={item.Value}\0")) + "\0";
            var environment = Marshal.StringToHGlobalUni(variables);
            try
            {
                const uint flags = 0x00080000 | 0x00000400 | 0x00000004 | 0x08000000;
                if (!CreateProcess(start.FileName, line, IntPtr.Zero, IntPtr.Zero, true, flags,
                        environment, start.WorkingDirectory, ref startup, out var child))
                    throw Refused();
                process = new(child.Process, ownsHandle: true);
                using var thread = new SafeFileHandle(child.Thread, ownsHandle: true);
                input.DisposeLocalCopyOfClientHandle();
                output.DisposeLocalCopyOfClientHandle();
                error.DisposeLocalCopyOfClientHandle();
                if (!IsProcessInJob(process, job, out var bound) || !bound || ResumeThread(thread) != 1)
                    throw Refused();
                return new(job, process, input, output, error);
            }
            finally { Marshal.FreeHGlobal(environment); }
        }
        catch
        {
            job.Dispose();
            if (process is { IsInvalid: false }) TerminateProcess(process, 125);
            process?.Dispose();
            input?.Dispose();
            output?.Dispose();
            error?.Dispose();
            throw;
        }
    }

    // Microsoft CRT argument quoting. Runs of backslashes preceding a quote or the
    // closing argument delimiter have to be doubled.
    private static string Quote(string argument)
    {
        var quoted = new StringBuilder().Append('"');
        int slashes = 0;
        foreach (var ch in argument)
        {
            if (ch == '\\') { slashes++; continue; }
            if (ch == '"') quoted.Append('\\', slashes + 1);
            quoted.Append('\\', slashes).Append(ch);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    internal static bool JobAbsent(string name)
    {
        using var job = OpenJobObject(0x0004, false, name); // JOB_OBJECT_QUERY
        return job.IsInvalid && Marshal.GetLastPInvokeError() == 2; // ERROR_FILE_NOT_FOUND
    }

    internal void Stop() => job.Dispose();

    public void Dispose()
    {
        Stop();
        process.Dispose();
        input.Dispose();
        output.Dispose();
        error.Dispose();
    }

    private static Win32Exception Refused() => new(Marshal.GetLastPInvokeError(), "Windows could not supervise the trusted helper.");

    private sealed class ProcessAttributes : IDisposable
    {
        internal IntPtr Pointer { get; }
        private readonly List<IntPtr> values = [];

        internal ProcessAttributes()
        {
            nuint size = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            if (size == 0) throw Refused();
            Pointer = Marshal.AllocHGlobal(checked((nint)size));
            if (InitializeProcThreadAttributeList(Pointer, 2, 0, ref size)) return;
            Marshal.FreeHGlobal(Pointer);
            throw Refused();
        }

        internal void Add(nuint attribute, params IntPtr[] handles)
        {
            int size = handles.Length * IntPtr.Size;
            var data = Marshal.AllocHGlobal(size);
            values.Add(data);
            Marshal.Copy(handles, 0, data, handles.Length);
            if (!UpdateProcThreadAttribute(Pointer, 0, attribute, data, (nuint)size, IntPtr.Zero, IntPtr.Zero))
                throw Refused();
        }

        public void Dispose()
        {
            DeleteProcThreadAttributeList(Pointer);
            foreach (var value in values) Marshal.FreeHGlobal(value);
            Marshal.FreeHGlobal(Pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicJobLimits
    {
        internal long PerProcessTime, PerJobTime;
        internal uint Flags;
        internal nuint MinWorkingSet, MaxWorkingSet;
        internal uint ActiveProcesses;
        internal nuint Affinity;
        internal uint Priority, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        internal ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        internal BasicJobLimits Basic;
        internal IoCounters Counters;
        internal nuint PerProcessMemory, PerJobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInformation
    {
        internal uint Size;
        internal IntPtr Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        internal ushort Show, ReservedSize;
        internal IntPtr ReservedBytes, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        internal IntPtr Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [DllImport("kernel32", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32", EntryPoint = "OpenJobObjectW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle OpenJobObject(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, uint kind, ref JobLimits limits, uint size);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr attributes, int count, uint flags, ref nuint size);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(IntPtr attributes, uint flags, nuint attribute,
        IntPtr value, nuint size, IntPtr previous, IntPtr returnedSize);

    [DllImport("kernel32")]
    private static extern void DeleteProcThreadAttributeList(IntPtr attributes);

    [DllImport("kernel32", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string executable, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment,
        string directory, ref StartupInformation startup, out ProcessInformation process);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job,
        [MarshalAs(UnmanagedType.Bool)] out bool member);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle process, uint milliseconds);

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);
}
