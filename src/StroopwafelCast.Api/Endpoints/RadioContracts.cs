using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.LiveTv;
using StroopwafelCast.Core.Radio;
using StroopwafelCast.Core.Radio.Sdr;

namespace StroopwafelCast.Api.Endpoints;

public enum StationSource
{
    Internet,
    Tuner,
}

/// <summary>A station for the Radio page and the player bar.</summary>
public sealed record RadioStationSummary(
    Guid Id,
    string Name,
    string? Group,
    ImageRef? Logo,
    StationSource Source,
    string? Where, // "FM 98.9 · DAB+ 11C" (tuner stations only)
    IReadOnlyList<RadioBand> Bands,
    bool Weak, // its DAB+ came in weakly at the last scan (it plays FM when it can)
    bool Live, // streaming in StroopwafelCast now (someone listens)
    string? NowPlaying,
    bool Favorite); // starred by the user asking

public sealed record RadioPlayInfo(RadioStationSummary Station, string Url);

public sealed record NowPlayingItem(DateTime At, string Text);

/// <summary>What the station said it plays (dated, oldest first) and its last slide's hash (DAB+ slideshow).</summary>
/// <summary><c>Signal</c>: the radio stick's reception while it plays the station (bars), else null.</summary>
public sealed record RadioNowResponse(IReadOnlyList<NowPlayingItem> Entries, string? Slide, SignalLevel? Signal);

public sealed record RadioReceptionResponse(RadioBand Band, string Label, long FrequencyHz, string? EnsembleLabel, SignalLevel? Signal, ReceptionQuality Quality);

public sealed record AdminRadioStation(
    Guid Id,
    string Name,
    bool NameLocked,
    string? Group,
    ImageRef? Logo,
    StationSource Source,
    Guid SourceId,
    string SourceName,
    string? StreamUrl,
    int? ServiceId,
    IReadOnlyList<RadioReceptionResponse> Receptions,
    bool PreferFm,
    bool Hidden,
    bool Live,
    string? OwnName,
    string? OwnGroup,
    bool CustomLogo,
    ImageRef? OwnLogo);

/// <summary>
/// An admin's change to a station. A name or group stays over refreshes; an empty one gives the station back its own.
/// <c>Hidden</c>: deleted (true) or restored (false). A tuner's station can't be restored: a scan finds it again.
/// </summary>
public sealed record UpdateRadioStationRequest(string? Name, bool? Hidden, bool? PreferFm, string? Group = null);

/// <summary>A listener's sleep timer: its playlists end after <c>Seconds</c> (null clears it).</summary>
public sealed record RadioSleepRequest(string Viewer, int? Seconds);

public sealed record NavigationResponse(bool LiveTv, bool Radio, bool MusicApps, bool ListenBrainz);

/// <summary>
/// <c>Usb3</c>: the stick is in a USB 3 port, which can weaken the signal. <c>Dab</c>: it can receive DAB+, which a radio on
/// another device can be too narrow for.
/// </summary>
public sealed record RadioDeviceResponse(string Key, string Name, bool Added, bool Usb3, bool Dab = true);

/// <summary>Sticks found now, and why none can be used or DAB+ can't be decoded (missing librtlsdr or libfaad2).</summary>
public sealed record RadioDevicesResponse(IReadOnlyList<RadioDeviceResponse> Devices, string? Problem, string? DabProblem);

/// <summary>Where a program shares a radio: "192.168.1.20" or with a port. Without <c>Program</c> it is rtl_tcp.</summary>
public sealed record NetworkStickRequest(string? Address, NetworkStickKind? Program = null);

public sealed record RadioTunerRequest(string? Name, string? DeviceKey, bool? Fm, bool? Dab, bool? AlwaysOn = null);

/// <summary>
/// A tuner's scan, for the list to pick stations from. <c>Complete</c>: every channel was looked at, so stations can be added
/// (it may still be waiting for logos). <c>TooWeak</c>: how many stations it left out, because they don't come in well enough.
/// </summary>
public sealed record RadioScanResponse(bool Scanning, bool Complete, RadioScanProgress? Progress, IReadOnlyList<RadioFoundStation> Stations,
    int TooWeak, string? Problem);

/// <summary>
/// A station a scan found, with the receptions that are good enough to listen to. <c>Added</c>: the tuner has it already.
/// </summary>
public sealed record RadioFoundStation(string Key, string Name, string? Group, IReadOnlyList<RadioReceptionResponse> Receptions, bool Added);

/// <summary>The stations to add from a scan, by their <c>Key</c>.</summary>
public sealed record AddStationsRequest(IReadOnlyList<string>? Stations);

/// <summary>The stick and bands to measure while its antenna is placed; asked again and again, it stops when that ends.</summary>
public sealed record AntennaRequest(string? DeviceKey, bool? Fm, bool? Dab);

/// <summary>
/// A radio stick. <c>FmStations</c> and <c>DabStations</c>: how many of its stations come in on each (one can be on both).
/// <c>GettingLogos</c>: logos of its stations may still come in. <c>AlwaysOn</c>: it stays tuned while nobody listens.
/// </summary>
public sealed record RadioTunerResponse(
    Guid Id,
    string Name,
    string DeviceKey,
    string DeviceName,
    bool Connected,
    bool Fm,
    bool Dab,
    int StationCount,
    DateTime? LastScanAt,
    string? LastError,
    bool Scanning,
    RadioScanProgress? Progress,
    RadioScanSummary? Summary,
    string? State,
    string? Address, // a radio on another device: "192.168.1.20:1234"
    int FmStations,
    int DabStations,
    bool GettingLogos,
    bool AlwaysOn,
    NetworkStickKind? Program); // what shares it there; null for a stick in this server
