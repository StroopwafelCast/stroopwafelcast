namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>A station's place in every CIF, and how it's protected.</summary>
public sealed record DabSubchannel(int Id, int Start, int Units, Protection Protection)
{
    public int Bitrate => Protection.DataBits / DabMode.CifMilliseconds;

    /// <summary>The bytes of 24 ms.</summary>
    public int FrameBytes => Protection.DataBits / 8;
}

/// <summary>A service's audio.</summary>
/// <param name="Plus">DAB+ (AAC) and not classic DAB (MP2).</param>
public sealed record DabAudioComponent(int Subchannel, bool Plus);

/// <summary>
/// What's in the ensemble, from the FIC (ETSI EN 300 401, clauses 5, 6 and 8): the stations, where they are in the CIFs, their names.
/// Read in small checked blocks (FIBs). On a bad signal one in 65536 broken blocks passes its check, so what would
/// change the list counts only once it came twice.
/// </summary>
public sealed class DabMultiplex
{
    private const int FibBytes = 32;
    private const int Forget = 100; // frames (~10 s) without a service before it's gone

    private static readonly string[] ProgrammeTypes =
    [
        "", "News", "Current Affairs", "Information", "Sport", "Education", "Drama", "Arts", "Science", "Talk", "Pop Music", "Rock Music",
        "Easy Listening", "Light classical", "Classical Music", "Other Music", "Weather", "Finance", "Children's", "Factual", "Religion",
        "Phone In", "Travel", "Leisure", "Jazz and Blues", "Country Music", "National Music", "Oldies Music", "Folk Music", "Documentary",
    ];

    /// <summary>A programme type's number (0 when there's none with that name).</summary>
    public static int ProgrammeTypeOf(string? name) => Math.Max(0, Array.IndexOf(ProgrammeTypes, name ?? ""));

    public sealed class Service(uint id)
    {
        public uint Id { get; } = id;
        public string Label { get; internal set; } = "";
        public string? ProgrammeType { get; internal set; }
        public DabAudioComponent? Audio { get; internal set; }

        /// <summary>The type its slideshow has in the texts and pictures beside the sound (12 when it doesn't say).</summary>
        public int SlideshowType { get; internal set; } = 12;

        internal long Seen { get; set; }
    }

    private readonly Dictionary<int, DabSubchannel> _subchannels = [];
    private readonly Dictionary<uint, Service> _services = [];
    private readonly Dictionary<(int Kind, uint Key), object> _seenOnce = [];
    private long _frame;

    public int Id { get; private set; }
    public string Label { get; private set; } = "";
    public IReadOnlyDictionary<int, DabSubchannel> Subchannels => _subchannels;
    public IReadOnlyDictionary<uint, Service> Services => _services;

    /// <summary>The number (0–4999) of the first CIF of the last frame, or null when that frame didn't say.</summary>
    public int? CifCount { get; private set; }

    /// <summary>Goes up when the list of services, their names or places changed.</summary>
    public int Version { get; private set; }

    /// <summary>Reads the frame's twelve FIBs; how many were right.</summary>
    public int Read(ReadOnlySpan<byte> fibs)
    {
        _frame++;
        CifCount = null;
        var good = 0;
        for (var n = 0; n < fibs.Length / FibBytes; n++)
        {
            var fib = fibs.Slice(n * FibBytes, FibBytes);
            if (!Crc16.Ccitt.Matches(fib)) continue;
            good++;
            ReadFib(fib[..^2], n / 3);
        }
        if (_frame % 10 == 0 && good >= 6)
            foreach (var service in _services.Values.Where(s => _frame - s.Seen > Forget).ToList())
            {
                _services.Remove(service.Id);
                Version++;
            }
        else if (good < 6)
            foreach (var service in _services.Values) service.Seen++; // no news isn't bad news then
        return good;
    }

