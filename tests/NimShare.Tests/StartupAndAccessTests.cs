using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NimShare.Api.Services;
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
        var errors = NimShare.Api.Controllers.StartupState.Errors.Where(e => e.Contains("Migration")).ToList();
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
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

public class SecurityHardeningTests
{
    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("[x](java\tscript:alert(1))")]
    [InlineData("[x](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("<script>alert(1)</script>")]
    public void Markdown_entfernt_gefaehrliche_Ziele(string md)
    {
        var html = NimShare.Api.Services.SafeMarkdown.ToHtml(md);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Markdown_behaelt_normale_Links()
    {
        var html = NimShare.Api.Services.SafeMarkdown.ToHtml("[Doku](https://example.com/a?b=c) und [Mail](mailto:a@b.de) und [rel](/x/y)");
        Assert.Contains("href=\"https://example.com/a?b=c\"", html);
        Assert.Contains("href=\"mailto:a@b.de\"", html);
        Assert.Contains("href=\"/x/y\"", html);
    }

    [Fact]
    public async Task Konto_wird_nach_zehn_Fehlversuchen_gesperrt()
    {
        using var f = new NimShareFactory();
        await f.CreateUserAsync("ziel@nimshare.test");
        var c = f.CreateClient();
        for (var i = 0; i < 10; i++)
            await c.PostAsJsonAsync("/api/v1/auth/login", new { email = "ziel@nimshare.test", password = "falsch-falsch" });
        var res = await c.PostAsJsonAsync("/api/v1/auth/login", new { email = "ziel@nimshare.test", password = "Test-Passwort-123" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Key_Store_zeigt_ohne_bestaetigte_Adresse_nichts_an()
    {
        using var f = new NimShareFactory();
        var owner = await f.CreateUserAsync("owner@nimshare.test");
        var file = await f.CreateFileAsync(owner.Id);
        var link = await f.CreateLinkAsync(owner.Id, file.Id, "lizenz");
        await f.WithDbAsync(async db =>
        {
            var l = await db.ShareLinks.SingleAsync(x => x.Id == link.Id);
            l.KeyStoreMode = true;
            return await db.SaveChangesAsync();
        });
        var c = f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/v1/links/public/lizenz/keystore/reveal", new { email = "kunde@firma.de" });
        Assert.Equal((HttpStatusCode)428, res.StatusCode);
    }

    [Fact]
    public async Task Antworten_tragen_Sicherheits_Header()
    {
        using var f = new NimShareFactory();
        var res = await f.CreateClient().GetAsync("/login");
        Assert.True(res.Headers.Contains("Content-Security-Policy"));
        Assert.Contains("object-src 'none'", string.Join(";", res.Headers.GetValues("Content-Security-Policy")));
    }

    [Fact]
    public async Task CSP_erlaubt_Weiterleitung_von_Formular_Downloads_in_den_Blob_Speicher()
    {
        // v1.12.31: Download-Formulare leiten per 302 in den Blob-Speicher weiter; fehlt dessen
        // Host in form-action, blockiert der Browser den Download (Regression aus v1.12.25).
        using var f = new NimShareFactory();
        var origin = f.Services.GetRequiredService<IBlobStorageService>().StorageOrigin;
        Assert.False(string.IsNullOrEmpty(origin));
        var res = await f.CreateClient().GetAsync("/login");
        var csp = string.Join(";", res.Headers.GetValues("Content-Security-Policy"));
        var formAction = csp.Split(';').Select(x => x.Trim()).Single(x => x.StartsWith("form-action "));
        Assert.Contains(origin, formAction.Split(' '));
    }
}

public class SecurityHardeningTests2
{
    [Theory]
    [InlineData("../../etc/passwd", "etc/passwd")]
    [InlineData("..\\..\\win.ini", "win.ini")]
    [InlineData("C:\\x\\y.txt", "C_/x/y.txt")]
    [InlineData("ordner/./bild.jpg", "ordner/bild.jpg")]
    [InlineData("..", "datei")]
    public void Zip_Namen_bleiben_im_Archiv(string input, string expected)
        => Assert.Equal(expected, NimShare.Api.Services.ZipNames.Safe(input));

    [Fact]
    public async Task Sperrstatus_fremder_Datei_ist_unsichtbar()
    {
        using var f = new NimShareFactory();
        var owner = await f.CreateUserAsync("owner@nimshare.test");
        await f.CreateUserAsync("other@nimshare.test");
        var file = await f.CreateFileAsync(owner.Id);
        var xc = await f.LoginAsync("other@nimshare.test");
        Assert.Equal(HttpStatusCode.NotFound, (await xc.GetAsync($"/api/v1/files/{file.Id}/lock")).StatusCode);
        var oc = await f.LoginAsync("owner@nimshare.test");
        Assert.Equal(HttpStatusCode.OK, (await oc.GetAsync($"/api/v1/files/{file.Id}/lock")).StatusCode);
    }

    [Fact]
    public void Webhook_Ziele_im_internen_Netz_werden_abgelehnt()
    {
        Assert.False(NimShare.Api.Services.SsrfGuard.IsPubliclyRoutableHttpUrl("http://169.254.169.254/latest"));
        Assert.False(NimShare.Api.Services.SsrfGuard.IsPubliclyRoutableHttpUrl("http://127.0.0.1:5133/"));
        Assert.False(NimShare.Api.Services.SsrfGuard.IsPubliclyRoutableHttpUrl("file:///etc/passwd"));
    }
}

public class PlatformTests
{
    [Fact]
    public async Task Swagger_Beschreibung_wird_erzeugt()
    {
        using var f = new NimShareFactory();
        var res = await f.CreateClient().GetAsync("/swagger/v1/swagger.json");
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, body.Length > 1500 ? body[..1500] : body);
        Assert.Contains("/api/v1/auth/login", await res.Content.ReadAsStringAsync());
    }
}
