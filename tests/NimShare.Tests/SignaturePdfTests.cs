using NimShare.Api.Services;
using NimShare.Core.Entities;
using PdfSharp.Pdf;

namespace NimShare.Tests;

/// <summary>Absicherung des Umstiegs PdfSharpCore → PDFsharp 6 (v1.12.25).</summary>
public class SignaturePdfTests
{
    // 1×1-PNG (rot), wie es das Unterschriftsfeld des Browsers liefert.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    private static byte[] BlankPdf()
    {
        using var doc = new PdfDocument();
        doc.AddPage();
        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    [Fact]
    public async Task Unterschrift_und_Auditseite_werden_eingebettet()
    {
        var participant = new SignatureParticipant { Name = "Erika Muster", Email = "erika@example.com" };
        var req = new SignatureRequest { Title = "Vertrag" };
        req.Participants.Add(participant);
        req.Fields.Add(new SignatureField
        {
            ParticipantId = participant.Id, Type = SignatureFieldType.Signature, Page = 1,
            X = 50, Y = 50, Width = 120, Height = 40, FilledAt = DateTimeOffset.UtcNow,
        });
        req.Fields.Add(new SignatureField
        {
            ParticipantId = participant.Id, Type = SignatureFieldType.Text, Page = 1,
            X = 50, Y = 120, Width = 200, Height = 20, Value = "Grüße äöü ß",
        });

        var src = BlankPdf();
        var output = await new SignaturePdfService().RenderFinalAsync(req, src,
            new Dictionary<Guid, byte[]> { [participant.Id] = Png });

        var raw = System.Text.Encoding.Latin1.GetString(output);
        Assert.Matches(@"/Subtype\s*/Image", raw);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(output, 0, 4));
        using var reopened = PdfSharp.Pdf.IO.PdfReader.Open(new MemoryStream(output), PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        Assert.True(reopened.PageCount >= 2, "Audit-Seite fehlt");
    }
}
