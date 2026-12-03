using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace StroopwafelCast.Core.IO;

/// <summary>
/// Windows: puts this process in a job that ends every process in it when its last handle closes. Children (ffmpeg,
/// welle-cli) inherit the job, and the handle is never closed by us: when the app ends, crashed or killed, Windows
/// closes it and ends them too, so none is left converting or holding cache files. Docker does this for the container.
/// </summary>
[SupportedOSPlatform("windows")]
public static partial class WindowsJob
{
    const int JobObjectExtendedLimitInformation = 9;
    const uint JobObjectLimitKillOnJobClose = 0x2000;

    /// <summary>False when Windows refused (the app then runs as before, without the clean-up).</summary>
    public static unsafe bool KillChildrenWithThisProcess()
    {
        var job = CreateJobObjectW(0, 0);
        if (job == 0) return false;
        var info = new ExtendedLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose };
        if (SetInformationJobObject(job, JobObjectExtendedLimitInformation, &info, (uint)sizeof(ExtendedLimitInformation))
            && AssignProcessToJobObject(job, GetCurrentProcess()))
            return true;
        CloseHandle(job);
        return false;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION: the basic limits, the I/O counters, four sizes.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint CreateJobObjectW(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(nint job, int infoClass, void* info, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}
