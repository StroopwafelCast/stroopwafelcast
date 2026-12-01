using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StroopwafelCast.Core.Data;

/// <summary>
/// SQLite has no DateTime type; EF reads values back with Kind=Unspecified, which serializes without a 'Z'
/// and makes browsers treat UTC values as local time. Every DateTime in StroopwafelCast is UTC: this converter
/// stamps the kind on read and normalizes on write.
/// </summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => ToUtc(v),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
{
    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
