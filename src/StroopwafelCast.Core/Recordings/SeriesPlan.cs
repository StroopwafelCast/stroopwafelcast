using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Core.Recordings;

/// <summary>An airing of the guide a series rule could record (several channels can show one guide channel).</summary>
public sealed record SeriesAiring(long ProgrammeId, Guid ChannelId, DateTime Start, DateTime End, AiringKey Key);

/// <summary>A recording (any status, deleted ones too) as series planning sees it.</summary>
public sealed record KnownRecording(Guid? RuleId, AiringKey Key, RecordingStatus Status, bool Complete);

/// <summary>Which airings a series rule records (pure).</summary>
public static class SeriesPlan
{
    /// <summary>
    /// The airings a rule records, in order:
    /// <list type="bullet">
    /// <item>never one that's scheduled or recording already (on any channel: a simulcast is one airing), nor one this
    /// rule had before (skipped, <see cref="RecordingStatus.Cancelled"/>, or failed: it started already); of airings of
    /// the title at the same moment, the first (the caller lists the rule's own channel first);</item>
    /// <item>with <paramref name="skipRepeats"/>, each episode once (<see cref="RecordingEditions.IsRepeat"/>): not one
    /// recorded completely before (deleted since too), scheduled, recording, or skipped by this rule. Of an episode's
    /// airings: the one asked for (<paramref name="preferred"/>), else the first still to start that fits
    /// (<paramref name="conflicts"/>: whether it fits with what's planned so far), else the first still to start, else
    /// the first. Failed and partial recordings don't count, so a later airing records it again.</item>
    /// </list>
    /// <paramref name="airings"/> may include ones that ended (the guide's last hours): they only tell editions apart.
    /// </summary>
    public static List<SeriesAiring> Choose(
        Guid ruleId,
        bool skipRepeats,
        IReadOnlyList<SeriesAiring> airings,
        IReadOnlyList<KnownRecording> known,
        DateTime now,
        Func<SeriesAiring, IReadOnlyList<SeriesAiring>, bool> conflicts,
        long? preferred = null)
    {
        var blocking = known.Where(k => k.Status is RecordingStatus.Scheduled or RecordingStatus.Recording || k.RuleId == ruleId)
            .Select(k => (k.Key.TitleKey, k.Key.StartUtc))
            .ToHashSet();
        var moments = new HashSet<(string, DateTime)>();
        var candidates = new List<SeriesAiring>();
        var editions = new RecordingEditions(airings.Select(a => (a.Key, a.End)));
        foreach (var airing in airings.Where(a => a.End > now).OrderBy(a => a.Start)) // stable: the caller's channel order within a moment
        {
            var moment = (airing.Key.TitleKey, airing.Start);
            if (!moments.Add(moment) || blocking.Contains(moment)) continue;
            candidates.Add(airing);
        }
        if (!skipRepeats) return candidates;

        var handled = known.Where(k => (k.Status == RecordingStatus.Done && k.Complete)
                                       || k.Status is RecordingStatus.Scheduled or RecordingStatus.Recording
                                       || (k.Status == RecordingStatus.Cancelled && k.RuleId == ruleId))
            .Select(k => k.Key)
            .ToList();
        var chosen = new List<SeriesAiring>();
        var decided = new HashSet<SeriesAiring>();
        foreach (var airing in candidates)
        {
            if (decided.Contains(airing)) continue;
            if (handled.Any(h => editions.IsRepeat(airing.Key, h)))
            {
                decided.Add(airing);
                continue;
            }
            // This episode's airings from here on: pick one, the rest are its repeats.
            var episode = candidates.Where(b => !decided.Contains(b) && (b == airing || editions.IsRepeat(b.Key, airing.Key))).ToList();
            var pick = episode.FirstOrDefault(b => b.ProgrammeId == preferred)
                       ?? episode.FirstOrDefault(b => b.Start >= now && !conflicts(b, chosen))
                       ?? episode.FirstOrDefault(b => b.Start >= now)
                       ?? episode[0];
            chosen.Add(pick);
            handled.Add(pick.Key);
            decided.UnionWith(episode);
        }
        return chosen;
    }
}
