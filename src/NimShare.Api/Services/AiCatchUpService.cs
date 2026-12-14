using Microsoft.EntityFrameworkCore;
using NimShare.Core.Data;
using NimShare.Core.Entities;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (Z9): Die KI-Warteschlange (AiPostProcessor) lebt nur im
/// Speicher — ein Neustart (Deploy, Recycle) verlor alle noch offenen
/// Aufträge still. Dieser Dienst holt sie einmal kurz nach dem Start nach:
/// Dateien der letzten 7 Tage ohne Embedding, deren Besitzer der KI
/// zugestimmt hat. Begrenzt auf 200 pro Start, damit Dateien, die nie ein
/// Ergebnis liefern, keinen Kosten-Kreislauf auslösen. Für ältere Bestände
/// gibt es weiterhin den manuellen Reindex.
/// </summary>
public sealed class AiCatchUpService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IAiPostProcessor _ai;
    private readonly ILogger<AiCatchUpService> _log;

    public AiCatchUpService(IServiceScopeFactory scopes, IAiPostProcessor ai, ILogger<AiCatchUpService> log)
    {
        _scopes = scopes; _ai = ai; _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch { return; }
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<NimShareDbContext>();
            var settings = await scope.ServiceProvider.GetRequiredService<IAiGatewayService>().LoadAsync(stoppingToken);
            if (settings.Provider == AiProvider.Disabled || !settings.EnableSemanticSearch) return;

            var since = DateTimeOffset.UtcNow.AddDays(-7);
            var candidates = await db.Files
                .Where(f => f.Status == StorageFileStatus.Ready && f.ReadyAt != null
                    && f.Owner.AiConsentedAt != null
                    && !db.FileEmbeddings.Any(e => e.FileId == f.Id))
                .Select(f => new { f.Id, f.ReadyAt })
                .ToListAsync(stoppingToken);
            var due = candidates.Where(c => c.ReadyAt >= since)
                .OrderByDescending(c => c.ReadyAt).Take(200).Select(c => c.Id).ToList();
            foreach (var id in due) _ai.QueueForFile(id);
            if (due.Count > 0)
                _log.LogInformation("KI-Nachholung: {Count} Datei(en) nach Neustart erneut eingereiht", due.Count);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.LogWarning(ex, "KI-Nachholung fehlgeschlagen"); }
    }
}
