using System.Text;
using Serilog.Core;
using Serilog.Events;

namespace StroopwafelCast.Api.Infrastructure;

/// <summary>
/// Keeps each value in a log message on its line: a file name, an address or a name with a line break in it could otherwise
/// write a line of its own, and fail2ban reads the log (docs/sign-in-security.md). A line break becomes " | ", so that the output
/// of a program stays readable, and another control character a space. An exception below the message keeps its lines.
/// </summary>
public sealed class OneLineValues : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        List<LogEventProperty>? cleaned = null;
        foreach (var (name, value) in logEvent.Properties)
            if (value is ScalarValue { Value: string text } && text.AsSpan().ContainsAny(Unsafe))
                (cleaned ??= []).Add(new LogEventProperty(name, new ScalarValue(Clean(text))));
        if (cleaned is null) return;
        foreach (var property in cleaned) logEvent.AddOrUpdateProperty(property);
    }

    /// <summary>The control characters, and Unicode's own line and paragraph separators.</summary>
    private static readonly System.Buffers.SearchValues<char> Unsafe = System.Buffers.SearchValues.Create(
        [.. Enumerable.Range(0, 0xA0).Select(c => (char)c).Where(char.IsControl), .. LineBreaks]);

    private const string LineBreaks = "\r\n\u0085\u2028\u2029";

    public static string Clean(string text)
    {
        var line = new StringBuilder(text.Length);
        var broken = false;
        foreach (var c in text)
        {
            if (LineBreaks.Contains(c))
            {
                broken = true;
                continue;
            }
            // Several breaks in a row are one, and none at the start or the end.
            if (broken && line.Length > 0) line.Append(" | ");
            broken = false;
            line.Append(char.IsControl(c) ? ' ' : c);
        }
        return line.ToString();
    }
}
