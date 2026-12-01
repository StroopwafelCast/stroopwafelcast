using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.Extensions.Primitives;

namespace StroopwafelCast.Api.Subsonic;

/// <summary>A request's parameters: the query string and, for a form POST (OpenSubsonic's formPost), its body.</summary>
public sealed class SubsonicParams(IEnumerable<KeyValuePair<string, StringValues>> values)
{
    private readonly Dictionary<string, List<string>> _values = values
        .GroupBy(v => v.Key, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.SelectMany(v => v.Value).OfType<string>().ToList(), StringComparer.Ordinal);

    public string? Get(string name) => _values.TryGetValue(name, out var v) && v.Count > 0 ? v[0] : null;

    /// <summary>Every value of a repeated parameter (<c>id=…&amp;id=…</c>).</summary>
    public IReadOnlyList<string> All(string name) => _values.TryGetValue(name, out var v) ? v : [];

    public int? Int(string name) => int.TryParse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    public long? Long(string name) => long.TryParse(Get(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;

    public bool? Bool(string name) => Get(name)?.ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };

    public Guid? Id(string name) => Guid.TryParse(Get(name), out var id) ? id : null;

    public IReadOnlyList<Guid> Ids(string name) => All(name).Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().ToList();
}

/// <summary>
/// An element of a Subsonic response, written as XML (scalars as attributes, children as elements) or as JSON (the
/// OpenSubsonic shape: scalars as properties, children named as lists as arrays even with one, text as <c>value</c>).
/// Null attributes are left out.
/// </summary>
public sealed class SubsonicNode(string name)
{
    public string Name { get; } = name;

    /// <summary>The item it shows, for putting lists in order (not written).</summary>
    public Guid Id { get; set; }
    private readonly List<(string Key, object Value)> _attributes = [];
    private readonly List<SubsonicNode> _children = [];
    private readonly HashSet<string> _lists = new(StringComparer.Ordinal);
    private readonly List<(string Key, string Value)> _texts = [];
    private readonly Dictionary<string, List<object>> _values = new(StringComparer.Ordinal);
    private string? _text;

    public SubsonicNode Attr(string key, object? value)
    {
        if (value is not null) _attributes.Add((key, value));
        return this;
    }

    public SubsonicNode Add(SubsonicNode? child)
    {
        if (child is not null) _children.Add(child);
        return this;
    }

    /// <summary>Children that are a list (a JSON array, also when empty or one).</summary>
    public SubsonicNode List(string name, IEnumerable<SubsonicNode> items)
    {
        _lists.Add(name);
        foreach (var item in items) _children.Add(item);
        return this;
    }

    /// <summary>A text child: <c>&lt;biography&gt;…&lt;/biography&gt;</c> in XML, a string property in JSON.</summary>
    public SubsonicNode Text(string key, string? value)
    {
        if (value is not null) _texts.Add((key, value));
        return this;
    }

    /// <summary>A list of plain values: repeated text elements in XML, an array in JSON.</summary>
    public SubsonicNode Values(string key, IEnumerable<object> values)
    {
        _values[key] = values.ToList();
        return this;
    }

    /// <summary>The element's own text: <c>&lt;genre&gt;Rock&lt;/genre&gt;</c>, <c>"value": "Rock"</c> in JSON.</summary>
    public SubsonicNode Value(string? text)
    {
        _text = text;
        return this;
    }

    public void WriteXml(XmlWriter xml, string? ns = null)
    {
        xml.WriteStartElement(Name, ns);
        foreach (var (key, value) in _attributes) xml.WriteAttributeString(key, Format(value));
        foreach (var (key, value) in _texts) xml.WriteElementString(key, ns, value);
        foreach (var (key, list) in _values)
            foreach (var value in list) xml.WriteElementString(key, ns, Format(value));
        foreach (var child in _children) child.WriteXml(xml, ns);
        if (_text is not null) xml.WriteString(_text);
        xml.WriteEndElement();
    }

