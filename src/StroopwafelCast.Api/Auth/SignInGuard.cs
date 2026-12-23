using System.Collections.Concurrent;

namespace StroopwafelCast.Api.Auth;

public enum SignInVia
{
    Password,
    MusicApp,
    /// <summary>The right password with a wrong two-factor code.</summary>
    Code,
}

/// <summary>A sign-in that failed, for Administration → Users → Security.</summary>
public sealed record FailedSignIn(DateTime At, string Username, string Address, bool AtHome, SignInVia Via, bool Paused);

/// <summary>An account whose password sign-in from outside is paused; <see cref="Key"/> lifts it.</summary>
public sealed record PausedAccount(string Key, string Username, DateTime Until, int Pauses);

/// <summary>
/// Guessing one account's password from many addresses (docs/sign-in-security.md): wrong passwords are counted per
/// username (any name tried, so a pause says nothing about which accounts exist), from outside the home network and on
/// devices that never signed in as that account. <see cref="FailureLimit"/> in <see cref="FailureWindow"/> pause that
/// account's password sign-in from such devices for <see cref="FirstPause"/>, each later pause twice as long (at most
/// <see cref="LongestPause"/>), until a day goes by without one. Home and known devices are never paused, so guessing
/// can't lock the owner out. Wrong two-factor codes (<see cref="CodesOf"/>) count everywhere, also at home: whoever types
/// them has the password. Also keeps the last <see cref="RecentLimit"/> failed sign-ins. In memory.
/// </summary>
public sealed class SignInGuard(TimeProvider time)
{
    public const int FailureLimit = 5;
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan FirstPause = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan LongestPause = TimeSpan.FromHours(24);
    /// <summary>A day without a wrong password forgets the account's pauses.</summary>
    public static readonly TimeSpan Forget = TimeSpan.FromHours(24);
    public const int RecentLimit = 100;
    private const int MaxNames = 10_000;

    private sealed class Account(string username)
    {
        public string Username { get; } = username;
        public int Failures;
        public DateTime WindowStart;
        public DateTime LastFailure;
        public int Pauses;
        public DateTime? PausedUntil;
    }

    private readonly ConcurrentDictionary<string, Account> _accounts = new(StringComparer.Ordinal);
    private readonly Queue<FailedSignIn> _recent = new();
    private int _sinceSweep;

    /// <summary>
    /// The name an account's two-factor codes are counted under, apart from its passwords. Lower case, so no username
    /// anyone types (normalized to capitals) is ever the same.
    /// </summary>
    public static string CodesOf(string normalized) => "code:" + normalized;

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Until when this name's password sign-in from outside is paused, or null.</summary>
    public DateTime? PausedUntil(string normalized)
    {
        if (!_accounts.TryGetValue(normalized, out var account)) return null;
        lock (account) return account.PausedUntil is { } until && until > Now ? until : null;
    }

    /// <summary>
    /// A failed sign-in: listed, and (when <paramref name="counted"/>: from outside on an unknown device) counted towards
    /// a pause. Returns until when the account is paused when this failure paused it.
    /// </summary>
    public DateTime? Fail(string normalized, string username, string address, bool atHome, SignInVia via, bool counted, bool paused = false)
    {
        var now = Now;
        Record(new FailedSignIn(now, username, address, atHome, via, paused));
        if (!counted || via == SignInVia.MusicApp) return null;

        if (Interlocked.Increment(ref _sinceSweep) >= 1000 || _accounts.Count >= MaxNames) Sweep();
        var account = _accounts.GetOrAdd(normalized, _ => new Account(username));
        lock (account)
        {
            if (now - account.LastFailure >= Forget) account.Pauses = 0;
            if (now - account.WindowStart >= FailureWindow)
            {
                account.Failures = 0;
                account.WindowStart = now;
            }
            account.LastFailure = now;
            if (++account.Failures < FailureLimit) return null;

            account.Pauses++;
            var length = TimeSpan.FromTicks(Math.Min(LongestPause.Ticks, FirstPause.Ticks << Math.Min(account.Pauses - 1, 16)));
            account.PausedUntil = now + length;
            account.Failures = 0;
            account.WindowStart = now + length;
            return account.PausedUntil;
        }
    }

    /// <summary>Lifts a pause (and forgets the count) from Administration.</summary>
    public bool Unpause(string normalized) => _accounts.TryRemove(normalized, out _);

    public IReadOnlyList<PausedAccount> Paused()
    {
        var now = Now;
        var paused = new List<PausedAccount>();
        foreach (var (key, account) in _accounts)
            lock (account)
                if (account.PausedUntil is { } until && until > now)
                    paused.Add(new PausedAccount(key, account.Username, until, account.Pauses));
        return paused.OrderByDescending(p => p.Until).ToList();
    }

    /// <summary>The last failed sign-ins, newest first.</summary>
    public IReadOnlyList<FailedSignIn> Recent()
    {
        lock (_recent) return _recent.Reverse().ToList();
    }

    private void Record(FailedSignIn failure)
    {
        lock (_recent)
        {
            _recent.Enqueue(failure);
            while (_recent.Count > RecentLimit) _recent.Dequeue();
        }
    }

    /// <summary>Forgets accounts with nothing to remember; past <see cref="MaxNames"/>, the longest quiet ones too.</summary>
    private void Sweep()
    {
        Interlocked.Exchange(ref _sinceSweep, 0);
        var now = Now;
        foreach (var (name, account) in _accounts)
        {
            bool idle;
            lock (account)
                idle = (account.PausedUntil is not { } until || until <= now)
                    && (now - account.LastFailure >= Forget || (account.Pauses == 0 && now - account.LastFailure >= FailureWindow));
            if (idle) _accounts.TryRemove(new KeyValuePair<string, Account>(name, account));
        }
        if (_accounts.Count < MaxNames) return;
        foreach (var (name, account) in _accounts.OrderBy(a => a.Value.LastFailure).Take(_accounts.Count - MaxNames / 2))
            _accounts.TryRemove(new KeyValuePair<string, Account>(name, account));
    }
}