    private void ReadFib(ReadOnlySpan<byte> fib, int cif)
    {
        while (fib.Length > 1)
        {
            var type = fib[0] >> 5;
            var length = fib[0] & 0x1F;
            if (type == 7 || length == 0 || length >= fib.Length) return; // 7: the end
            var data = fib.Slice(1, length);
            fib = fib[(1 + length)..];
            // Only this configuration of this ensemble: not the next one, not another ensemble's.
            if (type == 0 && (data[0] & 0xC0) == 0) ReadInformation(data[0] & 0x1F, (data[0] & 0x20) != 0, data[1..], cif);
            else if (type == 1 && (data[0] & 0x08) == 0) ReadLabel(data[0] >> 4, data[0] & 0x07, data[1..]);
        }
    }

    private void ReadInformation(int extension, bool longIds, ReadOnlySpan<byte> data, int cif)
    {
        var bits = new Bits(data);
        switch (extension)
        {
            case 0 when data.Length >= 4: // the ensemble and the CIF count
                var id = bits.Take(16);
                bits.Skip(3);
                CifCount = (bits.Take(5) % 20 * 250 + bits.Take(8) % 250 - cif + 5000) % 5000;
                if (id == Id || !Twice(0, 0, id)) break;
                if (Id != 0) Clear();
                Id = id;
                Version++;
                break;
            case 1: // where the stations are
                while (bits.Left >= 24)
                {
                    var (channel, start) = (bits.Take(6), bits.Take(10));
                    Protection? protection;
                    int units;
                    if (bits.Take(1) == 0)
                    {
                        bits.Skip(1);
                        (protection, units) = Unequal(bits.Take(6));
                    }
                    else if (bits.Left >= 15)
                    {
                        var option = bits.Take(3);
                        var level = bits.Take(2) + 1;
                        units = bits.Take(10);
                        protection = option > 1 ? null : Protections.GetOrAdd((option == 1, level, units));
                    }
                    else break;
                    if (protection is null || start + units > DabMode.Units) continue;
                    var subchannel = new DabSubchannel(channel, start, units, protection);
                    if (_subchannels.GetValueOrDefault(channel) == subchannel || !Twice(1, (uint)channel, subchannel)) continue;
                    _subchannels[channel] = subchannel;
                    Version++;
                }
                break;
            case 2: // which station is where
                while (bits.Left >= (longIds ? 40 : 24))
                {
                    var service = longIds ? (uint)bits.Take(16) << 16 | (uint)bits.Take(16) : (uint)bits.Take(16);
                    bits.Skip(4);
                    var components = bits.Take(4);
                    DabAudioComponent? audio = null;
                    for (var c = 0; c < components && bits.Left >= 16; c++)
                    {
                        var kind = bits.Take(2);
                        var type = bits.Take(6);
                        var channel = bits.Take(6);
                        var primary = bits.Take(1) == 1;
                        bits.Skip(1);
                        if (kind == 0 && type is 0 or 63 && (audio is null || primary)) audio = new DabAudioComponent(channel, type == 63);
                    }
                    if (_services.TryGetValue(service, out var known))
                    {
                        known.Seen = _frame;
                        if (known.Audio == audio || !Twice(2, service, audio ?? (object)false)) continue;
                        known.Audio = audio;
                    }
                    else if (!Twice(2, service, audio ?? (object)false)) continue;
                    else _services[service] = new Service(service) { Audio = audio, Seen = _frame };
                    Version++;
                }
                break;
            case 13: // how the slideshow comes
                while (bits.Left >= (longIds ? 40 : 24))
                {
                    var service = longIds ? (uint)bits.Take(16) << 16 | (uint)bits.Take(16) : (uint)bits.Take(16);
                    var component = bits.Take(4);
                    var applications = bits.Take(4);
                    for (var a = 0; a < applications && bits.Left >= 16; a++)
                    {
                        var type = bits.Take(11);
                        var length = bits.Take(5);
                        if (bits.Left < 8 * length) return;
                        var padType = length > 0 ? bits.Take(8) & 0x1F : 0;
                        bits.Skip(8 * Math.Max(0, length - 1));
                        if (type == 2 && component == 0 && padType > 0 && _services.TryGetValue(service, out var known)) known.SlideshowType = padType;
                    }
                }
                break;
            case 17: // what kind of station
                while (bits.Left >= 32)
                {
                    var service = (uint)bits.Take(16);
                    bits.Skip(2);
                    var (language, complement) = (bits.Take(1) == 1, bits.Take(1) == 1);
                    bits.Skip(4);
                    if (language) bits.Skip(8);
                    if (bits.Left < 8) return;
                    bits.Skip(3);
                    var type = bits.Take(5);
                    if (complement) bits.Skip(8);
                    if (!_services.TryGetValue(service, out var known)) continue;
                    known.ProgrammeType = type is > 0 and < 30 ? ProgrammeTypes[type] : null;
                }
                break;
        }
    }

