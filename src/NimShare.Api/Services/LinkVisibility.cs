using NimShare.Core.Entities;

namespace NimShare.Api.Services;

/// <summary>
/// v1.12.28 (Codecheck 2): Fremde Links waren für alle sichtbar, sobald ihr Ziel im
/// Scope "Öffentlich" lag, samt URL, Nachricht und Zugriffsbericht. Das galt auch für
/// Dateien in privaten Ordnern und für Nutzer ohne Leserecht auf "Öffentlich"; die URL
/// ist aber der Zugriff. Jetzt: eigene Links, Admin, vom Admin als öffentlich markierte
/// Links (IsPublic) und fremde Links nur, wenn der Nutzer das Ziel selbst lesen darf.
/// Die Datenbank-Abfragen bleiben als Vorfilter; diese Prüfung kommt danach.
/// </summary>
public static class LinkVisibility
{
    public static async Task<bool> CanSeeAsync(ShareLink l, User user,
        IFileAccessService files, IFolderService folders, CancellationToken ct)
    {
        if (user.Role == UserRole.Admin || l.OwnerId == user.Id || l.IsPublic) return true;
        if (l.File is not null) return await files.CanReadAsync(user, l.File, ct);
        if (l.Folder is not null) return await folders.CanReadAsync(l.Folder, user, ct);
        return false;
    }

    public static async Task<List<ShareLink>> FilterAsync(IEnumerable<ShareLink> links, User user,
        IFileAccessService files, IFolderService folders, CancellationToken ct)
    {
        var result = new List<ShareLink>();
        foreach (var l in links)
            if (await CanSeeAsync(l, user, files, folders, ct)) result.Add(l);
        return result;
    }

    public static Task<bool> CanSeeAsync(ShareLink l, User user, IServiceProvider sp, CancellationToken ct)
        => CanSeeAsync(l, user, sp.GetRequiredService<IFileAccessService>(), sp.GetRequiredService<IFolderService>(), ct);

    public static Task<List<ShareLink>> FilterAsync(IEnumerable<ShareLink> links, User user, IServiceProvider sp, CancellationToken ct)
        => FilterAsync(links, user, sp.GetRequiredService<IFileAccessService>(), sp.GetRequiredService<IFolderService>(), ct);
}
