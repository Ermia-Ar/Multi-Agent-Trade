using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Exceptions;

namespace ResearchPlatform.Domain.Tests;

public sealed class UtcTimestampTests
{
    [Theory]
    [InlineData("2026-01-06T22:00:00Z")]
    [InlineData("2026-01-06T22:00:00z")]
    [InlineData("2026-01-06t22:00:00z")]
    [InlineData("2026-01-06T22:00:00+00:00")]
    [InlineData("2026-01-06T22:00:00-00:00")]
    [InlineData("2026-01-06T17:00:00-05:00")]
    [InlineData("2026-01-07T03:30:00+05:30")]
    public void ParseExplicitOffsetUtc_AcceptsExplicitOffsetsAndNormalizesToSameInstant(string raw)
    {
        var expected = new DateTimeOffset(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

        var actual = UtcTimestamp.ParseExplicitOffsetUtc(raw);

        Assert.Equal(TimeSpan.Zero, actual.Offset);
        Assert.Equal(expected.UtcTicks, actual.UtcTicks);
    }

    [Theory]
    [InlineData("2026-01-06T22:00:00.1Z", 1_000_000)]
    [InlineData("2026-01-06T22:00:00.12Z", 1_200_000)]
    [InlineData("2026-01-06T22:00:00.123Z", 1_230_000)]
    [InlineData("2026-01-06T22:00:00.1234Z", 1_234_000)]
    [InlineData("2026-01-06T22:00:00.12345Z", 1_234_500)]
    [InlineData("2026-01-06T22:00:00.123456Z", 1_234_560)]
    [InlineData("2026-01-06T22:00:00.1234567Z", 1_234_567)]
    public void ParseExplicitOffsetUtc_AcceptsOneToSevenFractionalDigits(string raw, long expectedSubSecondTicks)
    {
        var baseInstant = new DateTimeOffset(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

        var actual = UtcTimestamp.ParseExplicitOffsetUtc(raw);

        Assert.Equal(TimeSpan.Zero, actual.Offset);
        Assert.Equal(baseInstant.UtcTicks + expectedSubSecondTicks, actual.UtcTicks);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    [InlineData("2026-01-06T22:00:00")]
    [InlineData("2026-01-06 22:00:00")]
    [InlineData("2026-01-06 22:00:00Z")]
    [InlineData("2026-01-06")]
    [InlineData("2026-01-06T22:00:00+25:00")]
    [InlineData("2026-01-06T22:00:00+24:00")]
    [InlineData("2026-01-06T22:00:00-24:00")]
    [InlineData("2026-01-06T22:00:00+05:60")]
    [InlineData("2026-01-06T22:00:00+5:00")]
    [InlineData("2026-01-06T22:00:00.12345678Z")]
    [InlineData("2026-01-06T22:00:00Z\n")]
    [InlineData(" 2026-01-06T22:00:00Z")]
    [InlineData("2026-02-30T10:00:00Z")]
    [InlineData("not-a-timestamp")]
    public void ParseExplicitOffsetUtc_RejectsInvalidNaiveOrBlankTimestamps(string raw)
    {
        Assert.Throws<InvalidTimestampException>(() => UtcTimestamp.ParseExplicitOffsetUtc(raw));
    }

    [Fact]
    public void ParseExplicitOffsetUtc_RejectsNull()
    {
        Assert.Throws<InvalidTimestampException>(() => UtcTimestamp.ParseExplicitOffsetUtc(null!));
    }

    [Fact]
    public void FormatCanonicalUtc_ProducesFixed28CharUtcString()
    {
        var nonUtc = new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(-5)).AddTicks(1234);

        var formatted = UtcTimestamp.FormatCanonicalUtc(nonUtc);

        Assert.Equal(28, formatted.Length);
        Assert.Equal("2026-01-06T22:00:00.0001234Z", formatted);
    }

    [Fact]
    public void FormatCanonicalUtc_PreservesLexicographicalOrderWithUtcTicks()
    {
        var t1 = new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(-5));
        var t2 = t1.ToUniversalTime().AddTicks(1);

        var s1 = UtcTimestamp.FormatCanonicalUtc(t1);
        var s2 = UtcTimestamp.FormatCanonicalUtc(t2);

        Assert.True(string.CompareOrdinal(s1, s2) < 0);
    }

    [Fact]
    public void NormalizeUtc_ConvertsOffsetToZeroPreservingInstant()
    {
        var offsetValue = new DateTimeOffset(2026, 1, 7, 3, 30, 0, TimeSpan.FromMinutes(330));

        var normalized = UtcTimestamp.NormalizeUtc(offsetValue);

        Assert.Equal(TimeSpan.Zero, normalized.Offset);
        Assert.Equal(offsetValue.UtcTicks, normalized.UtcTicks);
    }

    [Fact]
    public void EnsureUtc_ReturnsUtcValueUnchanged()
    {
        var utc = new DateTimeOffset(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

        var result = UtcTimestamp.EnsureUtc(utc);

        Assert.Equal(utc, result);
        Assert.Equal(TimeSpan.Zero, result.Offset);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(5)]
    [InlineData(1)]
    public void EnsureUtc_RejectsNonZeroOffset(int offsetHours)
    {
        var nonUtc = new DateTimeOffset(2026, 1, 6, 17, 0, 0, TimeSpan.FromHours(offsetHours));

        Assert.Throws<InvalidTimestampException>(() => UtcTimestamp.EnsureUtc(nonUtc));
    }
}
