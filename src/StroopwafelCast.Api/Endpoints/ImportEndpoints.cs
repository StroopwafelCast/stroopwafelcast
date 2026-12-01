using System.Security.Claims;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Import;
using StroopwafelCast.Core.Import.Jellyfin;
using StroopwafelCast.Core.Import.Plex;
using Microsoft.AspNetCore.Http.HttpResults;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>A Jellyfin or Emby server by its address and an API key (Advanced; signing in is the usual way).</summary>
public sealed record JellyfinConnectRequest(string Url, string ApiKey);

public sealed record JellyfinSignInRequest(string Url, string Username, string? Password);

/// <summary>
/// A sign-in at Jellyfin or Emby: its <paramref name="Session"/> (the token stays on this server), who signed in and
/// whether they're an administrator there (else only they can be imported), and what connecting found.
/// </summary>
public sealed record JellyfinSignInResponse(bool Ok, string? Error, string? Session, string? Account, bool IsAdmin, ImportConnectResponse? Server);

public sealed record ImportConnectResponse(
    bool Ok,
    string? Error,
    string? Product,
    string? ServerName,
    string? Version,
    IReadOnlyList<ImportSourceUser> Users,
    IReadOnlyList<ImportLibrary> Libraries);

/// <summary>A Jellyfin or Emby server: a sign-in's <paramref name="Session"/>, or <paramref name="Url"/> with an <paramref name="ApiKey"/>.</summary>
public sealed record JellyfinPreviewRequest(string? Session, string? Url, string? ApiKey, IReadOnlyList<ImportUserMapping> Users);

public sealed record PlexSignInRequest(string? ForwardUrl);

/// <summary>
/// A Plex server: a sign-in's <paramref name="Session"/> and the chosen <paramref name="Server"/> (its address found
/// through plex.tv, or <paramref name="Address"/>), or a pasted <paramref name="Token"/> at <paramref name="Address"/>.
/// </summary>
public sealed record PlexConnectRequest(string? Session, string? Server, string? Address, string? Token);

/// <param name="RatingFavorites">Count a rating of 4 stars or more as a favourite (Plex has no favourites).</param>
public sealed record PlexPreviewRequest(
    string? Session,
    string? Server,
    string? Address,
    string? Token,
    IReadOnlyList<ImportUserMapping> Users,
    bool RatingFavorites);

/// <summary>
/// Administration → Import (M11): watch history from Jellyfin, Emby or Plex. Sign in (or connect with a key or token),
/// preview (fetch and match in the background, nothing written), import, and the report until the next one. Sign-in
/// tokens stay on the server (<see cref="JellyfinSignIns"/>, <see cref="PlexSignIns"/>) and the browser only holds
/// their session; a Jellyfin key or pasted Plex token is sent with connect and preview only, and never kept.
/// </summary>
public static class ImportEndpoints
{
    public static void MapImportEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/import").WithTags("Import").RequireAuthorization(Policies.Admin);
        group.MapGet("/", (WatchImporter importer) => importer.Status());
        group.MapPost("/run", Run);
        group.MapDelete("/", ClearAsync);

        var jellyfin = group.MapGroup("/jellyfin");
        jellyfin.MapPost("/signin", JellyfinSignInAsync);
        jellyfin.MapGet("/signin/{session}", JellyfinSignInStatusAsync);
        jellyfin.MapDelete("/signin/{session}", JellyfinSignOutAsync);
        jellyfin.MapPost("/connect", ConnectAsync);
        jellyfin.MapPost("/preview", Preview);

