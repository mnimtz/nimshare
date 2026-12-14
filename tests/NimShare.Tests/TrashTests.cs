using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NimShare.Api.Services;
using NimShare.Core.Entities;

namespace NimShare.Tests;

public class TrashTests
{
    private static async Task<StorageFile> DeletedFileWithEverythingAsync(NimShareFactory f, Guid ownerId, int daysAgo)
    {
        var file = await f.CreateFileAsync(ownerId, "alt.pdf");
        await f.CreateLinkAsync(ownerId, file.Id, "link-" + file.Id.ToString("N")[..8]);
        f.Blobs.Blobs[file.BlobPath] = (new byte[] { 1 }, "application/pdf");
        f.Blobs.Blobs[$"thumbs/{file.Id:N}/400.jpg"] = (new byte[] { 1 }, "image/jpeg");
        await f.WithDbAsync(async db =>
        {
            var row = await db.Files.SingleAsync(x => x.Id == file.Id);
            row.Status = StorageFileStatus.Deleted;
            row.DeletedAt = DateTimeOffset.UtcNow.AddDays(-daysAgo);
            db.UserFavorites.Add(new UserFavorite { UserId = ownerId, FileId = file.Id });
            db.StorageFileVersions.Add(new StorageFileVersion
            {
                FileId = file.Id, VersionNumber = 1, BlobPath = file.BlobPath + ".v1", CreatedByUserId = ownerId,
            });
            return await db.SaveChangesAsync();
        });
        f.Blobs.Blobs[file.BlobPath + ".v1"] = (new byte[] { 1 }, "application/pdf");
        return file;
    }

    [Fact]
    public async Task App_Purge_loescht_Datei_mit_Link_Favorit_und_Version_komplett()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("trash@nimshare.test");
        var file = await DeletedFileWithEverythingAsync(f, u.Id, 1);
        var c = await f.LoginAsync("trash@nimshare.test");
        var res = await c.PostAsync($"/api/v1/trash/{file.Id}/purge", null);
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal(0, await f.WithDbAsync(db => db.Files.CountAsync()));
        Assert.Equal(0, await f.WithDbAsync(db => db.ShareLinks.CountAsync()));
        Assert.Empty(f.Blobs.Blobs);
    }

    [Fact]
    public async Task Papierkorb_Frist_loescht_nur_alte_Dateien()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("trash@nimshare.test");
        var old = await DeletedFileWithEverythingAsync(f, u.Id, 40);
        var fresh = await DeletedFileWithEverythingAsync(f, u.Id, 5);
        var purged = await f.Services.GetRequiredService<TrashRetentionService>().RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, purged);
        var left = await f.WithDbAsync(db => db.Files.Select(x => x.Id).ToListAsync());
        Assert.Equal(new[] { fresh.Id }, left);
        Assert.False(f.Blobs.Blobs.ContainsKey(old.BlobPath + ".v1"));
        Assert.True(f.Blobs.Blobs.ContainsKey(fresh.BlobPath));
    }
}

public class AbandonedUploadTests
{
    [Fact]
    public async Task Abgebrochene_Uploads_werden_nach_einem_Tag_entfernt()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("pending@nimshare.test");
        var old = await f.CreateFileAsync(u.Id, "alt.bin");
        var fresh = await f.CreateFileAsync(u.Id, "neu.bin");
        await f.WithDbAsync(async db =>
        {
            foreach (var row in await db.Files.ToListAsync()) row.Status = StorageFileStatus.Pending;
            (await db.Files.SingleAsync(x => x.Id == old.Id)).CreatedAt = DateTimeOffset.UtcNow.AddDays(-2);
            return await db.SaveChangesAsync();
        });
        var n = await f.Services.GetRequiredService<TrashRetentionService>().PurgeAbandonedUploadsAsync(CancellationToken.None);
        Assert.Equal(1, n);
        Assert.Equal(new[] { fresh.Id }, await f.WithDbAsync(db => db.Files.Select(x => x.Id).ToListAsync()));
    }
}
