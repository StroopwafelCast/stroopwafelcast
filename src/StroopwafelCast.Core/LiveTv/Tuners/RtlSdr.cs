namespace StroopwafelCast.Core.LiveTv.Tuners;

/// <summary>
/// RTL-SDR sticks: RTL2832U DVB-T sticks that librtlsdr turns into a software radio (FM, DAB+). Recognised by USB id,
/// from librtlsdr's own list (osmocom rtl-sdr 2.0, the same ids as its udev rules), because those are the sticks it
/// opens. They're radios, never TV tuners: most only do DVB-T (switched off in the Netherlands in 2019), and librtlsdr
/// unbinds the kernel's DVB driver while a radio program uses the stick, which would pull it from under a TV stream.
/// A stick that can do both (the Astrometa DVB-T2) counts as a radio too. The other way round needs no list: librtlsdr
/// doesn't open anything else, and other sticks (the WinTV's Si2168/Si2157) can't deliver raw radio samples anyway.
/// </summary>
public static class RtlSdr
{
    private static readonly HashSet<(string Vendor, string Product)> Known =
    [
        ("0bda", "2832"), // original RTL2832U (hama nano)
        ("0bda", "2838"), // RTL2832U OEM: most generic sticks, RTL-SDR Blog V3/V4
        ("0413", "6680"), // DigitalNow Quad DVB-T PCI-E
        ("0413", "6f0f"), // Leadtek WinFast DTV Dongle mini D
        ("0458", "707f"), // Genius TVGo DVB-T03 (ver. B)
        ("0ccd", "00a9"), // Terratec Cinergy T Stick Black (rev 1)
        ("0ccd", "00b3"), // Terratec NOXON rev 1
        ("0ccd", "00b4"), // Terratec Deutschlandradio DAB Stick
        ("0ccd", "00b5"), // Terratec NOXON DAB Stick (Radio Energy)
        ("0ccd", "00b7"), // Terratec Media Broadcast DAB Stick
        ("0ccd", "00b8"), // Terratec BR DAB Stick
        ("0ccd", "00b9"), // Terratec WDR DAB Stick
        ("0ccd", "00c0"), // Terratec MuellerVerlag DAB Stick
        ("0ccd", "00c6"), // Terratec Fraunhofer DAB Stick
        ("0ccd", "00d3"), // Terratec Cinergy T Stick RC (rev 3)
        ("0ccd", "00d7"), // Terratec T Stick PLUS
        ("0ccd", "00e0"), // Terratec NOXON rev 2
        ("1554", "5020"), // PixelView PV-DT235U(RN)
        ("15f4", "0131"), // Astrometa DVB-T/DVB-T2
        ("15f4", "0133"), // HanfTek DAB+FM+DVB-T
        ("185b", "0620"), // Compro Videomate U620F
        ("185b", "0650"), // Compro Videomate U650F
        ("185b", "0680"), // Compro Videomate U680F
        ("1b80", "d393"), // GIGABYTE GT-U7300
        ("1b80", "d394"), // DIKOM USB-DVBT HD
        ("1b80", "d395"), // Peak 102569AGPK
        ("1b80", "d397"), // KWorld KW-UB450-T USB DVB-T Pico TV
        ("1b80", "d398"), // Zaapa ZT-MINDVBZP
        ("1b80", "d39d"), // SVEON STV20 DVB-T USB & FM
        ("1b80", "d3a4"), // Twintech UT-40
        ("1b80", "d3a8"), // ASUS U3100MINI_PLUS_V2
        ("1b80", "d3af"), // SVEON STV27 DVB-T USB & FM
        ("1b80", "d3b0"), // SVEON STV21 DVB-T USB & FM
        ("1d19", "1101"), // Dexatek DK DVB-T Dongle (Logilink VG0002A)
        ("1d19", "1102"), // Dexatek DK DVB-T Dongle (MSI DigiVox mini II V3.0)
        ("1d19", "1103"), // Dexatek DK 5217 DVB-T Dongle
        ("1d19", "1104"), // MSI DigiVox Micro HD
        ("1f4d", "a803"), // Sweex DVB-T USB
        ("1f4d", "b803"), // GTek T803
        ("1f4d", "c803"), // Lifeview LV5TDeluxe
        ("1f4d", "d286"), // MyGica TD312
        ("1f4d", "d803"), // PROlectrix DV107669
    ];

    /// <summary>Whether a USB device (ids as sysfs writes them, four hex digits) is an RTL-SDR stick.</summary>
    public static bool IsRtlSdr(string vendor, string product) =>
        Known.Contains((vendor.Trim().ToLowerInvariant(), product.Trim().ToLowerInvariant()));
}
