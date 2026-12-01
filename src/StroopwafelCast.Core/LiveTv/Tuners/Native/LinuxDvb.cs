using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.LiveTv.Tuners.Native;

/// <summary>
/// The parts of the Linux DVB API (linux/dvb/frontend.h, dmx.h, API 5.x) StroopwafelCast uses, through libc. ioctl numbers are
/// for 64-bit Linux (x86-64, arm64); the struct sizes and numbers are checked in tests against the kernel headers.
/// </summary>
public static unsafe partial class LinuxDvb
{
    // ---- open(2) flags and errno values (the same on x86-64 and arm64) -------------------------------------------
    public const int ORdOnly = 0;
    public const int ORdWr = 2;
    public const int ONonBlock = 0x800;
    public const int OCloExec = 0x80000;

    public const int EPERM = 1;
    public const int ENOENT = 2;
    public const int EINTR = 4;
    public const int EIO = 5;
    public const int EAGAIN = 11;
    public const int EACCES = 13;
    public const int EBUSY = 16;
    public const int ENODEV = 19;
    public const int EINVAL = 22;
    public const int EOVERFLOW = 75;
    public const int ETIMEDOUT = 110;
    public const int EREMOTEIO = 121;

    public const short PollIn = 0x1;
    public const short PollErr = 0x8;
    public const short PollHup = 0x10;
    public const short PollNval = 0x20;

    // ---- ioctls ---------------------------------------------------------------------------------------------------
    public const uint FeGetInfo = 0x80A86F3D;       // _IOR('o', 61, struct dvb_frontend_info)
    public const uint FeReadStatus = 0x80046F45;    // _IOR('o', 69, fe_status_t)
    public const uint FeSetProperty = 0x40106F52;   // _IOW('o', 82, struct dtv_properties)
    public const uint FeGetProperty = 0x80106F53;   // _IOR('o', 83, struct dtv_properties)
    public const uint DmxStop = 0x00006F2A;         // _IO('o', 42)
    public const uint DmxSetPesFilter = 0x40146F2C; // _IOW('o', 44, struct dmx_pes_filter_params)
    public const uint DmxSetBufferSize = 0x00006F2D; // _IO('o', 45)
    public const uint DmxAddPid = 0x40026F33;       // _IOW('o', 51, __u16)
    public const uint DmxRemovePid = 0x40026F34;    // _IOW('o', 52, __u16)

    /// <summary>The ioctl number for a direction, type, number and argument size, as the kernel's _IOC macro builds it.</summary>
    public static uint Ioc(uint direction, char type, uint number, uint size) =>
        (direction << 30) | (size << 16) | ((uint)type << 8) | number;

    // ---- DTV properties -------------------------------------------------------------------------------------------
    public const uint DtvTune = 1;
    public const uint DtvClear = 2;
    public const uint DtvFrequency = 3;
    public const uint DtvModulation = 4;
    public const uint DtvBandwidthHz = 5;
    public const uint DtvInversion = 6;
    public const uint DtvSymbolRate = 8;
    public const uint DtvInnerFec = 9;
    public const uint DtvDeliverySystem = 17;
    public const uint DtvApiVersion = 35;
    public const uint DtvCodeRateHp = 36;
    public const uint DtvCodeRateLp = 37;
    public const uint DtvGuardInterval = 38;
    public const uint DtvTransmissionMode = 39;
    public const uint DtvHierarchy = 40;
    public const uint DtvStreamId = 42;
    public const uint DtvEnumDelsys = 44;
    public const uint DtvStatSignalStrength = 62;
    public const uint DtvStatCnr = 63;
    public const uint DtvStatErrorBlockCount = 68;
    public const uint DtvStatTotalBlockCount = 69;

    public const uint NoStreamIdFilter = ~0U;
    public const uint InversionAuto = 2;
    public const uint FecAuto = 9;
    public const uint QamAuto = 6;
    public const uint TransmissionModeAuto = 2;
    public const uint GuardIntervalAuto = 3;
    public const uint HierarchyAuto = 4;

    // enum fe_delivery_system
    public const uint SysDvbcAnnexA = 1;
    public const uint SysDvbt = 3;
    public const uint SysDvbt2 = 16;

    // fe_status_t
    public const uint FeHasSignal = 0x01;
    public const uint FeHasCarrier = 0x02;
    public const uint FeHasViterbi = 0x04;
    public const uint FeHasSync = 0x08;
    public const uint FeHasLock = 0x10;

    // enum fecap_scale_params
    public const byte FeScaleNotAvailable = 0;
    public const byte FeScaleDecibel = 1;
    public const byte FeScaleRelative = 2;
    public const byte FeScaleCounter = 3;

    // ---- demux ------------------------------------------------------------------------------------------------
    public const uint DmxInFrontend = 0;
    public const uint DmxOutTsDemuxTap = 3;
    public const uint DmxPesOther = 20;
    public const uint DmxImmediateStart = 4;

    /// <summary>struct dvb_frontend_info (168 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FrontendInfo
    {
        public fixed byte Name[128];
        public uint Type;
        public uint FrequencyMin;
        public uint FrequencyMax;
        public uint FrequencyStepSize;
        public uint FrequencyTolerance;
        public uint SymbolRateMin;
        public uint SymbolRateMax;
        public uint SymbolRateTolerance;
        public uint NotifierDelay;
        public uint Caps;
    }

    /// <summary>struct dtv_property (76 bytes, packed): cmd, 3 reserved words, a 56-byte union, result.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 76)]
    public struct DtvProperty
    {
        [FieldOffset(0)] public uint Cmd;
        [FieldOffset(16)] public uint Data;
        [FieldOffset(16)] public fixed byte Union[56];
        [FieldOffset(72)] public int Result;
    }

    /// <summary>struct dtv_properties (16 bytes on 64-bit).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DtvProperties
    {
        public uint Num;
        public DtvProperty* Props;
    }

    /// <summary>struct dmx_pes_filter_params (20 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DmxPesFilterParams
    {
        public ushort Pid;
        public uint Input;
        public uint Output;
        public uint PesType;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int fd);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, void* argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int fd, nuint request, nuint argument);

    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int fd, byte* buffer, nuint count);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollFd* fds, nuint count, int timeoutMs);

    [LibraryImport("libc", EntryPoint = "realpath", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint RealPathNative(string path, nint resolved);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void Free(nint pointer);

    /// <summary>The canonical path with every symlink resolved (sysfs links are relative to their real directory), or null.</summary>
    public static string? RealPath(string path)
    {
        var result = RealPathNative(path, 0);
        if (result == 0) return null;
        try
        {
            return Marshal.PtrToStringUTF8(result);
        }
        finally
        {
            Free(result);
        }
    }

    [LibraryImport("libc", EntryPoint = "strerror")]
    private static partial nint StrError(int errno);

    public static int LastError => Marshal.GetLastPInvokeError();

    public static string Describe(int errno) => Marshal.PtrToStringUTF8(StrError(errno)) ?? $"error {errno}";
}
