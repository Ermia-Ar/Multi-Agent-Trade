using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Normalized composite point-in-time key identifying a single <see cref="MarketBar"/> revision.
/// </summary>
public sealed record MarketBarKey
{
    public string Symbol { get; }
    public DateOnly Date { get; }
    public string Source { get; }
    public DateTimeOffset AvailableAtUtc { get; }

    public MarketBarKey(string symbol, DateOnly date, string source, DateTimeOffset availableAtUtc)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol cannot be null, empty, or whitespace.", nameof(symbol));
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("Source cannot be null, empty, or whitespace.", nameof(source));
        }

        Symbol = symbol.Trim().ToUpperInvariant();
        Date = date;
        Source = source.Trim();
        AvailableAtUtc = UtcTimestamp.NormalizeUtc(availableAtUtc);
    }

    public static MarketBarKey From(MarketBar bar)
    {
        ArgumentNullException.ThrowIfNull(bar);
        return new MarketBarKey(bar.Symbol, bar.Date, bar.Source, bar.AvailableAtUtc);
    }
}

/// <summary>
/// Normalized composite point-in-time key identifying a single <see cref="NewsItem"/> revision.
/// </summary>
public sealed record NewsItemKey
{
    public string Id { get; }
    public DateTimeOffset AvailableAtUtc { get; }

    public NewsItemKey(string id, DateTimeOffset availableAtUtc)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("News item id cannot be null, empty, or whitespace.", nameof(id));
        }

        Id = id.Trim();
        AvailableAtUtc = UtcTimestamp.NormalizeUtc(availableAtUtc);
    }

    public static NewsItemKey From(NewsItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new NewsItemKey(item.Id, item.AvailableAtUtc);
    }
}

/// <summary>
/// Manifest entry pinning a specific <see cref="MarketBar"/> revision key and content hash.
/// </summary>
public sealed record MarketBarManifestEntry
{
    public string Symbol { get; }
    public DateOnly Date { get; }
    public string Source { get; }
    public DateTimeOffset AvailableAtUtc { get; }
    public string ContentHash { get; }

    public MarketBarManifestEntry(
        string symbol,
        DateOnly date,
        string source,
        DateTimeOffset availableAtUtc,
        string contentHash)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol cannot be null, empty, or whitespace.", nameof(symbol));
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("Source cannot be null, empty, or whitespace.", nameof(source));
        }

        if (string.IsNullOrWhiteSpace(contentHash))
        {
            throw new ArgumentException("ContentHash cannot be null, empty, or whitespace.", nameof(contentHash));
        }

        var normalizedHash = contentHash.Trim();
        if (!Common.ContentHash.IsValidSha256Hex(normalizedHash))
        {
            throw new ArgumentException(
                $"ContentHash must be a {Common.ContentHash.Sha256HexLength}-character lowercase hex SHA-256 digest.",
                nameof(contentHash));
        }

        Symbol = symbol.Trim().ToUpperInvariant();
        Date = date;
        Source = source.Trim();
        AvailableAtUtc = UtcTimestamp.NormalizeUtc(availableAtUtc);
        ContentHash = normalizedHash;
    }

    public MarketBarKey ToKey() => new(Symbol, Date, Source, AvailableAtUtc);

    public static MarketBarManifestEntry From(MarketBar bar)
    {
        ArgumentNullException.ThrowIfNull(bar);
        return new MarketBarManifestEntry(bar.Symbol, bar.Date, bar.Source, bar.AvailableAtUtc, bar.ContentHash);
    }
}

/// <summary>
/// Manifest entry pinning a specific <see cref="NewsItem"/> revision key and content hash.
/// </summary>
public sealed record NewsItemManifestEntry
{
    public string Id { get; }
    public DateTimeOffset AvailableAtUtc { get; }
    public string ContentHash { get; }

