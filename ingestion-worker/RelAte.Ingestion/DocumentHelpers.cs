using System.Diagnostics;
using System.Text.RegularExpressions;

namespace RelAte.Ingestion;

public static class DocumentHelpers
{
    private const string Soffice = @"C:\Program Files\LibreOffice\program\soffice.exe";

    private static readonly Dictionary<string, string> Headings = new()
    {
        ["summary"] = @"^(professional |career |profile )?(summary|profile|objective)$",
        ["education"] = @"^(education(al)?( (qualifications?|details|and qualifications))?|academic (details|qualifications?|profile)|academics)$",
        ["employment_history"] = @"^((work|professional|employment) (experience|history)|experience( details)?|employment)$",
        ["skills_section"] = @"^((technical|key|core|it) )?(skills?( set| summary)?|skillset|competencies)$",
        ["projects"] = @"^((key|academic|major) )?projects?( (details|experience|summary))?$",
        ["certifications"] = @"^(certifications?|certificates)$",
        ["other"] = @"^(achievements|awards|languages|interests|hobbies|declaration|personal (details|information|profile))$"
    };

    // Converts a legacy .doc to a temporary .docx, then extracts it
    public static ExtractedResume ProcessDoc(string file)
    {
        var tempDir = Directory.CreateTempSubdirectory("relate_").FullName;
        try
        {
            if (File.Exists(Soffice))
            {
                var info = new ProcessStartInfo(Soffice) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { "--headless", "--convert-to", "docx", "--outdir", tempDir, file })
                    info.ArgumentList.Add(a);

                using var process = Process.Start(info)!;
                if (!process.WaitForExit(60000)) process.Kill(true);
            }

            var converted = Directory.GetFiles(tempDir, "*.docx").FirstOrDefault();
            if (converted == null)
            {
                var failed = ResumeExtractor.ProcessResume(file);
                failed.Errors.Add("DOC conversion failed. Check that LibreOffice is installed and closed.");
                return failed;
            }

            return ResumeExtractor.ProcessResume(converted) with
            {
                FilePath = file,
                FileName = Path.GetFileName(file),
                FileType = "doc",
                FileHash = ResumeExtractor.ComputeFileHash(file)
            };
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    public static Dictionary<string, string> GetSections(string text)
    {
        var sections = new Dictionary<string, string>();
        string? current = null;

        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            var title = line.TrimEnd(':', ' ', '-').ToLowerInvariant();
            var heading = Headings.FirstOrDefault(h => Regex.IsMatch(title, h.Value)).Key;

            if (heading != null) current = heading;
            else if (current != null && current != "other" && line.Length > 0)
                sections[current] = sections.GetValueOrDefault(current, "") + line + "\n";
        }
        return sections;
    }

    // Simple rule-based score, so the decision can be explained
    public static bool LooksLikeResume(ExtractedResume r)
    {
        var text = r.RawText.ToLowerInvariant();
        var start = text[..Math.Min(300, text.Length)];
        if (start.Contains("job description") || start.Contains("interview log") || start.Contains("interview feedback"))
            return false;

        var words = new[] { "experience", "education", "skills", "project", "certif", "summary", "objective" };
        var score = words.Count(text.Contains) + (r.Email != null || r.Phone != null ? 2 : 0);
        return score >= 4;
    }

    public static string? GetLocation(string text)
    {
        var match = Regex.Match(text, @"^\s*(?:current location|location|address)\s*[:\-]\s*(.+)$",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
}