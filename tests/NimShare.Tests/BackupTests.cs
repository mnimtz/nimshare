using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NimShare.Api.Services;
using NimShare.Core.Entities;

namespace NimShare.Tests;

public class BackupTests
{
    [Fact]
    public async Task Export_und_Restore_im_Rundlauf()
    {
        using var f = new NimShareFactory();
        var admin = await f.CreateUserAsync("admin@nimshare.test", UserRole.Admin);
        var file = await f.CreateFileAsync(admin.Id, "bericht.pdf");
        await f.CreateLinkAsync(admin.Id, file.Id, "rundlauf");

        using var ms = new MemoryStream();
        using (var scope = f.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IBackupService>().ExportToAsync(ms);
        Assert.True(ms.Length > 0);

        ms.Position = 0;
        using (var scope = f.Services.CreateScope())
        {
            var (tables, rows) = await scope.ServiceProvider.GetRequiredService<IBackupService>()
                .ImportAsync(ms, "admin@nimshare.test", CancellationToken.None);
            Assert.True(rows >= 3);
        }
        Assert.Equal(1, await f.WithDbAsync(db => db.Users.CountAsync()));
        Assert.Equal("bericht.pdf", await f.WithDbAsync(db => db.Files.Select(x => x.Name).SingleAsync()));
        Assert.Equal("rundlauf", await f.WithDbAsync(db => db.ShareLinks.Select(x => x.Slug).SingleAsync()));
    }
}
