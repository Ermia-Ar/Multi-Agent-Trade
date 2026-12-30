using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Python;

/// <summary>
/// Invokes the isolated Python TradingAgents v0.7.1 service over JSON stdin/stdout.
/// Falls back cleanly to stub mode inside Python when no LLM API key env var is set,
/// and degrades safely to TIMEOUT / INVALID on failure (never throwing unlogged errors).
/// Secrets are never logged or embedded in persisted error text.
/// </summary>
public sealed class PythonTradingAgentsAdapter : ILlmAssessmentProvider
{
    private readonly string _pythonExecutable;
    private readonly string _scriptPath;
    private readonly TimeSpan _timeout;
    private readonly bool _forceStub;

    public PythonTradingAgentsAdapter(
        string? pythonExecutable = null,
        string? scriptPath = null,
        TimeSpan? timeout = null,
        bool forceStub = false)
    {
        var repoRoot = PythonXgBoostSignalGenerator.FindRepoRoot();
        _pythonExecutable = pythonExecutable ?? Path.Combine(repoRoot, "python", ".venv", "bin", "python");
        _scriptPath = scriptPath ?? Path.Combine(repoRoot, "python", "trading_agents_service", "cli.py");
        _timeout = timeout ?? TimeSpan.FromMinutes(2);
        _forceStub = forceStub;
    }

    public async Task<LlmAssessmentResult> AssessAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<NewsItem> newsItemsAsOf,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(newsItemsAsOf);
        var normalizedAsOf = UtcTimestamp.NormalizeUtc(asOfUtc);
        var asOfText = UtcTimestamp.FormatCanonicalUtc(normalizedAsOf);
        var normalizedSym = symbol.Trim().ToUpperInvariant();
        var provider = Environment.GetEnvironmentVariable("LLM_PROVIDER")?.Trim().ToLowerInvariant() ?? "openai";
        var knownSecrets = CollectConfiguredSecrets();

        var payload = new
        {
            run_id = runId.ToString("D"),
            symbol = normalizedSym,
            as_of = asOfText,
            trade_date = normalizedAsOf.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            force_stub = _forceStub,
            news_items = newsItemsAsOf.Select(n => new
            {
                id = n.Id,
                published_at = UtcTimestamp.FormatCanonicalUtc(n.PublishedAtUtc),
                available_at = UtcTimestamp.FormatCanonicalUtc(n.AvailableAtUtc),
                source = n.Source,
                symbols = n.Symbols,
                title = n.Title,
                content = n.Content
            }).ToArray()
        };

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = _pythonExecutable,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(_scriptPath);

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start Python TradingAgents process '{_pythonExecutable}'.");

            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(payload)).ConfigureAwait(false);
            process.StandardInput.Close();

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_timeout);

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            string stdout;
            string stderr;
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                stdout = await stdoutTask.ConfigureAwait(false);
                stderr = SecretRedactor.Redact(await stderrTask.ConfigureAwait(false), knownSecrets);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                var msg = $"TradingAgents timed out after {_timeout.TotalSeconds:F0}s.";
                return BuildDegraded(runId, normalizedSym, asOfText, provider, "TIMEOUT", msg, newsItemsAsOf);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw;
            }

            if (process.ExitCode != 0)
            {
                var errMsg = $"TradingAgents exited with code {process.ExitCode}: {stderr.Trim()}";
                return BuildDegraded(runId, normalizedSym, asOfText, provider, "INVALID", errMsg, newsItemsAsOf);
            }

            var dto = JsonSerializer.Deserialize<AdapterResponseDto>(stdout);
            if (dto is null || string.IsNullOrWhiteSpace(dto.Stance) || string.IsNullOrWhiteSpace(dto.Status))
            {
                return BuildDegraded(runId, normalizedSym, asOfText, provider, "INVALID", "TradingAgents returned malformed JSON.", newsItemsAsOf);
            }

            var rawOutput = dto.RawOutput is null ? null : SecretRedactor.Redact(dto.RawOutput, knownSecrets);
            var assessment = new LlmAssessment(
                RunId: runId,
                Symbol: normalizedSym,
                AsOf: asOfText,
                Stance: dto.Stance,
                Reasons: (dto.Reasons ?? Array.Empty<string>()).Select(r => SecretRedactor.Redact(r, knownSecrets)).ToArray(),
                SourceIds: dto.SourceIds ?? Array.Empty<string>(),
                Model: dto.Model ?? "unknown",
                PromptVersion: dto.PromptVersion ?? "ta-v0.7.1",
                CostUsd: Math.Max(0m, dto.CostUsd),
                Status: dto.Status);

            var effectiveProvider = dto.IsStub ? "stub" : provider;
            return new LlmAssessmentResult(assessment, dto.IsStub, effectiveProvider, rawOutput);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var redacted = SecretRedactor.Redact($"{ex.GetType().Name}: {ex.Message}", knownSecrets);
            return BuildDegraded(runId, normalizedSym, asOfText, provider, "INVALID", redacted, newsItemsAsOf);
        }
    }

    private static LlmAssessmentResult BuildDegraded(
        Guid runId,
        string symbol,
        string asOfText,
        string provider,
        string status,
        string reason,
        IReadOnlyList<NewsItem> news)
    {
        var assessment = new LlmAssessment(
            runId,
            symbol,
            asOfText,
            Stance: "OPPOSE",
            Reasons: [reason],
            SourceIds: news.Select(n => n.Id).ToArray(),
            Model: "degraded",
            PromptVersion: "ta-v0.7.1-error",
            CostUsd: 0m,
            Status: status);

        return new LlmAssessmentResult(assessment, IsStub: false, provider, $"[{status}] {reason}");
    }

    private static string?[] CollectConfiguredSecrets() =>
    [
        Environment.GetEnvironmentVariable("LLM_API_KEY"),
        Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
        Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"),
        Environment.GetEnvironmentVariable("GOOGLE_API_KEY")
    ];

    private sealed class AdapterResponseDto
    {
        [JsonPropertyName("stance")]
        public string? Stance { get; set; }

        [JsonPropertyName("reasons")]
        public string[]? Reasons { get; set; }

        [JsonPropertyName("source_ids")]
        public string[]? SourceIds { get; set; }

        [JsonPropertyName("model")]
        public string? Model { get; set; }

        [JsonPropertyName("prompt_version")]
        public string? PromptVersion { get; set; }

        [JsonPropertyName("cost_usd")]
        public decimal CostUsd { get; set; }

        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("is_stub")]
        public bool IsStub { get; set; }

        [JsonPropertyName("raw_output")]
        public string? RawOutput { get; set; }
    }
}
