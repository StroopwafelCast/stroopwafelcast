using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using StroopwafelCast.Core.Entities;

namespace StroopwafelCast.Api.Auth;

/// <summary>
/// How account passwords are hashed: ASP.NET Core Identity's PBKDF2 with HMAC-SHA512, with more iterations than its
/// default of 100,000. A hash with fewer still works, and is replaced at the next password sign-in.
/// </summary>
public static class PasswordHashing
{
    public const int Iterations = 250_000;

    public static PasswordHasher<User> Create() =>
        new(Options.Create(new PasswordHasherOptions { IterationCount = Iterations }));
}
