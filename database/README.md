# Database Setup: SSMS (Local Dev) & Azure SQL (Production)

This directory contains database DDL scripts and stored procedures for the RelAte candidate intelligence engine.

## Path A: Local Development via SSMS (Current Phase)

Standard SQL Server / SQL Server Express / LocalDB in **SSMS** does not support the Azure SQL `VECTOR(1536, FLOAT32)` type yet. Use the scripts under `database/ssms/`, which store embeddings as JSON float arrays in `NVARCHAR(MAX)` with `ISJSON` validation:

1. Open **SSMS** and connect to your local SQL Server instance (e.g. `localhost`, `.\SQLEXPRESS`, or `(localdb)\MSSQLLocalDB`).
2. Run scripts in order:
   - `ssms/01_create_db_and_schema.sql` — Creates `RelAteDB`, `dbo.candidates`, `dbo.candidate_skills`, and `dbo.candidate_embeddings`.
   - `ssms/02_hybrid_retrieval_ssms.sql` — Installs `dbo.usp_HybridRetrieveCandidates` (keyword + experience filtering + JSON embeddings).
   - `ssms/03_seed_mock_ssms.sql` — Populates 3 sample candidates for immediate testing.

Set the local connection string in `appsettings.Development.json` or environment variable `AZURE_SQL_CONNECTION_STRING`:
```text
Server=(localdb)\MSSQLLocalDB;Database=RelAteDB;Trusted_Connection=True;TrustServerCertificate=True;
```

## Path B: Converting from SSMS to Azure SQL

When ready to cut over to **Azure SQL Database**:

1. Export/Import `RelAteDB` from SSMS to Azure SQL (e.g., **Tasks -> Deploy Database to Microsoft Azure SQL Database...** in SSMS, or BACPAC import).
2. Run `azure_migration.sql` on the Azure SQL database to add the native `VECTOR(1536, FLOAT32)` column and convert all `embedding_json` rows via `CAST(embedding_json AS VECTOR(1536))`.
3. Run `hybrid_retrieval.sql` on Azure SQL to switch `dbo.usp_HybridRetrieveCandidates` to native `VECTOR_DISTANCE('cosine', ...)`.

*(For a fresh Azure SQL instance with no SSMS data, run `schema.sql` and `hybrid_retrieval.sql` directly.)*
