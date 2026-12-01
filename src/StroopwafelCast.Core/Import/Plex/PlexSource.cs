using System.Globalization;

namespace StroopwafelCast.Core.Import.Plex;

/// <summary>
/// A Plex server as an import source (M11 phase 2). Plex keeps watch state per account, so each person is read with
/// their own token: the owner's from the sign-in, a friend's from plex.tv's <c>shared_servers</c>, a Plex Home
/// member's by switching to them (with their PIN when they have one) and asking plex.tv for their token for this
/// server. Signed in as someone who doesn't own the server, only they are there. With a pasted token (no plex.tv),
/// only the token's owner.
/// </summary>
public sealed class PlexSource : IImportSource
{
    private readonly PlexServerClient _server;
    private readonly PlexTv? _tv;
    private readonly string? _accountToken;
    private readonly string? _machineId;
    private readonly IReadOnlyList<Person> _people;
    private readonly bool _ratingFavorites;

    private sealed record Person(ImportSourceUser User, string? Token, long? HomeUserId, string? Picture = null);

    private readonly HttpClient _http;

    private PlexSource(HttpClient http, PlexServerClient server, PlexTv? tv, string? accountToken, string? machineId, IReadOnlyList<Person> people,
        bool ratingFavorites)
    {
        _http = http;
        _server = server;
        _tv = tv;
        _accountToken = accountToken;
        _machineId = machineId;
        _people = people;
        _ratingFavorites = ratingFavorites;
    }

    public static Uri? ParseAddress(string? input) => ImportAddress.Parse(input, 32400);

    public const string AddressHint = "Enter the server's address, like http://your-server:32400.";

    /// <summary>A server the signed-in account reaches, found through plex.tv (or at <paramref name="address"/>).</summary>
    public static async Task<PlexSource> OpenAsync(HttpClient http, PlexTv tv, string accountToken, string serverId, string? address,
        bool ratingFavorites, CancellationToken ct)
    {
        var account = await tv.AccountAsync(accountToken, ct);
        var resource = (await tv.ServersAsync(accountToken, ct)).FirstOrDefault(r => r.ClientIdentifier == serverId)
                       ?? throw new ImportException("Your Plex account doesn't reach that server any more.");
        var name = resource.Name ?? "the Plex server";
        IReadOnlyList<Uri> candidates = string.IsNullOrWhiteSpace(address)
            ? PlexServerClient.Candidates(resource)
            : [ParseAddress(address) ?? throw new ImportException(AddressHint)];
        var server = await PlexServerClient.ConnectAsync(http, candidates, serverId, resource.AccessToken ?? accountToken, name, ct);

        var people = new List<Person>
        {
            new(new ImportSourceUser(Id(account.Id), account.Name, resource.Owned, null, resource.Owned ? ImportUserKind.Owner : null),
                resource.AccessToken ?? accountToken, null, account.Thumb),
        };
        if (resource.Owned)
        {
            var shared = (await tv.SharedUsersAsync(accountToken, serverId, ct)).GroupBy(s => s.UserId).ToDictionary(g => g.Key, g => g.First());
            var pictures = shared.Count > 0 ? await tv.FriendPicturesAsync(accountToken, ct) : [];
            foreach (var home in await tv.HomeUsersAsync(accountToken, ct))
            {
                if (home.Admin || home.Id == account.Id) continue;
                var homeName = !string.IsNullOrWhiteSpace(home.Title) ? home.Title! : home.Username ?? $"Plex user {home.Id}";
                var token = shared.Remove(home.Id, out var entry) ? entry.AccessToken : null;
                people.Add(new Person(
                    new ImportSourceUser(Id(home.Id), homeName, false, null, ImportUserKind.Home, NeedsPin: token is null && home.Protected),
                    token, token is null ? home.Id : null, home.Thumb));
            }
            foreach (var friend in shared.Values)
            {
                var friendName = friend.Username is { Length: > 0 } u ? u : $"Plex user {friend.UserId}";
                people.Add(new Person(
                    new ImportSourceUser(Id(friend.UserId), friendName, false, null, ImportUserKind.Friend,
                        Unavailable: friend.AccessToken is null ? $"Plex doesn't give out {friendName}'s access to this server." : null),
                    friend.AccessToken, null, pictures.GetValueOrDefault(friend.UserId)));
            }
        }
        return new PlexSource(http, server, tv, accountToken, serverId, people, ratingFavorites);
    }

