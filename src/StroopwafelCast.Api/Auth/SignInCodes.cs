using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace StroopwafelCast.Api.Auth;

public enum SignInCodeState
{
    Waiting,
    Approved,
    Denied,
    Expired,
}

/// <summary>A code as the person approving it sees it.</summary>
public sealed record SignInCodeView(string Code, string? Device, string Network, DateTime RequestedAt, DateTime ExpiresAt);

/// <summary>Where a code is, for the device polling with its secret; the approver's id once approved.</summary>
public sealed record SignInCodeOutcome(SignInCodeState State, Guid? UserId, string? Device);

public sealed record SignInCodeStarted(string Code, string Secret, DateTime ExpiresAt);

/// <summary>Looking a code up or acting on it: the code, or none, or too many wrong ones by this person lately.</summary>
public sealed record SignInCodeLookup(SignInCodeView? Code, bool Throttled);

/// <summary>
/// Signing a device in with a code (a TV, where typing a password with a controller is the worst part): the device
/// asks for a code and polls with a secret only it has; someone signed in elsewhere (their phone) approves the code,
/// and the device's next poll gets their session. In memory only: a code lasts 10 minutes and is used once, at most
/// <see cref="MaxWaiting"/> wait at a time, and someone typing wrong codes is stopped for a while (codes are short).
/// </summary>
public sealed class SignInCodes : IDisposable
{
    public const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const int Length = 6;
    public const int MaxWaiting = 100;
    /// <summary>Of <see cref="MaxWaiting"/>, the most that may be from away from home, so home always gets a code.</summary>
    public const int MaxWaitingFromOutside = 50;
    public const int FailureLimit = 10;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Entry> _byCode = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Entry> _bySecret = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, (int Count, DateTime Since)> _failures = new();
    private readonly ITimer _sweep;

    public SignInCodes(TimeProvider time)
    {
        _time = time;
        _sweep = time.CreateTimer(_ => Sweep(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    private sealed class Entry(string code, string secret, string? device, string network, bool outside, DateTime requestedAt)
    {
        public string Code { get; } = code;
        public bool Outside { get; } = outside;
        public string Secret { get; } = secret;
        public string? Device { get; } = device;
        public string Network { get; } = network;
        public DateTime RequestedAt { get; } = requestedAt;
        public DateTime ExpiresAt { get; } = requestedAt + Lifetime;
        public SignInCodeState State { get; set; } = SignInCodeState.Waiting;
        public Guid? ApprovedBy { get; set; }

        public SignInCodeView View() => new(Code, Device, Network, RequestedAt, ExpiresAt);
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public int Count => _byCode.Count;

    /// <summary>"k7m-4qx", "K7M 4QX" → "K7M4QX"; null when it can't be a code.</summary>
    public static string? Normalize(string? typed)
    {
        if (typed is null) return null;
        var code = string.Concat(typed.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return code.Length == Length && code.All(c => Alphabet.Contains(c)) ? code : null;
    }

    /// <summary>"K7M4QX" → "K7M-4QX", as shown.</summary>
    public static string Format(string code) => code.Length == Length ? $"{code[..3]}-{code[3..]}" : code;

    /// <summary>
    /// A new code for a device; null when <see cref="MaxWaiting"/> are already waiting, or for a device away from home
    /// (<paramref name="outside"/>) when <see cref="MaxWaitingFromOutside"/> from outside are.
    /// </summary>
    public SignInCodeStarted? Start(string? device, string network, bool outside = false)
    {
        bool Full() => _byCode.Count >= MaxWaiting || (outside && _byCode.Values.Count(e => e.Outside) >= MaxWaitingFromOutside);
        if (Full()) Sweep();
        if (Full()) return null;
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        while (true)
        {
            var code = string.Concat(Enumerable.Range(0, Length).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]));
            var entry = new Entry(code, secret, device, network, outside, Now);
            if (!_byCode.TryAdd(code, entry)) continue;
            _bySecret[secret] = entry;
            return new SignInCodeStarted(code, secret, entry.ExpiresAt);
        }
    }

    /// <summary>A waiting code, for the person about to approve it.</summary>
    public SignInCodeLookup Find(string? typed, Guid user) => Act(typed, user, _ => true);

    /// <summary>Approves a waiting code: the device's next poll signs it in as <paramref name="user"/>.</summary>
    public SignInCodeLookup Approve(string? typed, Guid user) => Act(typed, user, entry =>
    {
        entry.State = SignInCodeState.Approved;
        entry.ApprovedBy = user;
        return true;
    });

    public SignInCodeLookup Deny(string? typed, Guid user) => Act(typed, user, entry =>
    {
        entry.State = SignInCodeState.Denied;
        return true;
    });

    /// <summary>The device's poll: an approved, denied or expired code is answered once and then gone.</summary>
    public SignInCodeOutcome Poll(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || !_bySecret.TryGetValue(secret, out var entry))
            return new SignInCodeOutcome(SignInCodeState.Expired, null, null);
        lock (entry)
        {
            if (entry.State == SignInCodeState.Waiting && Now < entry.ExpiresAt)
                return new SignInCodeOutcome(SignInCodeState.Waiting, null, entry.Device);
            if (!Remove(entry)) return new SignInCodeOutcome(SignInCodeState.Expired, null, null);
            return entry.State == SignInCodeState.Waiting
                ? new SignInCodeOutcome(SignInCodeState.Expired, null, entry.Device)
                : new SignInCodeOutcome(entry.State, entry.ApprovedBy, entry.Device);
        }
    }

    private SignInCodeLookup Act(string? typed, Guid user, Func<Entry, bool> act)
    {
        if (Throttled(user)) return new SignInCodeLookup(null, true);
        if (Normalize(typed) is { } code && _byCode.TryGetValue(code, out var entry))
        {
            lock (entry)
            {
                if (entry.State == SignInCodeState.Waiting && Now < entry.ExpiresAt && act(entry))
                    return new SignInCodeLookup(entry.View(), false);
            }
        }
        Fail(user);
        return new SignInCodeLookup(null, false);
    }

    private bool Throttled(Guid user) =>
        _failures.TryGetValue(user, out var f) && f.Count >= FailureLimit && Now - f.Since < FailureWindow;

    private void Fail(Guid user)
    {
        var now = Now;
        _failures.AddOrUpdate(user, _ => (1, now), (_, f) => now - f.Since < FailureWindow ? (f.Count + 1, f.Since) : (1, now));
    }

    private bool Remove(Entry entry)
    {
        var removed = _byCode.TryRemove(new KeyValuePair<string, Entry>(entry.Code, entry));
        _bySecret.TryRemove(new KeyValuePair<string, Entry>(entry.Secret, entry));
        return removed;
    }

    /// <summary>Drops codes a minute after they expired (a poll in between still hears Expired) and old failures.</summary>
    public void Sweep()
    {
        var now = Now;
        foreach (var entry in _byCode.Values)
            if (now >= entry.ExpiresAt + TimeSpan.FromMinutes(1))
                lock (entry) Remove(entry);
        foreach (var (user, f) in _failures)
            if (now - f.Since >= FailureWindow) _failures.TryRemove(new KeyValuePair<Guid, (int, DateTime)>(user, f));
    }

    public void Dispose() => _sweep.Dispose();
}
