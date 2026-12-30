using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Domain.Entities;

/// <summary>
/// Append-only signal record associated with a <see cref="DecisionRun"/>.
/// Preserves raw LLM output verbatim for reproducibility and auditing.
/// </summary>
public sealed class SignalRecord
{
    public Guid SignalId { get; }
    public Guid RunId { get; }
    public SignalType Type { get; }
    public string PayloadJson { get; }
    public string? RawOutput { get; }
    public string Version { get; }
    public decimal CostUsd { get; }
    public DateTimeOffset CreatedAtUtc { get; }

    public SignalRecord(
        Guid signalId,
        Guid runId,
        SignalType type,
        string payloadJson,
        string? rawOutput,
        string version,
        decimal costUsd,
        DateTimeOffset createdAtUtc)
    {
        if (signalId == Guid.Empty)
        {
            throw new ArgumentException("SignalId cannot be empty.", nameof(signalId));
        }

        if (runId == Guid.Empty)
        {
            throw new ArgumentException("RunId cannot be empty.", nameof(runId));
        }

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "SignalType value is not defined.");
        }

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            throw new ArgumentException("PayloadJson cannot be null, empty, or whitespace.", nameof(payloadJson));
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            throw new ArgumentException("Version cannot be null, empty, or whitespace.", nameof(version));
        }

        if (costUsd < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(costUsd), costUsd, "CostUsd cannot be negative.");
        }

        SignalId = signalId;
        RunId = runId;
        Type = type;
        PayloadJson = payloadJson;
        RawOutput = rawOutput;
        Version = version.Trim();
        CostUsd = costUsd;
        CreatedAtUtc = UtcTimestamp.NormalizeUtc(createdAtUtc);
    }
}
