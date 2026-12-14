using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;

namespace NimShare.Tests;

public class ZipTests
{
    [Fact]
    public async Task Sammel_ZIP_wird_gestreamt_und_ueberspringt_fehlende_Blobs()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("zip@nimshare.test");
        var a = await f.CreateFileAsync(u.Id, "a.txt");
        var b = await f.CreateFileAsync(u.Id, "../../b.txt");
        var missing = await f.CreateFileAsync(u.Id, "fehlt.txt");
        f.Blobs.Blobs[a.BlobPath] = ("hallo"u8.ToArray(), "text/plain");
        f.Blobs.Blobs[b.BlobPath] = ("welt"u8.ToArray(), "text/plain");

        var c = await f.LoginAsync("zip@nimshare.test");
        var res = await c.PostAsJsonAsync("/api/v1/files/bulk-zip", new { fileIds = new[] { a.Id, b.Id, missing.Id }, archiveName = "paket" });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);

        using var zip = new ZipArchive(await res.Content.ReadAsStreamAsync());
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("a.txt", names);
        Assert.Contains("b.txt", names);
        Assert.DoesNotContain(names, n => n.Contains(".."));
        using var sr = new StreamReader(zip.GetEntry("a.txt")!.Open());
        Assert.Equal("hallo", await sr.ReadToEndAsync());
    }

    [Fact]
    public async Task Sammel_ZIP_ohne_lesbare_Datei_liefert_502()
    {
        using var f = new NimShareFactory();
        var u = await f.CreateUserAsync("zip@nimshare.test");
        var missing = await f.CreateFileAsync(u.Id, "fehlt.txt");
        var c = await f.LoginAsync("zip@nimshare.test");
        var res = await c.PostAsJsonAsync("/api/v1/files/bulk-zip", new { fileIds = new[] { missing.Id } });
        Assert.Equal(HttpStatusCode.BadGateway, res.StatusCode);
    }
}
