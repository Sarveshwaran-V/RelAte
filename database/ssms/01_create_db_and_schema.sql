-- =========================================================================
-- RelAte: SSMS / Local SQL Server Schema DDL
-- Owner: Sarvesh (Track 1)
-- Compatible with: SQL Server 2017 / 2019 / 2022 / Express / LocalDB in SSMS
-- Migration Note: Embeddings are stored as JSON float arrays in NVARCHAR(MAX)
-- so they can be cast directly to VECTOR(1536) when migrating to Azure SQL.
-- =========================================================================

IF DB_ID('RelAteDB') IS NULL
BEGIN
    CREATE DATABASE RelAteDB;
END
GO

USE RelAteDB;
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

-- 1. Candidates Table (Structured Candidate Profile)
IF OBJECT_ID('dbo.candidates', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.candidates (
        candidate_id UNIQUEIDENTIFIER DEFAULT NEWID() PRIMARY KEY,
        full_name NVARCHAR(200) NOT NULL,
        email NVARCHAR(255) NULL,
        phone NVARCHAR(50) NULL,
        linkedin_url NVARCHAR(500) NULL,
        total_experience_years DECIMAL(4, 1) NOT NULL DEFAULT 0.0,
        current_or_last_role NVARCHAR(200) NULL,
        raw_resume_text NVARCHAR(MAX) NULL,
        resume_file_path NVARCHAR(500) NULL,
        file_hash NVARCHAR(64) NULL,
        created_at DATETIME2 DEFAULT SYSUTCDATETIME() NOT NULL,
        updated_at DATETIME2 DEFAULT SYSUTCDATETIME() NOT NULL
    );

    CREATE NONCLUSTERED INDEX IX_candidates_experience
        ON dbo.candidates(total_experience_years);
    CREATE NONCLUSTERED INDEX IX_candidates_email
        ON dbo.candidates(email) WHERE email IS NOT NULL;
    CREATE NONCLUSTERED INDEX IX_candidates_file_hash
        ON dbo.candidates(file_hash) WHERE file_hash IS NOT NULL;
END
GO

-- 2. Candidate Canonical Skills (Normalized Skill Tags)
IF OBJECT_ID('dbo.candidate_skills', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.candidate_skills (
        skill_id BIGINT IDENTITY(1,1) PRIMARY KEY,
        candidate_id UNIQUEIDENTIFIER NOT NULL,
        canonical_skill NVARCHAR(100) NOT NULL,
        raw_skill_mention NVARCHAR(150) NULL,
        years_experience DECIMAL(3, 1) NULL,
        created_at DATETIME2 DEFAULT SYSUTCDATETIME() NOT NULL,
        CONSTRAINT FK_candidate_skills_candidate FOREIGN KEY (candidate_id)
            REFERENCES dbo.candidates(candidate_id) ON DELETE CASCADE
    );

    CREATE NONCLUSTERED INDEX IX_candidate_skills_canonical
        ON dbo.candidate_skills(canonical_skill) INCLUDE (candidate_id);
    CREATE NONCLUSTERED INDEX IX_candidate_skills_candidate
        ON dbo.candidate_skills(candidate_id);
END
GO

-- 3. Candidate Embeddings (SSMS-Compatible JSON Vector Storage)
-- Stores 1536-dim float array as JSON string '[0.01, -0.02, ...]'.
-- Converts 1:1 to Azure SQL VECTOR(1536) via CAST(embedding_json AS VECTOR(1536)).
IF OBJECT_ID('dbo.candidate_embeddings', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.candidate_embeddings (
        candidate_id UNIQUEIDENTIFIER PRIMARY KEY,
        embedding_json NVARCHAR(MAX) NOT NULL,
        model_name NVARCHAR(100) NOT NULL DEFAULT 'text-embedding-004',
        last_updated DATETIME2 DEFAULT SYSUTCDATETIME() NOT NULL,
        CONSTRAINT FK_candidate_embeddings_candidate FOREIGN KEY (candidate_id)
            REFERENCES dbo.candidates(candidate_id) ON DELETE CASCADE,
        CONSTRAINT CK_candidate_embeddings_isjson CHECK (ISJSON(embedding_json) = 1)
    );
END
GO
