using System.Security.Cryptography;
using System.Text;
using UglyToad.PdfPig;

namespace SapProject.Services;

public class PdfExtractorService
{
    public (string Text, string Sha256Hex) ExtractTextAndHash(byte[] pdfBytes)
    {
        var hashBytes = SHA256.HashData(pdfBytes);
        var sha256Hex = Convert.ToHexString(hashBytes).ToLowerInvariant();

        using var stream = new MemoryStream(pdfBytes);
        using var document = PdfDocument.Open(stream);

        var sb = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            sb.AppendLine(page.Text);
        }

        return (sb.ToString().Trim(), sha256Hex);
    }
}

