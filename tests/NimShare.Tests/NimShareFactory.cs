using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NimShare.Api.Services;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Tests;

/// <summary>
/// Startet die echte Anwendung gegen eine eigene, frische SQLite-Datei.
/// Damit läuft bei jedem Test auch der komplette Start-/Migrationspfad mit.
/// Blob Storage wird nicht gebraucht: Testdaten werden direkt in der DB angelegt.
/// </summary>
public sealed class NimShareFactory : WebApplicationFactory<Program>
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nimshare-tests", Guid.NewGuid().ToString("N"));

    public string DbPath => Path.Combine(_dir, "nimshare.db");

    public InMemoryBlobStorage Blobs { get; } = new();

    public NimShareFactory() { }

    /// <summary>Startet gegen eine Kopie einer vorhandenen Datenbank (Bestands-DB-Szenario).</summary>
    public NimShareFactory(string seedDbFile)
    {
        Directory.CreateDirectory(_dir);
        File.Copy(seedDbFile, DbPath);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "dp-keys"));
        builder.UseEnvironment("Development");
        // UseSetting statt ConfigureAppConfiguration: Program.cs liest die
        // Konfiguration schon vor builder.Build().
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={DbPath}");
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(_dir, "dp-keys"));
        builder.UseSetting("App:PublicBaseUrl", "https://nimshare.test");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService>(Blobs);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    public async Task<User> CreateUserAsync(string email, UserRole role = UserRole.User, string password = "Test-Passwort-123")
    {
        using var scope = Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<ILocalAuthService>();
        return await auth.CreateAsync(email, email.Split('@')[0], password, role);
    }

    public async Task<HttpClient> LoginAsync(string email, string password = "Test-Passwort-123")
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.Token);
        return client;
    }

    public async Task<T> WithDbAsync<T>(Func<NimShareDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
        return await action(db);
    }

    /// <summary>Legt eine "fertig hochgeladene" Datei ohne Blob an.</summary>
    public Task<StorageFile> CreateFileAsync(Guid ownerId, string name = "test.txt", FileScope scope = FileScope.Personal) =>
        WithDbAsync(async db =>
        {
            var f = new StorageFile
            {
                OwnerId = ownerId,
                Name = name,
                SizeBytes = 5,
                ContentType = "text/plain",
                Scope = scope,
                Status = StorageFileStatus.Ready,
            };
            f.BlobPath = $"users/{ownerId:N}/{f.Id:N}/{name}";
            db.Files.Add(f);
            await db.SaveChangesAsync();
            return f;
        });

    public Task<ShareLink> CreateLinkAsync(Guid ownerId, Guid fileId, string slug, string? subdomain = null) =>
        WithDbAsync(async db =>
        {
            var l = new ShareLink { OwnerId = ownerId, FileId = fileId, Slug = slug, SubdomainSlug = subdomain };
            db.ShareLinks.Add(l);
            await db.SaveChangesAsync();
            return l;
        });

    private sealed record LoginResponse(string Token);
}
