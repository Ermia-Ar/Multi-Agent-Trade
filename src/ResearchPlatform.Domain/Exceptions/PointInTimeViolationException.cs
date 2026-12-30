namespace ResearchPlatform.Domain.Exceptions;

/// <summary>
/// Thrown when data with an availability timestamp strictly after a snapshot's
/// as-of cutoff is included in a point-in-time snapshot.
/// </summary>
public sealed class PointInTimeViolationException : Exception
{
    public PointInTimeViolationException()
    {
    }

    public PointInTimeViolationException(string message)
        : base(message)
    {
    }

    public PointInTimeViolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
