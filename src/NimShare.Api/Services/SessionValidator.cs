using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (SECURITY): Widerruf von Sitzungen. Vorher blieben Cookie (30 Tage,
/// gleitend) und JWT (30 Tage) gültig, auch nachdem ein Admin den Benutzer
/// deaktiviert, seine Rolle entzogen oder das Passwort geändert wurde.
///
/// Jede lokale Sitzung trägt jetzt einen "Stempel" (Hash aus Passwort-Hash,
/// Rolle und Aktiv-Status). Bei jeder Anfrage wird er gegen die DB geprüft
/// (30 s gecacht). Passwort-Änderung, Rollenwechsel oder Deaktivierung
/// beenden damit alle bestehenden Sitzungen dieses Benutzers.
/// Ältere Sitzungen ohne Stempel bleiben gültig, solange der Benutzer aktiv
/// ist und seine Rolle unverändert ist (keine Zwangsabmeldung beim Update).
/// </summary>
public interface ISessionValidator
{
    Task<bool> IsValidAsync(ClaimsPrincipal principal, CancellationToken ct = default);
    void Invalidate(Guid userId);
}

public sealed class SessionValidator : ISessionValidator
{
    public const string StampClaim = "nimshare.stamp";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopes;
    private readonly IMemoryCache _cache;

    public SessionValidator(IServiceScopeFactory scopes, IMemoryCache cache)
    {
        _scopes = scopes;
        _cache = cache;
    }

    public static string Stamp(User user)
    {
        var raw = $"{user.PasswordHash}|{user.Role}|{user.IsActive}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToBase64String(hash, 0, 12);
    }

    public void Invalidate(Guid userId) => _cache.Remove(Key(userId));

    public async Task<bool> IsValidAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        if (!principal.HasClaim(c => c.Type == "local" && c.Value == "true"))
        {
            // Entra-Sitzung: nur der Aktiv-Status zählt (Rollen kommen aus der DB).
            var oid = principal.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value
                      ?? principal.FindFirst("oid")?.Value;
            if (oid is null) return true; // API-Token u. a. prüfen ihren Owner selbst
            var active = await _cache.GetOrCreateAsync($"session-oid:{oid}", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = CacheTtl;
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
                var u = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.EntraOid == oid, ct);
                return u?.IsActive ?? true; // noch nicht provisioniert → zulassen
            });
            return active;
        }
        if (!Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)) return false;

        var state = await _cache.GetOrCreateAsync(Key(userId), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = CacheTtl;
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
            var u = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == userId, ct);
            return u is null ? null : new UserState(u.IsActive, u.Role.ToString(), Stamp(u));
        });

        if (state is null || !state.IsActive) return false;
        var role = principal.FindFirst(ClaimTypes.Role)?.Value;
        if (role is not null && !string.Equals(role, state.Role, StringComparison.Ordinal)) return false;
        var stamp = principal.FindFirst(StampClaim)?.Value;
        if (stamp is not null && stamp != state.Stamp) return false;
        return true;
    }

    private static string Key(Guid userId) => $"session-state:{userId:N}";

    private sealed record UserState(bool IsActive, string Role, string Stamp);
}
