using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Tests;

// v1.12.28: Regressionstests zu Befunden aus dem zweiten Codecheck.
public class Codecheck2Tests
{
    private static async Task<(Guid a, Guid b)> TwoPersonalFoldersAsync(NimShareFactory f, Guid userId)
    {
        using var scope = f.Services.CreateScope();
        var fs = scope.ServiceProvider.GetRequiredService<IFolderService>();
        var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
        var me = await db.Users.SingleAsync(x => x.Id == userId);
        var root = await fs.GetOrCreateRootAsync(FileScope.Personal, userId, null, me);
        var a = await fs.CreateChildAsync(root, "A", me);
        var b = await fs.CreateChildAsync(root, "B", me);
        return (a.Id, b.Id);
    }

    [Fact]
    public async Task Ordner_mit_Datei_im_Papierkorb_und_Link_laesst_sich_loeschen()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("ordner@nimshare.test");
        var (a, b) = await TwoPersonalFoldersAsync(f, u.Id);
        var trashed = await f.CreateFileAsync(u.Id, "alt.txt");
        var live = await f.CreateFileAsync(u.Id, "neu.txt");
        await f.WithDbAsync(async db =>
        {
            var x = await db.Files.SingleAsync(z => z.Id == trashed.Id);
            x.FolderId = a; x.Status = StorageFileStatus.Deleted; x.DeletedAt = DateTimeOffset.UtcNow;
            var y = await db.Files.SingleAsync(z => z.Id == live.Id);
            y.FolderId = b;
            db.ShareLinks.Add(new ShareLink { OwnerId = u.Id, FolderId = a, Slug = "ordner-link-a" });
            return await db.SaveChangesAsync();
        });
        var c = await f.LoginAsync("ordner@nimshare.test");

        var r1 = await c.DeleteAsync($"/api/v1/folders/{a}");
        Assert.True(r1.IsSuccessStatusCode, $"A: {(int)r1.StatusCode}");
        var r2 = await c.DeleteAsync($"/api/v1/folders/{b}?force=true");
        Assert.True(r2.IsSuccessStatusCode, $"B: {(int)r2.StatusCode}");

        // Beide Dateien liegen im Papierkorb und hängen an der Bibliotheks-Wurzel, nicht an null.
        var rows = await f.WithDbAsync(db => db.Files.Where(z => z.Id == trashed.Id || z.Id == live.Id).ToListAsync());
        Assert.All(rows, r => Assert.NotNull(r.FolderId));
        Assert.All(rows, r => Assert.Equal(StorageFileStatus.Deleted, r.Status));
    }

    [Fact]
    public async Task Purge_einer_aktiven_Datei_wird_abgelehnt()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("purge@nimshare.test");
        var file = await f.CreateFileAsync(u.Id, "aktiv.txt");
        var c = await f.LoginAsync("purge@nimshare.test");
        var r = await c.PostAsync($"/api/v1/trash/{file.Id}/purge", null);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(1, await f.WithDbAsync(db => db.Files.CountAsync(z => z.Id == file.Id)));
    }

    [Fact]
    public void Weitergeleiteter_Beteiligter_blockiert_den_Abschluss_nicht()
    {
        var weitergeleitet = new SignatureParticipant
        {
            Role = SignatureParticipantRole.Signer, Status = SignatureParticipantStatus.Declined,
            DeclinedReason = "reassigned to b@beispiel.de",
        };
        var abgelehnt = new SignatureParticipant
        {
            Role = SignatureParticipantRole.Signer, Status = SignatureParticipantStatus.Declined,
            DeclinedReason = "keine Zeit",
        };
        var viewer = new SignatureParticipant { Role = SignatureParticipantRole.Viewer, Status = SignatureParticipantStatus.Viewed };
        Assert.True(SignatureCompletion.IsDone(weitergeleitet));
        Assert.False(SignatureCompletion.IsDone(abgelehnt));
        Assert.True(SignatureCompletion.IsDone(viewer));
    }

    [Fact]
    public async Task Aktives_2FA_laesst_sich_nicht_ohne_Deaktivieren_ersetzen()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("totp@nimshare.test");
        var c = await f.LoginAsync("totp@nimshare.test");
        await f.WithDbAsync(async db =>
        {
            var me = await db.Users.SingleAsync(x => x.Id == u.Id);
            me.TotpEnabled = true; me.TotpSecret = "JBSWY3DPEHPK3PXP";
            return await db.SaveChangesAsync();
        });
        var r = await c.PostAsJsonAsync("/api/v1/2fa/setup/verify", new { secret = "KRSXG5DSNFXGOIDB", code = "000000" });
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("JBSWY3DPEHPK3PXP", await f.WithDbAsync(db => db.Users.Where(x => x.Id == u.Id).Select(x => x.TotpSecret).SingleAsync()));
    }
}
