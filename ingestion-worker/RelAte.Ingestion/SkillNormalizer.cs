using System.Text.Json;
using System.Text.Json.Serialization;
using RelAte.Api.Services;

namespace RelAte.Ingestion;

public class CandidateSkillInfo
{
    [JsonPropertyName("canonical_skill")]
    public string CanonicalSkill { get; set; } = string.Empty;

    [JsonPropertyName("raw_mention")]
    public string RawMention { get; set; } = string.Empty;

    [JsonPropertyName("years_experience")]
    public double? YearsExperience { get; set; }
}

public class NormalizedCandidateProfile
{
    [JsonPropertyName("full_name")]
    public string FullName { get; set; } = string.Empty;

    [JsonPropertyName("total_experience_years")]
    public double TotalExperienceYears { get; set; }

    [JsonPropertyName("current_role")]
    public string CurrentRole { get; set; } = string.Empty;

    [JsonPropertyName("skills")]
    public List<CandidateSkillInfo> Skills { get; set; } = new();
}

/// <summary>
/// Skill Normalization Pipeline for Pradeep (Track 2B)
/// Standardizes variations like 'ASP.NET Core 8', 'C# developer' into canonical tags.
/// Includes exponential backoff for Gemini Flash free-tier quotas.
/// </summary>
public class SkillNormalizer
{
    private const string SystemInstruction = """
        You are a technical talent taxonomy parser.
        Read the resume text and return ONLY one JSON object, with no markdown, using exactly these keys:
        {
          "full_name": "string",
          "total_experience_years": number,
          "current_role": "string",
          "skills": [
            { "canonical_skill": "string", "raw_mention": "string", "years_experience": number or null }
          ]
        }
        Rules:
        - total_experience_years: total years of professional experience as a number. Use 0 if unknown.
        - current_role: the most recent job title only, for example "Software Engineer".
        - canonical_skill: one standard name per skill, for example "JavaScript" not "JS", "SQL Server" not "MSSQL", "C#" not "C# developer".
        - raw_mention: the skill exactly as written in the resume.
        - years_experience: a number if the resume states or clearly implies it, otherwise null.
        """;

    // Limits below match the column sizes in database/schema.sql
    private const int MaxNameLength = 200;          // candidates.full_name, current_or_last_role NVARCHAR(200)
    private const int MaxSkillNameLength = 100;     // candidate_skills.canonical_skill NVARCHAR(100)
    private const int MaxRawMentionLength = 150;    // candidate_skills.raw_skill_mention NVARCHAR(150)
    private const double MaxSkillYears = 99.9;      // candidate_skills.years_experience DECIMAL(3,1)
    private const double MaxTotalYears = 99.9;      // sanity limit for total experience

    // Known spelling variants -> the one agreed name the scorer will compare against.
    // OrdinalIgnoreCase means "JS", "js" and "Js" all find the same entry.
    private static readonly Dictionary<string, string> SkillAliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["js"] = "JavaScript",
            ["c sharp"] = "C#",
            ["csharp"] = "C#",
            ["mssql"] = "SQL Server",
            ["ms sql"] = "SQL Server",
            ["dotnet core"] = ".NET Core",
            [".net core"] = ".NET Core"
        };

    private readonly ILlmProvider _llmProvider;

    public SkillNormalizer(ILlmProvider llmProvider)
    {
        _llmProvider = llmProvider;
    }

    // Maps a skill name to its agreed spelling, or returns it unchanged.
    public static string CleanSkillName(string? raw)
    {
        var trimmed = raw?.Trim() ?? string.Empty;

        if (SkillAliases.TryGetValue(trimmed, out var canonical))
        {
            return canonical;
        }

        return trimmed;
    }

    private static string Truncate(string? value, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    // Final safety net: guarantees the profile fits the database before we try to save it.
    private static void ValidateAndCleanProfile(NormalizedCandidateProfile profile)
    {
        // --- Candidate-level fields ---
        profile.FullName = Truncate(profile.FullName, MaxNameLength);
        if (string.IsNullOrWhiteSpace(profile.FullName))
        {
            throw new InvalidDataException("The LLM response did not contain a candidate name.");
        }

        profile.CurrentRole = Truncate(profile.CurrentRole, MaxNameLength);

        if (profile.TotalExperienceYears < 0 || profile.TotalExperienceYears > MaxTotalYears)
        {
            profile.TotalExperienceYears = 0;
        }

        // --- Skills ---
        profile.Skills ??= new List<CandidateSkillInfo>();

        profile.Skills.RemoveAll(s => s is null);

        foreach (var skill in profile.Skills)
        {
            skill.CanonicalSkill = CleanSkillName(skill.CanonicalSkill);
            skill.RawMention = Truncate(skill.RawMention, MaxRawMentionLength);

            if (skill.YearsExperience < 0 || skill.YearsExperience > MaxSkillYears)
            {
                skill.YearsExperience = null;   // unknown is better than wrong
            }
        }

        profile.Skills.RemoveAll(s => string.IsNullOrWhiteSpace(s.CanonicalSkill));
        profile.Skills.RemoveAll(s => s.CanonicalSkill.Length > MaxSkillNameLength);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        profile.Skills.RemoveAll(s => !seen.Add(s.CanonicalSkill));
    }

    private static NormalizedCandidateProfile ParseProfile(string response)
    {
        var clean = response.Trim();
        if (clean.StartsWith("```json", StringComparison.OrdinalIgnoreCase)) clean = clean[7..];
        else if (clean.StartsWith("```")) clean = clean[3..];
        if (clean.EndsWith("```")) clean = clean[..^3];

        var profile = JsonSerializer.Deserialize<NormalizedCandidateProfile>(clean.Trim());
        return profile ?? throw new JsonException("The LLM returned an empty JSON value.");
    }

    // Retry only problems that can go away by themselves.
    internal static bool IsRetryable(Exception ex)
    {
        if (ex is JsonException) return true;   // the LLM may answer correctly next time

        if (ex is HttpRequestException http)
        {
            var code = (int?)http.StatusCode;
            return code is null || code == 429 || code >= 500;   // network issue, rate limit, server error
        }

        return false;   // bad API key, bad config, invalid data: retrying cannot help
    }

    public async Task<NormalizedCandidateProfile> NormalizeSkillsAsync(string rawResumeText)
    {
        var truncated = rawResumeText.Length > 4000 ? rawResumeText[..4000] : rawResumeText;
        var prompt = $"Resume Content:\n\n{truncated}";

        const int maxAttempts = 3;
        var delayMs = 2000;

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var response = await _llmProvider.GenerateTextAsync(prompt, SystemInstruction, temperature: 0.0);
                var profile = ParseProfile(response);
                ValidateAndCleanProfile(profile);
                return profile;
            }
            catch (Exception ex) when (attempt < maxAttempts && IsRetryable(ex))
            {
                Console.WriteLine($"[Warning] Normalization attempt {attempt} failed: {ex.Message}");

                // Only wait for server/rate-limit problems. A bad JSON answer can be retried immediately.
                if (ex is HttpRequestException)
                {
                    Console.WriteLine($"          Retrying in {delayMs}ms...");
                    await Task.Delay(delayMs);
                    delayMs *= 2;
                }
            }
        }
    }
}