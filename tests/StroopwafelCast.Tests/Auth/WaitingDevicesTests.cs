using StroopwafelCast.Api.Auth;
using StroopwafelCast.Core.Activity;
using StroopwafelCast.Tests.Support;

namespace StroopwafelCast.Tests.Auth;

/// <summary>Which devices people at home get a notice of: those that show a sign-in code now, on their own network.</summary>
public sealed class WaitingDevicesTests
{
    private const string Home = "192.0.2.0/24";

    private readonly TestClock _clock = new(new DateTime(2026, 1, 2, 12, 0, 0));

    [Fact]
    public void Shows_devices_on_the_same_network_at_home()
    {
        using var codes = new SignInCodes(_clock);
        var xbox = codes.Start("Edge on Xbox", Home, address: "192.0.2.5", kind: DeviceKind.Xbox)!;
        codes.Start("Chrome on Mac", "198.51.100.0/24", address: "198.51.100.5");
        codes.Start("Firefox on Linux", Home, outside: true, address: "192.0.2.6");
        codes.Start("Safari on Mac", "unknown");

        Assert.Equal([new WaitingDevice(xbox.Code, "Edge on Xbox", DeviceKind.Xbox, "192.0.2.5")], codes.Waiting(Home));
        Assert.Empty(codes.Waiting("unknown"));
    }

    [Fact]
    public void Goes_when_the_device_stops_polling_or_has_its_answer()
    {
        using var codes = new SignInCodes(_clock);
        var left = codes.Start("Edge on Xbox", Home, address: "192.0.2.5")!;
        _clock.Advance(TimeSpan.FromSeconds(4));
        codes.Poll(left.Secret);
        _clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Single(codes.Waiting(Home));
        _clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Empty(codes.Waiting(Home));

        var denied = codes.Start("Edge on Xbox", Home, address: "192.0.2.5")!;
        Assert.Single(codes.Waiting(Home));
        codes.Deny(denied.Code, Guid.NewGuid());
        Assert.Empty(codes.Waiting(Home));
    }

    [Fact]
    public void Goes_at_once_when_the_device_cancels_or_hides_its_code()
    {
        using var codes = new SignInCodes(_clock);
        var started = codes.Start("Edge on Xbox", Home, address: "192.0.2.5")!;
        codes.Poll(started.Secret, showing: false);
        Assert.Empty(codes.Waiting(Home));
        codes.Poll(started.Secret);
        Assert.Single(codes.Waiting(Home));

        codes.Cancel("another secret");
        Assert.Single(codes.Waiting(Home));
        codes.Cancel(started.Secret);
        Assert.Empty(codes.Waiting(Home));
        Assert.Null(codes.Find(started.Code, Guid.NewGuid()).Code);
        Assert.Equal(SignInCodeState.Expired, codes.Poll(started.Secret).State);
    }

    [Fact]
    public void Shows_a_few_at_most()
    {
        using var codes = new SignInCodes(_clock);
        for (var i = 10; i < 20; i++) codes.Start("Edge on Xbox", Home, address: $"192.0.2.{i}");
        Assert.Equal(SignInCodes.MaxNotices, codes.Waiting(Home).Count);
    }
}
