namespace StroopwafelCast.Api.Endpoints;

internal static class UserRules
{
    public const int MinPasswordLength = 12;

    public static Dictionary<string, string[]> Validate(string? username, string? password, string passwordField = "password")
    {
        var errors = new Dictionary<string, string[]>();
        ValidateUsername(errors, username);
        ValidatePassword(errors, password, passwordField, username);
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

    /// <summary>
    /// At least <see cref="MinPasswordLength"/> characters, not the username, and not one of the passwords bots try
    /// first (<see cref="Auth.CommonPasswords"/>). For passwords set from now on; existing ones keep working.
    /// </summary>
    public static void ValidatePassword(Dictionary<string, string[]> errors, string? password, string field, string? username)
    {
        password ??= "";
        if (password.Length < MinPasswordLength)
            errors[field] = [$"Password must be at least {MinPasswordLength} characters."];
        else if (username is not null && string.Equals(password.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase))
            errors[field] = ["The password can't be the username."];
        else if (Auth.CommonPasswords.Contains(password))
            errors[field] = ["That password is too common. Choose another."];
    }
}