        var plex = group.MapGroup("/plex");
        plex.MapPost("/signin", SignInAsync);
        plex.MapGet("/signin/{session}", SignInStatusAsync);
        plex.MapDelete("/signin/{session}", SignOutAsync);
        plex.MapPost("/connect", PlexConnectAsync);
        plex.MapPost("/preview", PlexPreview);
    }

    // ---- Jellyfin and Emby ------------------------------------------------------------------------------------------

    private static Func<CancellationToken, Task<IImportSource>> Jellyfin(IHttpClientFactory http, string url, string apiKey) =>
        async ct => await JellyfinClient.OpenAsync(http.CreateClient(JellyfinClient.HttpClientName), url, apiKey, ct);

    private static Func<CancellationToken, Task<IImportSource>> Jellyfin(JellyfinSignIns signIns, JellyfinLogin login) =>
        _ => Task.FromResult<IImportSource>(signIns.Open(login));

    /// <summary>Signs in and connects: the server's people and libraries. A sign-in that can't connect ends at once.</summary>
    private static async Task<JellyfinSignInResponse> JellyfinSignInAsync(JellyfinSignInRequest request, JellyfinSignIns signIns,
        WatchImporter importer, ClaimsPrincipal user, CancellationToken ct)
    {
        string session;
        JellyfinLogin login;
        try
        {
            (session, login) = await signIns.StartAsync(user.GetUserId(), request.Url, request.Username, request.Password, ct);
        }
        catch (ImportException ex)
        {
            return new JellyfinSignInResponse(false, ex.Message, null, null, false, null);
        }

        var server = await ConnectWithAsync(importer, Jellyfin(signIns, login), ct);
        if (server.Ok)
            return new JellyfinSignInResponse(true, null, session, login.Account.Name, login.Account.IsAdmin, server);
        await signIns.EndAsync(session);
        return new JellyfinSignInResponse(false, server.Error, null, null, false, null);
    }

    /// <summary>A sign-in as it stands, connected again (the dialog opened once more). 404: it ended.</summary>
    private static async Task<Results<Ok<JellyfinSignInResponse>, NotFound>> JellyfinSignInStatusAsync(string session, JellyfinSignIns signIns,
        WatchImporter importer, ClaimsPrincipal user, CancellationToken ct)
    {
        if (signIns.Login(session, user.GetUserId()) is not { } login)
            return TypedResults.NotFound();
        var server = await ConnectWithAsync(importer, Jellyfin(signIns, login), ct);
        return TypedResults.Ok(new JellyfinSignInResponse(server.Ok, server.Error, session, login.Account.Name, login.Account.IsAdmin, server));
    }

    private static async Task<Results<NoContent, NotFound>> JellyfinSignOutAsync(string session, JellyfinSignIns signIns, ClaimsPrincipal user) =>
        await signIns.EndAsync(session, user.GetUserId()) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static async Task<ImportConnectResponse> ConnectAsync(JellyfinConnectRequest request, WatchImporter importer, IHttpClientFactory http,
        CancellationToken ct) =>
        await ConnectWithAsync(importer, Jellyfin(http, request.Url, request.ApiKey), ct);

    private static Results<Accepted<ImportStatus>, ValidationProblem, ProblemHttpResult> Preview(JellyfinPreviewRequest request, WatchImporter importer,
        JellyfinSignIns signIns, IHttpClientFactory http, ClaimsPrincipal user)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Session is { Length: > 0 } session)
        {
            // Signed in: the sign-in ends once the import is done.
            var login = signIns.Login(session, user.GetUserId());
            if (login is null)
                errors["session"] = ["The sign-in ended: sign in again."];
            return Start(importer, Jellyfin(signIns, login!), request.Users, errors, () => signIns.EndAsync(session));
        }

        if (JellyfinClient.ParseServer(request.Url) is null)
            errors["url"] = [JellyfinClient.AddressHint];
        if (string.IsNullOrWhiteSpace(request.ApiKey))
            errors["apiKey"] = ["Enter the server's API key."];
        return Start(importer, Jellyfin(http, request.Url ?? "", request.ApiKey ?? ""), request.Users, errors, null);
    }

    // ---- Plex -------------------------------------------------------------------------------------------------------

    private static async Task<Results<Ok<PlexSignInStart>, ProblemHttpResult>> SignInAsync(PlexSignInRequest request, PlexSignIns signIns,
        ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return TypedResults.Ok(await signIns.StartAsync(user.GetUserId(), request.ForwardUrl, ct));
        }
        catch (ImportException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message);
        }
    }

    private static async Task<Results<Ok<PlexSignInStatus>, NotFound>> SignInStatusAsync(string session, PlexSignIns signIns, ClaimsPrincipal user,
        CancellationToken ct) =>
        await signIns.StatusAsync(session, user.GetUserId(), ct) is { } status ? TypedResults.Ok(status) : TypedResults.NotFound();

    private static async Task<Results<NoContent, NotFound>> SignOutAsync(string session, PlexSignIns signIns, ClaimsPrincipal user) =>
        await signIns.EndAsync(session, user.GetUserId()) ? TypedResults.NoContent() : TypedResults.NotFound();

    /// <summary>How to open the Plex server a request names, or what's missing.</summary>
    private static (Func<CancellationToken, Task<IImportSource>> Open, Func<Task>? OnDone) Plex(string? session, string? server, string? address,
        string? token, bool ratingFavorites, ClaimsPrincipal user, PlexSignIns signIns, PlexTv tv, IHttpClientFactory http,
        Dictionary<string, string[]> errors)
    {
        var client = http.CreateClient(JellyfinClient.HttpClientName);
        if (!string.IsNullOrWhiteSpace(token))
        {
            if (PlexSource.ParseAddress(address) is null)
                errors["address"] = [PlexSource.AddressHint];
            return (async ct => await PlexSource.OpenWithTokenAsync(client, address!, token, ratingFavorites, ct), null);
        }

        var accountToken = signIns.Token(session ?? "", user.GetUserId());
        if (accountToken is null)
            errors["session"] = ["Sign in with Plex first."];
        if (string.IsNullOrWhiteSpace(server))
            errors["server"] = ["Choose a Plex server."];
        if (!string.IsNullOrWhiteSpace(address) && PlexSource.ParseAddress(address) is null)
            errors["address"] = [PlexSource.AddressHint];
        return (async ct => await PlexSource.OpenAsync(client, tv, accountToken!, server!, address, ratingFavorites, ct),
            () => signIns.EndAsync(session!));
    }

    private static async Task<ImportConnectResponse> PlexConnectAsync(PlexConnectRequest request, WatchImporter importer, PlexSignIns signIns,
        PlexTv tv, IHttpClientFactory http, ClaimsPrincipal user, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var (open, _) = Plex(request.Session, request.Server, request.Address, request.Token, false, user, signIns, tv, http, errors);
        return errors.Count > 0
            ? new ImportConnectResponse(false, string.Join(" ", errors.Values.SelectMany(e => e)), null, null, null, [], [])
            : await ConnectWithAsync(importer, open, ct);
    }

    private static Results<Accepted<ImportStatus>, ValidationProblem, ProblemHttpResult> PlexPreview(PlexPreviewRequest request,
        WatchImporter importer, PlexSignIns signIns, PlexTv tv, IHttpClientFactory http, ClaimsPrincipal user)
    {
        var errors = new Dictionary<string, string[]>();
        var (open, onDone) = Plex(request.Session, request.Server, request.Address, request.Token, request.RatingFavorites, user, signIns, tv,
            http, errors);
        return Start(importer, open, request.Users, errors, onDone);
    }

    // ---- Shared -----------------------------------------------------------------------------------------------------

    private static async Task<ImportConnectResponse> ConnectWithAsync(WatchImporter importer, Func<CancellationToken, Task<IImportSource>> open,
        CancellationToken ct)
    {
        try
        {
            var server = await importer.ConnectAsync(open, ct);
            return new ImportConnectResponse(true, null, server.Product, server.Name, server.Version, server.Users, server.Libraries);
        }
        catch (ImportException ex)
        {
            return new ImportConnectResponse(false, ex.Message, null, null, null, [], []);
        }
    }

    private static Results<Accepted<ImportStatus>, ValidationProblem, ProblemHttpResult> Start(WatchImporter importer,
        Func<CancellationToken, Task<IImportSource>> open, IReadOnlyList<ImportUserMapping>? requested, Dictionary<string, string[]> errors,
        Func<Task>? onDone)
    {
        var users = requested ?? [];
        if (users.Count == 0)
            errors["users"] = ["Choose whose watch history to import."];
        else if (users.Select(u => u.SourceUserId).Distinct().Count() != users.Count)
            errors["users"] = ["Each person can only be imported once."];
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        if (!importer.StartPreview(open, users, onDone))
            return Busy();
        return TypedResults.Accepted("/api/import", importer.Status());
    }

    private static Results<Accepted<ImportStatus>, ProblemHttpResult> Run(WatchImporter importer) =>
        importer.StartImport()
            ? TypedResults.Accepted("/api/import", importer.Status())
            : TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "There's no preview to import: connect and preview first.");

    private static async Task<Results<NoContent, ProblemHttpResult>> ClearAsync(WatchImporter importer) =>
        await importer.ClearAsync() ? TypedResults.NoContent() : Busy();

    private static ProblemHttpResult Busy() =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "An import is running: wait until it's done.");
}
