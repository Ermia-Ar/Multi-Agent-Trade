using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Immutable daily OHLCV market bar revision keyed by (Symbol, Date, Source, AvailableAtUtc).
/// </summary>
public sealed class MarketBar
{
    public string Symbol { get; }
    public DateOnly Date { get; }
    public decimal Open { get; }
    public decimal High { get; }
    public decimal Low { get; }
    public decimal Close { get; }
    public long Volume { get; }
    public decimal AdjustedClose { get; }
    public DateTimeOffset AvailableAtUtc { get; }
    public string Source { get; }
    public string ContentHash { get; }
    public DateTimeOffset? IngestedAtUtc { get; }

    public MarketBar(
        string symbol,
        DateOnly date,
        decimal open,
        decimal high,
        decimal low,
        decimal close,
        long volume,
        decimal adjustedClose,
        DateTimeOffset availableAtUtc,
        string source,
        DateTimeOffset? ingestedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            throw new ArgumentException("Symbol cannot be null, empty, or whitespace.", nameof(symbol));
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("Source cannot be null, empty, or whitespace.", nameof(source));
        }

        if (open <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(open), open, "Open price must be positive.");
        }

        if (high <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(high), high, "High price must be positive.");
        }

        if (low <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(low), low, "Low price must be positive.");
        }

        if (close <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(close), close, "Close price must be positive.");
        }

        if (adjustedClose <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(adjustedClose), adjustedClose, "Adjusted close price must be positive.");
        }

        if (volume < 0L)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), volume, "Volume cannot be negative.");
        }

        var maxOpenClose = Math.Max(open, close);
        if (high < maxOpenClose)
        {
            throw new ArgumentOutOfRangeException(
                nameof(high),
                high,
                $"High price ({high}) must be greater than or equal to max(open, close) ({maxOpenClose}).");
        }

        var minOpenClose = Math.Min(open, close);
        if (low > minOpenClose)
        {
            throw new ArgumentOutOfRangeException(
                nameof(low),
                low,
                $"Low price ({low}) must be less than or equal to min(open, close) ({minOpenClose}).");
        }

        Symbol = symbol.Trim().ToUpperInvariant();
        Date = date;
        Open = open;
        High = high;
        Low = low;
        Close = close;
        Volume = volume;
        AdjustedClose = adjustedClose;
        AvailableAtUtc = UtcTimestamp.NormalizeUtc(availableAtUtc);
        Source = source.Trim();
        IngestedAtUtc = ingestedAtUtc.HasValue ? UtcTimestamp.NormalizeUtc(ingestedAtUtc.Value) : null;
        ContentHash = Common.ContentHash.ComputeMarketBarHash(
            Symbol,
            Date,
            Open,
            High,
            Low,
            Close,
            Volume,
            AdjustedClose,
            AvailableAtUtc,
            Source);
    }

    /// <summary>
    /// Returns <see langword="true"/> when all key and OHLCV/adjusted_close fields match exactly.
    /// </summary>
    public bool HasSameContentAs(MarketBar other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return string.Equals(Symbol, other.Symbol, StringComparison.Ordinal)
            && Date == other.Date
            && string.Equals(Source, other.Source, StringComparison.Ordinal)
            && AvailableAtUtc.UtcTicks == other.AvailableAtUtc.UtcTicks
            && Open == other.Open
            && High == other.High
            && Low == other.Low
            && Close == other.Close
            && Volume == other.Volume
            && AdjustedClose == other.AdjustedClose;
    }
}
