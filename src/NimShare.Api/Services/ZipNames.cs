namespace NimShare.Api.Services;

/// <summary>
/// v1.12.25 (SECURITY): Datei- und Ordnernamen kommen vom Nutzer und landen
/// als Pfade in ZIP-Archiven. Namen wie "../../evil.sh" oder "C:\x" würden
/// beim Entpacken mit naiven Tools außerhalb des Zielordners landen (Zip-Slip).
/// Hier werden ".."/"." und leere Segmente entfernt, Backslashes und
/// Laufwerksangaben neutralisiert.
/// </summary>
public static class ZipNames
{
    public static string Safe(string? path)
    {
        var segments = (path ?? "")
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Replace(':', '_').Trim())
            .Where(s => s.Length > 0 && s != "." && s != "..");
        var joined = string.Join('/', segments);
        return joined.Length == 0 ? "datei" : joined;
    }
}
