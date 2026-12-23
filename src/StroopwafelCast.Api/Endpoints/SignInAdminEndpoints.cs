using StroopwafelCast.Api.Auth;
using StroopwafelCast.Api.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;

namespace StroopwafelCast.Api.Endpoints;

/// <summary>This device as the server sees it: its address, and whether that's the home network.</summary>
public sealed record SignInDevice(string Address, bool AtHome);

public sealed record SignInAdminResponse(
    SignInSettings Settings, SignInDevice You, IReadOnlyList<PausedAccount> Paused, IReadOnlyList<FailedSignIn> Failures);

public sealed record UnpauseRequest(string Key);

/// <summary>Administration → Users → Security (docs/sign-in-security.md): the settings, paused accounts and failed sign-ins.</summary>
public static class SignInAdminEndpoints
{
    public static void MapSignInAdminEndpoints(this IEndpointRouteBuilder api)
    {
        var admin = api.MapGroup("/admin/sign-in").WithTags("Auth").RequireAuthorization(Policies.Admin);

        admin.MapGet("/", async (HttpContext http, HomeNetwork homeNetwork, SignInSettingsStore store, SignInGuard guard, CancellationToken ct) =>
            new SignInAdminResponse(await store.GetAsync(ct), new SignInDevice(HomeNetwork.AddressOf(http), homeNetwork.IsHome(http)),
                guard.Paused(), guard.Recent()));

        admin.MapPut("/", async (SignInSettings request, SignInSettingsStore store, CancellationToken ct) =>
        {
            await store.SaveAsync(request, ct);
            return request;
        });

        admin.MapOidcAdminEndpoints();

        admin.MapPost("/unpause", Results<NoContent, NotFound> (UnpauseRequest request, SignInGuard guard) =>
            guard.Unpause(request.Key) ? TypedResults.NoContent() : TypedResults.NotFound());
    }
}
