using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using NimShare.Core.Data;

namespace NimShare.Api.Services;

/// <summary>
/// v1.10.116 — Vollständiges DB-Backup/Restore für Admins, über die
/// EF-Metadaten und nicht über DB-Dumps. Serialisiert JEDE Entität mit
/// ihren SKALAR-Feldern (keine Navigationen →
/// keine Zyklen) zu JSON. Der Blob-Inhalt (Datei-Bytes im Storage) ist NICHT
/// Teil des Backups — die StorageFile-Zeilen samt BlobPath schon, ein Restore
/// zeigt also wieder auf dieselben Blobs.
/// </summary>
public interface IBackupService
{
    Task<string> ExportAsync(CancellationToken ct = default);
    /// <summary>v1.12.25 (Z6): Export direkt in einen Stream, Tabelle für Tabelle.</summary>
    Task ExportToAsync(Stream output, CancellationToken ct = default);
    /// <summary>v1.12.25 (Z6): Restore direkt aus einem Stream (keine String-Kopie).</summary>
    Task<(int Tables, int Rows)> ImportAsync(Stream json, string? actingAdminEmail, CancellationToken ct = default);
    Task<(int Tables, int Rows)> ImportAsync(string json, CancellationToken ct = default);
    /// <summary>v1.10.145 — Restore mit Self-Lockout-Schutz: bricht ab, wenn
    /// die E-Mail des aktuell handelnden Admins nicht im Backup enthalten ist.</summary>
    Task<(int Tables, int Rows)> ImportAsync(string json, string? actingAdminEmail, CancellationToken ct = default);
}

public class BackupService : IBackupService
{
    private readonly NimShareDbContext _db;
    public BackupService(NimShareDbContext db) => _db = db;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    /// <summary>Entitätstypen in FK-sicherer Reihenfolge (Eltern vor Kindern).</summary>
    private List<IEntityType> OrderedEntityTypes()
    {
        var types = _db.Model.GetEntityTypes().Where(t => !t.IsOwned()).ToList();
        // Topologische Sortierung: ein Typ kommt NACH allen Typen, auf die er
        // per FK zeigt. Zyklen (self-ref FKs) werden ignoriert.
        var result = new List<IEntityType>();
        var visiting = new HashSet<IEntityType>();
        var done = new HashSet<IEntityType>();
        void Visit(IEntityType t)
        {
            if (done.Contains(t) || visiting.Contains(t)) return;
            visiting.Add(t);
            foreach (var fk in t.GetForeignKeys())
            {
                var principal = fk.PrincipalEntityType;
                if (principal != t && types.Contains(principal)) Visit(principal);
            }
            visiting.Remove(t);
            done.Add(t);
            result.Add(t);
        }
        foreach (var t in types) Visit(t);
        return result;
    }

