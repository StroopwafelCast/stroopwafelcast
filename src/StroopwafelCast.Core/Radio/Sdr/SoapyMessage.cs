using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace StroopwafelCast.Core.Radio.Sdr;

/// <summary>What SoapyRemote can ask of its server; the ones that we use.</summary>
public enum SoapyCall
{
    Find = 0, Make = 1, HangUp = 3, SetupStream = 300, CloseStream = 301, ActivateStream = 302, GetNativeStreamFormat = 305, SetGainMode = 701,
    SetGain = 703, GetGainRange = 707, HasGainMode = 709, SetFrequency = 800, SetSampleRate = 900, GetSampleRateRange = 907,
}

/// <summary>From the lowest to the highest value that a device takes.</summary>
public readonly record struct SoapyRange(double Low, double High);

/// <summary>
/// A message of SoapyRemote: <c>SRPC</c>, the version, the length of all of it, then values with their type in front,
/// then <c>CPRS</c>. All big endian.
/// </summary>
public sealed class SoapyMessage
{
    public const int Version = 0x000400, HeaderLength = 12, TrailerLength = 4, MaxLength = 1 << 20;

    private const int MantissaBits = 53;

    private enum Kind : byte
    {
        Char = 0, Bool = 1, Int32 = 2, Int64 = 3, Float64 = 4, String = 6, Range = 7, RangeList = 8, Dictionary = 11, Dictionaries = 12, Exception = 13, Void = 14,
        Call = 15, Sizes = 16,
    }

    private readonly ArrayBufferWriter<byte> _body = new();

    public SoapyMessage()
    {
    }

    public SoapyMessage(SoapyCall call) : this()
    {
        Put(Kind.Call);
        Int((int)call);
    }

    private void Put(Kind kind) => _body.Write([(byte)kind]);

    private void Raw(int value)
    {
        BinaryPrimitives.WriteInt32BigEndian(_body.GetSpan(4), value);
        _body.Advance(4);
    }

    public SoapyMessage Void()
    {
        Put(Kind.Void);
        return this;
    }

    public SoapyMessage Char(byte value)
    {
        _body.Write([(byte)Kind.Char, value]);
        return this;
    }

    public SoapyMessage Bool(bool value)
    {
        _body.Write([(byte)Kind.Bool, value ? (byte)1 : (byte)0]);
        return this;
    }

    public SoapyMessage Int(int value)
    {
        Put(Kind.Int32);
        Raw(value);
        return this;
    }

    public SoapyMessage Long(long value)
    {
        Put(Kind.Int64);
        BinaryPrimitives.WriteInt64BigEndian(_body.GetSpan(8), value);
        _body.Advance(8);
        return this;
    }

    /// <summary>An exponent, and a mantissa from 0.5 to 1 as a whole number of 53 bits.</summary>
    public SoapyMessage Double(double value)
    {
        Put(Kind.Float64);
        var exponent = value == 0 ? 0 : Math.ILogB(value) + 1;
        return Int(exponent).Long((long)Math.ScaleB(value, MantissaBits - exponent));
    }

    public SoapyMessage String(string value)
    {
        Put(Kind.String);
        var bytes = Encoding.UTF8.GetBytes(value);
        Int(bytes.Length);
        _body.Write(bytes);
        return this;
    }

    public SoapyMessage Dictionary(IReadOnlyDictionary<string, string> values)
    {
        Put(Kind.Dictionary);
        Int(values.Count);
        foreach (var (key, value) in values) String(key).String(value);
        return this;
    }

    public SoapyMessage Dictionaries(IReadOnlyList<IReadOnlyDictionary<string, string>> values)
    {
        Put(Kind.Dictionaries);
        Int(values.Count);
        foreach (var value in values) Dictionary(value);
        return this;
    }

    public SoapyMessage Sizes(params int[] values)
    {
        Put(Kind.Sizes);
        Int(values.Length);
        foreach (var value in values) Int(value);
        return this;
    }

    public SoapyMessage Range(SoapyRange range)
    {
        Put(Kind.Range);
        return Double(range.Low).Double(range.High).Double(0); // the step
    }

    public SoapyMessage Ranges(params SoapyRange[] ranges)
    {
        Put(Kind.RangeList);
        Int(ranges.Length);
        foreach (var range in ranges) Range(range);
        return this;
    }

    public SoapyMessage Exception(string message)
    {
        Put(Kind.Exception);
        return String(message);
    }

