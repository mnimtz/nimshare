using Microsoft.EntityFrameworkCore;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Services;

/// <summary>
/// v1.10.82: App-Store-Blocker — Apple Guideline 5.1.1(v) verlangt seit
/// Juni 2022 dass jede App mit Account-Erstellung auch Account-Löschung
/// IN-APP anbietet. "Nur im Web" reicht NICHT für Review-Approval.
///
/// Diese Klasse räumt einen User + alle seine Daten sauber ab:
///   • StorageFiles (Blob + DB row + Version-Blobs)
///   • Persönliche Assets: Contacts, ApiTokens, Webhooks, EmailTemplates,
///     LandingTemplates (nur Personal — Global-Templates bleiben), FilePins,
///     UserFavorites, UserNotifications, SigningCertificates
///   • Ownership: Folders, ShareLinks, UploadRequests, CustomDomains,
///     DirectShares (SharedBy + Target), SignatureRequests (Initiator)
///   • Membership: GroupMemberships, Invitations (InvitedBy)
///   • Avatar-Blob
///   • Wiki-Pages (Owner)
///
/// SignatureParticipants sind email-linked (nicht user-linked) und bleiben
/// als Audit-Trail stehen — DSGVO-konform, weil sie den forensischen Nachweis
/// der Signatur belegen (Art. 6(1)(f) berechtigtes Interesse).
///
/// v1.12.28: ActivityEvents, deren Actor der User war, werden gelöscht. Vorher
/// wurde ActorUserId auf Guid.Empty gesetzt; das verletzte den Fremdschlüssel,
/// die Löschung brach mit 500 ab, nachdem die Blobs schon weg waren. Jetzt
/// laufen alle Datenbank-Änderungen in einer Transaktion, und Blobs werden erst
/// nach erfolgreichem Commit gelöscht. Abhängige Zeilen anderer Nutzer, die auf
/// Dateien/Ordner/den User verweisen (Links, Freigaben, Favoriten, Versionen,
/// Ordner-Ausnahmen, Signaturanfragen auf seine Dateien), werden mit aufgeräumt.
/// </summary>
public interface IUserDeletionService
{
    Task<UserDeletionResult> DeleteAsync(Guid userId, CancellationToken ct = default);
}

public sealed record UserDeletionResult(
    int FilesDeleted,
    long BytesFreed,
    int BlobDeleteFailures);

public class UserDeletionService : IUserDeletionService
{
    private readonly NimShareDbContext _db;
    private readonly IBlobStorageService _blobs;
    private readonly ILogger<UserDeletionService> _log;

    public UserDeletionService(NimShareDbContext db, IBlobStorageService blobs,
        ILogger<UserDeletionService> log)
    {
        _db = db; _blobs = blobs; _log = log;
    }

    public async Task<UserDeletionResult> DeleteAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return new UserDeletionResult(0, 0, 0);

        _log.LogWarning("Account-Löschung startet für User {Id}", user.Id);

        var files = await _db.Files.Where(f => f.OwnerId == userId).ToListAsync(ct);
        var fileIds = files.Select(f => f.Id).ToList();
        var folderIds = await _db.Folders.Where(f => f.OwnerUserId == userId).Select(f => f.Id).ToListAsync(ct);
        var versions = await _db.StorageFileVersions.Where(v => fileIds.Contains(v.FileId)).ToListAsync(ct);

        // Blob-Pfade merken; gelöscht wird erst nach dem Commit.
        var blobPaths = versions.Select(v => v.BlobPath)
            .Concat(files.Select(f => f.BlobPath))
            .Concat(fileIds.SelectMany(id => new[] { $"thumbs/{id:N}/400.jpg", $"thumbs/{id:N}/1600.jpg" }))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct()
            .ToList();
        if (!string.IsNullOrWhiteSpace(user.AvatarUrl) && user.AvatarUrl.StartsWith("/avatars/", StringComparison.OrdinalIgnoreCase))
            blobPaths.Add(user.AvatarUrl.TrimStart('/'));
        long freed = files.Sum(f => f.SizeBytes);

