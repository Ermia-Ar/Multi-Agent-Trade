namespace ResearchPlatform.Domain.Exceptions;

/// <summary>
/// Thrown when an ingested record shares a revision key with an existing record
/// but contains different content.
/// </summary>
public sealed class IngestionConflictException : Exception
{
    public IngestionConflictException()
    {
    }

    public IngestionConflictException(string message)
        : base(message)
    {
    }

    public IngestionConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
