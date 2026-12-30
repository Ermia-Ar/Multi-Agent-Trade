namespace ResearchPlatform.Domain.Exceptions;

/// <summary>
/// Thrown when a timestamp is missing, malformed, lacks an explicit UTC offset,
/// or violates temporal ordering constraints.
/// </summary>
public sealed class InvalidTimestampException : Exception
{
    public InvalidTimestampException()
    {
    }

    public InvalidTimestampException(string message)
        : base(message)
    {
    }

    public InvalidTimestampException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
