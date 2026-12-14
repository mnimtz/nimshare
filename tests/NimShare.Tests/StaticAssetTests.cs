using System.Net;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace NimShare.Tests;

// v1.12.26: pdf.js kam von cdnjs in Version 4.0.379 (CVE-2024-4367, Code-Ausführung
// über präparierte PDFs). Jetzt liegt es lokal unter wwwroot/lib/pdfjs. Diese Tests
// verhindern, dass Skripte wieder von fremden Servern geladen werden.
public class StaticAssetTests
{
    private static string RepoRoot([CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [Fact]
    public void Views_laden_keine_Skripte_von_fremden_Servern()
    {
        var views = Path.Combine(RepoRoot(), "src", "NimShare.Api", "Views");
        var extern_ = new Regex(@"(src|import[^""']*from|workerSrc\s*=)\s*=?\s*[""']https?://", RegexOptions.IgnoreCase);
        var treffer = Directory.EnumerateFiles(views, "*.cshtml", SearchOption.AllDirectories)
            .SelectMany(p => File.ReadLines(p).Select((l, i) => (p, i, l)))
            .Where(x => x.l.Contains("<script", StringComparison.OrdinalIgnoreCase) || x.l.Contains("import ") || x.l.Contains("workerSrc"))
            .Where(x => extern_.IsMatch(x.l))
            .Select(x => $"{Path.GetFileName(x.p)}:{x.i + 1}")
            .ToList();
        Assert.Empty(treffer);
    }

    [Theory]
    [InlineData("/lib/pdfjs/pdf.min.mjs")]
    [InlineData("/lib/pdfjs/pdf.worker.min.mjs")]
    public async Task PdfJs_wird_lokal_als_JavaScript_ausgeliefert(string pfad)
    {
        using var f = new NimShareFactory();
        var c = f.CreateClient();
        var res = await c.GetAsync(pfad);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Contains("javascript", res.Content.Headers.ContentType?.MediaType ?? "");
        var head = (await res.Content.ReadAsStringAsync())[..2000];
        Assert.DoesNotContain("4.0.379", head);
    }
}
