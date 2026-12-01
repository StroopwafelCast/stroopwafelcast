using System.Runtime.InteropServices;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>librtlsdr (osmocom rtl-sdr 2.x, Ubuntu's <c>librtlsdr0</c>): the RTL2832U sticks as software radios.</summary>
internal static unsafe partial class LibRtlSdr
{
    private const string Lib = "librtlsdr.so.0";

    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_device_count")]
    public static partial uint GetDeviceCount();

    /// <summary>Manufacturer, product and serial (each a 256-byte buffer).</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_device_usb_strings")]
    public static partial int GetDeviceUsbStrings(uint index, byte* manufacturer, byte* product, byte* serial);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_open")]
    public static partial int Open(out nint device, uint index);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_close")]
    public static partial int Close(nint device);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_center_freq")]
    public static partial int SetCenterFreq(nint device, uint frequency);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_freq_correction")]
    public static partial int SetFreqCorrection(nint device, int ppm);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_sample_rate")]
    public static partial int SetSampleRate(nint device, uint rate);

    /// <summary>0 = automatic (the tuner's AGC), 1 = manual.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_tuner_gain_mode")]
    public static partial int SetTunerGainMode(nint device, int manual);

    /// <summary>In tenths of a dB, one of <see cref="GetTunerGains"/>.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_tuner_gain")]
    public static partial int SetTunerGain(nint device, int gain);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_tuner_gains")]
    public static partial int GetTunerGains(nint device, int* gains);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_get_tuner_type")]
    public static partial int GetTunerType(nint device);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_set_agc_mode")]
    public static partial int SetAgcMode(nint device, int on);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_reset_buffer")]
    public static partial int ResetBuffer(nint device);

    /// <summary>Blocks, calling <paramref name="callback"/> with each buffer, until <see cref="CancelAsync"/>.</summary>
    [LibraryImport(Lib, EntryPoint = "rtlsdr_read_async")]
    public static partial int ReadAsync(nint device, delegate* unmanaged<byte*, uint, nint, void> callback, nint context, uint buffers, uint length);

    [LibraryImport(Lib, EntryPoint = "rtlsdr_cancel_async")]
    public static partial int CancelAsync(nint device);

    public static string Text(byte* buffer)
    {
        var length = 0;
        while (length < 256 && buffer[length] != 0) length++;
        return System.Text.Encoding.UTF8.GetString(buffer, length).Trim();
    }
}