    private void ReadLabel(int charset, int extension, ReadOnlySpan<byte> data)
    {
        // 0: the ensemble's, 1: a station's, 5: a data service's. The ID, 16 characters, which of them make the short name.
        var idBytes = extension == 5 ? 4 : 2;
        if (extension is not (0 or 1 or 5) || data.Length < idBytes + 16) return;
        uint id = 0;
        foreach (var b in data[..idBytes]) id = id << 8 | b;
        var text = DabText.Decode(data.Slice(idBytes, 16), charset);
        if (extension == 0)
        {
            if (id != Id || text == Label || (Label.Length > 0 && !Twice(3, id, text))) return;
            Label = text;
        }
        else
        {
            if (!_services.TryGetValue(id, out var service) || text == service.Label || (service.Label.Length > 0 && !Twice(4, id, text))) return;
            service.Label = text;
        }
        Version++;
    }

    /// <summary>Whether this came before, with nothing else for the same thing in between.</summary>
    private bool Twice(int kind, uint key, object value)
    {
        if (_seenOnce.TryGetValue((kind, key), out var before) && before.Equals(value))
        {
            _seenOnce.Remove((kind, key));
            return true;
        }
        if (_seenOnce.Count > 1000) _seenOnce.Clear();
        _seenOnce[(kind, key)] = value;
        return false;
    }

    private void Clear()
    {
        Label = "";
        _services.Clear();
        _subchannels.Clear();
    }

    /// <summary>Classic DAB's 64 combinations of bit rate, level and size (clause 6.2.1, table 8).</summary>
    private static (Protection?, int Units) Unequal(int index)
    {
        ReadOnlySpan<short> sizes =
        [
            16, 21, 24, 29, 35, 24, 29, 35, 42, 52, 29, 35, 42, 52, 32, 42, 48, 58, 70, 40, 52, 58, 70, 84, 48, 58, 70, 84, 104, 58, 70, 84, 104,
            64, 84, 96, 116, 140, 80, 104, 116, 140, 168, 96, 116, 140, 168, 208, 116, 140, 168, 208, 232, 128, 168, 192, 232, 280, 160, 208, 280, 192, 280, 416,
        ];
        return (Protections.GetOrAdd(index), sizes[index]);
    }

    /// <summary>Made once: comparing two places compares their protections by reference.</summary>
    private static class Protections
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(bool B, int Level, int Units), Protection?> Equal = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Protection?> ByIndex = new();

        public static Protection? GetOrAdd((bool B, int Level, int Units) key) => Equal.GetOrAdd(key, k => Protection.Equal(k.B, k.Level, k.Units));
        public static Protection? GetOrAdd(int index) => ByIndex.GetOrAdd(index, Protection.ForUnequal);
    }

    private ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at;

        public readonly int Left => _data.Length * 8 - _at;

        public int Take(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++, _at++) value = value << 1 | (_at < _data.Length * 8 ? _data[_at / 8] >> (7 - _at % 8) & 1 : 0);
            return value;
        }

        public void Skip(int count) => _at += count;
    }
}
