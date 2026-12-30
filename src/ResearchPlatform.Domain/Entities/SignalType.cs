namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Source category for a recorded signal attached to a <see cref="DecisionRun"/>.
/// </summary>
public enum SignalType
{
    Quant = 0,
    Llm = 1
}
