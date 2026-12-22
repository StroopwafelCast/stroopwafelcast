using System.Text;
using StroopwafelCast.Api.Auth;

namespace StroopwafelCast.Tests.Auth;

public sealed class TotpTests
{
    /// <summary>The secret of RFC 6238's test vectors, whose codes these are (their last 6 digits).</summary>
    private static readonly byte[] Key = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Gives_the_codes_of_the_standard(long seconds, string code)
    {
        var at = DateTime.UnixEpoch.AddSeconds(seconds);
        Assert.Equal(code, Totp.CodeAt(Key, Totp.StepAt(at)));
        Assert.Equal(Totp.StepAt(at), Totp.Match(Totp.Encode(Key), code, at));
    }

    [Theory]
    [InlineData(-60, false)]
    [InlineData(-30, true)]
    [InlineData(30, true)]
    [InlineData(60, false)]
    public void Takes_one_step_of_clock_difference(int seconds, bool taken)
    {
        var at = new DateTime(2026, 3, 2, 20, 0, 0, DateTimeKind.Utc);
        var code = Totp.CodeAt(Key, Totp.StepAt(at));
        Assert.Equal(taken, Totp.Match(Totp.Encode(Key), code, at.AddSeconds(seconds)) is not null);
    }

    [Fact]
    public void A_secret_survives_base32()
    {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.Encode(Key));
        Assert.Equal(Key, Totp.Decode("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
        Assert.Equal(Totp.SecretBytes, Totp.Decode(Totp.NewSecret())!.Length);
        Assert.Null(Totp.Decode("not base32!"));
    }

    [Fact]
    public void The_qr_code_names_the_app_and_the_person() =>
        Assert.Equal("otpauth://totp/StroopwafelCast:wafel%20bakker?secret=ABC&issuer=StroopwafelCast", Totp.Uri("ABC", "wafel bakker"));
}