    public NewsItemManifestEntry(
        string id,
        DateTimeOffset availableAtUtc,
        string contentHash)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("News item id cannot be null, empty, or whitespace.", nameof(id));
        }

        if (string.IsNullOrWhiteSpace(contentHash))
        {
            throw new ArgumentException("ContentHash cannot be null, empty, or whitespace.", nameof(contentHash));
        }

        var normalizedHash = contentHash.Trim();
        if (!Common.ContentHash.IsValidSha256Hex(normalizedHash))
        {
            throw new ArgumentException(
                $"ContentHash must be a {Common.ContentHash.Sha256HexLength}-character lowercase hex SHA-256 digest.",
                nameof(contentHash));
        }

        Id = id.Trim();
        AvailableAtUtc = UtcTimestamp.NormalizeUtc(availableAtUtc);
        ContentHash = normalizedHash;
    }

    public NewsItemKey ToKey() => new(Id, AvailableAtUtc);

    public static NewsItemManifestEntry From(NewsItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new NewsItemManifestEntry(item.Id, item.AvailableAtUtc, item.ContentHash);
    }
}

/// <summary>
/// Deterministically ordered manifest of exact record keys and content hashes included in a
/// <see cref="PointInTimeSnapshot"/>, persisted per <see cref="DecisionRun"/> so reconstruction
/// never depends on caller-supplied filters or mutable point-in-time queries.
/// </summary>
public sealed class SnapshotManifest
{
    private const string DateFormat = "yyyy-MM-dd";

    public static SnapshotManifest Empty { get; } = new([], []);

    public IReadOnlyList<MarketBarManifestEntry> MarketBars { get; }
    public IReadOnlyList<NewsItemManifestEntry> NewsItems { get; }

    public SnapshotManifest(
        IEnumerable<MarketBarManifestEntry> marketBars,
        IEnumerable<NewsItemManifestEntry> newsItems)
    {
        ArgumentNullException.ThrowIfNull(marketBars);
        ArgumentNullException.ThrowIfNull(newsItems);

        var barsList = new List<MarketBarManifestEntry>();
        var barKeys = new HashSet<MarketBarKey>();
        foreach (var entry in marketBars)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!barKeys.Add(entry.ToKey()))
            {
                throw new ArgumentException(
                    $"Duplicate MarketBar key in SnapshotManifest: ({entry.Symbol}, {entry.Date.ToString(DateFormat, CultureInfo.InvariantCulture)}, " +
                    $"{entry.Source}, {UtcTimestamp.FormatCanonicalUtc(entry.AvailableAtUtc)}).",
                    nameof(marketBars));
            }

