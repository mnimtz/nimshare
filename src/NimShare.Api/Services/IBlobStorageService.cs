namespace NimShare.Api.Services;

public interface IBlobStorageService
{
    /// <summary>
    /// Herkunft (Schema, Host, Port) des Blob-Speichers, auf den Download-Links weiterleiten.
    /// Gehört in die CSP-Regel form-action: Formular-Downloads leiten dorthin weiter (v1.12.31).
    /// </summary>
    string StorageOrigin => "";

    /// <summary>
    /// Creates the container if it doesn't exist yet. Idempotent — safe to call on every startup.
    /// </summary>
    Task EnsureContainerAsync(CancellationToken ct = default);

    /// <summary>
    /// v1.10.166 — Setzt CORS-Regeln am Storage-Account so, dass Browser-
    /// Uploads via SAS-PUT von beliebigen HTTPS-Origins durchgehen (Custom-
    /// Domains, mehrere Instanzen). Ohne diese Regel scheitert der Preflight
    /// und der PUT wird im Browser vor Response geblockt („CORS/Netzwerk").
    /// Idempotent + best-effort — Fehler werden geloggt, App-Start läuft weiter.
    /// </summary>
    Task EnsureCorsAsync(CancellationToken ct = default);

    /// <summary>
    /// Returns a write-SAS URL for a specific blob path. TTL is short (default 30 min) to give
    /// the client time to upload chunked but not much longer.
    /// </summary>
    UploadTicket CreateUploadTicket(string blobPath, TimeSpan? ttl = null);

    /// <summary>
    /// Returns a read-SAS URL for a specific blob, with response headers overridden so the
    /// browser prompts a download with the original filename and content-type.
    /// </summary>
    Uri CreateDownloadSas(string blobPath, string originalFilename, string contentType, TimeSpan? ttl = null);

    /// <summary>Read-SAS with Content-Disposition: inline (browser renders, doesn't force download).</summary>
    Uri CreateInlineSas(string blobPath, string contentType, TimeSpan? ttl = null);

    /// <summary>Returns true if the blob exists and its size in bytes. Used at upload completion.</summary>
    Task<(bool Exists, long SizeBytes, string? ContentType)> ProbeAsync(string blobPath, CancellationToken ct = default);

    /// <summary>Deletes a blob (idempotent — missing blob is not an error).</summary>
    Task DeleteAsync(string blobPath, CancellationToken ct = default);

    /// <summary>Streams the blob content to <paramref name="destination"/> — used for the ZIP folder download.</summary>
    Task DownloadToAsync(string blobPath, Stream destination, CancellationToken ct = default);

    /// <summary>Server-side copy from one blob path to another within the same container.</summary>
    Task CopyAsync(string sourcePath, string destPath, CancellationToken ct = default);

    /// <summary>v1.10.70: Upload a stream to a specific blob path (overwrite if exists).
    /// Used by OfficePreviewService to cache LibreOffice-rendered PDFs.</summary>
    Task UploadFromStreamAsync(string blobPath, Stream source, string contentType, CancellationToken ct = default);

    /// <summary>v1.10.70: Existence check without downloading the blob content.</summary>
    Task<bool> ExistsAsync(string blobPath, CancellationToken ct = default);
}

public record UploadTicket(Uri UploadUrl, string Method, DateTimeOffset ExpiresAt);
