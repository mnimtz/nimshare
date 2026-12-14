using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Services;

public interface ICurrentUserService
{
    /// <summary>Ensures a <see cref="User"/> row exists for the signed-in principal and returns it.</summary>
    Task<User> GetOrProvisionAsync(ClaimsPrincipal principal, CancellationToken ct = default);
}

public class CurrentUserService : ICurrentUserService
{
    private readonly NimShareDbContext _db;
    private readonly IConfiguration? _cfg;

    public CurrentUserService(NimShareDbContext db, IConfiguration? cfg = null)
    {
        _db = db;
        _cfg = cfg;
    }

    /// <summary>
    /// v1.12.25 (SECURITY, S9): Ein Entra-Konto darf nur dann mit einem
    /// bestehenden lokalen Konto gleicher E-Mail verknüpft werden, wenn die
    /// Adresse vertrauenswürdig ist. Vorher reichte preferred_username — in
    /// Mehr-Mandanten-Setups kann sich jeder Gast-Mandant einen beliebigen
    /// UPN geben und so ein lokales Admin-Konto übernehmen.
    /// Vertrauenswürdig: Anmeldung aus dem konfigurierten eigenen Mandanten
    /// (AzureAd:TenantId als GUID) oder Microsoft bestätigt den Domain-Besitz
    /// (Claim xms_edov).
    /// </summary>
    private bool EmailIsTrustworthy(ClaimsPrincipal principal)
    {
        var tid = principal.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value
                  ?? principal.FindFirst("tid")?.Value;
        var configured = _cfg?["AzureAd:TenantId"];
        if (Guid.TryParse(configured, out var own) && Guid.TryParse(tid, out var actual) && own == actual)
            return true;
        var edov = principal.FindFirst("xms_edov")?.Value;
        return string.Equals(edov, "true", StringComparison.OrdinalIgnoreCase) || edov == "1";
    }

    public async Task<User> GetOrProvisionAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        // Local cookie sign-in path: NameIdentifier holds the user's Guid directly.
        if (principal.HasClaim(c => c.Type == "local" && c.Value == "true"))
        {
            var sub = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
                      ?? throw new UnauthorizedAccessException("No sub claim on local principal.");
            if (!Guid.TryParse(sub, out var userId))
                throw new UnauthorizedAccessException("Bad sub claim.");
            var existing = await _db.Users.SingleOrDefaultAsync(x => x.Id == userId, ct)
                           ?? throw new UnauthorizedAccessException("User no longer exists.");
            existing.LastSeenAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return existing;
        }

        // Entra ID path: look up (or auto-provision) by object id.
        var oid = principal.FindFirst("http://schemas.microsoft.com/identity/claims/objectidentifier")?.Value
                  ?? principal.FindFirst("oid")?.Value
                  ?? throw new UnauthorizedAccessException("No oid claim on principal.");

        var existingByOid = await _db.Users.SingleOrDefaultAsync(x => x.EntraOid == oid, ct);
        if (existingByOid is not null)
        {
            existingByOid.LastSeenAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
            return existingByOid;
        }

        var name = principal.FindFirst("name")?.Value ?? principal.Identity?.Name ?? "New user";
        var email = (principal.FindFirst("preferred_username")?.Value
                     ?? principal.FindFirst(ClaimTypes.Email)?.Value
                     ?? "").Trim().ToLowerInvariant();

        // If a local user with the same email exists, link the Entra oid to it —
        // only when the address is trustworthy (see EmailIsTrustworthy).
        if (!string.IsNullOrEmpty(email))
        {
            var linkable = await _db.Users.SingleOrDefaultAsync(x => x.Email == email, ct);
            if (linkable is not null && !EmailIsTrustworthy(principal))
                throw new UnauthorizedAccessException(
                    "An account with this email already exists; it can only be linked from the configured tenant.");
            if (linkable is not null)
            {
                linkable.EntraOid = oid;
                linkable.LastSeenAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
                return linkable;
            }
        }

        var user = new User
        {
            EntraOid = oid,
            DisplayName = name,
            Email = email,
            Role = UserRole.User,
            IsActive = true,
            LastSeenAt = DateTimeOffset.UtcNow,
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync(ct);
        return user;
    }
}
