using System.IO.Compression;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (Z7): ZIP-Downloads direkt in die HTTP-Antwort streamen.
/// Vorher wurde das komplette Archiv erst in eine Temp-Datei gebaut und dann
/// ausgeliefert — bei großen Ordnern kam das erste Byte erst nach Minuten,
/// und Azure App Service bricht Anfragen ohne Antwort nach 230 s ab.
///
/// Beibehalten aus v1.10.143: ein einzelner unlesbarer Blob wird übersprungen
/// (Eintrag bleibt, Archiv bleibt gültig), und ist überhaupt KEINE Datei
/// lesbar, gibt es einen klaren Fehler, bevor das Streaming beginnt.
/// </summary>
public static class ZipStreaming
{
    /// <summary>Prüft vor dem Streamen, ob mindestens eine Datei existiert.</summary>
    public static async Task<bool> AnyReadableAsync(IBlobStorageService blobs,
        IEnumerable<string> blobPaths, CancellationToken ct)
    {
        foreach (var p in blobPaths.Take(5))
        {
            try { if ((await blobs.ProbeAsync(p, ct)).Exists) return true; }
            catch (OperationCanceledException) { throw; }
            catch { /* nächsten probieren */ }
        }
        return false;
    }

    public static async Task WriteAsync(HttpResponse response, string archiveName,
        IReadOnlyList<(string BlobPath, string EntryName, CompressionLevel Level)> items,
        IBlobStorageService blobs, ILogger log, CancellationToken ct)
    {
        // Teile von ZipArchive (Deflate-/Datendeskriptor-Flush beim Schließen
        // eines Eintrags) schreiben auch über die asynchrone API synchron.
        // Nur für diese Antwort erlauben.
        var bodyControl = response.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>();
        if (bodyControl is not null) bodyControl.AllowSynchronousIO = true;
        response.ContentType = "application/zip";
        response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = archiveName }.ToString();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var zip = await ZipArchive.CreateAsync(response.Body, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        int skipped = 0;
        foreach (var (blobPath, entryName, level) in items)
        {
            ct.ThrowIfCancellationRequested();
            // Fehlende Blobs VOR dem Anlegen des Eintrags erkennen und ganz
            // weglassen: ein Fehler bei offenem Eintrag lässt diesen in der
            // asynchronen ZIP-API offen, jeder weitere CreateEntry scheitert dann.
            bool exists;
            try { exists = (await blobs.ProbeAsync(blobPath, ct)).Exists; }
            catch (OperationCanceledException) { throw; }
            catch { exists = false; }
            if (!exists)
            {
                skipped++;
                log.LogWarning("ZIP: Blob {Blob} fehlt, übersprungen", blobPath);
                continue;
            }
            var name = Unique(ZipNames.Safe(entryName), used);
            var entry = zip.CreateEntry(name, level);
            // Ein Lesefehler MITTEN im Blob bricht die Antwort ab (das Archiv
            // wäre ohnehin unvollständig) — der Client sieht einen Abbruch statt
            // eines stillschweigend kaputten ZIPs.
            await using (var es = await entry.OpenAsync(ct))
                await blobs.DownloadToAsync(blobPath, es, ct);
        }
        if (skipped > 0)
            log.LogWarning("ZIP {Name}: {Skipped} von {Total} Dateien übersprungen", archiveName, skipped, items.Count);
    }

    private static string Unique(string desired, HashSet<string> used)
    {
        var name = desired; int n = 1;
        while (!used.Add(name))
        {
            var dir = Path.GetDirectoryName(desired)?.Replace('\\', '/');
            var ext = Path.GetExtension(desired);
            var stem = Path.GetFileNameWithoutExtension(desired);
            name = (string.IsNullOrEmpty(dir) ? "" : dir + "/") + $"{stem} ({++n}){ext}";
        }
        return name;
    }
}
