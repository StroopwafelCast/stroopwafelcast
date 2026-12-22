using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StroopwafelCast.Api.Infrastructure;
using StroopwafelCast.Core.Configuration;
using StroopwafelCast.Core.Data;

namespace StroopwafelCast.Tests.Infrastructure;

/// <summary>Starting with a database that a newer version changed.</summary>
public sealed class DatabaseInitializerTests : IAsyncLifetime
{
    private const string Unknown = "99990101000000_MadeUpLater";
    private readonly StroopwafelCastPaths _paths = new(Directory.CreateTempSubdirectory("database-initializer-").FullName);
    private ServiceProvider _services = null!;

    public async ValueTask InitializeAsync()
    {
        _paths.EnsureCreated();
        _services = new ServiceCollection().AddLogging().AddSingleton(_paths)
            .AddDbContextFactory<StroopwafelCastDbContext>(o => o.UseSqlite($"Data Source={_paths.DatabaseFile};Pooling=False"))
            .BuildServiceProvider();
        await DatabaseInitializer.InitializeAsync(_services);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Directory.Delete(_paths.DataDir, recursive: true);
    }

    [Fact]
    public async Task Starts_again_with_its_own_database() => await DatabaseInitializer.InitializeAsync(_services);

    [Fact]
    public async Task Refuses_a_newer_database_and_names_the_newest_backup_it_can_use()
    {
        await ChangeByNewerVersionAsync();
        var known = await LastKnownAsync();
        Backup(known, "20260101-120000");
        var usable = Backup(known, "20260301-120000");
        Backup(Unknown, "20260401-120000"); // made by a version newer still

        var problem = await Assert.ThrowsAsync<NewerDatabaseException>(() => DatabaseInitializer.InitializeAsync(_services));

        Assert.Equal(usable, problem.Backup);
        Assert.Contains(usable, problem.Message);
        Assert.Equal(3, Directory.GetFiles(_paths.BackupsDir).Length); // none made, none deleted
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refuses_a_newer_database_without_a_backup_it_can_use(bool newerBackup)
    {
        await ChangeByNewerVersionAsync();
        if (newerBackup) Backup(Unknown, "20260401-120000");

        var problem = await Assert.ThrowsAsync<NewerDatabaseException>(() => DatabaseInitializer.InitializeAsync(_services));

        Assert.Null(problem.Backup);
        Assert.Contains("no backup", problem.Message);
    }

    private async Task ChangeByNewerVersionAsync()
    {
        await using var connection = new SqliteConnection($"Data Source={_paths.DatabaseFile};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('{Unknown}', '99.0.0')";
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string> LastKnownAsync()
    {
        await using var db = await _services.GetRequiredService<IDbContextFactory<StroopwafelCastDbContext>>().CreateDbContextAsync();
        return db.Database.GetMigrations().Last();
    }

    private string Backup(string migration, string made)
    {
        Directory.CreateDirectory(_paths.BackupsDir);
        var file = Path.Combine(_paths.BackupsDir, $"stroopwafelcast-{migration}-{made}.db");
        File.WriteAllText(file, "");
        return file;
    }
}
