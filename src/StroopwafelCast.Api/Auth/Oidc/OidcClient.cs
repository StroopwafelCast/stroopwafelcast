using StroopwafelCast.Core.Network;
using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using StroopwafelCast.Core.Configuration;

namespace StroopwafelCast.Api.Auth.Oidc;

/// <summary>Who signed in at the provider.</summary>
/// <param name="Subject">Theirs for good; <paramref name="Username"/> can change, or be missing.</param>
public sealed record OidcPerson(string Issuer, string Subject, string? Username);

/// <summary>What a sign-in keeps until the browser comes back (in its cookie, encrypted).</summary>
public sealed record OidcAttempt(string State, string Nonce, string Verifier, string RedirectUri);

/// <summary>
/// The requests to the sign-in provider (docs/sign-in-provider.md): its addresses from the discovery document, the
/// authorization code flow with PKCE, and its keys. Both documents are kept for an hour.
/// </summary>
public sealed class OidcClient(IHttpClientFactory clients, ISecretProtector secrets, TimeProvider time)
{
    public const string HttpClientName = "oidc";
    public const string Scopes = "openid profile";
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    private sealed record Provider(string Issuer, string Authorization, string Token, string? UserInfo, string KeysUrl, bool PostsSecret, DateTimeOffset ReadAt)
    {
        public JsonElement? Keys { get; set; }
    }

    private volatile Provider? _provider;

    /// <summary>
    /// The provider's own spelling of <paramref name="issuer"/> (a slash at the end is easily forgotten), or an
    /// <see cref="OidcException"/> that says why it can't be used.
    /// </summary>
    public async Task<string> CheckAsync(string issuer, CancellationToken ct) => (_provider = await DiscoverAsync(issuer, ct)).Issuer;

