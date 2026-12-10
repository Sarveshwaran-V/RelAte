using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using RelAte.Api.Services;

namespace RelAte.Ingestion;

public enum UpsertResult { DryRun, Inserted, SkippedDuplicate }

/// <summary>
/// Embedding Generation & SQL Batch Upsert Worker for Pradeep (Track 2B)
/// Supports SSMS (embedding_json) and Azure SQL migration.
/// </summary>
public class VectorEmbedder
{
    private const int ExpectedDimensions = 1536;   // must match VECTOR(1536) in Azure SQL
    private const int MaxEmbeddingAttempts = 3;

    private readonly ILlmProvider _llmProvider;
    private readonly string _connectionString;

    public VectorEmbedder(ILlmProvider llmProvider, string connectionString)
    {
        _llmProvider = llmProvider;
        _connectionString = connectionString;
    }

    public bool IsDryRun => string.IsNullOrWhiteSpace(_connectionString);

    public static string BuildDenseText(NormalizedCandidateProfile profile)
    {
        var skillNames = profile.Skills.Select(s => s.CanonicalSkill).Where(s => !string.IsNullOrEmpty(s));
        return $"Role: {profile.CurrentRole}. Experience: {profile.TotalExperienceYears} years. Skills: {string.Join(", ", skillNames)}.";
    }

