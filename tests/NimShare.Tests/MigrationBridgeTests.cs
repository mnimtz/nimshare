using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using NimShare.Core.Data;

namespace NimShare.Tests;

/// <summary>
/// v1.12.25: Brücke vom alten Migrationsstand (V177–V211) zur Basis V212.
/// Simuliert die Produktions-DB: vollständiges Schema, History bis V211,
/// vorhandene Daten. Erwartung: Basis wird nur gestempelt, Daten bleiben.
/// </summary>
public class MigrationBridgeTests
{
    private static readonly string[] LegacyHistory =
    {
        "20260719145800_V178_SigningCertificates",
        "20260720055248_V181_FilePins",
        "20260721145510_V184_FolderIsPrivate",
        "20260813090000_V211_ShareLinkSubfolders",
    };

    private static string CreateLegacyDb(bool dropColumn = false)
    {
        var dir = Path.Combine(Path.GetTempPath(), "nimshare-tests", "legacy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "legacy.db");
        var opts = new DbContextOptionsBuilder<NimShareDbContext>().UseSqlite($"Data Source={file}").Options;
        using (var db = new NimShareDbContext(opts))
        {
            db.GetService<IRelationalDatabaseCreator>().Create();
            db.GetService<IRelationalDatabaseCreator>().CreateTables();
        }
        using var cn = new SqliteConnection($"Data Source={file}");
        cn.Open();
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE __EFMigrationsHistory (MigrationId TEXT NOT NULL PRIMARY KEY, ProductVersion TEXT NOT NULL)";
            cmd.ExecuteNonQuery();
        }
        foreach (var id in LegacyHistory)
        {
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "INSERT INTO __EFMigrationsHistory VALUES ($id, '8.0.10')";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        if (dropColumn)
        {
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "ALTER TABLE ShareLinks DROP COLUMN SubfolderDepth";
            cmd.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        return file;
    }

    [Fact]
    public async Task Bestands_DB_bekommt_Basis_nur_gestempelt_und_behaelt_Daten()
    {
        var seed = CreateLegacyDb();
        using var f = new NimShareFactory(seed);
        await f.CreateUserAsync("bestand@nimshare.test");
        var pending = await f.WithDbAsync(async db => (await db.Database.GetPendingMigrationsAsync()).ToList());
        Assert.Empty(pending);
        var applied = await f.WithDbAsync(async db => (await db.Database.GetAppliedMigrationsAsync()).ToList());
        Assert.Contains(applied, m => m.EndsWith("_V212_Baseline"));
        Assert.Contains("20260813090000_V211_ShareLinkSubfolders", applied);
        Assert.Equal(1, await f.WithDbAsync(db => db.Users.CountAsync()));
        var c = await f.LoginAsync("bestand@nimshare.test");
        Assert.Equal(System.Net.HttpStatusCode.OK, (await c.GetAsync("/api/v1/links")).StatusCode);
    }

    [Fact]
    public async Task Fehlende_Spalte_wird_sichtbar_gemeldet()
    {
        var seed = CreateLegacyDb(dropColumn: true);
        using var f = new NimShareFactory(seed);
        _ = f.CreateClient();
        Assert.Contains(NimShare.Api.Controllers.StartupState.Errors, e => e.Contains("ShareLinks.SubfolderDepth"));
    }
}
