using Microsoft.Extensions.Localization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Controllers;

/// <summary>
/// Trash — soft-deleted files can be restored or purged. Deleted files remain
/// visible only to their owner and admins; blobs are kept until purge.
/// </summary>
[Authorize(Policy = "WebUser")]
public class TrashController : Controller
{
    private readonly NimShareDbContext _db;
    private readonly ICurrentUserService _users;
    private readonly IBlobStorageService _blobs;
    private readonly IStringLocalizer<SharedResources> _l;

    public TrashController(NimShareDbContext db, ICurrentUserService users, IBlobStorageService blobs,
        IStringLocalizer<SharedResources> l)
    {
        _db = db; _users = users; _blobs = blobs; _l = l;
    }

    [HttpGet("/trash")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var query = _db.Files.Where(f => f.Status == StorageFileStatus.Deleted);
        // Non-admins only see their own trashed files.
        if (me.Role != UserRole.Admin)
            query = query.Where(f => f.OwnerId == me.Id);
        var items = await query
            .Include(f => f.Owner)
            .OrderByDescending(f => f.DeletedAt)
            .ToListAsync(ct);
        ViewData["Files"] = items;
        return View("Trash");
    }

    [HttpPost("/trash/{id:guid}/restore")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(Guid id, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { id }, ct);
        if (file is null) return NotFound();
        if (me.Role != UserRole.Admin && file.OwnerId != me.Id) return Forbid();
        if (file.Status != StorageFileStatus.Deleted) return BadRequest();
        file.Status = StorageFileStatus.Ready;
        file.DeletedAt = null;
        await _db.SaveChangesAsync(ct);
        TempData["Notice"] = string.Format(_l["notice.file_restored"].Value, file.Name);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("/trash/{id:guid}/purge")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Purge(Guid id, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { id }, ct);
        if (file is null) return NotFound();
        if (me.Role != UserRole.Admin && file.OwnerId != me.Id) return Forbid();
        // v1.12.28 (Codecheck 2): endgültig löschen nur aus dem Papierkorb.
        if (file.Status != StorageFileStatus.Deleted) return BadRequest();
        // v1.12.25 (Z8): gemeinsamer Lösch-Dienst (Abhängige, Links, Versionen, Thumbs).
        await HttpContext.RequestServices.GetRequiredService<IFilePurgeService>().PurgeAsync(new[] { file.Id }, ct);
        TempData["Notice"] = _l["notice.purged_one"].Value;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("/trash/empty")]
    [ValidateAntiForgeryToken]
    // v1.10.48: `new` keyword unterdrückt die CS0108 Warning — unsere Route-
    // Action "Empty" versteckt Controller.Empty() (die 204-Helper-Methode)
    // absichtlich. Kein Feature-Loss weil unsere Action HttpPost ist und der
    // Controller.Empty()-Helper eh im Body als Return-Statement genutzt wird.
    public new async Task<IActionResult> Empty(CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var query = _db.Files.Where(f => f.Status == StorageFileStatus.Deleted);
        // Non-admin users empty their own trash only. Admins also purge only
        // their own by default — nuking every user's trash needs an explicit
        // ?scope=all switch.
        query = query.Where(f => f.OwnerId == me.Id);
        var ids = await query.Select(f => f.Id).ToListAsync(ct);
        var purgedCount = await HttpContext.RequestServices.GetRequiredService<IFilePurgeService>().PurgeAsync(ids, ct);
        TempData["Notice"] = string.Format(_l["notice.purged_many"].Value, purgedCount);
        return RedirectToAction(nameof(Index));
    }

    // ── JSON API used by the iOS app ────────────────────────────────────
    public record TrashItemDto(Guid Id, string Name, long SizeBytes, string ContentType,
        DateTimeOffset? DeletedAt, string? OwnerName);

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = "ApiUser")]
    [HttpGet("/api/v1/trash")]
    public async Task<IActionResult> ApiList(CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var query = _db.Files.Where(f => f.Status == StorageFileStatus.Deleted);
        if (me.Role != UserRole.Admin) query = query.Where(f => f.OwnerId == me.Id);
        var rows = await query.Include(f => f.Owner)
            .OrderByDescending(f => f.DeletedAt)
            .Select(f => new TrashItemDto(f.Id, f.Name, f.SizeBytes, f.ContentType, f.DeletedAt, f.Owner.DisplayName))
            .ToListAsync(ct);
        return Ok(rows);
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = "ApiUser")]
    [HttpPost("/api/v1/trash/{id:guid}/restore")]
    public async Task<IActionResult> ApiRestore(Guid id, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { id }, ct);
        if (file is null) return NotFound();
        if (me.Role != UserRole.Admin && file.OwnerId != me.Id) return Forbid();
        if (file.Status != StorageFileStatus.Deleted) return BadRequest();
        file.Status = StorageFileStatus.Ready;
        file.DeletedAt = null;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = "ApiUser")]
    [HttpPost("/api/v1/trash/{id:guid}/purge")]
    public async Task<IActionResult> ApiPurge(Guid id, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { id }, ct);
        if (file is null) return NotFound();
        if (me.Role != UserRole.Admin && file.OwnerId != me.Id) return Forbid();
        // v1.12.28 (Codecheck 2): endgültig löschen nur aus dem Papierkorb (vorher auch aktive Dateien).
        if (file.Status != StorageFileStatus.Deleted) return Problem(statusCode: 409, title: "Datei liegt nicht im Papierkorb.");
        // v1.12.25 (Z8): gemeinsamer Lösch-Dienst — vorher ohne abhängige Zeilen
        // (FK-Fehler bei freigegebenen/favorisierten Dateien) und ohne Links/Versionen.
        await HttpContext.RequestServices.GetRequiredService<IFilePurgeService>().PurgeAsync(new[] { file.Id }, ct);
        return NoContent();
    }
}
