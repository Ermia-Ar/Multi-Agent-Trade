using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Immutable news item revision keyed by (Id, AvailableAtUtc).
/// <see cref="ContentHash"/> is always computed internally over normalized fields.
/// </summary>
public sealed class NewsItem
{
    public string Id { get; }
    public DateTimeOffset PublishedAtUtc { get; }
    public DateTimeOffset AvailableAtUtc { get; }
    public string Source { get; }
    public IReadOnlyList<string> Symbols { get; }
    public string Title { get; }
    public string Content { get; }
    public string? Url { get; }
    public string ContentHash { get; }
    public DateTimeOffset? IngestedAtUtc { get; }

    /// <summary>
    /// Creates a normalized <see cref="NewsItem"/> and computes <see cref="ContentHash"/> automatically.
    /// Throws <see cref="InvalidTimestampException"/> if <paramref name="publishedAtUtc"/> is after
    /// <paramref name="availableAtUtc"/> (availability cannot precede publication per TDD §6).
    /// </summary>
    public NewsItem(
        string id,
        DateTimeOffset publishedAtUtc,
        DateTimeOffset availableAtUtc,
        string source,
        IEnumerable<string>? symbols,
        string title,
        string content,
        string? url = null,
        DateTimeOffset? ingestedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("News item id cannot be null, empty, or whitespace.", nameof(id));
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("News item source cannot be null, empty, or whitespace.", nameof(source));
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("News item title cannot be null, empty, or whitespace.", nameof(title));
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("News item content cannot be null, empty, or whitespace.", nameof(content));
        }

        var normalizedPublished = UtcTimestamp.NormalizeUtc(publishedAtUtc);
        var normalizedAvailable = UtcTimestamp.NormalizeUtc(availableAtUtc);

        if (normalizedPublished > normalizedAvailable)
        {
            throw new InvalidTimestampException(
                $"News item '{id.Trim()}' cannot be available ({UtcTimestamp.FormatCanonicalUtc(normalizedAvailable)}) " +
                $"before it was published ({UtcTimestamp.FormatCanonicalUtc(normalizedPublished)}).");
        }

        Id = id.Trim();
        PublishedAtUtc = normalizedPublished;
        AvailableAtUtc = normalizedAvailable;
        Source = source.Trim();
        Symbols = Common.ContentHash.NormalizeSymbols(symbols);
        Title = title.Trim();
        Content = content.Trim();
        Url = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        IngestedAtUtc = ingestedAtUtc.HasValue ? UtcTimestamp.NormalizeUtc(ingestedAtUtc.Value) : null;

        ContentHash = Common.ContentHash.ComputeNewsItemHash(
            Id,
            PublishedAtUtc,
            AvailableAtUtc,
            Source,
            Symbols,
            Title,
            Content,
            Url);
    }

    /// <summary>
    /// Returns <see langword="true"/> when the internally computed SHA-256 content hashes match.
    /// </summary>
    public bool HasSameContentAs(NewsItem other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal);
    }
}