    /// <summary>The address the browser goes to.</summary>
    public async Task<(string Url, OidcAttempt Attempt)> StartAsync(OidcSettings settings, string redirectUri, CancellationToken ct)
    {
        var provider = await ProviderAsync(settings.Issuer, ct);
        var attempt = new OidcAttempt(Random(), Random(), Random(), redirectUri);
        return (QueryHelpers.AddQueryString(provider.Authorization, new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = settings.ClientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = Scopes,
            ["state"] = attempt.State,
            ["nonce"] = attempt.Nonce,
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(attempt.Verifier))),
            ["code_challenge_method"] = "S256",
        }), attempt);
    }

    /// <summary>Exchanges the code the browser came back with for the person.</summary>
    public async Task<OidcPerson> FinishAsync(OidcSettings settings, OidcAttempt attempt, string code, CancellationToken ct)
    {
        var provider = await ProviderAsync(settings.Issuer, ct);
        var secret = settings.ProtectedSecret is { } stored
            ? secrets.Unprotect(stored) ?? throw new OidcException("The client secret can't be read any more. Enter it again.")
            : null;
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = attempt.RedirectUri,
            ["code_verifier"] = attempt.Verifier,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, provider.Token);
        if (secret is not null && !provider.PostsSecret)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(settings.ClientId)}:{Uri.EscapeDataString(secret)}")));
        else
        {
            form["client_id"] = settings.ClientId;
            if (secret is not null) form["client_secret"] = secret;
        }
        request.Content = new FormUrlEncodedContent(form);
        var tokens = await SendAsync(request, "token", ct);

        var token = IdToken.Text(tokens, "id_token") ?? throw new OidcException("The provider gave no ID token.");
        var claims = IdToken.Validate(token, await KeysAsync(provider, token, ct), provider.Issuer, settings.ClientId, secret, attempt.Nonce, time.GetUtcNow());
        var subject = IdToken.Text(claims, "sub")!;
        var username = IdToken.Text(claims, "preferred_username");
        // Authelia keeps the name out of the ID token.
        if (string.IsNullOrWhiteSpace(username) && provider.UserInfo is not null && IdToken.Text(tokens, "access_token") is { } access)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, provider.UserInfo);
            ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            var info = await SendAsync(ask, "user info", ct);
            if (IdToken.Text(info, "sub") == subject) username = IdToken.Text(info, "preferred_username");
        }
        return new OidcPerson(provider.Issuer, subject, string.IsNullOrWhiteSpace(username) ? null : username.Trim());
    }

    private async Task<JsonElement> KeysAsync(Provider provider, string token, CancellationToken ct)
    {
        var (algorithm, keyId) = IdToken.Header(token);
        // A key it didn't have before: the provider changed its keys.
        if (provider.Keys is not { } keys || !IdToken.HasKey(keys, algorithm, keyId))
            provider.Keys = keys = await GetAsync(provider.KeysUrl, "keys", ct);
        return keys;
    }

    private async Task<Provider> ProviderAsync(string issuer, CancellationToken ct)
    {
        if (_provider is { } provider && provider.Issuer == issuer && time.GetUtcNow() - provider.ReadAt < KeptFor) return provider;
        provider = await DiscoverAsync(issuer, ct);
        if (provider.Issuer != issuer) throw new OidcException($"The provider calls itself {provider.Issuer}, not {issuer}.");
        return _provider = provider;
    }

    private async Task<Provider> DiscoverAsync(string issuer, CancellationToken ct)
    {
        var document = await GetAsync($"{issuer.TrimEnd('/')}/.well-known/openid-configuration", "configuration", ct);
        var own = IdToken.Text(document, "issuer");
        if (own is null) throw new OidcException("There is no OpenID Connect provider at that address.");
        if (own.TrimEnd('/') != issuer.TrimEnd('/')) throw new OidcException($"The provider calls itself {own}. Use that address.");
        string Address(string name) => IdToken.Text(document, name) is { } url && IsWeb(url)
            ? url
            : throw new OidcException($"The provider's configuration has no {name}.");
        var methods = document.TryGetProperty("token_endpoint_auth_methods_supported", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(m => m.ToString()).ToList()
            : [];
        return new Provider(own, Address("authorization_endpoint"), Address("token_endpoint"),
            IdToken.Text(document, "userinfo_endpoint") is { } info && IsWeb(info) ? info : null, Address("jwks_uri"),
            PostsSecret: methods.Contains("client_secret_post") && !methods.Contains("client_secret_basic"), time.GetUtcNow());
    }

    public static bool IsWeb(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0;

    private async Task<JsonElement> GetAsync(string url, string what, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        return await SendAsync(request, what, ct);
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage request, string what, CancellationToken ct)
    {
        request.Headers.Accept.ParseAdd("application/json");
        try
        {
            // Often at home, and trusted by its nature: it says who is who.
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request.MayGoHome(), ct);
            // Not followed: the token request carries the secret.
            if (response.Headers.Location is { } location && (int)response.StatusCode is >= 300 and < 400)
                throw new OidcException($"The provider sends requests on to {(location.IsAbsoluteUri ? location.GetLeftPart(UriPartial.Authority) : location)}. Use that address.");
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonElement json = default;
            try
            {
                using var document = JsonDocument.Parse(text);
                json = document.RootElement.Clone();
            }
            catch (JsonException) { }
            if (response.IsSuccessStatusCode && json.ValueKind == JsonValueKind.Object) return json;
            var error = SignInLog.Name(string.Join(": ", new[] { IdToken.Text(json, "error"), IdToken.Text(json, "error_description") }.OfType<string>()));
            throw new OidcException(response.IsSuccessStatusCode
                ? $"The provider's {what} answer can't be read."
                : $"The provider answered the {what} request with {(int)response.StatusCode}{(error.Length > 0 ? $" ({error})" : "")}.");
        }
        catch (HttpRequestException ex)
        {
            throw new OidcException(ex.HttpRequestError == HttpRequestError.SecureConnectionError
                ? "The provider's certificate isn't trusted by this server."
                : "The provider can't be reached from this server.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OidcException("The provider doesn't answer.", ex);
        }
    }

    private static string Random() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
}