            barsList.Add(entry);
        }

        barsList.Sort(static (a, b) =>
        {
            var cmp = string.Compare(a.Symbol, b.Symbol, StringComparison.Ordinal);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = a.Date.CompareTo(b.Date);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = string.Compare(a.Source, b.Source, StringComparison.Ordinal);
            if (cmp != 0)
            {
                return cmp;
            }

            return a.AvailableAtUtc.UtcTicks.CompareTo(b.AvailableAtUtc.UtcTicks);
        });

        var newsList = new List<NewsItemManifestEntry>();
        var newsKeys = new HashSet<NewsItemKey>();
        foreach (var entry in newsItems)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!newsKeys.Add(entry.ToKey()))
            {
                throw new ArgumentException(
                    $"Duplicate NewsItem key in SnapshotManifest: ({entry.Id}, {UtcTimestamp.FormatCanonicalUtc(entry.AvailableAtUtc)}).",
                    nameof(newsItems));
            }

            newsList.Add(entry);
        }

        newsList.Sort(static (a, b) =>
        {
            var cmp = string.Compare(a.Id, b.Id, StringComparison.Ordinal);
            if (cmp != 0)
            {
                return cmp;
            }

            return a.AvailableAtUtc.UtcTicks.CompareTo(b.AvailableAtUtc.UtcTicks);
        });

        MarketBars = Array.AsReadOnly(barsList.ToArray());
        NewsItems = Array.AsReadOnly(newsList.ToArray());
    }

    public static SnapshotManifest FromSnapshot(PointInTimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new SnapshotManifest(
            snapshot.MarketBars.Select(MarketBarManifestEntry.From),
            snapshot.NewsItems.Select(NewsItemManifestEntry.From));
    }

    public string ToCanonicalJson()
    {
        var dto = new SnapshotManifestDto
        {
            MarketBars = MarketBars
                .Select(b => new MarketBarEntryDto
                {
                    Symbol = b.Symbol,
                    Date = b.Date.ToString(DateFormat, CultureInfo.InvariantCulture),
                    Source = b.Source,
                    AvailableAt = UtcTimestamp.FormatCanonicalUtc(b.AvailableAtUtc),
                    ContentHash = b.ContentHash
                })
                .ToArray(),
            NewsItems = NewsItems
                .Select(n => new NewsItemEntryDto
                {
                    Id = n.Id,
                    AvailableAt = UtcTimestamp.FormatCanonicalUtc(n.AvailableAtUtc),
                    ContentHash = n.ContentHash
                })
                .ToArray()
        };

        return JsonSerializer.Serialize(dto);
    }

    public static SnapshotManifest FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("SnapshotManifest JSON cannot be null, empty, or whitespace.");
        }

        SnapshotManifestDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<SnapshotManifestDto>(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"SnapshotManifest JSON is malformed: {ex.Message}", ex);
        }

        if (dto is null || dto.MarketBars is null || dto.NewsItems is null)
        {
            throw new FormatException("SnapshotManifest JSON must contain non-null 'market_bars' and 'news_items' arrays.");
        }

        var bars = new MarketBarManifestEntry[dto.MarketBars.Length];
        for (var i = 0; i < dto.MarketBars.Length; i++)
        {
            var entry = dto.MarketBars[i]
                ?? throw new FormatException($"SnapshotManifest 'market_bars[{i}]' cannot be null.");

            if (!DateOnly.TryParseExact(entry.Date, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw new FormatException($"SnapshotManifest 'market_bars[{i}].date' value '{entry.Date}' must use format '{DateFormat}'.");
            }

            var availableAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(entry.AvailableAt ?? string.Empty);
            bars[i] = new MarketBarManifestEntry(entry.Symbol ?? string.Empty, date, entry.Source ?? string.Empty, availableAtUtc, entry.ContentHash ?? string.Empty);
        }

        var news = new NewsItemManifestEntry[dto.NewsItems.Length];
        for (var i = 0; i < dto.NewsItems.Length; i++)
        {
            var entry = dto.NewsItems[i]
                ?? throw new FormatException($"SnapshotManifest 'news_items[{i}]' cannot be null.");

            var availableAtUtc = UtcTimestamp.ParseExplicitOffsetUtc(entry.AvailableAt ?? string.Empty);
            news[i] = new NewsItemManifestEntry(entry.Id ?? string.Empty, availableAtUtc, entry.ContentHash ?? string.Empty);
        }

        return new SnapshotManifest(bars, news);
    }

    private sealed class SnapshotManifestDto
    {
        [JsonPropertyName("market_bars")]
        public MarketBarEntryDto[]? MarketBars { get; set; }

        [JsonPropertyName("news_items")]
        public NewsItemEntryDto[]? NewsItems { get; set; }
    }

    private sealed class MarketBarEntryDto
    {
        [JsonPropertyName("symbol")]
        public string? Symbol { get; set; }

        [JsonPropertyName("date")]
        public string? Date { get; set; }

        [JsonPropertyName("source")]
        public string? Source { get; set; }

        [JsonPropertyName("available_at")]
        public string? AvailableAt { get; set; }

        [JsonPropertyName("content_hash")]
        public string? ContentHash { get; set; }
    }

    private sealed class NewsItemEntryDto
    {
        [JsonPropertyName("id")]
        public string? Id { get; set; }

        [JsonPropertyName("available_at")]
        public string? AvailableAt { get; set; }

        [JsonPropertyName("content_hash")]
        public string? ContentHash { get; set; }
    }
}
