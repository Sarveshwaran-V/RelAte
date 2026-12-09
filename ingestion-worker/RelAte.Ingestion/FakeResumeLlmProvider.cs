using RelAte.Api.Models;
using RelAte.Api.Services;

namespace RelAte.Ingestion;

/// <summary>
/// Test double: returns fixed, realistic resume JSON so the pipeline can run
/// offline, without an API key or network.
/// </summary>
public class FakeResumeLlmProvider : ILlmProvider
{
    public Task<string> GenerateTextAsync(string prompt, string? systemInstruction = null, double temperature = 0.2)
    {
        const string json = """
            {
              "full_name": "Arjun Mehta",
              "total_experience_years": 4,
              "current_role": "Software Engineer",
              "skills": [
                { "canonical_skill": "ASP.NET Core", "raw_mention": "ASP.NET Core 8", "years_experience": 4 },
                { "canonical_skill": "C#", "raw_mention": "C# developer", "years_experience": 4 },
                { "canonical_skill": "SQL Server", "raw_mention": "MS SQL", "years_experience": 4 },
                { "canonical_skill": "JavaScript", "raw_mention": "JS", "years_experience": null },
                { "canonical_skill": "Docker", "raw_mention": "Docker", "years_experience": 2 }
              ]
            }
            """;
        return Task.FromResult(json);
    }

    public Task<ParsedJD> ParseJobDescriptionAsync(string rawJdText)
    {
        throw new NotSupportedException("The ingestion pipeline does not parse job descriptions.");
    }

    public Task<float[]> GenerateEmbeddingAsync(string text)
    {
        var vector = new float[1536];
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = (i % 10) * 0.01f;
        }
        return Task.FromResult(vector);
    }
}