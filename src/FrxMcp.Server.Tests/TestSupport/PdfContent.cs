using System.Security.Cryptography;
using System.Text;

namespace FrxMcp.Server.Tests;

/// <summary>
/// Hashes just the stream payloads of a PDF.
/// </summary>
/// <remarks>
/// PDFSimpleExport rasterises each page into an embedded JPEG, so the page content is a stream
/// rather than extractable text. It also writes a random <c>/ID</c> into the trailer, which makes
/// whole-file comparison useless — two renders of identical data differ. Hashing only the streams
/// gives a stable fingerprint of what was actually drawn.
/// </remarks>
internal static class PdfContent
{
    public static string HashStreams(byte[] pdf)
    {
        var begin = Encoding.ASCII.GetBytes("stream");
        var end = Encoding.ASCII.GetBytes("endstream");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var found = 0;
        var cursor = 0;

        while (true)
        {
            var start = IndexOf(pdf, begin, cursor);
            if (start < 0)
            {
                break;
            }

            var dataStart = start + begin.Length;
            if (dataStart < pdf.Length && pdf[dataStart] == (byte)'\r') dataStart++;
            if (dataStart < pdf.Length && pdf[dataStart] == (byte)'\n') dataStart++;

            var dataEnd = IndexOf(pdf, end, dataStart);
            if (dataEnd < 0)
            {
                break;
            }

            hash.AppendData(pdf, dataStart, dataEnd - dataStart);
            found++;
            cursor = dataEnd + end.Length;
        }

        if (found == 0)
        {
            throw new InvalidOperationException("The PDF contains no streams to compare.");
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static int IndexOf(byte[] haystack, byte[] needle, int startIndex)
    {
        for (var i = startIndex; i <= haystack.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return i;
            }
        }

        return -1;
    }
}
