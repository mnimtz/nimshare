using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Controllers;

/// <summary>
/// Per-file version history: list, upload-new-version, restore. The current
/// version lives at StorageFile.BlobPath; older versions live at
/// users/{ownerId}/{fileId}/versions/{n}/{name}. Retention is per-file
/// (StorageFile.KeepVersions, default 10).
/// </summary>
[ApiController]
[Route("api/v1/files/{fileId:guid}/versions")]
[Authorize(Policy = "ApiUser")]
public class FileVersionsController : ControllerBase
{
    private readonly NimShareDbContext _db;
    private readonly IBlobStorageService _blobs;
    private readonly ICurrentUserService _users;
    private readonly IFileAccessService _access;

    public FileVersionsController(NimShareDbContext db, IBlobStorageService blobs,
        ICurrentUserService users, IFileAccessService access)
    {
        _db = db; _blobs = blobs; _users = users; _access = access;
    }

    public record VersionDto(Guid Id, int VersionNumber, long SizeBytes, string ContentType,
        string CreatedByName, DateTimeOffset CreatedAt, bool IsCurrent);
    public record NewVersionResponse(Guid VersionId, int VersionNumber, string UploadUrl, DateTimeOffset ExpiresAt);

    [HttpGet]
    public async Task<IActionResult> List(Guid fileId, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { fileId }, ct);
        if (file is null) return NotFound();
        if (!await _access.CanReadAsync(me, file, ct)) return Forbid();

