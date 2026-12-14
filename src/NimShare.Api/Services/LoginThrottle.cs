using Microsoft.Extensions.Caching.Memory;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (SECURITY): Sperre pro Konto gegen Passwort-Durchprobieren.
/// Nach <see cref="MaxFailures"/> Fehlversuchen innerhalb von
/// <see cref="Window"/> wird jede weitere Anmeldung für dieses Konto bis zum
/// Ablauf des Fensters abgelehnt — auch mit richtigem Passwort, damit ein
/// Angreifer aus der Antwort nichts lernt. Ergänzt das IP-Limit "auth"
/// (verteilte Angriffe über viele IPs auf ein Konto).
/// Bewusst im Speicher: ein Neustart setzt die Zähler zurück, das ist
/// vertretbar und braucht keine Migration.
/// </summary>
public interface ILoginThrottle
{
    bool IsLocked(string email);
    void RegisterFailure(string email);
    void Reset(string email);
}

public sealed class LoginThrottle : ILoginThrottle
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    private readonly IMemoryCache _cache;

    public LoginThrottle(IMemoryCache cache) => _cache = cache;

    private static string Key(string email) => "login-fail:" + email.Trim().ToLowerInvariant();

    public bool IsLocked(string email) =>
        _cache.TryGetValue<Counter>(Key(email), out var c) && c!.Count >= MaxFailures;

    public void RegisterFailure(string email)
    {
        var c = _cache.GetOrCreate(Key(email), e =>
        {
            e.AbsoluteExpirationRelativeToNow = Window;
            return new Counter();
        })!;
        Interlocked.Increment(ref c.Count);
    }

    public void Reset(string email) => _cache.Remove(Key(email));

    private sealed class Counter { public int Count; }
}
