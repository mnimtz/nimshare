using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NimShare.Api.Services;
using NimShare.Core.Entities;

namespace NimShare.Tests;

// v1.12.28: Die Kontolöschung brach mit einem Fremdschlüssel-Fehler ab
// (ActivityEvent.ActorUserId = Guid.Empty), nachdem die Blobs schon gelöscht
// waren. Übrig blieben Nutzer und Dateien ohne Inhalt.
public class AccountDeletionTests
{
    [Fact]
    public async Task Kontoloeschung_raeumt_alles_ab_auch_Verweise_anderer_Nutzer()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("weg@nimshare.test");
        var other = await f.CreateUserAsync("bleibt@nimshare.test");
        var file = await f.CreateFileAsync(u.Id, "vertrag.pdf");
        var otherFile = await f.CreateFileAsync(other.Id, "fremd.txt");
        await f.CreateLinkAsync(u.Id, file.Id, "link-weg");
        f.Blobs.Blobs[file.BlobPath] = (new byte[] { 1 }, "application/pdf");
        f.Blobs.Blobs[file.BlobPath + ".v1"] = (new byte[] { 1 }, "application/pdf");

        await f.WithDbAsync(async db =>
        {
            db.ActivityEvents.Add(new ActivityEvent { ActorUserId = u.Id, FileId = file.Id, Summary = "hochgeladen" });
            db.StorageFileVersions.Add(new StorageFileVersion { FileId = file.Id, VersionNumber = 1, BlobPath = file.BlobPath + ".v1", CreatedByUserId = u.Id });
            // Er hat eine Version an der Datei eines anderen angelegt.
            db.StorageFileVersions.Add(new StorageFileVersion { FileId = otherFile.Id, VersionNumber = 1, BlobPath = otherFile.BlobPath + ".v1", CreatedByUserId = u.Id });
            // Ein anderer Nutzer hat seine Datei als Favorit und bekommt sie direkt geteilt.
            db.UserFavorites.Add(new UserFavorite { UserId = other.Id, FileId = file.Id });
            db.DirectShares.Add(new DirectShare { FileId = file.Id, SharedByUserId = u.Id, TargetUserId = other.Id });
            db.SignatureRequests.Add(new SignatureRequest { SourceFileId = file.Id, InitiatorUserId = u.Id, Title = "x" });
            return await db.SaveChangesAsync();
        });

        using (var scope = f.Services.CreateScope())
        {
            var res = await scope.ServiceProvider.GetRequiredService<IUserDeletionService>().DeleteAsync(u.Id);
            Assert.Equal(1, res.FilesDeleted);
        }

        Assert.Equal(0, await f.WithDbAsync(db => db.Users.CountAsync(x => x.Id == u.Id)));
        Assert.Equal(0, await f.WithDbAsync(db => db.Files.CountAsync(x => x.Id == file.Id)));
        Assert.Equal(0, await f.WithDbAsync(db => db.UserFavorites.CountAsync(x => x.FileId == file.Id)));
        Assert.Equal(0, await f.WithDbAsync(db => db.ActivityEvents.CountAsync(x => x.ActorUserId == u.Id)));
        Assert.Equal(other.Id, await f.WithDbAsync(db => db.StorageFileVersions.Where(v => v.FileId == otherFile.Id).Select(v => v.CreatedByUserId).SingleAsync()));
        Assert.Equal(1, await f.WithDbAsync(db => db.Users.CountAsync(x => x.Id == other.Id)));
        Assert.False(f.Blobs.Blobs.ContainsKey(file.BlobPath));
        Assert.False(f.Blobs.Blobs.ContainsKey(file.BlobPath + ".v1"));
    }

    [Fact]
    public async Task Konto_loeschen_ueber_API_liefert_Erfolg()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("api-weg@nimshare.test");
        var file = await f.CreateFileAsync(u.Id, "a.txt");
        await f.WithDbAsync(async db =>
        {
            db.ActivityEvents.Add(new ActivityEvent { ActorUserId = u.Id, FileId = file.Id, Summary = "x" });
            return await db.SaveChangesAsync();
        });
        var c = await f.LoginAsync("api-weg@nimshare.test");
        var r = await c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/me")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { password = "Test-Passwort-123" }),
        });
        Assert.True(r.IsSuccessStatusCode, $"Status {(int)r.StatusCode}");
        Assert.Equal(0, await f.WithDbAsync(db => db.Users.CountAsync(x => x.Id == u.Id)));
    }

    [Fact]
    public async Task Admin_loescht_Benutzer_mit_Daten_ueber_API()
    {
        using var f = new NimShareFactory();
        await f.CreateUserAsync("chef@nimshare.test", UserRole.Admin);
        var u = await f.CreateUserAsync("mitdaten@nimshare.test");
        var file = await f.CreateFileAsync(u.Id, "a.txt");
        await f.CreateLinkAsync(u.Id, file.Id, "link-admin-del");
        var c = await f.LoginAsync("chef@nimshare.test");
        var r = await c.DeleteAsync($"/api/v1/users/{u.Id}");
        Assert.True(r.IsSuccessStatusCode, $"Status {(int)r.StatusCode}");
        Assert.Equal(0, await f.WithDbAsync(db => db.Users.CountAsync(x => x.Id == u.Id)));
        Assert.Equal(0, await f.WithDbAsync(db => db.Files.CountAsync(x => x.Id == file.Id)));
    }
}