        var versions = await _db.StorageFileVersions
            .Where(v => v.FileId == fileId)
            .Include(v => v.CreatedByUser)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new VersionDto(v.Id, v.VersionNumber, v.SizeBytes, v.ContentType,
                v.CreatedByUser!.DisplayName, v.CreatedAt, v.VersionNumber == file.VersionNumber))
            .ToListAsync(ct);
        return Ok(versions);
    }

    public record NewVersionRequest(string ContentType, long SizeBytes);

    [HttpPost]
    public async Task<IActionResult> InitNewVersion(Guid fileId, [FromBody] NewVersionRequest req, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { fileId }, ct);
        if (file is null) return NotFound();
        // Whoever can delete may also replace bytes (owners, admins, group
        // managers, write-grant recipients).
        if (!await _access.CanDeleteAsync(me, file, ct)) return Forbid();
        // v1.12.28 (Codecheck 2): Solange eine Signaturanfrage auf dieser Datei läuft, keine
        // neue Version — sonst setzt der Abschluss die Unterschriften auf einen anderen Inhalt.
        if (await _db.SignatureRequests.AnyAsync(r => (r.SourceFileId == fileId || r.FinalFileId == fileId)
                && (r.Status == SignatureRequestStatus.Sent || r.Status == SignatureRequestStatus.Completed), ct))
            return Problem(statusCode: 409, title: "File is part of a signature request and cannot be replaced.");

        // Quota gilt nur für Personal-Scope (v1.10.24). Versions einer
        // Public/Group-Datei liegen im gemeinsamen Speicher → keine Prüfung.
        if (file.Scope == FileScope.Personal)
        {
            var usedPersonal = await _db.Files.Where(f => f.OwnerId == file.OwnerId
                    && f.Scope == FileScope.Personal
                    && f.Status != StorageFileStatus.Deleted)
                .SumAsync(f => (long?)f.SizeBytes, ct) ?? 0;
            var extra = req.SizeBytes - file.SizeBytes;
            if (extra > 0)
            {
                var owner = await _db.Users.FindAsync(new object[] { file.OwnerId }, ct);
                if (owner is not null && usedPersonal + extra > owner.QuotaBytes)
                    return Problem(statusCode: 413, title: "Quota exceeded.");
            }
        }

        // Freeze the current bytes into a versioned path — the caller uploads
        // the NEW bytes over the current blob path so it stays the "current".
        var nextNo = file.VersionNumber + 1;
        var currentPath = $"users/{file.OwnerId:N}/{file.Id:N}/versions/{file.VersionNumber}/{Sanitise(file.Name)}";
        await _blobs.CopyAsync(file.BlobPath, currentPath, ct);

        var snapshot = new StorageFileVersion
        {
            FileId = file.Id, VersionNumber = file.VersionNumber,
            BlobPath = currentPath, SizeBytes = file.SizeBytes,
            ContentType = file.ContentType, Sha256 = file.Sha256,
            CreatedByUserId = file.OwnerId, CreatedAt = file.CreatedAt,
        };
        _db.StorageFileVersions.Add(snapshot);

        file.VersionNumber = nextNo;
        file.SizeBytes = req.SizeBytes;
        file.ContentType = req.ContentType;
        // v1.10.191: Bytes am BlobPath werden gleich ersetzt → gecachte Thumbs
        // zeigen sonst für immer das ALTE Bild (Landing rendert rein DB-
        // getrieben, der Worker fasst geflaggte Files nie wieder an).
        file.ThumbsReadyAt = null;
        try { await _blobs.DeleteAsync($"thumbs/{file.Id:N}/400.jpg", ct); } catch { }
        try { await _blobs.DeleteAsync($"thumbs/{file.Id:N}/1600.jpg", ct); } catch { }
        await _db.SaveChangesAsync(ct);
        await InvalidateAlbumZipsAsync(file.FolderId, ct);

        var ticket = _blobs.CreateUploadTicket(file.BlobPath);
        return Ok(new NewVersionResponse(snapshot.Id, snapshot.VersionNumber,
            ticket.UploadUrl.ToString(), ticket.ExpiresAt));
    }

    [HttpPost("{versionId:guid}/restore")]
    public async Task<IActionResult> Restore(Guid fileId, Guid versionId, CancellationToken ct)
    {
        var me = await _users.GetOrProvisionAsync(User, ct);
        var file = await _db.Files.FindAsync(new object[] { fileId }, ct);
        if (file is null) return NotFound();
        if (!await _access.CanDeleteAsync(me, file, ct)) return Forbid();

        var v = await _db.StorageFileVersions.SingleOrDefaultAsync(x => x.Id == versionId && x.FileId == fileId, ct);
        if (v is null) return NotFound();

        // Snapshot the current bytes then copy the target version onto the current blob path.
        var nextNo = file.VersionNumber + 1;
        var frozenPath = $"users/{file.OwnerId:N}/{file.Id:N}/versions/{file.VersionNumber}/{Sanitise(file.Name)}";
        await _blobs.CopyAsync(file.BlobPath, frozenPath, ct);
        _db.StorageFileVersions.Add(new StorageFileVersion
        {
            FileId = file.Id, VersionNumber = file.VersionNumber,
            BlobPath = frozenPath, SizeBytes = file.SizeBytes,
            ContentType = file.ContentType, Sha256 = file.Sha256,
            CreatedByUserId = file.OwnerId, CreatedAt = file.CreatedAt,
        });
        await _blobs.CopyAsync(v.BlobPath, file.BlobPath, ct);
        file.SizeBytes = v.SizeBytes;
        file.ContentType = v.ContentType;
        file.VersionNumber = nextNo;
        // v1.10.191: Bytes wurden ersetzt → Thumb-Cache + Flag invalidieren
        // (siehe InitNewVersion). Der Worker baut beim nächsten Enqueue neu.
        file.ThumbsReadyAt = null;
        try { await _blobs.DeleteAsync($"thumbs/{file.Id:N}/400.jpg", ct); } catch { }
        try { await _blobs.DeleteAsync($"thumbs/{file.Id:N}/1600.jpg", ct); } catch { }
        await _db.SaveChangesAsync(ct);
        await InvalidateAlbumZipsAsync(file.FolderId, ct);
        return NoContent();
    }

    // v1.11.62: InitNewVersion/Restore ersetzen die Bytes am BESTEHENDEN
    // BlobPath (gleiche File-Id) — anders als ein normaler Upload wird das
    // hier von KEINEM bestehenden Trigger erfasst, der das vorgebaute
    // Album-ZIP für öffentliche Ordner-Links invalidiert (der lief bisher
    // nur bei neuen/gelöschten Dateien, siehe FilesController.Complete).
    // Marcus's Frage: "wird das im ZIP berücksichtigt, oder ist im ZIP noch
    // das alte File?" — ohne diesen Fix: noch das alte File, bis der Link
    // abläuft oder jemand sonst was in den Ordner hochlädt.
    private async Task InvalidateAlbumZipsAsync(Guid? folderId, CancellationToken ct)
    {
        if (folderId is null) return;
        var linkIds = await _db.ShareLinks
            .Where(l => l.FolderId == folderId)
            .Select(l => l.Id).ToListAsync(ct);
        if (linkIds.Count == 0) return;
        var zc = HttpContext.RequestServices.GetRequiredService<IAlbumZipCache>();
        foreach (var lid in linkIds)
            _ = zc.DeleteAsync(lid, CancellationToken.None);
    }

    private static string Sanitise(string name) =>
        string.Concat(name.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'));
}
