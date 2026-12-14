using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NimShare.Core.Entities;

namespace NimShare.Tests;

public class StartupAndAccessTests
{
    [Fact]
    public async Task Leere_Datenbank_startet_ohne_ausstehende_Migrationen()
    {
        using var f = new NimShareFactory();
        _ = f.CreateClient();
        var pending = await f.WithDbAsync(async db => (await db.Database.GetPendingMigrationsAsync()).ToList());
        Assert.Empty(pending);
        var users = await f.WithDbAsync(db => db.Users.CountAsync());
        Assert.Equal(0, users);
    }

    [Fact]
    public async Task Login_liefert_Token_und_me()
    {
        using var f = new NimShareFactory();
        await f.CreateUserAsync("admin@nimshare.test", UserRole.Admin);
        var c = await f.LoginAsync("admin@nimshare.test");
        var res = await c.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task Einzeldatei_liefert_Projektion_fuer_Besitzer_und_404_fuer_Fremde()
    {
        using var f = new NimShareFactory();
        var owner = await f.CreateUserAsync("owner@nimshare.test");
        await f.CreateUserAsync("other@nimshare.test");
        var file = await f.CreateFileAsync(owner.Id);

        var oc = await f.LoginAsync("owner@nimshare.test");
        var res = await oc.GetAsync($"/api/v1/files/{file.Id}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"owner\"", json, StringComparison.OrdinalIgnoreCase);

        var xc = await f.LoginAsync("other@nimshare.test");
        Assert.Equal(HttpStatusCode.NotFound, (await xc.GetAsync($"/api/v1/files/{file.Id}")).StatusCode);
    }

    [Fact]
    public async Task Fremde_Subdomain_Links_sind_fuer_andere_Nutzer_unsichtbar()
    {
        using var f = new NimShareFactory();
        var owner = await f.CreateUserAsync("owner@nimshare.test");
        await f.CreateUserAsync("other@nimshare.test");
        var file = await f.CreateFileAsync(owner.Id);
        var link = await f.CreateLinkAsync(owner.Id, file.Id, "geheim", subdomain: "geheim");
        await f.WithDbAsync(async db =>
        {
            db.UploadRequests.Add(new UploadRequestLink { OwnerId = owner.Id, Slug = "up-geheim", SubdomainSlug = "up-geheim" });
            return await db.SaveChangesAsync();
        });

        var xc = await f.LoginAsync("other@nimshare.test");
        var links = JsonDocument.Parse(await xc.GetStringAsync("/api/v1/links")).RootElement;
        Assert.Equal(0, links.GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await xc.GetAsync($"/api/v1/links/{link.Id}/report")).StatusCode);
        var uploads = await xc.GetStringAsync("/api/v1/upload-requests");
        Assert.DoesNotContain("up-geheim", uploads);

        var oc = await f.LoginAsync("owner@nimshare.test");
        var own = JsonDocument.Parse(await oc.GetStringAsync("/api/v1/links")).RootElement;
        Assert.Equal(1, own.GetArrayLength());
    }

    [Fact]
    public async Task Admin_API_verweigert_normalen_Nutzer_mit_403()
    {
        using var f = new NimShareFactory();
        await f.CreateUserAsync("user@nimshare.test");
        var c = await f.LoginAsync("user@nimshare.test");
        var res = await c.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}

public class SessionRevocationTests
{
    [Fact]
    public async Task Deaktivierter_Benutzer_verliert_bestehendes_App_Token()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("weg@nimshare.test");
        var c = await f.LoginAsync("weg@nimshare.test");
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/v1/auth/me")).StatusCode);

        await f.WithDbAsync(async db =>
        {
            var row = await db.Users.SingleAsync(x => x.Id == u.Id);
            row.IsActive = false;
            return await db.SaveChangesAsync();
        });
        f.Services.GetRequiredService<NimShare.Api.Services.ISessionValidator>().Invalidate(u.Id);

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Passwortwechsel_beendet_alte_Tokens()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("pw@nimshare.test");
        var c = await f.LoginAsync("pw@nimshare.test");
        await f.WithDbAsync(async db =>
        {
            var row = await db.Users.SingleAsync(x => x.Id == u.Id);
            row.PasswordHash = BCrypt.Net.BCrypt.HashPassword("neues-Passwort-456");
            return await db.SaveChangesAsync();
        });
        f.Services.GetRequiredService<NimShare.Api.Services.ISessionValidator>().Invalidate(u.Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/v1/auth/me")).StatusCode);
    }
}