    public byte[] ToArray()
    {
        var message = new byte[HeaderLength + _body.WrittenCount + TrailerLength];
        "SRPC"u8.CopyTo(message);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(4), Version);
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(8), message.Length);
        _body.WrittenSpan.CopyTo(message.AsSpan(HeaderLength));
        "CPRS"u8.CopyTo(message.AsSpan(message.Length - TrailerLength));
        return message;
    }

    /// <summary>The length of what comes after a header; throws <see cref="InvalidDataException"/> when it isn't one.</summary>
    public static int LengthAfter(ReadOnlySpan<byte> header)
    {
        var length = BinaryPrimitives.ReadInt32BigEndian(header[8..]);
        if (!header[..4].SequenceEqual("SRPC"u8) || length is <= HeaderLength + TrailerLength or > MaxLength) throw new InvalidDataException("Not a message of SoapyRemote.");
        return length - HeaderLength;
    }

    /// <summary>
    /// Reads the values of a message, in their order. What isn't there, or of another type, throws <see cref="InvalidDataException"/>;
    /// an error from the server throws <see cref="SoapyException"/>.
    /// </summary>
    public ref struct Reader
    {
        private ReadOnlySpan<byte> _rest;
        private readonly bool _steps;

        public Reader(ReadOnlySpan<byte> header, ReadOnlySpan<byte> body)
        {
            if (body.Length < TrailerLength || !body[^TrailerLength..].SequenceEqual("CPRS"u8)) throw new InvalidDataException("A message of SoapyRemote without its end.");
            _rest = body[..^TrailerLength];
            _steps = BinaryPrimitives.ReadInt32BigEndian(header[4..]) >= Version; // older ones have no step in a range
            if (_rest.IsEmpty || _rest[0] != (byte)Kind.Exception) return;
            Take(1);
            throw new SoapyException(String());
        }

        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _rest.Length) throw new InvalidDataException("A message of SoapyRemote that is too short.");
            var taken = _rest[..count];
            _rest = _rest[count..];
            return taken;
        }

        private void Expect(Kind kind)
        {
            if (Take(1)[0] != (byte)kind) throw new InvalidDataException($"A message of SoapyRemote without the {kind} we expected.");
        }

        private int Count()
        {
            var count = Int();
            // Every value takes a byte at least: no lists longer than the message.
            return count >= 0 && count <= _rest.Length ? count : throw new InvalidDataException("A message of SoapyRemote with a wrong length.");
        }

        public SoapyCall Call()
        {
            Expect(Kind.Call);
            return (SoapyCall)Int();
        }

        public byte Char()
        {
            Expect(Kind.Char);
            return Take(1)[0];
        }

        public bool Bool()
        {
            Expect(Kind.Bool);
            return Take(1)[0] != 0;
        }

        public int Int()
        {
            Expect(Kind.Int32);
            return BinaryPrimitives.ReadInt32BigEndian(Take(4));
        }

        public long Long()
        {
            Expect(Kind.Int64);
            return BinaryPrimitives.ReadInt64BigEndian(Take(8));
        }

        public double Double()
        {
            Expect(Kind.Float64);
            var exponent = Int();
            return Math.ScaleB(Long(), exponent - MantissaBits);
        }

        public string String()
        {
            Expect(Kind.String);
            return Encoding.UTF8.GetString(Take(Int()));
        }

        public Dictionary<string, string> Dictionary()
        {
            Expect(Kind.Dictionary);
            var values = new Dictionary<string, string>();
            for (var left = Count(); left > 0; left--)
            {
                var key = String();
                values[key] = String();
            }
            return values;
        }

        public List<Dictionary<string, string>> Dictionaries()
        {
            Expect(Kind.Dictionaries);
            var values = new List<Dictionary<string, string>>();
            for (var left = Count(); left > 0; left--) values.Add(Dictionary());
            return values;
        }

        public List<int> Sizes()
        {
            Expect(Kind.Sizes);
            var values = new List<int>();
            for (var left = Count(); left > 0; left--) values.Add(Int());
            return values;
        }

        public SoapyRange Range()
        {
            Expect(Kind.Range);
            var range = new SoapyRange(Double(), Double());
            if (_steps) Double();
            return range;
        }

        public List<SoapyRange> Ranges()
        {
            Expect(Kind.RangeList);
            var values = new List<SoapyRange>();
            for (var left = Count(); left > 0; left--) values.Add(Range());
            return values;
        }
    }
}

/// <summary>An error that a SoapyRemote server sent.</summary>
public sealed class SoapyException(string message) : Exception(OneLine(message))
{
    // The text is the other server's own: with a line break in it, a logged exception could write a line of its own in our log.
    private static string OneLine(string text) => string.Create(text.Length, text, (line, from) =>
    {
        for (var n = 0; n < line.Length; n++) line[n] = char.IsControl(from[n]) || from[n] is '\u2028' or '\u2029' ? ' ' : from[n];
    });
}
