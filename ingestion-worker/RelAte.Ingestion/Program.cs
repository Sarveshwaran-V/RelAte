using System.Text.Json;
using System.Text.Json.Nodes;
using RelAte.Api.Services;
using RelAte.Ingestion;

var runTrack2B = args.Contains("--full");
var folder = args.FirstOrDefault(a => !a.StartsWith("--"));
if (folder == null || !Directory.Exists(folder))
{
    Console.WriteLine("Give a valid folder path.");
    return;
}

var inputDir = Path.GetFullPath(folder);
var outputDir = Path.Combine(Directory.GetParent(inputDir)!.FullName, "outputs");
Directory.CreateDirectory(outputDir);
var jsonOptions = new JsonSerializerOptions { WriteIndented = true };

ILlmProvider llm = new MockLlmProvider();
var normalizer = new SkillNormalizer(llm);
var embedder = new VectorEmbedder(llm, Environment.GetEnvironmentVariable("AZURE_SQL_CONNECTION_STRING") ?? "");

var seen = new HashSet<string>();
var counts = new Dictionary<string, int>();
using var report = new StreamWriter(Path.Combine(outputDir, "report.csv"));
report.WriteLine("file_path,status,is_resume");

void Record(string path, string status, bool? isResume)
{
    counts[status] = counts.GetValueOrDefault(status) + 1;
    report.WriteLine($"\"{path.Replace("\"", "\"\"")}\",{status},{isResume}");
    Console.WriteLine($"[{status}] {Path.GetFileName(path)}");
}

foreach (var file in Directory.EnumerateFiles(inputDir, "*", SearchOption.AllDirectories))
{
    try
    {
        var hash = ResumeExtractor.ComputeFileHash(file);
        if (!seen.Add(hash))
        {
            Record(file, "duplicate", null);
            continue;
        }

        var extracted = Path.GetExtension(file).Equals(".doc", StringComparison.OrdinalIgnoreCase)
            ? DocumentHelpers.ProcessDoc(file)
            : ResumeExtractor.ProcessResume(file);

        var success = extracted.ExtractionStatus == "success";
        var isResume = success && DocumentHelpers.LooksLikeResume(extracted);
        var sections = DocumentHelpers.GetSections(extracted.RawText);

        var json = JsonSerializer.SerializeToNode(extracted)!.AsObject();
        json["is_resume"] = success ? isResume : null;
        json["location"] = DocumentHelpers.GetLocation(extracted.RawText);
        foreach (var key in new[] { "summary", "education", "employment_history", "skills_section", "projects", "certifications" })
            json[key] = sections.GetValueOrDefault(key)?.Trim();

        File.WriteAllText(Path.Combine(outputDir, $"{extracted.FileName}_{hash[..8]}.json"), json.ToJsonString(jsonOptions));
        Record(file, extracted.ExtractionStatus, success ? isResume : null);

        if (runTrack2B && isResume)
        {
            var normalized = await normalizer.NormalizeSkillsAsync(extracted.RawText);
            var embedding = await embedder.GenerateEmbeddingAsync(normalized);
            await embedder.UpsertCandidateToAzureSqlAsync(extracted, normalized, embedding);
        }
    }
    catch (Exception ex)
    {
        Record(file, "error", null);
        Console.WriteLine(ex.Message);
    }
}

Console.WriteLine("\n" + string.Join(" | ", counts.Select(c => $"{c.Key}: {c.Value}")));