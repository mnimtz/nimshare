using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NimShare.Api.Services;
using NimShare.Core.Data;

namespace NimShare.Api.Controllers;

[Authorize(Policy = "WebUser")]
public class ProfileController : Controller
{
    private readonly NimShareDbContext _db;
    private readonly ICurrentUserService _users;
    private readonly IPasswordHasher _hasher;
    private readonly IStringLocalizer<SharedResources> _l;

    public ProfileController(NimShareDbContext db, ICurrentUserService users, IPasswordHasher hasher, IStringLocalizer<SharedResources> l)
    {
        _db = db;
        _users = users;
        _hasher = hasher;
        _l = l;
    }

    public record ProfileFormModel(string DisplayName,
        string? CurrentPassword, string? NewPassword, string? NewPasswordConfirm,
        // v1.10.178 legacy — bleibt aus Backwards-Compat; die neuen
        // Public/Personal-Toggles unten überschreiben ihn effektiv beim Save.
        bool ShowAvatarOnLandings = false,
        // v1.10.188: getrennter Toggle für öffentliche vs persönliche
        // Freigaben (siehe Migration V190_AvatarLandingSplit).
        bool ShowAvatarOnPublicShares = false,
        bool ShowAvatarOnPersonalShares = false);

    [HttpGet("/settings/profile")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        return View(me);
    }

