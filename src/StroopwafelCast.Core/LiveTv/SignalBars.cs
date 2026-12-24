using System.Globalization;
using StroopwafelCast.Core.LiveTv.Tuners;

namespace StroopwafelCast.Core.LiveTv;

/// <summary>A reading as bars (0–4, 0 = no signal) and the numbers behind them ("Strength −53 dBm · Quality 25 dB", for the tooltip).</summary>
public sealed record SignalLevel(int Bars, string Label);

/// <summary>Turns tuner and radio readings into bars, so every player draws the same thing.</summary>
public static class SignalBars
{
    // DVB-T2 C/N: Dutch antenna TV (256-QAM) needs about 20 dB for a clean picture; the simulator gives 26.
    private static readonly double[] CnrDb = [18, 22, 26];
    // Strength when the tuner gives no C/N yet (the Si2157 gives dBm about a second after tuning, C/N only with lock).
    private static readonly double[] StrengthDbm = [-80, -70, -60];
    // Drivers that only give a relative strength.
    private static readonly double[] StrengthPercent = [25, 50, 75];
    // DAB+ SNR on the null symbol's scale: under about 5.5 dB the sound breaks up; 7 dB is the scan's "good".
    private static readonly double[] DabSnrDb = [5, 7, 12];
    // FM quality (FmReceiver.QualityDb ≈ the C/N in 240 kHz − 10 dB, radio.md): below 0 it hisses (C/N under ~10 dB,
    // the FM threshold), 16 and up is clean stereo; an empty frequency reads about −11.
    private static readonly double[] FmQualityDb = [0, 8, 16];
    private const double FmNothingDb = -8;

    public static SignalLevel Tuner(SignalReading? reading, bool lost)
    {
        if (lost || reading is null) return new SignalLevel(0, "No signal");
        var label = Label(reading);
        if (reading.CnrDb is { } cnr) return new SignalLevel(Bars(cnr, CnrDb), label);
        if (reading.StrengthDbm is { } dbm) return new SignalLevel(Bars(dbm, StrengthDbm), label);
        if (reading.StrengthPercent is { } percent) return new SignalLevel(Bars(percent, StrengthPercent), label);
        return new SignalLevel(0, "No signal");
    }

    public static SignalLevel Dab(double snrDb) => new(Bars(snrDb, DabSnrDb), "Quality " + Db(snrDb));

    public static SignalLevel Fm(double qualityDb) =>
        double.IsFinite(qualityDb) && qualityDb >= FmNothingDb
            ? new(Bars(qualityDb, FmQualityDb), "Quality " + Db(qualityDb))
            : new(0, "No signal");

    /// <summary>1 bar below the first step, one more for each step reached.</summary>
    private static int Bars(double value, double[] steps) => 1 + steps.Count(s => value >= s);

    private static string Label(SignalReading r)
    {
        var parts = new List<string>();
        if (r.StrengthDbm is { } dbm) parts.Add("Strength " + Number(dbm) + " dBm");
        else if (r.StrengthPercent is { } percent) parts.Add("Strength " + Number(percent) + " %");
        if (r.CnrDb is { } cnr) parts.Add("Quality " + Db(cnr));
        return string.Join(" · ", parts);
    }

    private static string Db(double value) => Number(value) + " dB";

    // A real minus sign, as the admin pages write it.
    private static string Number(double value) =>
        Math.Round(value).ToString("0", CultureInfo.InvariantCulture).Replace('-', '−');
}
