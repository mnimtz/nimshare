using Microsoft.EntityFrameworkCore;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (Z8): ein gemeinsamer Weg zum endgültigen Löschen von Dateien.
/// Vorher gab es drei Kopien (Web-Purge, Web-Papierkorb-Leeren, App-Purge)
/// mit unterschiedlichem Umfang:
/// <list type="bullet">
/// <item>Der App-Weg entfernte keine abhängigen Zeilen → Dateien mit
/// Freigabe/Favorit ließen sich aus der App nicht löschen (FK-Fehler).</item>
/// <item>Keiner entfernte Freigabe-Links (Restrict) → Dateien mit Link
/// ließen sich gar nicht endgültig löschen.</item>
/// <item>Blobs älterer Versionen blieben für immer im Speicher liegen.</item>
/// </list>
/// Dateien, die Quelle/Ergebnis eines Signaturvorgangs sind, werden nie
/// gelöscht (Nachweispflicht) und übersprungen.
/// </summary>
public interface IFilePurgeService
{
    /// <summary>Löscht die Dateien endgültig; liefert die Anzahl tatsächlich gelöschter.</summary>
    Task<int> PurgeAsync(IReadOnlyCollection<Guid> fileIds, CancellationToken ct = default);
}

public sealed class FilePurgeService : IFilePurgeService
{
    private readonly NimShareDbContext _db;
    private readonly IBlobStorageService _blobs;
    private readonly ILogger<FilePurgeService> _log;

    public FilePurgeService(NimShareDbContext db, IBlobStorageService blobs, ILogger<FilePurgeService> log)
    {
        _db = db; _blobs = blobs; _log = log;
    }

    public async Task<int> PurgeAsync(IReadOnlyCollection<Guid> fileIds, CancellationToken ct = default)
    {
        if (fileIds.Count == 0) return 0;
        var ids = fileIds.Distinct().ToList();

        // Signatur-Dokumente bleiben (Quelle und Endergebnis sind Nachweise).
        var signatureBound = await _db.SignatureRequests
            .Where(r => ids.Contains(r.SourceFileId) || (r.FinalFileId != null && ids.Contains(r.FinalFileId.Value)))
            .Select(r => new { r.SourceFileId, r.FinalFileId })
            .ToListAsync(ct);
        var keep = signatureBound.Select(x => x.SourceFileId)
            .Concat(signatureBound.Where(x => x.FinalFileId != null).Select(x => x.FinalFileId!.Value))
            .ToHashSet();
        if (keep.Count > 0)
            _log.LogInformation("Purge: {Count} Signatur-Dokument(e) übersprungen", keep.Count);
        ids = ids.Where(i => !keep.Contains(i)).ToList();
        if (ids.Count == 0) return 0;

        var files = await _db.Files.Where(f => ids.Contains(f.Id)).ToListAsync(ct);
        var versionPaths = await _db.StorageFileVersions
            .Where(v => ids.Contains(v.FileId))
            .Select(v => v.BlobPath)
            .ToListAsync(ct);

        _db.DirectShares.RemoveRange(_db.DirectShares.Where(s => s.FileId != null && ids.Contains(s.FileId!.Value)));
        _db.UserFavorites.RemoveRange(_db.UserFavorites.Where(f => f.FileId != null && ids.Contains(f.FileId!.Value)));
        _db.FileEmbeddings.RemoveRange(_db.FileEmbeddings.Where(e => ids.Contains(e.FileId)));
        // Freigabe-Links auf die Datei sind ohne Datei wertlos; Zugriffe und
        // Reaktionen hängen per Cascade daran.
        _db.ShareLinks.RemoveRange(_db.ShareLinks.Where(l => l.FileId != null && ids.Contains(l.FileId!.Value)));
        _db.Files.RemoveRange(files);
        await _db.SaveChangesAsync(ct);

        var blobPaths = files.Select(f => f.BlobPath)
            .Concat(versionPaths)
            .Concat(ids.SelectMany(id => new[] { $"thumbs/{id:N}/400.jpg", $"thumbs/{id:N}/1600.jpg" }))
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct();
        foreach (var p in blobPaths)
        {
            try { await _blobs.DeleteAsync(p, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { _log.LogWarning(ex, "Purge: Blob {Path} nicht gelöscht", p); }
        }
        return files.Count;
    }
}

/// <summary>
/// v1.12.25 (Z8): löst das Versprechen der Papierkorb-Seite ein ("liegen
/// 30 Tage im Papierkorb, bevor sie endgültig entfernt werden") — bisher
/// wurde nie automatisch geleert. Läuft alle 6 Stunden.
/// Frist über Trash:RetentionDays (Standard 30; 0 = aus).
/// </summary>
public sealed class TrashRetentionService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IConfiguration _cfg;
    private readonly ILogger<TrashRetentionService> _log;

    public TrashRetentionService(IServiceScopeFactory scopes, IConfiguration cfg, ILogger<TrashRetentionService> log)
    {
        _scopes = scopes; _cfg = cfg; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); } catch { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); await PurgeAbandonedUploadsAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { _log.LogWarning(ex, "Papierkorb-Aufräumen fehlgeschlagen"); }
            try { await Task.Delay(TimeSpan.FromHours(6), stoppingToken); } catch { return; }
        }
    }

    /// <summary>
    /// v1.12.25 (Z10): abgebrochene Uploads (Init ohne Complete) blieben für
    /// immer als "Pending"-Einträge stehen und zählten teils in die Quota.
    /// Nach 24 Stunden werden sie samt eventuell hochgeladener Bytes entfernt.
    /// </summary>
    public async Task<int> PurgeAbandonedUploadsAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        var pending = await db.Files
            .Where(f => f.Status == StorageFileStatus.Pending)
            .Select(f => new { f.Id, f.CreatedAt })
            .ToListAsync(ct);
        var due = pending.Where(p => p.CreatedAt < cutoff).Select(p => p.Id).ToList();
        if (due.Count == 0) return 0;
        var purged = 0;
        foreach (var batch in due.Chunk(100))
            purged += await scope.ServiceProvider.GetRequiredService<IFilePurgeService>().PurgeAsync(batch, ct);
        _log.LogInformation("Abgebrochene Uploads: {Count} Eintrag/Einträge entfernt", purged);
        return purged;
    }

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var days = _cfg.GetValue("Trash:RetentionDays", 30);
        if (days <= 0) return 0;
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
        // DateTimeOffset-Vergleiche übersetzt SQLite nicht zuverlässig → im Speicher filtern.
        var candidates = await db.Files
            .Where(f => f.Status == StorageFileStatus.Deleted && f.DeletedAt != null)
            .Select(f => new { f.Id, f.DeletedAt })
            .ToListAsync(ct);
        var due = candidates.Where(c => c.DeletedAt < cutoff).Select(c => c.Id).ToList();
        if (due.Count == 0) return 0;
        var purged = 0;
        foreach (var batch in due.Chunk(100))
            purged += await scope.ServiceProvider.GetRequiredService<IFilePurgeService>().PurgeAsync(batch, ct);
        _log.LogInformation("Papierkorb: {Count} Datei(en) älter als {Days} Tage endgültig gelöscht", purged, days);
        return purged;
    }
}
