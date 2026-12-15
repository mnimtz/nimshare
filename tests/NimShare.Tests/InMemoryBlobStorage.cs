using System.Collections.Concurrent;
using NimShare.Api.Services;

namespace NimShare.Tests;

/// <summary>Blob-Speicher im Arbeitsspeicher für Tests (kein Azure/Azurite nötig).</summary>
public sealed class InMemoryBlobStorage : IBlobStorageService
{
    public ConcurrentDictionary<string, (byte[] Data, string ContentType)> Blobs { get; } = new();

    public Task EnsureContainerAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task EnsureCorsAsync(CancellationToken ct = default) => Task.CompletedTask;
    public UploadTicket CreateUploadTicket(string blobPath, TimeSpan? ttl = null)
        => new(new Uri("https://blob.test/" + blobPath), "PUT", DateTimeOffset.UtcNow.AddMinutes(15));
    public string StorageOrigin => "https://blob.test";
    public Uri CreateDownloadSas(string blobPath, string originalFilename, string contentType, TimeSpan? ttl = null)
        => new("https://blob.test/" + blobPath + "?download");
    public Uri CreateInlineSas(string blobPath, string contentType, TimeSpan? ttl = null)
        => new("https://blob.test/" + blobPath + "?inline");
    public Task<(bool Exists, long SizeBytes, string? ContentType)> ProbeAsync(string blobPath, CancellationToken ct = default)
        => Task.FromResult(Blobs.TryGetValue(blobPath, out var b) ? (true, (long)b.Data.Length, (string?)b.ContentType) : (false, 0L, (string?)null));
    public Task DeleteAsync(string blobPath, CancellationToken ct = default) { Blobs.TryRemove(blobPath, out _); return Task.CompletedTask; }
    public async Task DownloadToAsync(string blobPath, Stream destination, CancellationToken ct = default)
    {
        if (!Blobs.TryGetValue(blobPath, out var b)) throw new FileNotFoundException(blobPath);
        await destination.WriteAsync(b.Data, ct);
    }
    public Task CopyAsync(string sourcePath, string destPath, CancellationToken ct = default)
    { Blobs[destPath] = Blobs[sourcePath]; return Task.CompletedTask; }
    public async Task UploadFromStreamAsync(string blobPath, Stream source, string contentType, CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await source.CopyToAsync(ms, ct);
        Blobs[blobPath] = (ms.ToArray(), contentType);
    }
    public Task<bool> ExistsAsync(string blobPath, CancellationToken ct = default) => Task.FromResult(Blobs.ContainsKey(blobPath));
}
