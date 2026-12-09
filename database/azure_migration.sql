-- =========================================================================
-- RelAte: SSMS -> Azure SQL Migration Script
-- Owner: Sarvesh (Track 1)
-- Run this on Azure SQL Database after migrating tables/data from SSMS
-- (e.g., via BACPAC export/import or Azure Data Studio).
-- =========================================================================

-- 1. Add native VECTOR(1536, FLOAT32) column to candidate_embeddings
IF COL_LENGTH('dbo.candidate_embeddings', 'embedding') IS NULL
BEGIN
    ALTER TABLE dbo.candidate_embeddings
        ADD embedding VECTOR(1536, FLOAT32) NULL;
END
GO

-- 2. Convert JSON float arrays ('[0.01, ...]') into native Azure SQL VECTOR(1536)
UPDATE dbo.candidate_embeddings
SET embedding = CAST(embedding_json AS VECTOR(1536))
WHERE embedding IS NULL
  AND ISJSON(embedding_json) = 1;
GO

-- 3. (Optional) Once verified, enforce NOT NULL and drop legacy JSON column
-- ALTER TABLE dbo.candidate_embeddings ALTER COLUMN embedding VECTOR(1536, FLOAT32) NOT NULL;
-- ALTER TABLE dbo.candidate_embeddings DROP CONSTRAINT CK_candidate_embeddings_isjson;
-- ALTER TABLE dbo.candidate_embeddings DROP COLUMN embedding_json;
-- GO
