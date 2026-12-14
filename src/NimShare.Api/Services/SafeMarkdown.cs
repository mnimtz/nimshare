using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace NimShare.Api.Services;

/// <summary>
/// Gemeinsamer gehärteter Markdown→HTML-Renderer für alle vom Nutzer
/// geschriebenen Texte, die anonymen Besuchern gezeigt werden (Link-/Upload-
/// Nachrichten, Landing-/Theme-Texte bei Freigabe, Ordner, Signatur, Upload).
///
/// <list type="bullet">
/// <item><c>DisableHtml()</c> entfernt rohes HTML (&lt;script&gt; usw.).</item>
/// <item>v1.12.25 (SECURITY): Link- und Bildziele werden nach dem Parsen
/// gefiltert. Vorher ging <c>[Klick](javascript:…)</c> als ausführbarer Link
/// durch (gespeichertes XSS auf öffentlichen Seiten). Erlaubt sind nur
/// http, https, mailto, tel und relative Ziele; alles andere wird zu "#".</item>
/// </list>
/// </summary>
public static class SafeMarkdown
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().DisableHtml().UseSoftlineBreakAsHardlineBreak().Build();

    private static readonly string[] AllowedSchemes = { "http", "https", "mailto", "tel" };

    /// <summary>Rendert Nutzer-Markdown ohne rohes HTML und ohne gefährliche Link-Ziele.</summary>
    public static string ToHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        var doc = Markdown.Parse(markdown, Pipeline);
        foreach (var link in doc.Descendants<LinkInline>())
        {
            if (!IsSafeUrl(link.Url)) link.Url = "#";
        }
        foreach (var autolink in doc.Descendants<AutolinkInline>())
        {
            if (!IsSafeUrl(autolink.Url)) autolink.Url = "#";
        }
        return doc.ToHtml(Pipeline);
    }

    public static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        // Steuer- und Leerzeichen entfernen, die Browser beim Schema ignorieren
        // ("java\tscript:" ist in Browsern gültig).
        var cleaned = new string(url.Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
        var colon = cleaned.IndexOf(':');
        if (colon < 0) return true; // relativ
        var slash = cleaned.IndexOfAny(new[] { '/', '?', '#' });
        if (slash >= 0 && slash < colon) return true; // ":" erst im Pfad → relativ
        var scheme = cleaned[..colon];
        return AllowedSchemes.Contains(scheme, StringComparer.OrdinalIgnoreCase);
    }
}
