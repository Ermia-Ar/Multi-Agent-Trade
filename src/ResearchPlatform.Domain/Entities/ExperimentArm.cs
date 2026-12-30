namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Experimental arms defined in TDD §9 and locked Group B decisions.
/// </summary>
public enum ExperimentArm
{
    A0Spy = 0,
    A0EqualWeight = 1,
    A1Momentum = 2,
    A2XgBoost = 3,
    A3TradingAgentsOnly = 4,
    A4QuantPlusLlm = 5
}

public static class TradingUniverse
{
    public const string PrimaryBenchmarkSymbol = "SPY";
    public static readonly IReadOnlyList<string> Symbols = Array.AsReadOnly(["SPY", "TLT", "GLD", "EFA"]);

    public static string ToArmCode(ExperimentArm arm) => arm switch
    {
        ExperimentArm.A0Spy => "A0_SPY",
        ExperimentArm.A0EqualWeight => "A0_EW",
        ExperimentArm.A1Momentum => "A1",
        ExperimentArm.A2XgBoost => "A2",
        ExperimentArm.A3TradingAgentsOnly => "A3",
        ExperimentArm.A4QuantPlusLlm => "A4",
        _ => throw new ArgumentOutOfRangeException(nameof(arm), arm, "Unknown experiment arm.")
    };

    public static ExperimentArm ParseArmCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Arm code cannot be null, empty, or whitespace.", nameof(code));
        }

        return code.Trim().ToUpperInvariant() switch
        {
            "A0_SPY" => ExperimentArm.A0Spy,
            "A0_EW" => ExperimentArm.A0EqualWeight,
            "A1" => ExperimentArm.A1Momentum,
            "A2" => ExperimentArm.A2XgBoost,
            "A3" => ExperimentArm.A3TradingAgentsOnly,
            "A4" => ExperimentArm.A4QuantPlusLlm,
            _ => throw new ArgumentException($"Unknown experiment arm code '{code}'. Valid values: A0_SPY, A0_EW, A1, A2, A3, A4.", nameof(code))
        };
    }
}