    public async Task<string> ExportAsync(CancellationToken ct = default)
    {
        using var ms = new MemoryStream();
        await ExportToAsync(ms, ct);
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    // v1.12.25 (Z6): Vorher wurde die komplette DB als Dictionary, dann als
    // String und im Controller noch einmal als Byte-Array gehalten. Jetzt
    // streamt der Export Zeile für Zeile (AsAsyncEnumerable) über einen
    // Utf8JsonWriter. Das Format ist identisch zum bisherigen.
    public async Task ExportToAsync(Stream output, CancellationToken ct = default)
    {
        await using var w = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = JsonOpts.WriteIndented });
        w.WriteStartObject();
        w.WritePropertyName("_meta");
        JsonSerializer.Serialize(w, new { format = "nimshare-backup", version = 1, createdAt = DateTimeOffset.UtcNow }, JsonOpts);
        w.WritePropertyName("tables");
        w.WriteStartObject();
        foreach (var et in OrderedEntityTypes())
        {
            var props = et.GetProperties().ToList();
            var set = (IQueryable<object>)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!
                .MakeGenericMethod(et.ClrType).Invoke(_db, null)!;
            w.WritePropertyName(et.Name);
            w.WriteStartArray();
            await foreach (var entity in set.AsNoTracking().AsAsyncEnumerable().WithCancellation(ct))
            {
                var dict = new Dictionary<string, object?>(props.Count);
                foreach (var p in props)
                    dict[p.Name] = p.PropertyInfo?.GetValue(entity) ?? p.FieldInfo?.GetValue(entity);
                JsonSerializer.Serialize(w, dict, JsonOpts);
                if (w.BytesPending > 64 * 1024) await w.FlushAsync(ct);
            }
            w.WriteEndArray();
            await w.FlushAsync(ct);
        }
        w.WriteEndObject();
        w.WriteEndObject();
        await w.FlushAsync(ct);
    }

    public Task<(int Tables, int Rows)> ImportAsync(string json, CancellationToken ct = default)
        => ImportAsync(json, actingAdminEmail: null, ct);

    /// <summary>
    /// v1.10.145 — Restore-Kern mit zwei Härtungen aus dem Audit:
    /// (1) Self-Lockout-Schutz: wenn die E-Mail des aktuell handelnden Admins
    ///     im Backup FEHLT, wird der Restore VOR dem Wipe abgebrochen — nach
    ///     dem DB-Umzug-Schreck genau die Absicherung, die wir brauchten;
    /// (2) Aufrufer kann echte InnerException-Kette entfalten (siehe Controller).
    /// </summary>
    public async Task<(int Tables, int Rows)> ImportAsync(Stream json, string? actingAdminEmail, CancellationToken ct = default)
    {
        using var doc = await JsonDocument.ParseAsync(json, cancellationToken: ct);
        return await ImportDocumentAsync(doc, actingAdminEmail, ct);
    }

    public async Task<(int Tables, int Rows)> ImportAsync(string json, string? actingAdminEmail, CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(json);
        return await ImportDocumentAsync(doc, actingAdminEmail, ct);
    }

    private async Task<(int Tables, int Rows)> ImportDocumentAsync(JsonDocument doc, string? actingAdminEmail, CancellationToken ct)
    {
        if (!doc.RootElement.TryGetProperty("tables", out var tablesEl))
            throw new InvalidOperationException("Backup-Datei hat kein 'tables'-Objekt.");

        var ordered = OrderedEntityTypes();

        // (2) Self-Lockout-Schutz: bevor überhaupt etwas gewiped wird, prüfen
        // ob der aktuelle Admin im Backup vorkommt. Sonst wäre er nach dem
        // Restore weg → Willkommens-/Admin-anlegen-Seite → alle ausgesperrt.
        if (!string.IsNullOrWhiteSpace(actingAdminEmail))
        {
            var usersEt = ordered.FirstOrDefault(t => t.ClrType.Name == "User");
            if (usersEt is null || !tablesEl.TryGetProperty(usersEt.Name, out var usersEl) || usersEl.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Backup enthält keine Users-Tabelle — Restore würde dich aussperren.");
            var needle = actingAdminEmail.Trim().ToLowerInvariant();
            bool present = false;
            foreach (var u in usersEl.EnumerateArray())
            {
                if (u.TryGetProperty("Email", out var em) && em.ValueKind == JsonValueKind.String
                    && string.Equals(em.GetString()?.Trim().ToLowerInvariant(), needle, StringComparison.Ordinal))
                { present = true; break; }
            }
            if (!present)
                throw new InvalidOperationException(
                    $"Dein Admin-Konto ({actingAdminEmail}) ist im Backup nicht enthalten. Restore würde dich aussperren — abgebrochen.");
        }

        // Transaktional. Kinder zuerst löschen (reverse),
        // dann Eltern-zuerst wieder einfügen.
        await using var tx = await _db.Database.BeginTransactionAsync(ct);

        // 1) Alles leeren (umgekehrte FK-Reihenfolge).
        foreach (var et in Enumerable.Reverse(ordered))
        {
            var clr = et.ClrType;
            var set = (IQueryable<object>)typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!
                .MakeGenericMethod(clr).Invoke(_db, null)!;
            var existing = await EntityFrameworkQueryableExtensions.ToListAsync(set, ct);
            if (existing.Count > 0) _db.RemoveRange(existing);
        }
        await _db.SaveChangesAsync(ct);

        // 2) Einfügen (Eltern-zuerst).
        int tableCount = 0, rowCount = 0;
        foreach (var et in ordered)
        {
            if (!tablesEl.TryGetProperty(et.Name, out var rowsEl) || rowsEl.ValueKind != JsonValueKind.Array)
                continue;
            var clr = et.ClrType;
            var props = et.GetProperties().ToList();
            tableCount++;

            foreach (var rowEl in rowsEl.EnumerateArray())
            {
                var entity = Activator.CreateInstance(clr)!;
                foreach (var p in props)
                {
                    if (!rowEl.TryGetProperty(p.Name, out var valEl)) continue;
                    var target = p.ClrType;
                    var value = DeserializeValue(valEl, target);
                    if (p.PropertyInfo is not null && p.PropertyInfo.CanWrite)
                        p.PropertyInfo.SetValue(entity, value);
                    else
                        p.FieldInfo?.SetValue(entity, value);
                }
                _db.Add(entity);
                rowCount++;
            }
            // Batchweise speichern, damit große Backups nicht den Change-Tracker sprengen.
            await _db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return (tableCount, rowCount);
    }

    private static object? DeserializeValue(JsonElement el, Type target)
    {
        var underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (el.ValueKind == JsonValueKind.Null) return null;
        try
        {
            if (underlying == typeof(string)) return el.GetString();
            if (underlying == typeof(Guid)) return el.GetGuid();
            if (underlying == typeof(bool)) return el.GetBoolean();
            if (underlying == typeof(int)) return el.GetInt32();
            if (underlying == typeof(long)) return el.GetInt64();
            if (underlying == typeof(double)) return el.GetDouble();
            if (underlying == typeof(float)) return el.GetSingle();
            if (underlying == typeof(decimal)) return el.GetDecimal();
            if (underlying == typeof(DateTimeOffset)) return el.GetDateTimeOffset();
            if (underlying == typeof(DateTime)) return el.GetDateTime();
            if (underlying == typeof(byte[])) return el.ValueKind == JsonValueKind.String ? el.GetBytesFromBase64() : null;
            if (underlying.IsEnum)
                return el.ValueKind == JsonValueKind.Number
                    ? Enum.ToObject(underlying, el.GetInt32())
                    : Enum.Parse(underlying, el.GetString() ?? "0");
            // Fallback: über System.Text.Json deserialisieren.
            return JsonSerializer.Deserialize(el.GetRawText(), target);
        }
        catch { return null; }
    }
}
