using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StroopwafelCast.Api.Auth.Oidc;

/// <summary>What went wrong with the provider, in words for an administrator (the log and the settings).</summary>
public sealed class OidcException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Checks an ID token (OpenID Connect Core 3.1.3.7): the signature, then who made it, for whom, when, and for which
/// sign-in. RSA and ECDSA with the provider's keys; HMAC with the client secret, which Authentik uses when its provider
/// has no signing key. Nothing else, so not <c>none</c>.
/// </summary>
public static class IdToken
{
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    /// <summary>The key id and algorithm of a token, to find its key.</summary>
    public static (string Algorithm, string? KeyId) Header(string token)
    {
        var header = Part(token, 0);
        return (Text(header, "alg") ?? throw new OidcException("The ID token names no algorithm."), Text(header, "kid"));
    }

    /// <summary>The token's claims, or an <see cref="OidcException"/> that says what is wrong with it.</summary>
    /// <param name="keys">The provider's JSON Web Key Set.</param>
    public static JsonElement Validate(string token, JsonElement keys, string issuer, string clientId, string? secret, string nonce, DateTimeOffset now)
    {
        var (algorithm, keyId) = Header(token);
        var dot = token.LastIndexOf('.');
        var signed = Encoding.ASCII.GetBytes(token[..dot]);
        if (!Verify(algorithm, keyId, keys, secret, signed, Decode(token[(dot + 1)..])))
            throw new OidcException($"The ID token's signature ({algorithm}) isn't right.");

        var claims = Part(token, 1);
        if (Text(claims, "iss") != issuer) throw new OidcException($"The ID token is from {Text(claims, "iss")}, not {issuer}.");
        var audience = claims.TryGetProperty("aud", out var aud)
            ? aud.ValueKind == JsonValueKind.Array ? aud.EnumerateArray().Select(a => a.ToString()).ToList() : [aud.ToString()]
            : [];
        if (!audience.Contains(clientId) || (Text(claims, "azp") is { } party ? party != clientId : audience.Count > 1))
            throw new OidcException("The ID token is for another client.");
        if (Seconds(claims, "exp") is not { } expires || now - Skew >= DateTimeOffset.FromUnixTimeSeconds(expires))
            throw new OidcException("The ID token has expired. Check the clocks of both servers.");
        if (Seconds(claims, "nbf") is { } from && now + Skew < DateTimeOffset.FromUnixTimeSeconds(from))
            throw new OidcException("The ID token isn't valid yet. Check the clocks of both servers.");
        if (Text(claims, "nonce") != nonce) throw new OidcException("The ID token is for another sign-in.");
        if (Text(claims, "sub") is not { Length: > 0 and <= 255 }) throw new OidcException("The ID token names nobody.");
        return claims;
    }

    public static string? Text(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Whether the set has a key this token could be signed with; if not, the provider may have new ones.</summary>
    public static bool HasKey(JsonElement keys, string algorithm, string? keyId) =>
        algorithm.StartsWith("HS", StringComparison.Ordinal) || Candidates(keys, algorithm, keyId).Any();

    private static bool Verify(string algorithm, string? keyId, JsonElement keys, string? secret, byte[] signed, byte[] signature)
    {
        if (algorithm.Length != 5) throw Unsupported(algorithm);
        var hash = algorithm[2..] switch
        {
            "256" => HashAlgorithmName.SHA256,
            "384" => HashAlgorithmName.SHA384,
            "512" => HashAlgorithmName.SHA512,
            _ => throw Unsupported(algorithm),
        };
        switch (algorithm[..2])
        {
            case "HS":
                if (string.IsNullOrEmpty(secret)) throw new OidcException("The ID token is signed with a client secret, and none is set.");
                return CryptographicOperations.FixedTimeEquals(CryptographicOperations.HmacData(hash, Encoding.UTF8.GetBytes(secret), signed), signature);
            case "RS" or "PS":
                return Candidates(keys, algorithm, keyId).Any(key =>
                {
                    using var rsa = RSA.Create(new RSAParameters { Modulus = Bytes(key, "n"), Exponent = Bytes(key, "e") });
                    if (rsa.KeySize < 2048) throw new OidcException("The provider's signing key is too short.");
                    return rsa.VerifyData(signed, signature, hash, algorithm[0] == 'R' ? RSASignaturePadding.Pkcs1 : RSASignaturePadding.Pss);
                });
            case "ES":
                return Candidates(keys, algorithm, keyId).Any(key =>
                {
                    var curve = algorithm switch { "ES256" => ECCurve.NamedCurves.nistP256, "ES384" => ECCurve.NamedCurves.nistP384, _ => ECCurve.NamedCurves.nistP521 };
                    using var ecdsa = ECDsa.Create(new ECParameters { Curve = curve, Q = new ECPoint { X = Bytes(key, "x"), Y = Bytes(key, "y") } });
                    return ecdsa.VerifyData(signed, signature, hash);
                });
            default:
                throw Unsupported(algorithm);
        }
    }

    private static IEnumerable<JsonElement> Candidates(JsonElement keys, string algorithm, string? keyId)
    {
        var type = algorithm.StartsWith("ES", StringComparison.Ordinal) ? "EC" : "RSA";
        var curve = algorithm switch { "ES256" => "P-256", "ES384" => "P-384", "ES512" => "P-521", _ => null };
        if (keys.ValueKind != JsonValueKind.Object || !keys.TryGetProperty("keys", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        return list.EnumerateArray().Where(k => Text(k, "kty") == type && Text(k, "use") is null or "sig"
            && (Text(k, "alg") is not { } alg || alg == algorithm) && (curve is null || Text(k, "crv") == curve)
            && (keyId is null || Text(k, "kid") == keyId));
    }

    private static OidcException Unsupported(string algorithm) =>
        new($"The provider signs its ID tokens with {SignInLog.Name(algorithm)}, which isn't supported. Choose RS256 or ES256 there.");

    private static JsonElement Part(string token, int index)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) throw new OidcException(parts.Length == 5 ? "The ID token is encrypted. Turn encryption off at the provider." : "The ID token can't be read.");
        try
        {
            using var json = JsonDocument.Parse(Decode(parts[index]));
            return json.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new OidcException("The ID token can't be read.", ex);
        }
    }

    private static byte[] Bytes(JsonElement key, string name) => Decode(Text(key, name) ?? throw new OidcException("The provider's signing key can't be read."));

    private static byte[] Decode(string text)
    {
        try
        {
            return Base64Url.DecodeFromChars(text);
        }
        catch (FormatException ex)
        {
            throw new OidcException("The ID token can't be read.", ex);
        }
    }

    private static long? Seconds(JsonElement claims, string name) =>
        claims.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var seconds)
        && seconds is > 0 and < 253_402_300_799 ? (long)seconds : null;
}
