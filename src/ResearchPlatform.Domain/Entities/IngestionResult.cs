namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Summary of an append-only idempotent ingestion batch.
/// </summary>
public sealed record IngestionResult(int InsertedCount, int SkippedCount);
