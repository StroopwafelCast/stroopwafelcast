namespace StroopwafelCast.Api.Endpoints;

internal static class UserRules
{
    public const int MinPasswordLength = 8;

    public static Dictionary<string, string[]> Validate(string? username, string? password, string passwordField = "password")
    {
        var errors = new Dictionary<string, string[]>();
        ValidateUsername(errors, username);
        ValidatePassword(errors, password, passwordField);
        return errors;
    }

    public static void ValidateUsername(Dictionary<string, string[]> errors, string? username)
    {
        var name = username?.Trim() ?? "";
        if (name.Length is 0 or > 64)
            errors["username"] = ["Username must be 1 to 64 characters."];
    }

    /// <summary>At most 64 characters; empty is fine (it becomes the username).</summary>
    public static void ValidateDisplayName(Dictionary<string, string[]> errors, string? displayName)
    {
        if ((displayName?.Trim().Length ?? 0) > 64)
            errors["displayName"] = ["Display name can be at most 64 characters."];
    }

    public static void ValidatePassword(Dictionary<string, string[]> errors, string? password, string field = "password")
    {
        if ((password ?? "").Length < MinPasswordLength)
            errors[field] = [$"Password must be at least {MinPasswordLength} characters."];
    }
}
