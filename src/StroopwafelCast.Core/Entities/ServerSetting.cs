namespace StroopwafelCast.Core.Entities;

/// <summary>Key/value server settings editable from the admin UI. Configuration (env vars) overrides them.</summary>
public sealed class ServerSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}
