using System.Text.Json;
using System.Text.Json.Serialization;

namespace StroopwafelCast.Tests.Support;

/// <summary>Same wire format as the API: web defaults plus string enums.</summary>
public static class TestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
