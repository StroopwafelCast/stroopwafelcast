using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace StroopwafelCast.Tests.Support;

/// <summary>An OpenID Connect provider at <c>https://id.test</c>, in memory: its answers, and what it was asked.</summary>
public sealed class FakeProvider : HttpMessageHandler
{
    public const string Issuer = "https://id.test/app/";
    public const string ClientId = "stroopwafelcast";
    public const string Secret = "a made-up secret/with+signs";

    private readonly Dictionary<string, (string Nonce, string Challenge, string Redirect)> _codes = [];
    private RSA _rsa = RSA.Create(2048);
    private int _key = 1;

    public string Subject { get; set; } = "person-1";
    public string? Username { get; set; } = "noor";
    /// <summary>The name only from the user info endpoint, as Authelia does.</summary>
    public bool NameInUserInfoOnly { get; set; }
    public string Algorithm { get; set; } = "RS256";
    public bool Down { get; set; }
    /// <summary>Changes the claims before they are signed.</summary>
    public Action<Dictionary<string, object?>>? Claims { get; set; }
    public int KeyRequests { get; private set; }

    public void NewKey()
    {
        _rsa = RSA.Create(2048);
        _key++;
    }

    /// <summary>The person signs in on the provider's page: the address their browser is sent back to.</summary>
    public string SignIn(string url)
    {
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal(ClientId, query["client_id"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Contains("openid", query["scope"].ToString());
        var code = Guid.NewGuid().ToString("N");
        _codes[code] = (query["nonce"]!, query["code_challenge"]!, query["redirect_uri"]!);
        return QueryHelpers.AddQueryString(new Uri(query["redirect_uri"]!).PathAndQuery, new Dictionary<string, string?> { ["code"] = code, ["state"] = query["state"] });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Down) throw new HttpRequestException("down");
        switch (request.RequestUri!.AbsolutePath)
        {
            case "/app/.well-known/openid-configuration":
                return Json(new
                {
                    issuer = Issuer, authorization_endpoint = "https://id.test/authorize", token_endpoint = "https://id.test/token",
                    userinfo_endpoint = "https://id.test/userinfo", jwks_uri = "https://id.test/keys",
                });
            case "/keys":
                KeyRequests++;
                var key = _rsa.ExportParameters(false);
                return Json(new { keys = new[] { new { kty = "RSA", use = "sig", kid = $"k{_key}", n = Base64Url.EncodeToString(key.Modulus), e = Base64Url.EncodeToString(key.Exponent) } } });
            case "/userinfo":
                Assert.Equal("access", request.Headers.Authorization!.Parameter);
                return Json(new { sub = Subject, preferred_username = Username });
            case "/token":
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                var basic = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)).Split(':');
                Assert.Equal((ClientId, Secret), (Uri.UnescapeDataString(basic[0]), Uri.UnescapeDataString(basic[1])));
                if (!_codes.Remove(form["code"]!, out var asked)) return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
                Assert.Equal(asked.Redirect, form["redirect_uri"]);
                Assert.Equal(asked.Challenge, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))));
                return Json(new { access_token = "access", token_type = "Bearer", id_token = Token(asked.Nonce) });
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private string Token(string nonce)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object?> { ["iss"] = Issuer, ["aud"] = ClientId, ["sub"] = Subject, ["nonce"] = nonce, ["iat"] = now, ["exp"] = now + 300 };
        if (!NameInUserInfoOnly) claims["preferred_username"] = Username;
        Claims?.Invoke(claims);
        var signed = $"{Encode(new { alg = Algorithm, kid = $"k{_key}" })}.{Encode(claims)}";
        var bytes = Encoding.ASCII.GetBytes(signed);
        var signature = Algorithm switch
        {
            "RS256" => _rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            "HS256" => HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), bytes),
            _ => [],
        };
        return $"{signed}.{Base64Url.EncodeToString(signature)}";
    }

    private static string Encode(object json) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(json));

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}
