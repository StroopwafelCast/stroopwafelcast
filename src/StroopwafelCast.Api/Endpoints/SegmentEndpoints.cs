using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Segments;
using Microsoft.AspNetCore.Http.HttpResults;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>Episodes' intros and end credits, for the film player's Skip intro and Up next.</summary>
public static class SegmentEndpoints
{
    public static void MapSegmentEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGroup("/files/{id:guid}/segments").WithTags("Playback").RequireAuthorization().RequireFileAccess().MapGet("", InfoAsync);

    /// <summary>
    /// A file's intro and credits so far (chapters named so, else what the background pass found). Not complete while
    /// the pass hasn't done its season: asking moves the season to the front, and the player asks again until it is.
    /// </summary>
    private static async Task<Results<Ok<MediaSegmentsInfo>, NotFound>> InfoAsync(Guid id, SegmentService segments, CancellationToken ct)
    {
        if (await segments.StateAsync(id, ct) is not { } state) return TypedResults.NotFound();
        static SegmentSpan? Span(SegmentRange? r) => r is null ? null : new SegmentSpan(r.Start, r.End);
        return TypedResults.Ok(new MediaSegmentsInfo(Span(state.Segments.Intro), Span(state.Segments.Credits), state.Complete));
    }
}
