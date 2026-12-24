namespace StroopwafelCast.Core.Radio.Dab;

/// <summary>
/// A DAB ensemble from a stick's samples: what's in it, and the data of the stations asked for. Everything happens in
/// <see cref="Process"/>, on the caller's thread.
/// </summary>
public sealed class DabReceiver
{
    private const int Depth = 16; // CIFs a bit is spread over

    /// <summary>How many CIFs later than the first each bit of sixteen is sent (clause 12): time interleaving.</summary>
    private static ReadOnlySpan<byte> Delays => [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];

    private readonly DabDemodulator _demodulator;
    private readonly DabMultiplex _multiplex = new();
    private readonly Viterbi _viterbi = new();
    private readonly sbyte[] _cifs = new sbyte[Depth * DabMode.CifBits]; // a ring of the last sixteen
    private readonly sbyte[] _code = new sbyte[4 * (384 * DabMode.CifMilliseconds + 6)];
    private readonly byte[] _fibs = new byte[DabMode.Cifs * 96];
    private readonly byte[] _data = new byte[384 * DabMode.CifMilliseconds / 8];
    private readonly Dictionary<uint, Listener> _listeners = [];
    private long _cif; // CIFs so far, with the ones that were lost
    private int? _count; // the ensemble's number of the last frame's first CIF
    private double _fibsRight = 0;

    private sealed class Listener(Action<DabSubchannel, bool, ReadOnlyMemory<byte>> onData)
    {
        public Action<DabSubchannel, bool, ReadOnlyMemory<byte>> OnData => onData;
        public DabSubchannel? Subchannel;
        public byte[] Frame = [];
    }

    public DabReceiver() => _demodulator = new DabDemodulator(Frame);

    public DabMultiplex Multiplex => _multiplex;
    public DabDemodulator Demodulator => _demodulator;

    /// <summary>The share (0–1) of the last frames' FIBs that were right: under about half, sound breaks up.</summary>
    public double FibsRight => _fibsRight;

    /// <summary>FIBs so far, and the ones that were right.</summary>
    public (long Total, long Right) Fibs { get; private set; }

    public void Process(ReadOnlySpan<byte> iq) => _demodulator.Process(iq);

    /// <summary>
    /// Gives a station's data from now on: every 24 ms its place, whether it's DAB+ (AAC) or classic DAB (MP2), and the bytes (reused
    /// afterwards). The last CIFs are kept for every station, so the first comes at once.
    /// </summary>
    public void Listen(uint service, Action<DabSubchannel, bool, ReadOnlyMemory<byte>> onData) => _listeners[service] = new Listener(onData);

    public void Leave(uint service) => _listeners.Remove(service);

    private void Frame(sbyte[] soft)
    {
        ReadFic(soft);
        // Lost samples: the CIFs in between count as unknown bits, so the ones around them keep their place.
        if (_multiplex.CifCount is { } count)
        {
            if (_count is { } before)
            {
                var lost = (count - before - DabMode.Cifs + 5000) % 5000;
                if (lost is > 0 and < 250)
                    for (var n = 0; n < lost; n++) Cif([]);
            }
            _count = count;
        }
        else if (_count is { } last) _count = (last + DabMode.Cifs) % 5000;
        for (var n = 0; n < DabMode.Cifs; n++) Cif(soft.AsSpan(DabMode.FicSymbols * DabMode.SymbolBits + n * DabMode.CifBits, DabMode.CifBits));
    }

    private void ReadFic(ReadOnlySpan<sbyte> soft)
    {
        var protection = Protection.Fic;
        var sent = protection.Positions.Length;
        for (var n = 0; n < DabMode.Cifs; n++)
        {
            var data = _fibs.AsSpan(n * 96, 96);
            Decode(protection, soft.Slice(n * sent, sent), data);
        }
        var right = _multiplex.Read(_fibs);
        Fibs = (Fibs.Total + 12, Fibs.Right + right);
        _fibsRight += 0.2 * (right / 12.0 - _fibsRight);
    }

    private void Decode(Protection protection, ReadOnlySpan<sbyte> sent, Span<byte> data)
    {
        var code = _code.AsSpan(0, 4 * (protection.DataBits + 6));
        code.Clear();
        var positions = protection.Positions;
        for (var i = 0; i < positions.Length; i++) code[positions[i]] = sent[i];
        _viterbi.Decode(code, protection.DataBits, data);
        EnergyDispersal.Apply(data);
    }

    /// <summary>The next CIF, or an empty one when it was lost.</summary>
    private void Cif(ReadOnlySpan<sbyte> bits)
    {
        var place = _cifs.AsSpan((int)(_cif % Depth) * DabMode.CifBits, DabMode.CifBits);
        if (bits.IsEmpty) place.Clear();
        else bits.CopyTo(place);
        _cif++;
        foreach (var (id, listener) in _listeners)
        {
            if (_multiplex.Services.GetValueOrDefault(id)?.Audio is not { } audio
                || _multiplex.Subchannels.GetValueOrDefault(audio.Subchannel) is not { } subchannel) continue;
            if (listener.Subchannel != subchannel)
            {
                listener.Subchannel = subchannel;
                listener.Frame = new byte[subchannel.FrameBytes];
            }
            Read(subchannel, listener.Frame);
            listener.OnData(subchannel, audio.Plus, listener.Frame);
        }
    }

    /// <summary>A station's 24 ms that is complete now: its first bits came fifteen CIFs ago.</summary>
    private void Read(DabSubchannel subchannel, Span<byte> data)
    {
        var protection = subchannel.Protection;
        var code = _code.AsSpan(0, 4 * (protection.DataBits + 6));
        code.Clear();
        var positions = protection.Positions;
        Span<int> from = stackalloc int[Depth];
        for (var d = 0; d < Depth; d++)
            from[d] = (int)((_cif + Delays[d]) % Depth) * DabMode.CifBits + subchannel.Start * DabMode.UnitBits;
        for (var i = 0; i < positions.Length; i++) code[positions[i]] = _cifs[from[i & (Depth - 1)] + i];
        _viterbi.Decode(code, protection.DataBits, data);
        EnergyDispersal.Apply(data);
    }
}
