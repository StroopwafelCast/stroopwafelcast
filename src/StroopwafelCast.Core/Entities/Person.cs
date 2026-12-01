namespace StroopwafelCast.Core.Entities;

/// <summary>Someone in the cast or crew, from TMDB. Shared across libraries; removed when no credits are left.</summary>
public sealed class Person
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public int TmdbId { get; set; }
    public required string Name { get; set; }

    /// <summary>The name for search (<see cref="Naming.SearchText"/>); kept up to date by <c>StroopwafelCastDbContext.SaveChanges</c>.</summary>
    public string SearchName { get; set; } = "";

    /// <summary>The profile photo (an <see cref="Artwork"/> row owned by this person).</summary>
    public Guid? ImageId { get; set; }

    public string? ImageHash { get; set; }

    // Filled in when the person page is opened (M3).
    public string? Biography { get; set; }
    public DateOnly? Birthday { get; set; }
    public DateOnly? Deathday { get; set; }
    public string? Birthplace { get; set; }
    public DateTime? DetailsRefreshedAt { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public enum CreditKind
{
    Actor,
    Director,
    Writer,
    Producer,
    Creator,
}

/// <summary>A person's part in a movie or series: a character for actors, a job for crew.</summary>
public sealed class Credit
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ItemId { get; set; }
    public Guid PersonId { get; set; }
    public Person Person { get; set; } = null!;
    public CreditKind Kind { get; set; }

    /// <summary>The character (actors, several joined with " / ") or the job (crew).</summary>
    public string? Role { get; set; }

    public int Order { get; set; }
}