    public void WriteJsonBody(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        foreach (var (key, value) in _attributes) WriteJsonValue(json, key, value);
        foreach (var (key, value) in _texts) json.WriteString(key, value);
        foreach (var (key, list) in _values)
        {
            json.WriteStartArray(key);
            foreach (var value in list) WriteJsonValue(json, null, value);
            json.WriteEndArray();
        }
        foreach (var group in _children.GroupBy(c => c.Name, StringComparer.Ordinal))
        {
            if (_lists.Contains(group.Key))
            {
                json.WriteStartArray(group.Key);
                foreach (var child in group) child.WriteJsonBody(json);
                json.WriteEndArray();
            }
            else
            {
                json.WritePropertyName(group.Key);
                group.Last().WriteJsonBody(json);
            }
        }
        foreach (var empty in _lists.Where(l => _children.All(c => c.Name != l)))
        {
            json.WriteStartArray(empty);
            json.WriteEndArray();
        }
        if (_text is not null) json.WriteString("value", _text);
        json.WriteEndObject();
    }

    private static void WriteJsonValue(Utf8JsonWriter json, string? key, object value)
    {
        if (key is not null) json.WritePropertyName(key);
        switch (value)
        {
            case bool b: json.WriteBooleanValue(b); break;
            case int i: json.WriteNumberValue(i); break;
            case long l: json.WriteNumberValue(l); break;
            case double d: json.WriteNumberValue(d); break;
            default: json.WriteStringValue(Format(value)); break;
        }
    }

    /// <summary>Times as UTC ISO 8601 with milliseconds; booleans lower case; numbers invariant.</summary>
    public static string Format(object value) => value switch
    {
        bool b => b ? "true" : "false",
        DateTime t => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}

/// <summary>A whole response: <c>subsonic-response</c> with its status and versions, and the method's element.</summary>
public sealed class SubsonicResult(Action<SubsonicNode>? fill, int? errorCode = null, string? errorMessage = null) : IResult
{
    public const string ApiVersion = "1.16.1";
    private const string Namespace = "http://subsonic.org/restapi";

    public static readonly string ServerVersion =
        typeof(SubsonicResult).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0";

    /// <summary><c>xml</c> (the default), <c>json</c> or <c>jsonp</c> (with <see cref="Callback"/>): the request's <c>f</c>.</summary>
    public string? Format { get; set; }

    public string? Callback { get; set; }

    public static SubsonicResult Ok(SubsonicNode? payload = null) => new(payload is null ? null : root => root.Add(payload));

    /// <summary>A response whose method answers with a list right under the root (<c>openSubsonicExtensions</c>).</summary>
    public static SubsonicResult OkList(string name, IEnumerable<SubsonicNode> items) => new(root => root.List(name, items));

    public static SubsonicResult Error(int code, string message) => new(null, code, message);

    public SubsonicNode Envelope()
    {
        var root = new SubsonicNode("subsonic-response")
            .Attr("status", errorCode is null ? "ok" : "failed").Attr("version", ApiVersion)
            .Attr("type", "stroopwafelcast").Attr("serverVersion", ServerVersion).Attr("openSubsonic", true);
        if (errorCode is { } code) root.Add(new SubsonicNode("error").Attr("code", code).Attr("message", errorMessage));
        else fill?.Invoke(root);
        return root;
    }

    public async Task ExecuteAsync(HttpContext http)
    {
        var format = Format ?? "xml";
        http.Response.StatusCode = StatusCodes.Status200OK;
        if (format is "json" or "jsonp")
        {
            var callback = Callback ?? "";
            var jsonp = format == "jsonp" && callback.Length > 0 && callback.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '$');
            http.Response.ContentType = jsonp ? "application/javascript; charset=utf-8" : "application/json; charset=utf-8";
            using var buffer = new MemoryStream();
            await using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WritePropertyName("subsonic-response");
                Envelope().WriteJsonBody(json);
                json.WriteEndObject();
            }
            if (jsonp) await http.Response.WriteAsync(callback + "(", Encoding.UTF8);
            await http.Response.Body.WriteAsync(buffer.ToArray());
            if (jsonp) await http.Response.WriteAsync(");", Encoding.UTF8);
            return;
        }
        http.Response.ContentType = "text/xml; charset=utf-8";
        await http.Response.WriteAsync(Xml(), Encoding.UTF8);
    }

    public string Xml()
    {
        var text = new StringBuilder();
        using (var xml = XmlWriter.Create(new Utf8StringWriter(text), new XmlWriterSettings { Encoding = Encoding.UTF8 }))
        {
            xml.WriteStartDocument();
            Envelope().WriteXml(xml, Namespace);
            xml.WriteEndDocument();
        }
        return text.ToString();
    }

    private sealed class Utf8StringWriter(StringBuilder sb) : StringWriter(sb, CultureInfo.InvariantCulture)
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}
