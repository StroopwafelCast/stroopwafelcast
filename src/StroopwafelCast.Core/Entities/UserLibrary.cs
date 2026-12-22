namespace StroopwafelCast.Core.Entities;

/// <summary>A library a person has, when they don't have all of them (<see cref="User.AllLibraries"/>).</summary>
public sealed class UserLibrary
{
    public Guid UserId { get; set; }
    public Guid LibraryId { get; set; }
}
