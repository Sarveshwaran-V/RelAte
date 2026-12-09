-- =========================================================================
-- RelAte: SSMS-Compatible Tier 1 Hybrid Retrieval Stored Procedure
-- Owner: Sarvesh (Track 1) & Priya (Track 3)
-- Description: Filters candidates by minimum experience + skill keyword match
-- and returns candidate metadata + embedding_json for cosine ranking in C#.
-- =========================================================================

USE RelAteDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE dbo.usp_HybridRetrieveCandidates
    @RequiredSkillsCsv NVARCHAR(MAX) = NULL,
    @MinExperience DECIMAL(4, 1) = 0.0,
    @TopK INT = 150
AS
BEGIN
    SET NOCOUNT ON;

    ;WITH RequestedSkills AS (
        SELECT LOWER(LTRIM(RTRIM(value))) AS skill_name
        FROM STRING_SPLIT(ISNULL(@RequiredSkillsCsv, ''), ',')
        WHERE LTRIM(RTRIM(value)) <> ''
    ),
    CandidateSkillMatches AS (
        SELECT
            c.candidate_id,
            COUNT(DISTINCT rs.skill_name) AS skill_match_count
        FROM dbo.candidates c
        LEFT JOIN dbo.candidate_skills cs
            ON c.candidate_id = cs.candidate_id
        LEFT JOIN RequestedSkills rs
            ON LOWER(cs.canonical_skill) = rs.skill_name
        WHERE c.total_experience_years >= (@MinExperience * 0.7)
        GROUP BY c.candidate_id
    )
    SELECT TOP (@TopK)
        c.candidate_id,
        c.full_name,
        c.email,
        c.linkedin_url,
        c.total_experience_years,
        c.current_or_last_role,
        c.raw_resume_text,
        csm.skill_match_count,
        ce.embedding_json,
        STRING_AGG(cs.canonical_skill, ', ') AS matched_canonical_skills
    FROM dbo.candidates c
    INNER JOIN CandidateSkillMatches csm
        ON c.candidate_id = csm.candidate_id
    LEFT JOIN dbo.candidate_embeddings ce
        ON c.candidate_id = ce.candidate_id
    LEFT JOIN dbo.candidate_skills cs
        ON c.candidate_id = cs.candidate_id
    GROUP BY
        c.candidate_id,
        c.full_name,
        c.email,
        c.linkedin_url,
        c.total_experience_years,
        c.current_or_last_role,
        c.raw_resume_text,
        csm.skill_match_count,
        ce.embedding_json
    ORDER BY
        csm.skill_match_count DESC,
        c.total_experience_years DESC;
END
GO
