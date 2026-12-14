using System.Globalization;

namespace NimShare.Api;

/// <summary>
/// Richtung B (14.12.2026): Zeitangaben in der Oberfläche lesbar statt ISO ("2026-12-14 07:59:21Z"):
/// Ortszeit Europe/Berlin, kurzes Datum und Uhrzeit in der Sprache der Oberfläche.
/// </summary>
public static class UiFormat
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    public static string When(DateTimeOffset t) =>
        TimeZoneInfo.ConvertTime(t, Berlin).ToString("g", CultureInfo.CurrentCulture);

    public static string When(DateTimeOffset? t) => t is null ? "—" : When(t.Value);
}
