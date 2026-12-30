using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Domain.Tests;

public sealed class MarketBarTests
{
    private static readonly DateOnly TradingDate = new(2026, 1, 6);
    private static readonly DateTimeOffset AvailableUtc = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Constructor_UppercasesSymbolTrimsSourceAndNormalizesTimestampToUtc()
    {
        var bar = new MarketBar(
            symbol: " aapl ",
            date: TradingDate,
            open: 100m,
            high: 105m,
            low: 99m,
            close: 104m,
            volume: 1_000_000L,
            adjustedClose: 104m,
            availableAtUtc: new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(-5)),
            source: " csv ");

        Assert.Equal("AAPL", bar.Symbol);
        Assert.Equal("csv", bar.Source);
        Assert.Equal(TimeSpan.Zero, bar.AvailableAtUtc.Offset);
        Assert.Equal(AvailableUtc.UtcTicks, bar.AvailableAtUtc.UtcTicks);
    }

    [Fact]
    public void Constructor_AcceptsZeroVolumeAndBoundaryHighLow()
    {
        var bar = new MarketBar(
            symbol: "MSFT",
            date: TradingDate,
            open: 200m,
            high: 205m,
            low: 200m,
            close: 205m,
            volume: 0L,
            adjustedClose: 205m,
            availableAtUtc: AvailableUtc,
            source: "fixture");

        Assert.Equal(0L, bar.Volume);
        Assert.Equal(205m, bar.High);
        Assert.Equal(200m, bar.Low);
    }

    [Fact]
    public void HasSameContentAs_ReturnsTrueForEquivalentNormalizedBars()
    {
        var barA = new MarketBar("aapl", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture");
        var barB = new MarketBar(
            "AAPL",
            TradingDate,
            100.00m,
            105.0m,
            99m,
            104m,
            500,
            104m,
            new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(-5)),
            " fixture ");

        Assert.True(barA.HasSameContentAs(barB));
    }

    [Theory]
    [InlineData("symbol")]
    [InlineData("date")]
    [InlineData("open")]
    [InlineData("high")]
    [InlineData("low")]
    [InlineData("close")]
    [InlineData("volume")]
    [InlineData("adjustedClose")]
    [InlineData("availableAt")]
    [InlineData("source")]
    public void HasSameContentAs_ReturnsFalseWhenAnyFieldDiffers(string field)
    {
        var baseline = new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture");

        var other = field switch
        {
            "symbol" => new MarketBar("MSFT", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture"),
            "date" => new MarketBar("AAPL", TradingDate.AddDays(1), 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture"),
            "open" => new MarketBar("AAPL", TradingDate, 101m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture"),
            "high" => new MarketBar("AAPL", TradingDate, 100m, 106m, 99m, 104m, 500, 104m, AvailableUtc, "fixture"),
            "low" => new MarketBar("AAPL", TradingDate, 100m, 105m, 98m, 104m, 500, 104m, AvailableUtc, "fixture"),
            "close" => new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 103m, 500, 104m, AvailableUtc, "fixture"),
            "volume" => new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 501, 104m, AvailableUtc, "fixture"),
            "adjustedClose" => new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 500, 103.5m, AvailableUtc, "fixture"),
            "availableAt" => new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc.AddSeconds(1), "fixture"),
            "source" => new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "other"),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };

        Assert.False(baseline.HasSameContentAs(other));
    }

    [Theory]
    [InlineData("", "fixture")]
    [InlineData("   ", "fixture")]
    [InlineData("AAPL", "")]
    [InlineData("AAPL", "  ")]
    public void Constructor_RejectsBlankSymbolOrSource(string symbol, string source)
    {
        Assert.Throws<ArgumentException>(() =>
            new MarketBar(symbol, TradingDate, 100m, 105m, 99m, 104m, 100, 104m, AvailableUtc, source));
    }

    [Theory]
    [InlineData(0, 105, 99, 104, 100, 104)]
    [InlineData(-1, 105, 99, 104, 100, 104)]
    [InlineData(100, 0, 99, 104, 100, 104)]
    [InlineData(100, 105, 0, 104, 100, 104)]
    [InlineData(100, 105, -5, 104, 100, 104)]
    [InlineData(100, 105, 99, 0, 100, 104)]
    [InlineData(100, 105, 99, 104, 100, 0)]
    [InlineData(100, 105, 99, 104, 100, -2)]
    [InlineData(100, 103, 99, 104, 100, 104)] // high < close
    [InlineData(105, 104, 99, 102, 100, 102)] // high < open
    [InlineData(100, 105, 101, 104, 100, 104)] // low > open
    [InlineData(104, 105, 103, 102, 100, 102)] // low > close
    [InlineData(100, 105, 99, 104, -1, 104)] // negative volume
    public void Constructor_RejectsInvalidPricesOrVolume(
        decimal open,
        decimal high,
        decimal low,
        decimal close,
        long volume,
        decimal adjustedClose)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MarketBar("AAPL", TradingDate, open, high, low, close, volume, adjustedClose, AvailableUtc, "fixture"));
    }

    [Fact]
    public void HasSameContentAs_ThrowsForNull()
    {
        var bar = new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 100, 104m, AvailableUtc, "fixture");

        Assert.Throws<ArgumentNullException>(() => bar.HasSameContentAs(null!));
    }

    [Fact]
    public void ContentHash_IsDeterministicInsensitiveToTrailingZerosAndIngestedAtUtc()
    {
        var barA = new MarketBar("aapl", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture");
        var barB = new MarketBar(
            "AAPL",
            TradingDate,
            100.00m,
            105.0m,
            99.000m,
            104.0m,
            500,
            104.00m,
            AvailableUtc.ToOffset(TimeSpan.FromHours(-5)),
            " fixture ",
            ingestedAtUtc: new DateTimeOffset(2026, 1, 7, 5, 0, 0, TimeSpan.FromHours(-5)));

        Assert.Null(barA.IngestedAtUtc);
        Assert.NotNull(barB.IngestedAtUtc);
        Assert.Equal(TimeSpan.Zero, barB.IngestedAtUtc.Value.Offset);
        Assert.Equal(new DateTimeOffset(2026, 1, 7, 10, 0, 0, TimeSpan.Zero).UtcTicks, barB.IngestedAtUtc.Value.UtcTicks);
        Assert.True(ResearchPlatform.Domain.Common.ContentHash.IsValidSha256Hex(barA.ContentHash));
        Assert.Equal(barA.ContentHash, barB.ContentHash);
        Assert.True(barA.HasSameContentAs(barB));
    }

    [Fact]
    public void ContentHash_ChangesWhenAnyMarketFieldDiffers()
    {
        var baseline = new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 500, 104m, AvailableUtc, "fixture");
        var changedClose = new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104.01m, 500, 104m, AvailableUtc, "fixture");
        var changedVolume = new MarketBar("AAPL", TradingDate, 100m, 105m, 99m, 104m, 501, 104m, AvailableUtc, "fixture");

        Assert.NotEqual(baseline.ContentHash, changedClose.ContentHash);
        Assert.NotEqual(baseline.ContentHash, changedVolume.ContentHash);
    }
}
