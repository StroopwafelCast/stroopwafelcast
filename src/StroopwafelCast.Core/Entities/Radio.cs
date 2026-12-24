namespace StroopwafelCast.Core.Entities;

/// <summary>What an M3U playlist lists: TV channels (Live TV) or radio stations (Radio).</summary>
public enum SourcePurpose
{
    Tv,
    Radio,
}

public enum RadioBand
{
    Fm,
    Dab,
}

/// <summary>How well a station came in at the last scan; DAB+ that's Weak isn't chosen while FM is there.</summary>
public enum ReceptionQuality
{
    Good,
    Weak,
}

/// <summary>A radio tuner (an RTL-SDR stick) whose stations are in Radio. One per device.</summary>
public sealed class RadioTunerSource
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }

    /// <summary>The stick's key (<c>rtlsdr:{vendor}:{product}:{serial}</c>, plus the USB path when serials collide).</summary>
    public required string DeviceKey { get; set; }

    /// <summary>The product as last seen, shown while it's unplugged.</summary>
    public required string DeviceName { get; set; }

    public bool ScanFm { get; set; } = true;
    public bool ScanDab { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastScanAt { get; set; }
    public string? LastError { get; set; }
    public int StationCount { get; set; }

    /// <summary>What the last scan found (<c>RadioScanSummary</c>), JSON.</summary>
    public string? ScanSummaryJson { get; set; }

    /// <summary>
    /// How far the stick's clock is off, in ppm, as learned from the DAB+ decoder (this one: −3). Set on the stick when it
    /// opens.
    /// </summary>
    public int? FrequencyCorrectionPpm { get; set; }

    /// <summary>The stick stays open and tuned while nobody listens, so the first station starts sooner (<c>RadioKeeper</c>).</summary>
    public bool AlwaysOn { get; set; }

    /// <summary>What someone listened to last on a stick that is always on: a DAB+ ensemble's frequency, or an FM window's centre.</summary>
    public long? LastFrequencyHz { get; set; }
}

/// <summary>
/// A radio station: from a radio playlist (a stream URL) or from a radio tuner (one or more <see cref="RadioReception"/>s:
/// the same station on FM and DAB+ is one station, by its RDS PI / DAB SId).
/// </summary>
public sealed class RadioStation
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Exactly one of M3uSourceId and RadioTunerSourceId is set.</summary>
    public Guid? M3uSourceId { get; set; }

    public Guid? RadioTunerSourceId { get; set; }

    public required string Name { get; set; }

    /// <summary>Renamed by an admin: refreshes and rescans keep the name.</summary>
    public bool NameLocked { get; set; }

    /// <summary>The name the source gives, also while an admin's shows. Null until the next refresh for stations renamed before it was kept.</summary>
    public string? SourceName { get; set; }

    /// <summary>The playlist's group-title, or the programme type a tuner station sends ("Pop Music").</summary>
    public string? Group { get; set; }

    /// <summary>The group is an admin's: refreshes and rescans keep it.</summary>
    public bool GroupLocked { get; set; }

    /// <summary>The group the source gives, also while an admin's shows.</summary>
    public string? SourceGroup { get; set; }

    /// <summary>
    /// Deleted by an admin. The row stays, so a refresh or rescan recognises the station and leaves it deleted, and
    /// restoring brings everything back.
    /// </summary>
    public bool Hidden { get; set; }

    /// <summary>The order in the playlist (tuner stations: 0).</summary>
    public int Position { get; set; }

    /// <summary>The admin's order (drag and drop): lists go by it, then by name. Null: not placed. Scans never change it.</summary>
    public int? DisplayOrder { get; set; }

    /// <summary>
    /// The playlist's stream URL; for tuner stations an identity that's never empty (<c>dab:11C:8201</c>, <c>fm:98900000</c>),
    /// so rescans keep the station.
    /// </summary>
    public required string StreamUrl { get; set; }

    /// <summary>The playlist's tvg-id; for tuner stations <c>pi:8201</c>.</summary>
    public string? TvgId { get; set; }

    public string? UserAgent { get; set; }
    public string? Referrer { get; set; }

    /// <summary>The playlist's logo URL; the logo shown is <see cref="LogoImageId"/>.</summary>
    public string? LogoUrl { get; set; }

    public Guid? LogoImageId { get; set; }
    public string? LogoImageHash { get; set; }

    /// <summary>Tuner stations: the RDS PI / DAB SId (16 bits), the same code on FM and DAB+.</summary>
    public int? ServiceId { get; set; }

    /// <summary>Play FM even when DAB+ is there (an admin's choice when DAB+ breaks up).</summary>
    public bool PreferFm { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenAt { get; set; }
}

/// <summary>Where a tuner station can be received: an FM frequency or a DAB+ ensemble.</summary>
public sealed class RadioReception
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid StationId { get; set; }
    public RadioBand Band { get; set; }

    /// <summary>FM: the station's frequency; DAB: the ensemble's centre frequency.</summary>
    public long FrequencyHz { get; set; }

    /// <summary>"98.9 MHz" or the DAB channel ("11C").</summary>
    public required string Label { get; set; }

    public int? EnsembleId { get; set; }
    public string? EnsembleLabel { get; set; }

    /// <summary>FM: the receiver's quality figure at the scan (FmReceiver.QualityDb; older scans stored the carrier over the window's median); DAB: the demodulator's SNR. Both in dB.</summary>
    public double? SignalDb { get; set; }

    public ReceptionQuality Quality { get; set; }
    public DateTime? LastSeenAt { get; set; }
}
