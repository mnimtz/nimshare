using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Controllers;

/// <summary>
/// Direct-share management API. A direct share grants Read or Write on a file
/// or a folder to either a specific user or a group, without going through a
/// public link. Used by the "Share to user/group" modal.
/// </summary>
[ApiController]
[Authorize(Policy = "ApiUser")]
[Route("api/v1/direct-shares")]
public class DirectSharesController : ControllerBase
{
    private readonly NimShareDbContext _db;
    private readonly ICurrentUserService _users;
    private readonly IFileAccessService _access;
    private readonly IFolderService _folders;
    private readonly IActivityLogger _log;

    public DirectSharesController(NimShareDbContext db, ICurrentUserService users,
        IFileAccessService access, IFolderService folders, IActivityLogger log)
    {
        _db = db;
        _users = users;
        _access = access;
        _folders = folders;
        _log = log;
    }

    public record CreateReq(Guid? FileId, Guid? FolderId, Guid? UserId, Guid? GroupId, string Permission);
    public record DirectShareDto(Guid Id, Guid? FileId, Guid? FolderId, Guid? UserId, string? UserDisplayName,
        Guid? GroupId, string? GroupName, string Permission, DateTimeOffset CreatedAt);
    public record UserOption(Guid Id, string DisplayName, string Email);
    public record GroupOption(Guid Id, string Name);