        await using (var tx = await _db.Database.BeginTransactionAsync(ct))
        {
            // 1) Signaturanfragen des Users und alle auf seine Dateien (Felder/Teilnehmer per Cascade)
            var sigReqs = await _db.SignatureRequests
                .Where(r => r.InitiatorUserId == userId || fileIds.Contains(r.SourceFileId)
                            || (r.FinalFileId != null && fileIds.Contains(r.FinalFileId.Value)))
                .ToListAsync(ct);
            var sigIds = sigReqs.Select(r => r.Id).ToList();
            _db.SignatureAudits.RemoveRange(await _db.SignatureAudits.Where(a => sigIds.Contains(a.RequestId)).ToListAsync(ct));
            _db.SignatureFields.RemoveRange(await _db.SignatureFields.Where(x => sigIds.Contains(x.RequestId)).ToListAsync(ct));
            _db.SignatureParticipants.RemoveRange(await _db.SignatureParticipants.Where(x => sigIds.Contains(x.RequestId)).ToListAsync(ct));
            _db.SignatureRequests.RemoveRange(sigReqs);
            await _db.SaveChangesAsync(ct);

            // 2) Alles, was auf seine Dateien/Ordner oder auf ihn verweist (auch Zeilen anderer Nutzer)
            _db.ShareLinks.RemoveRange(await _db.ShareLinks
                .Where(s => s.OwnerId == userId || (s.FileId != null && fileIds.Contains(s.FileId.Value))
                            || (s.FolderId != null && folderIds.Contains(s.FolderId.Value))).ToListAsync(ct));
            _db.DirectShares.RemoveRange(await _db.DirectShares
                .Where(d => d.SharedByUserId == userId || d.TargetUserId == userId
                            || (d.FileId != null && fileIds.Contains(d.FileId.Value))
                            || (d.FolderId != null && folderIds.Contains(d.FolderId.Value))).ToListAsync(ct));
            _db.UserFavorites.RemoveRange(await _db.UserFavorites
                .Where(f => f.UserId == userId || (f.FileId != null && fileIds.Contains(f.FileId.Value))
                            || (f.FolderId != null && folderIds.Contains(f.FolderId.Value))).ToListAsync(ct));
            _db.FilePins.RemoveRange(await _db.FilePins.Where(p => p.UserId == userId || fileIds.Contains(p.FileId)).ToListAsync(ct));
            _db.FileEmbeddings.RemoveRange(await _db.FileEmbeddings.Where(e => fileIds.Contains(e.FileId)).ToListAsync(ct));
            _db.UploadRequests.RemoveRange(await _db.UploadRequests
                .Where(u => u.OwnerId == userId || (u.TargetFolderId != null && folderIds.Contains(u.TargetFolderId.Value))).ToListAsync(ct));
            _db.FolderAccessOverrides.RemoveRange(await _db.FolderAccessOverrides
                .Where(o => o.TargetUserId == userId || o.CreatedByUserId == userId || folderIds.Contains(o.FolderId)).ToListAsync(ct));
            _db.ActivityEvents.RemoveRange(await _db.ActivityEvents.Where(a => a.ActorUserId == userId).ToListAsync(ct));

            // Versionen fremder Dateien, die er angelegt hat, gehören dem Datei-Besitzer.
            var foreignVersions = await _db.StorageFileVersions
                .Where(v => v.CreatedByUserId == userId && !fileIds.Contains(v.FileId))
                .Join(_db.Files, v => v.FileId, f => f.Id, (v, f) => new { v, f.OwnerId })
                .ToListAsync(ct);
            foreach (var x in foreignVersions) x.v.CreatedByUserId = x.OwnerId;

            // 3) Dateien und Versionen
            _db.StorageFileVersions.RemoveRange(versions);
            _db.Files.RemoveRange(files);

            // 4) Persönliche Daten
            _db.SigningCertificates.RemoveRange(await _db.SigningCertificates.Where(c => c.OwnerUserId == userId).ToListAsync(ct));
            _db.LandingTemplates.RemoveRange(await _db.LandingTemplates.Where(t => t.OwnerUserId == userId).ToListAsync(ct));
            _db.EmailTemplates.RemoveRange(await _db.EmailTemplates.Where(t => t.OwnerUserId == userId).ToListAsync(ct));
            _db.Contacts.RemoveRange(await _db.Contacts.Where(c => c.OwnerUserId == userId).ToListAsync(ct));
            _db.UserNotifications.RemoveRange(await _db.UserNotifications.Where(n => n.UserId == userId).ToListAsync(ct));
            _db.ApiTokens.RemoveRange(await _db.ApiTokens.Where(t => t.OwnerUserId == userId).ToListAsync(ct));
            _db.Webhooks.RemoveRange(await _db.Webhooks.Where(w => w.OwnerUserId == userId).ToListAsync(ct));
            _db.CustomDomains.RemoveRange(await _db.CustomDomains.Where(d => d.OwnerId == userId).ToListAsync(ct));
            _db.GroupMemberships.RemoveRange(await _db.GroupMemberships.Where(m => m.UserId == userId).ToListAsync(ct));
            _db.Invitations.RemoveRange(await _db.Invitations.Where(i => i.InvitedByUserId == userId).ToListAsync(ct));
            await _db.SaveChangesAsync(ct);

            // 5) Ordner (eigene Hierarchie; EF sortiert Kinder vor Eltern), dann der User
            _db.Folders.RemoveRange(await _db.Folders.Where(f => f.OwnerUserId == userId).ToListAsync(ct));
            _db.Users.Remove(user);
            await _db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        int blobFailures = 0;
        foreach (var path in blobPaths)
        {
            try { await _blobs.DeleteAsync(path, ct); }
            catch (Exception ex) { blobFailures++; _log.LogWarning(ex, "Blob {P} konnte nicht gelöscht werden", path); }
        }

        _log.LogWarning("Account-Löschung fertig für {Id}: {Files} Dateien, {Bytes} Bytes, {Fail} Blob-Fehler",
            userId, files.Count, freed, blobFailures);
        return new UserDeletionResult(files.Count, freed, blobFailures);
    }
}
