using System.Text;

namespace FrxMcp.Server.Tests;

/// <summary>
/// Writes a small, valid, uncompressed single-page PDF with selectable text.
/// </summary>
/// <remarks>
/// The knowledge base tests need a PDF whose text PdfPig can extract. They used to copy a large
/// manual out of the repository's own <c>docs/</c> folder, which meant the fixture was not in
/// source control and every one of those tests failed on a fresh clone. Generating the fixture
/// keeps them self-contained.
/// </remarks>
internal static class MinimalPdf
{
    public static byte[] Create(IReadOnlyList<string> lines)
    {
        var content = BuildContentStream(lines);

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
                + "/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream"
        };

        var pdf = new MemoryStream();
        Append(pdf, "%PDF-1.4\n");

        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add((int)pdf.Length);
            Append(pdf, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xrefOffset = (int)pdf.Length;
        Append(pdf, $"xref\n0 {objects.Count + 1}\n");
        Append(pdf, "0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Append(pdf, $"{offset:D10} 00000 n \n");
        }

        Append(pdf, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        return pdf.ToArray();
    }

    private static string BuildContentStream(IReadOnlyList<string> lines)
    {
        var builder = new StringBuilder("BT\n/F1 14 Tf\n72 720 Td\n16 TL\n");

        foreach (var line in lines)
        {
            builder.Append('(').Append(Escape(line)).Append(") Tj\nT*\n");
        }

        return builder.Append("ET\n").ToString();
    }

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static void Append(Stream stream, string text)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }
}