    /// <summary>A pasted token at a typed address: no plex.tv, so only the token's own account.</summary>
    public static async Task<PlexSource> OpenWithTokenAsync(HttpClient http, string address, string token, bool ratingFavorites, CancellationToken ct)
    {
        var url = ParseAddress(address) ?? throw new ImportException(AddressHint);
        if (string.IsNullOrWhiteSpace(token))
            throw new ImportException("Enter the Plex token.");
        var server = await PlexServerClient.ConnectAsync(http, [url], null, token.Trim(), url.Host, ct);
        var root = await server.RootAsync(ct);
        var person = new ImportSourceUser("token", root.MyPlexUsername is { Length: > 0 } owner ? owner : "The token's account", false, null);
        return new PlexSource(http, server, null, null, root.MachineIdentifier, [new Person(person, token.Trim(), null)], ratingFavorites);
    }

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    public async Task<ImportServer> ServerAsync(CancellationToken ct)
    {
        var root = await _server.RootAsync(ct);
        var sections = await _server.SectionsAsync(ct);
        return new ImportServer(
            "Plex",
            root.FriendlyName ?? _server.Name,
            PlexJson.ShortVersion(root.Version),
            _server.Base.Host,
            [.. _people.Select(p => p.User)],
            [.. sections.Where(s => s.Type is "movie" or "show")
                .Select(s => new ImportLibrary(s.Title ?? "", s.Type, [.. (s.Location ?? []).Select(l => l.Path).OfType<string>()]))]);
    }

    public async Task<SourceUserData> UserDataAsync(ImportSourceUser user, string? pin, CancellationToken ct)
    {
        var person = _people.FirstOrDefault(p => p.User.Id == user.Id) ?? throw new ImportException($"Plex has no user {user.Name} any more.");
        var client = _server.As(await TokenAsync(person, pin, ct));

        var items = new Dictionary<string, ImportItem>();
        var series = new Dictionary<string, ImportSeries>();
        try
        {
            foreach (var section in await client.SectionsAsync(ct))
            {
                if (section.Key is not { Length: > 0 } key) continue;
                var types = section.Type switch
                {
                    "movie" => new[] { 1 },
                    "show" => [2, 4],
                    _ => [],
                };
                foreach (var type in types)
                {
                    await foreach (var m in client.ItemsAsync(key, type, ct))
                    {
                        if (type == 2 && m.RatingKey is { Length: > 0 } showKey)
                            series.TryAdd(showKey, PlexItems.ToSeries(m));
                        if (PlexItems.ToItem(m, _ratingFavorites) is { } item && PlexItems.HasWatchData(item))
                            items.TryAdd(item.SourceId, item);
                    }
                }
            }
        }
        catch (PlexUnauthorizedException)
        {
            throw new ImportException($"{_server.Name} didn't accept {person.User.Name}'s access: sign in with Plex again.");
        }
        return new SourceUserData([.. items.Values], series);
    }

    /// <summary>
    /// Their plex.tv avatar, fetched without any token. It only ever fills in a picture nobody here chose (an account
    /// that never chose one there may still have Plex's default).
    /// </summary>
    public Task<byte[]?> PictureAsync(ImportSourceUser user, CancellationToken ct) =>
        _people.FirstOrDefault(p => p.User.Id == user.Id)?.Picture is { } thumb && Uri.TryCreate(thumb, UriKind.Absolute, out var url)
            ? ImportPictures.DownloadAsync(_http, url, null, ct)
            : Task.FromResult<byte[]?>(null);

    private async Task<string> TokenAsync(Person person, string? pin, CancellationToken ct)
    {
        if (person.Token is { } token) return token;
        if (person.HomeUserId is not { } homeId || _tv is null || _accountToken is null || _machineId is null)
            throw new ImportException(person.User.Unavailable ?? $"Plex doesn't give out {person.User.Name}'s access.");
        if (person.User.NeedsPin && pin is null)
            throw new ImportException($"{person.User.Name} has a PIN: enter it next to their name.");

        // A switched token only works on plex.tv; plex.tv gives the server's token for them in exchange.
        var switched = await _tv.SwitchAsync(_accountToken, homeId, pin, person.User.Name, ct);
        var resource = (await _tv.ServersAsync(switched, ct)).FirstOrDefault(r => r.ClientIdentifier == _machineId);
        return resource?.AccessToken ?? throw new ImportException($"{person.User.Name} has no access to {_server.Name}.");
    }
}
