namespace StroopwafelCast.Core.Entities;

/// <summary>A TV channel a user starred: it's in their Favourites group and comes first in Home's On now.</summary>
public sealed class UserChannelFavorite
{
    public Guid UserId { get; set; }
    public Guid ChannelId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A radio station a user starred: it's at the top of their Radio page.</summary>
public sealed class UserStationFavorite
{
    public Guid UserId { get; set; }
    public Guid StationId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
