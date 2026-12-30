using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Deterministically ordered, immutable point-in-time dataset snapshot frozen at <see cref="AsOfUtc"/>.
/// Rejects any item whose <c>AvailableAtUtc</c> is strictly after <see cref="AsOfUtc"/>.
/// </summary>
public sealed class PointInTimeSnapshot
{
    public DateTimeOffset AsOfUtc { get; }
    public IReadOnlyList<MarketBar> MarketBars { get; }
    public IReadOnlyList<NewsItem> NewsItems { get; }
    public string SnapshotHash { get; }
    public SnapshotManifest Manifest { get; }

    public PointInTimeSnapshot(
        DateTimeOffset asOfUtc,
        IEnumerable<MarketBar> marketBars,
        IEnumerable<NewsItem> newsItems)
    {
        ArgumentNullException.ThrowIfNull(marketBars);
        ArgumentNullException.ThrowIfNull(newsItems);

        AsOfUtc = UtcTimestamp.NormalizeUtc(asOfUtc);

        var barsList = new List<MarketBar>();
        foreach (var bar in marketBars)
        {
            ArgumentNullException.ThrowIfNull(bar);
            if (bar.AvailableAtUtc > AsOfUtc)
            {
                throw new PointInTimeViolationException(
                    $"MarketBar ({bar.Symbol}, {bar.Date:yyyy-MM-dd}, {bar.Source}) has " +
                    $"available_at={UtcTimestamp.FormatCanonicalUtc(bar.AvailableAtUtc)} " +
                    $"strictly after as_of={UtcTimestamp.FormatCanonicalUtc(AsOfUtc)}.");
            }

            barsList.Add(bar);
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

        var newsList = new List<NewsItem>();
        foreach (var item in newsItems)
        {
            ArgumentNullException.ThrowIfNull(item);
            if (item.AvailableAtUtc > AsOfUtc)
            {
                throw new PointInTimeViolationException(
                    $"NewsItem '{item.Id}' has " +
                    $"available_at={UtcTimestamp.FormatCanonicalUtc(item.AvailableAtUtc)} " +
                    $"strictly after as_of={UtcTimestamp.FormatCanonicalUtc(AsOfUtc)}.");
            }

            newsList.Add(item);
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
        SnapshotHash = ContentHash.ComputeSnapshotHash(AsOfUtc, MarketBars, NewsItems);
        Manifest = SnapshotManifest.FromSnapshot(this);
    }
}