    [HttpPost("/settings/profile")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update([FromForm] ProfileFormModel form, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        if (!string.IsNullOrWhiteSpace(form.DisplayName))
            me.DisplayName = form.DisplayName.Trim();
        // v1.10.188: die zwei feiner-granulierten Toggles sind ab jetzt
        // die Quelle der Wahrheit. Der Legacy-Toggle wird aus Konsistenz-
        // gründen auf true gesetzt sobald mindestens einer der beiden neuen
        // an ist — falls jemand irgendwo im Code noch die alte Property liest.
        me.ShowAvatarOnPublicShares = form.ShowAvatarOnPublicShares;
        me.ShowAvatarOnPersonalShares = form.ShowAvatarOnPersonalShares;
        me.ShowAvatarOnLandings = form.ShowAvatarOnPublicShares || form.ShowAvatarOnPersonalShares;

        // v1.10.154: Optionaler Passwort-Wechsel nur dann prüfen, wenn ein
        // NEUES Passwort gesetzt werden soll. Vorher triggerte der Zweig auch
        // dann, wenn nur „Aktuelles Passwort" aus Gewohnheit ausgefüllt war
        // (z.B. beim Bild-Upload) — dann fiel die Länge-Prüfung des leeren
        // NewPassword und der User bekam eine irreführende „zu kurz"-Meldung
        // obwohl er gar kein Passwort ändern wollte.
        if (!string.IsNullOrEmpty(form.NewPassword))
        {
            if (string.IsNullOrEmpty(me.PasswordHash))
            {
                TempData["Error"] = _l["err.entra_only"].Value;
                return RedirectToAction(nameof(Index));
            }
            if (string.IsNullOrEmpty(form.CurrentPassword) || !_hasher.Verify(form.CurrentPassword, me.PasswordHash))
            {
                TempData["Error"] = _l["err.wrong_password"].Value;
                return RedirectToAction(nameof(Index));
            }
            if (form.NewPassword != form.NewPasswordConfirm)
            {
                TempData["Error"] = _l["err.password_mismatch"].Value;
                return RedirectToAction(nameof(Index));
            }
            if ((form.NewPassword ?? "").Length < 8)
            {
                TempData["Error"] = _l["err.password_too_short"].Value;
                return RedirectToAction(nameof(Index));
            }
            me.PasswordHash = _hasher.Hash(form.NewPassword!);
        }

        await _db.SaveChangesAsync(ct);
        if (!string.IsNullOrEmpty(form.NewPassword))
        {
            // v1.12.25: eigene Sitzung mit neuem Stempel erneuern (andere enden).
            var current = await HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await HttpContext.RequestServices.GetRequiredService<ILocalAuthService>()
                .SignInAsync(HttpContext, me, current.Properties?.IsPersistent ?? false);
            HttpContext.RequestServices.GetRequiredService<ISessionValidator>().Invalidate(me.Id);
        }
        TempData["Notice"] = _l["notice.profile_saved"].Value;
        return RedirectToAction(nameof(Index));
    }

    // ── Avatar upload: multipart with a client-cropped PNG (256×256) ───────

    [HttpPost("/settings/profile/avatar")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(4 * 1024 * 1024)] // 4 MiB is more than enough for a 256px PNG
    public async Task<IActionResult> UploadAvatar([FromForm] IFormFile file,
        [FromServices] IBlobStorageService blobs, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        if (file is null || file.Length == 0)
        {
            TempData["Error"] = _l["err.no_image"].Value;
            return RedirectToAction(nameof(Index));
        }
        if (file.Length > 3 * 1024 * 1024)
        {
            TempData["Error"] = _l["err.image_too_large"].Value;
            return RedirectToAction(nameof(Index));
        }
        // v1.11.81: NIE den vom Client gelieferten Content-Type übernehmen. Ein als
        // image/svg+xml oder text/html hochgeladenes "Bild" wird von AvatarController
        // inline (und für opted-in Landings anonym) ausgeliefert und im App-Origin als
        // Script ausgeführt → Stored XSS. Nur echte Raster-Bilder zulassen und mit einem
        // festen, sicheren Content-Type speichern.
        var safeContentType = SafeAvatarContentType(file.ContentType);
        if (safeContentType is null)
        {
            TempData["Error"] = _l["err.no_image"].Value;
            return RedirectToAction(nameof(Index));
        }
        // Store as a single fixed blob path per user; overwrite on re-upload.
        var path = $"users/{me.Id:N}/avatar.png";
        var ticket = blobs.CreateUploadTicket(path);
        // Upload from the server (simpler than another round-trip to Blob).
        using (var http = new HttpClient())
        using (var content = new StreamContent(file.OpenReadStream()))
        {
            content.Headers.Add("x-ms-blob-type", "BlockBlob");
            content.Headers.Add("x-ms-blob-content-type", safeContentType);
            var resp = await http.PutAsync(ticket.UploadUrl, content, ct);
            if (!resp.IsSuccessStatusCode)
            {
                TempData["Error"] = _l["err.upload_failed"].Value;
                return RedirectToAction(nameof(Index));
            }
        }
        me.AvatarBlobPath = path;
        me.AvatarUrl = $"/avatars/{me.Id}?v={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        await _db.SaveChangesAsync(ct);
        TempData["Notice"] = _l["notice.avatar_updated"].Value;
        return RedirectToAction(nameof(Index));
    }

    // Whitelist of genuinely safe, browser-inline-renderable raster image types.
    // Deliberately excludes image/svg+xml (can carry <script>) and everything else.
    // Returns the canonical safe content-type to store, or null to reject the upload.
    private static string? SafeAvatarContentType(string? clientContentType) =>
        (clientContentType ?? "").Trim().ToLowerInvariant() switch
        {
            "image/png" => "image/png",
            "image/jpeg" or "image/jpg" => "image/jpeg",
            "image/webp" => "image/webp",
            "image/gif" => "image/gif",
            _ => null,
        };

    [HttpPost("/settings/profile/avatar/remove")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveAvatar([FromServices] IBlobStorageService blobs, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        if (!string.IsNullOrEmpty(me.AvatarBlobPath))
        {
            try { await blobs.DeleteAsync(me.AvatarBlobPath, ct); } catch { /* best effort */ }
        }
        me.AvatarBlobPath = null;
        me.AvatarUrl = null;
        await _db.SaveChangesAsync(ct);
        TempData["Notice"] = _l["notice.avatar_removed"].Value;
        return RedirectToAction(nameof(Index));
    }
}
