using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Tests.Auth;

public sealed class AppTokensTests : IAsyncLifetime
{
    private readonly string _dbFile = Path.Combine(Path.GetTempPath(), $"stroopwafelcast-apptokens-{Guid.NewGuid():N}.db");
    private readonly TestClock _clock = new(new DateTime(2026, 3, 2, 20, 0, 0, DateTimeKind.Utc));
    private Factory _factory = null!;
    private UserSessions _sessions = null!;
    private AppTokens _tokens = null!;
    private User _user = null!;

    public async ValueTask InitializeAsync()
    {
        _factory = new Factory(new DbContextOptionsBuilder<StroopwafelCastDbContext>().UseSqlite($"Data Source={_dbFile}").Options);
        await using var db = _factory.CreateDbContext();
        await db.Database.MigrateAsync();
        _user = new User { Username = "wafelaar", NormalizedUsername = User.Normalize("wafelaar") };
        db.Users.Add(_user);
        await db.SaveChangesAsync();
        _sessions = new UserSessions(_factory);
        _tokens = new AppTokens(_factory, _sessions, _clock);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _dbFile, _dbFile + "-wal", _dbFile + "-shm" })
            File.Delete(file);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_token_signs_its_user_in_and_only_its_hash_is_kept()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone 3\n", default);

        Assert.StartsWith(AppTokens.Prefix, token);
        var principal = await _tokens.AuthenticateAsync(token, default);
        Assert.NotNull(principal);
        Assert.Equal(_user.Id, principal.GetUserId());
        Assert.Equal("wafelaar", principal.Identity?.Name);
        Assert.Equal(AppTokens.Scheme, principal.Identity?.AuthenticationType);
        Assert.False(principal.IsInRole(Roles.Admin));

        await using var db = _factory.CreateDbContext();
        var row = await db.AppSessions.SingleAsync();
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), row.TokenHash);
        Assert.Equal("Testphone 3", row.DeviceName);
        Assert.DoesNotContain(token, row.DeviceName + row.Stamp);
    }

    [Theory]
    [InlineData("swc_not-a-token-anyone-was-given")]
    [InlineData("not-even-the-prefix")]
    [InlineData("")]
    public async Task An_unknown_token_signs_nobody_in(string token)
    {
        await _tokens.IssueAsync(_user, "Testphone", default);
        Assert.Null(await _tokens.AuthenticateAsync(token, default));
    }

    [Fact]
    public async Task An_altered_token_signs_nobody_in()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone", default);
        var altered = token[..^1] + (token[^1] == 'A' ? 'B' : 'A');
        Assert.Null(await _tokens.AuthenticateAsync(altered, default));
    }

    [Fact]
    public async Task Use_keeps_a_token_going_and_thirty_days_unused_end_it()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone", default);

        _clock.Advance(TimeSpan.FromDays(29));
        Assert.NotNull(await _tokens.AuthenticateAsync(token, default));
        _clock.Advance(TimeSpan.FromDays(29)); // 58 days old, 29 unused
        Assert.NotNull(await _tokens.AuthenticateAsync(token, default));

        // The last use was written, so a restart (a new cache) agrees.
        var restarted = new AppTokens(_factory, new UserSessions(_factory), _clock);
        _clock.Advance(TimeSpan.FromDays(30));
        Assert.Null(await restarted.AuthenticateAsync(token, default));
        await using var db = _factory.CreateDbContext();
        Assert.Empty(db.AppSessions);
    }

    [Fact]
    public async Task The_app_is_in_use_until_its_last_token_goes_thirty_days_unused()
    {
        Assert.False(await _tokens.AnyInUseAsync(default));
        await _tokens.IssueAsync(_user, "Testphone", default);
        Assert.True(await _tokens.AnyInUseAsync(default));

        _clock.Advance(TimeSpan.FromDays(29));
        Assert.True(await _tokens.AnyInUseAsync(default));
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.False(await _tokens.AnyInUseAsync(default));
    }

    [Fact]
    public async Task A_new_password_ends_the_token()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone", default);
        Assert.NotNull(await _tokens.AuthenticateAsync(token, default));

        await NewStampAsync();

        Assert.Null(await _tokens.AuthenticateAsync(token, default));
    }

    [Fact]
    public async Task A_password_changed_in_the_app_keeps_its_token_and_ends_the_others()
    {
        var mine = await _tokens.IssueAsync(_user, "Testphone", default);
        var other = await _tokens.IssueAsync(_user, "Testtablet", default);

        var stamp = await NewStampAsync();
        await _tokens.RestampAsync(mine, stamp, default);

        Assert.NotNull(await _tokens.AuthenticateAsync(mine, default));
        Assert.Null(await _tokens.AuthenticateAsync(other, default));
    }

    [Fact]
    public async Task Signing_out_ends_the_token()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone", default);
        Assert.NotNull(await _tokens.AuthenticateAsync(token, default));

        await _tokens.RevokeAsync(token, default);

        Assert.Null(await _tokens.AuthenticateAsync(token, default));
        await using var db = _factory.CreateDbContext();
        Assert.Empty(db.AppSessions);
    }

    [Fact]
    public async Task A_removed_user_is_signed_out()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone", default);
        Assert.NotNull(await _tokens.AuthenticateAsync(token, default));

        await using (var db = _factory.CreateDbContext())
            await db.Users.Where(u => u.Id == _user.Id).ExecuteDeleteAsync();
        _sessions.Forget(_user.Id);

        Assert.Null(await _tokens.AuthenticateAsync(token, default));
    }

    [Fact]
    public async Task A_role_or_name_change_shows_at_once()
    {
        var token = await _tokens.IssueAsync(_user, "Testphone", default);
        Assert.NotNull(await _tokens.AuthenticateAsync(token, default));

        await using (var db = _factory.CreateDbContext())
            await db.Users.Where(u => u.Id == _user.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsAdmin, true).SetProperty(u => u.Username, "stroopmeester"));
        _sessions.Forget(_user.Id);

        var principal = await _tokens.AuthenticateAsync(token, default);
        Assert.NotNull(principal);
        Assert.True(principal.IsInRole(Roles.Admin));
        Assert.Equal("stroopmeester", principal.FindFirstValue(ClaimTypes.Name));
    }

    [Theory]
    [InlineData("  Testphone 3  ", "Testphone 3")]
    [InlineData("Test\r\nphone", "Test  phone")]
    [InlineData(null, "")]
    public void Device_names_are_cleaned(string? typed, string expected) => Assert.Equal(expected, AppTokens.CleanDeviceName(typed));

    [Fact]
    public void Long_device_names_are_cut() => Assert.Equal(64, AppTokens.CleanDeviceName(new string('x', 100)).Length);

    /// <summary>What a password change does to the user (UserEndpoints.StorePasswordAsync).</summary>
    private async Task<string> NewStampAsync()
    {
        var stamp = User.NewStamp();
        await using var db = _factory.CreateDbContext();
        await db.Users.Where(u => u.Id == _user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, stamp));
        _sessions.Forget(_user.Id);
        return stamp;
    }

    private sealed class Factory(DbContextOptions<StroopwafelCastDbContext> options) : IDbContextFactory<StroopwafelCastDbContext>
    {
        public StroopwafelCastDbContext CreateDbContext() => new(options);
    }
}