    public async Task<float[]> GenerateEmbeddingAsync(NormalizedCandidateProfile profile)
    {
        var denseText = BuildDenseText(profile);
        var delayMs = 2000;

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var embedding = await _llmProvider.GenerateEmbeddingAsync(denseText);
                
                // The SSMS JSON column accepts any length, so we check here, before the data
                // reaches a database that would only complain during the Azure migration.
                if (embedding.Length != ExpectedDimensions)
                {
                    throw new InvalidDataException(
                        $"Embedding has {embedding.Length} dimensions, expected {ExpectedDimensions}.");
                }

                return embedding;
            }
            catch (Exception ex) when (attempt < MaxEmbeddingAttempts && SkillNormalizer.IsRetryable(ex))
            {
                Console.WriteLine($"[Warning] Embedding attempt {attempt} failed: {ex.Message}");

                if (ex is HttpRequestException)
                {
                    Console.WriteLine($"          Retrying in {delayMs}ms...");
                    await Task.Delay(delayMs);
                    delayMs *= 2;
                }
            }
        }
    }

    /// <summary>True when a candidate with this resume file hash is already stored.</summary>
    public async Task<bool> ExistsByFileHashAsync(string fileHash)
    {
        if (IsDryRun) return false;

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();

        await using var cmd = new SqlCommand("SELECT 1 FROM dbo.candidates WHERE file_hash = @FileHash;", conn);
        AddParam(cmd, "@FileHash", SqlDbType.NVarChar, fileHash, 64);

        return await cmd.ExecuteScalarAsync() is not null;
    }

    public async Task<UpsertResult> UpsertCandidateToSqlAsync(
        ExtractedResume extracted,
        NormalizedCandidateProfile normalized,
        float[] embedding,
        string? modelName = null)
    {
        modelName ??= string.Equals(Environment.GetEnvironmentVariable("LLM_PROVIDER"), "gemini", StringComparison.OrdinalIgnoreCase)
            ? Environment.GetEnvironmentVariable("Gemini__EmbeddingModel") ?? "gemini-embedding-001"
            : "fake-embedding";

        if (embedding.Length != ExpectedDimensions)
        {
            throw new InvalidDataException(
                $"Embedding has {embedding.Length} dimensions, expected {ExpectedDimensions}.");
        }

        if (IsDryRun)
        {
            Console.WriteLine($"[Dry Run] Skipping DB write: Candidate '{normalized.FullName}' with {normalized.Skills.Count} skills and {embedding.Length}-dim vector ready.");
            return UpsertResult.DryRun;
        }

        if (await ExistsByFileHashAsync(extracted.FileHash))
        {
            Console.WriteLine($"[Skipped] '{normalized.FullName}' already ingested (same file hash).");
            return UpsertResult.SkippedDuplicate;
        }

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var tx = (SqlTransaction)await conn.BeginTransactionAsync();

        try
        {
            var candidateId = Guid.NewGuid();

            // 1. Candidate row
            const string insertCandidateSql = """
                INSERT INTO dbo.candidates (candidate_id, full_name, email, phone, linkedin_url, total_experience_years, current_or_last_role, raw_resume_text, resume_file_path, file_hash)
                VALUES (@Id, @Name, @Email, @Phone, @LinkedIn, @Exp, @Role, @RawText, @Path, @FileHash);
                """;

            await using (var cmd = new SqlCommand(insertCandidateSql, conn, tx))
            {
                AddParam(cmd, "@Id", SqlDbType.UniqueIdentifier, candidateId);
                AddParam(cmd, "@Name", SqlDbType.NVarChar, normalized.FullName, 200);
                AddParam(cmd, "@Email", SqlDbType.NVarChar, extracted.Email, 255);
                AddParam(cmd, "@Phone", SqlDbType.NVarChar, extracted.Phone, 50);
                AddParam(cmd, "@LinkedIn", SqlDbType.NVarChar, extracted.LinkedInUrl, 500);

                var exp = cmd.Parameters.Add("@Exp", SqlDbType.Decimal);
                exp.Precision = 4;
                exp.Scale = 1;
                exp.Value = (decimal)Math.Round(normalized.TotalExperienceYears, 1);

                AddParam(cmd, "@Role", SqlDbType.NVarChar, normalized.CurrentRole, 200);
                AddParam(cmd, "@RawText", SqlDbType.NVarChar, extracted.RawText, -1);   // -1 = NVARCHAR(MAX)
                AddParam(cmd, "@Path", SqlDbType.NVarChar, extracted.FilePath, 500);
                AddParam(cmd, "@FileHash", SqlDbType.NVarChar, extracted.FileHash, 64);
                await cmd.ExecuteNonQueryAsync();
            }

            // 2. All skills in ONE bulk operation instead of one INSERT per skill
            if (normalized.Skills.Count > 0)
            {
                var table = new DataTable();
                table.Columns.Add("candidate_id", typeof(Guid));
                table.Columns.Add("canonical_skill", typeof(string));
                table.Columns.Add("raw_skill_mention", typeof(string));
                table.Columns.Add("years_experience", typeof(decimal));

                foreach (var skill in normalized.Skills)
                {
                    object raw = string.IsNullOrEmpty(skill.RawMention) ? DBNull.Value : skill.RawMention;
                    object years = skill.YearsExperience is double y ? (decimal)Math.Round(y, 1) : DBNull.Value;
                    table.Rows.Add(candidateId, skill.CanonicalSkill, raw, years);
                }

                using var bulk = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx)
                {
                    DestinationTableName = "dbo.candidate_skills",
                    BatchSize = 500
                };
                foreach (DataColumn column in table.Columns)
                {
                    bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                }
                await bulk.WriteToServerAsync(table);
            }

            // 3. Embedding (SSMS JSON array format; converts 1:1 to Azure SQL VECTOR)
            const string insertEmbeddingSql = """
                INSERT INTO dbo.candidate_embeddings (candidate_id, embedding_json, model_name)
                VALUES (@CandidateId, @EmbeddingJson, @ModelName);
                """;

            await using (var cmd = new SqlCommand(insertEmbeddingSql, conn, tx))
            {
                AddParam(cmd, "@CandidateId", SqlDbType.UniqueIdentifier, candidateId);
                AddParam(cmd, "@EmbeddingJson", SqlDbType.NVarChar, JsonSerializer.Serialize(embedding), -1);
                AddParam(cmd, "@ModelName", SqlDbType.NVarChar, modelName, 100);
                await cmd.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            Console.WriteLine($"[Success] Ingested candidate '{normalized.FullName}' (ID: {candidateId}) into SQL Server.");
            return UpsertResult.Inserted;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    // Explicit SQL types: no guessing, and null becomes SQL NULL.
    private static void AddParam(SqlCommand cmd, string name, SqlDbType type, object? value, int size = 0)
    {
        var parameter = size == 0 ? cmd.Parameters.Add(name, type) : cmd.Parameters.Add(name, type, size);
        parameter.Value = value ?? DBNull.Value;
    }
}
