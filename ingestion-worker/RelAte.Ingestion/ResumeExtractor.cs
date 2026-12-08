using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace RelAte.Ingestion;

public record ExtractedResume(
    [property: JsonPropertyName("file_path")] string FilePath,
    [property: JsonPropertyName("file_hash")] string FileHash,
    [property: JsonPropertyName("raw_text")] string RawText,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("phone")] string? Phone,
    [property: JsonPropertyName("linkedin_url")] string? LinkedInUrl,
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("file_type")] string FileType,
    [property: JsonPropertyName("extraction_status")] string ExtractionStatus,
    [property: JsonPropertyName("errors")] List<string> Errors
);

/// <summary>
/// Resume text & metadata extractor for Sivaram (Track 2A)
/// Supports PDF (PdfPig), DOCX (OpenXml), and TXT documents.
/// </summary>
public static class ResumeExtractor
{
    private static readonly Regex EmailRegex = new(
        @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
        RegexOptions.Compiled);

    private static readonly Regex IndianPhoneRegex = new(
        @"(?<!\d)(?:(?:\+91|91|0)[-\s]?)?[6-9](?:[-\s]?\d){9}(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex OtherPhoneRegex = new(
        @"(?<!\d)(?:\+?\d{1,3}[-.\s]?)?\(?\d{3}\)?[-.\s]?\d{3}[-.\s]?\d{4}(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex LinkedInRegex = new(
        @"(?:https?://)?(?:[a-z]{2,3}\.)?linkedin\.com/in/[\w\-%]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static ExtractedResume ProcessResume(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var errors = new List<string>();
        var hash = "";
        var text = "";
        var status = "success";

        try
        {
            hash = ComputeFileHash(filePath);

            if (ext is not (".pdf" or ".docx" or ".txt"))
            {
                status = "unsupported";
                errors.Add($"Unsupported file format: {ext}");
            }
            else
            {
                text = ExtractText(filePath);

                if (text.Length < 100)
                {
                    status = ext == ".pdf" ? "needs_ocr" : "failed";
                    errors.Add("Little or no text found.");
                }
            }
        }
        catch (Exception ex)
        {
            status = "failed";
            errors.Add(ex.Message);
        }

        return new ExtractedResume(
            FilePath: filePath,
            FileHash: hash,
            RawText: text,
            Email: Find(EmailRegex, text),
            Phone: Find(IndianPhoneRegex, text) ?? Find(OtherPhoneRegex, text),
            LinkedInUrl: Find(LinkedInRegex, text),
            FileName: Path.GetFileName(filePath),
            FileType: ext.TrimStart('.'),
            ExtractionStatus: status,
            Errors: errors
        );
    }

    public static string ComputeFileHash(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string ExtractText(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => ExtractPdfText(filePath),
            ".docx" => ExtractDocxText(filePath),
            ".txt" => File.ReadAllText(filePath).Trim(),
            _ => throw new NotSupportedException($"Unsupported file format: {ext}")
        };
    }

    public static string ExtractPdfText(string filePath)
    {
        using var document = PdfDocument.Open(filePath);
        var pages = document.GetPages().Select(p => ContentOrderTextExtractor.GetText(p));
        return string.Join(Environment.NewLine, pages).Trim();
    }

    public static string ExtractDocxText(string filePath)
    {
        using var wordDoc = WordprocessingDocument.Open(filePath, false);
        var main = wordDoc.MainDocumentPart;
        if (main?.Document?.Body is not { } body) return "";

        var headers = main.HeaderParts.SelectMany(h =>
            h.Header?.Descendants<Paragraph>() ?? Enumerable.Empty<Paragraph>());
        var footers = main.FooterParts.SelectMany(f =>
            f.Footer?.Descendants<Paragraph>() ?? Enumerable.Empty<Paragraph>());

        var lines = headers
            .Concat(body.Descendants<Paragraph>())
            .Concat(footers)
            .Select(GetParagraphText)
            .Where(t => !string.IsNullOrWhiteSpace(t));

        return string.Join(Environment.NewLine, lines).Trim();
    }

    private static string GetParagraphText(Paragraph paragraph)
    {
        var sb = new StringBuilder();
        foreach (var element in paragraph.Descendants())
        {
            if (element is Text text) sb.Append(text.Text);
            else if (element is TabChar or Break or CarriageReturn) sb.Append(' ');
        }
        return sb.ToString();
    }

    private static string? Find(Regex regex, string text)
    {
        var match = regex.Match(text);
        return match.Success ? match.Value : null;
    }
}