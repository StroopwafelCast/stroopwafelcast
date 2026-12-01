using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Recordings;

/// <summary>A new recording of a guide programme: a copy of the programme (its row is replaced on every guide import).</summary>
public static class RecordingRows
{
    public static Recording From(Programme programme, Guid channelId, string channelName, RecordingFormat format, Guid? userId, DateTime now,
        RecordingRule? rule = null) => new()
    {
        RuleId = rule?.Id,
        ChannelId = channelId,
        ChannelName = channelName,
        Title = programme.Title,
        TitleKey = RecordingRules.TitleKey(programme.Title),
        SubTitle = programme.SubTitle,
        Description = programme.Description,
        CategoriesJson = programme.CategoriesJson,
        Season = programme.Season,
        Episode = programme.Episode,
        Year = programme.Year,
        ImageUrl = programme.IconUrl,
        EpisodeKey = RecordingRules.EpisodeKey(programme.Season, programme.Episode, programme.SubTitle),
        ProgrammeStartUtc = programme.StartUtc,
        ProgrammeEndUtc = programme.EndUtc,
        PaddingBeforeMinutes = rule?.PaddingBeforeMinutes,
        PaddingAfterMinutes = rule?.PaddingAfterMinutes,
        Format = format,
        Status = RecordingStatus.Scheduled,
        CreatedByUserId = userId,
        CreatedAt = now,
    };
}