    // ── Look-up helpers used by the pickers ─────────────────────────────
    [HttpGet("users")]
    public async Task<IActionResult> SearchUsers(string q,
        [FromServices] IModerationService? moderation = null, CancellationToken ct = default)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        q = (q ?? "").Trim();
        // Require at least 2 characters so an empty q doesn't enumerate the
        // whole directory. Escape LIKE meta-chars so users can't wildcard.
        if (q.Length < 2) return Ok(Array.Empty<UserOption>());
        var escaped = q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var like = "%" + escaped + "%";
        // v1.10.147: blockierte User rausfiltern (analog zu Adressbuch-
        // Directory, ContactsController.Directory). App-Store-relevant
        // (Apple Guideline 1.2 — blockierte User dürfen nirgends mehr
        // als Empfänger vorgeschlagen werden).
        var blocked = moderation is null
            ? new HashSet<Guid>()
            : await moderation.GetBlockedUserIdsAsync(me.Id, ct);
        var rows = await _db.Users
            .Where(u => u.IsActive && u.Id != me.Id && u.Role != UserRole.System
                     && !blocked.Contains(u.Id))
            .Where(u => EF.Functions.Like(u.DisplayName, like, "\\") || EF.Functions.Like(u.Email, like, "\\"))
            .OrderBy(u => u.DisplayName)
            .Take(20)
            .Select(u => new UserOption(u.Id, u.DisplayName, u.Email))
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("groups")]
    public async Task<IActionResult> ListGroups(CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        // Admins see all groups (can share into any). Regular users only their
        // own — you can't grant to a group you're not part of.
        IQueryable<Group> q = _db.Groups.OrderBy(g => g.Name);
        if (me.Role != UserRole.Admin)
        {
            var mine = _db.GroupMemberships.Where(m => m.UserId == me.Id).Select(m => m.GroupId);
            q = q.Where(g => mine.Contains(g.Id));
        }
        var rows = await q.Select(g => new GroupOption(g.Id, g.Name)).ToListAsync(ct);
        return Ok(rows);
    }

    // ── List grants for a single file or folder ─────────────────────────
    [HttpGet("for-file/{fileId:guid}")]
    public async Task<IActionResult> ForFile(Guid fileId, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { fileId }, ct);
        if (file is null) return NotFound();
        if (!await _access.CanShareAsync(me, file, ct)) return Forbid();
        var rows = await _db.DirectShares
            .Where(s => s.FileId == fileId)
            .Include(s => s.TargetUser)
            .Include(s => s.TargetGroup)
            .OrderBy(s => s.CreatedAt)
            .Select(s => new DirectShareDto(s.Id, s.FileId, s.FolderId,
                s.TargetUserId, s.TargetUser!.DisplayName,
                s.TargetGroupId, s.TargetGroup!.Name,
                s.Permission.ToString(), s.CreatedAt))
            .ToListAsync(ct);
        return Ok(rows);
    }

    [HttpGet("for-folder/{folderId:guid}")]
    public async Task<IActionResult> ForFolder(Guid folderId, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var folder = await _db.Folders.FindAsync(new object[] { folderId }, ct);
        if (folder is null) return NotFound();
        if (!await _folders.CanReadAsync(folder, me, ct)) return Forbid();
        var rows = await _db.DirectShares
            .Where(s => s.FolderId == folderId)
            .Include(s => s.TargetUser)
            .Include(s => s.TargetGroup)
            .OrderBy(s => s.CreatedAt)
            .Select(s => new DirectShareDto(s.Id, s.FileId, s.FolderId,
                s.TargetUserId, s.TargetUser!.DisplayName,
                s.TargetGroupId, s.TargetGroup!.Name,
                s.Permission.ToString(), s.CreatedAt))
            .ToListAsync(ct);
        // v1.10.199: Diagnose für Marcus's „Grant verschwindet"-Report —
        // zeigt im Log, wie viele Rows die DB für den Ordner wirklich hat.
        HttpContext.RequestServices.GetRequiredService<ILogger<DirectSharesController>>()
            .LogInformation("DirectShares FOR-FOLDER {FolderId}: {Count} rows (caller {User})",
                folderId, rows.Count, me.Email);
        return Ok(rows);
    }

    // ── Grant / revoke ──────────────────────────────────────────────────
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateReq req, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        if ((req.FileId is null) == (req.FolderId is null))
            return Problem(statusCode: 422, title: "Either FileId or FolderId is required (exactly one).");
        if ((req.UserId is null) == (req.GroupId is null))
            return Problem(statusCode: 422, title: "Either UserId or GroupId is required (exactly one).");
        if (!Enum.TryParse<DirectSharePermission>(req.Permission, true, out var perm))
            return Problem(statusCode: 422, title: "Permission must be Read or Write.");

        // Authorization: not just "can share", but "may not grant a higher
        // permission than you have yourself" — otherwise a Read-recipient
        // could re-share as Write and escalate. Compute the caller's own
        // effective permission on the item, then require perm ≤ that.
        DirectSharePermission? mine = null;
        if (req.FileId is Guid fid)
        {
            var file = await _db.Files.FindAsync(new object[] { fid }, ct);
            if (file is null) return NotFound();
            mine = await _access.EffectivePermissionOnFileAsync(me, file, ct);
        }
        Folder? sharedFolder = null;
        if (req.FolderId is Guid)
        {
            sharedFolder = await _db.Folders.FindAsync(new object[] { req.FolderId!.Value }, ct);
            if (sharedFolder is null) return NotFound();
            mine = await _access.EffectivePermissionOnFolderAsync(me, sharedFolder, ct);
        }
        if (mine is null) return Forbid();
        if (perm > mine)
            return Problem(statusCode: 403, title: "Cannot grant a permission higher than your own on this item.");

        // Idempotency: same (item, target) upserts the permission.
        var existing = await _db.DirectShares.FirstOrDefaultAsync(s =>
            s.FileId == req.FileId && s.FolderId == req.FolderId
            && s.TargetUserId == req.UserId && s.TargetGroupId == req.GroupId, ct);
        DirectShare share;
        if (existing is not null)
        {
            // v1.12.28 (Codecheck 2): Eine bestehende Freigabe eines Dritten darf nur ändern,
            // wer sie angelegt hat, Admin ist oder selbst Schreibrecht hat — sonst könnte ein
            // Leser fremde Schreib-Freigaben auf Lesen herabsetzen.
            if (existing.SharedByUserId != me.Id && me.Role != UserRole.Admin && mine != DirectSharePermission.Write)
                return Problem(statusCode: 403, title: "Only the person who created this share can change it.");
            existing.Permission = perm;
            share = existing;
        }
        else
        {
            share = new DirectShare
            {
                FileId = req.FileId,
                FolderId = req.FolderId,
                TargetUserId = req.UserId,
                TargetGroupId = req.GroupId,
                Permission = perm,
                SharedByUserId = me.Id,
            };
            _db.DirectShares.Add(share);
        }

        // v1.10.144: Auto-Privatschalten. Wird eine Freigabe auf einen
        // ÖFFENTLICHEN Ordner gesetzt, wird er automatisch privat
        // (deny-by-default) — sonst bliebe er additiv für ALLE sichtbar und
        // die Freigabe „beschränkt" gar nichts. So heisst „Gruppe X freigeben"
        // tatsächlich „nur X (plus Ersteller/Admin) sehen ihn". Persönliche/
        // Gruppen-Scope-Ordner sind davon unberührt.
        bool autoPrivatized = false;
        // v1.12.25 (SECURITY, S6): nur Ersteller oder Admin dürfen einen
        // öffentlichen Ordner auf diesem Weg privat schalten. Vorher konnte
        // ein reiner Leser sich selbst "Read" freigeben und damit den Ordner
        // für alle anderen unsichtbar machen.
        var mayPrivatize = me.Role == UserRole.Admin || sharedFolder?.CreatedByUserId == me.Id;
        if (mayPrivatize && sharedFolder is { Scope: FileScope.Public, IsPrivate: false })
        {
            sharedFolder.IsPrivate = true;
            autoPrivatized = true;
        }

        await _db.SaveChangesAsync(ct);
        await _log.LogAsync(ActivityKind.DirectShareGranted, me,
            $"granted {perm} on {(req.FileId is null ? "folder" : "file")} to {(req.UserId is null ? "group" : "user")}",
            fileId: req.FileId, folderId: req.FolderId, groupId: req.GroupId, targetUserId: req.UserId, ct: ct);

        // Ping the recipient(s) so the tray badge lights up right away.
        // v1.10.193: Titel in der Sprache des EMPFÄNGERS (PreferredCulture)
        // statt hardcodiert Deutsch — EFIGS+NL-Regel gilt auch für den Tray.
        var notifier = HttpContext.RequestServices.GetService(typeof(IUserNotifier)) as IUserNotifier;
        if (notifier is not null)
        {
            var itemName = req.FileId is Guid ff
                ? (await _db.Files.FindAsync(new object[] { ff }, ct))?.Name
                : (await _db.Folders.FindAsync(new object[] { req.FolderId!.Value }, ct))?.Name;
            var locFactory = HttpContext.RequestServices
                .GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizerFactory>();
            string TitleFor(string? culture)
            {
                var prev = System.Globalization.CultureInfo.CurrentUICulture;
                try
                {
                    System.Globalization.CultureInfo.CurrentUICulture =
                        System.Globalization.CultureInfo.GetCultureInfo(
                            string.IsNullOrWhiteSpace(culture) ? "en" : culture);
                    var t = locFactory.Create(typeof(SharedResources));
                    return perm == DirectSharePermission.Write
                        ? t["notify.direct_share.write", me.DisplayName, itemName ?? "?"].Value
                        : t["notify.direct_share.read", me.DisplayName, itemName ?? "?"].Value;
                }
                catch
                {
                    return $"{me.DisplayName}: {itemName}";
                }
                finally { System.Globalization.CultureInfo.CurrentUICulture = prev; }
            }
            if (req.UserId is Guid u)
            {
                var culture = await _db.Users.Where(x => x.Id == u)
                    .Select(x => x.PreferredCulture).FirstOrDefaultAsync(ct);
                await notifier.NotifyAsync(u, NotificationKind.DirectShareGranted, TitleFor(culture),
                    href: "/shared-with-me", fileId: req.FileId, ct: ct);
            }
            else if (req.GroupId is Guid g)
            {
                var members = await _db.GroupMemberships.Where(m => m.GroupId == g && m.UserId != me.Id)
                    .Select(m => new { m.UserId, m.User.PreferredCulture }).ToListAsync(ct);
                foreach (var m in members)
                    await notifier.NotifyAsync(m.UserId, NotificationKind.DirectShareGranted, TitleFor(m.PreferredCulture),
                        href: "/shared-with-me", fileId: req.FileId, ct: ct);
            }
        }
        // v1.10.199: Diagnose — bestätigt im Log, dass der Grant persistiert ist.
        HttpContext.RequestServices.GetRequiredService<ILogger<DirectSharesController>>()
            .LogInformation("DirectShare CREATED {ShareId}: file={FileId} folder={FolderId} → user={UserId} group={GroupId} perm={Perm} by {Email}",
                share.Id, req.FileId, req.FolderId, req.UserId, req.GroupId, perm, me.Email);
        // autoPrivatized meldet der UI, dass der öffentliche Ordner beim
        // Freigeben automatisch auf privat gestellt wurde (für einen Hinweis).
        return Ok(new { id = share.Id, autoPrivatized });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var share = await _db.DirectShares.FindAsync(new object[] { id }, ct);
        if (share is null) return NotFound();
        // Revoke rights: the granter, an admin, or the original file/folder
        // owner may all take a grant back.
        var ok = me.Role == UserRole.Admin || share.SharedByUserId == me.Id;
        if (!ok && share.FileId is Guid fid)
        {
            var file = await _db.Files.FindAsync(new object[] { fid }, ct);
            ok = file is not null && file.OwnerId == me.Id;
        }
        if (!ok && share.FolderId is Guid folid)
        {
            var folder = await _db.Folders.FindAsync(new object[] { folid }, ct);
            // v1.10.108: Public-Ordner haben OwnerUserId == null — dort ist
            // der Ersteller (CreatedByUserId) der faktische Eigentümer.
            // Ohne den Zweig konnte der Ordner-Ersteller fremd angelegte
            // Grants auf seinem eigenen privaten Ordner nicht widerrufen.
            ok = folder is not null
                && (folder.OwnerUserId == me.Id || folder.CreatedByUserId == me.Id);
        }
        if (!ok) return Forbid();
        _db.DirectShares.Remove(share);
        await _db.SaveChangesAsync(ct);
        await _log.LogAsync(ActivityKind.DirectShareRevoked, me, "revoked direct share",
            fileId: share.FileId, folderId: share.FolderId, groupId: share.TargetGroupId, targetUserId: share.TargetUserId, ct: ct);
        return NoContent();
    }

    // ── "Shared with me" — files/folders others have granted to me ──────
    public record SharedWithMeItem(string Kind, Guid Id, string Name, string Permission, string SharedByName, DateTimeOffset SharedAt);

    [HttpGet("shared-with-me")]
    public async Task<IActionResult> SharedWithMe(CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var myGroupIds = await _db.GroupMemberships
            .Where(m => m.UserId == me.Id).Select(m => m.GroupId).ToListAsync(ct);
        var shares = await _db.DirectShares
            .Where(s => (s.TargetUserId == me.Id || (s.TargetGroupId != null && myGroupIds.Contains(s.TargetGroupId.Value)))
                && s.SharedByUserId != me.Id
                && (s.File == null || s.File.OwnerId != me.Id)
                && (s.Folder == null || s.Folder.OwnerUserId != me.Id)
                // v1.10.147: soft-deleted Files ausblenden — sonst zeigt iOS
                // Phantom-Zeilen, Tap führt zu 404. Web hatte den Filter schon.
                && (s.FileId == null || s.File!.Status != StorageFileStatus.Deleted))
            .Include(s => s.File).Include(s => s.Folder).Include(s => s.SharedByUser)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(ct);
        var items = shares.Select(s => new SharedWithMeItem(
            Kind: s.FileId is not null ? "file" : "folder",
            Id: s.FileId ?? s.FolderId!.Value,
            Name: s.File?.Name ?? s.Folder?.Name ?? "?",
            Permission: s.Permission.ToString(),
            SharedByName: s.SharedByUser?.DisplayName ?? "?",
            SharedAt: s.CreatedAt)).ToList();
        return Ok(items);
    }
}
