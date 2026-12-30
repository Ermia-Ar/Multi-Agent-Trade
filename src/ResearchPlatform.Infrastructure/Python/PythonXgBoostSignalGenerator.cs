using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ResearchPlatform.Application.Ports;
using ResearchPlatform.Domain.Common;
using ResearchPlatform.Domain.Contracts;
using ResearchPlatform.Domain.Entities;

namespace ResearchPlatform.Infrastructure.Python;

/// <summary>
/// Invokes the isolated Python walk-forward XGBoost service over strict JSON stdin/stdout.
/// </summary>
public sealed class PythonXgBoostSignalGenerator : IQuantSignalGenerator
{
    public const string DefaultStrategyVersion = "a2-xgboost-h5-v1";
    private const string DateFormat = "yyyy-MM-dd";

    private readonly string _pythonExecutable;
    private readonly string _scriptPath;
    private readonly TimeSpan _timeout;

    public string StrategyVersion => DefaultStrategyVersion;

    public PythonXgBoostSignalGenerator(
        string? pythonExecutable = null,
        string? scriptPath = null,
        TimeSpan? timeout = null)
    {
        var repoRoot = FindRepoRoot();
        _pythonExecutable = pythonExecutable ?? Path.Combine(repoRoot, "python", ".venv", "bin", "python");
        _scriptPath = scriptPath ?? Path.Combine(repoRoot, "python", "xgboost_service", "cli.py");
        _timeout = timeout ?? TimeSpan.FromMinutes(3);
    }

    public async Task<QuantSignal> GenerateSignalAsync(
        Guid runId,
        string symbol,
        DateTimeOffset asOfUtc,
        IReadOnlyList<MarketBar> sortedBarsAsOf,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sortedBarsAsOf);
        if (sortedBarsAsOf.Count == 0)
        {
            return new QuantSignal(runId, symbol.Trim().ToUpperInvariant(), UtcTimestamp.FormatCanonicalUtc(UtcTimestamp.NormalizeUtc(asOfUtc)), "FLAT", 0.0, 5, StrategyVersion);
        }

        var payload = new
        {
            run_id = runId.ToString("D"),
            symbol = symbol.Trim().ToUpperInvariant(),
            as_of = UtcTimestamp.FormatCanonicalUtc(UtcTimestamp.NormalizeUtc(asOfUtc)),
            horizon_days = 5,
            embargo_days = 5,
            bars = sortedBarsAsOf.Select(MapBar).ToArray()
        };

        var stdout = await RunPythonAsync(JsonSerializer.Serialize(payload), batchMode: false, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<QuantSignal>(stdout)
            ?? throw new InvalidOperationException("XGBoost service returned null QuantSignal JSON.");
    }

    public async Task<IReadOnlyDictionary<DateOnly, QuantSignal>> GenerateBatchSignalsAsync(
        string symbol,
        IReadOnlyList<MarketBar> allSortedBars,
        IReadOnlyList<(DateOnly Date, Guid RunId, DateTimeOffset AsOfUtc)> requests,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(allSortedBars);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0 || allSortedBars.Count == 0)
        {
            return new Dictionary<DateOnly, QuantSignal>();
        }

        var payload = new
        {
            symbol = symbol.Trim().ToUpperInvariant(),
            horizon_days = 5,
            embargo_days = 5,
            bars = allSortedBars.Select(MapBar).ToArray(),
            requests = requests.Select(r => new
            {
                date = r.Date.ToString(DateFormat, CultureInfo.InvariantCulture),
                run_id = r.RunId.ToString("D"),
                as_of = UtcTimestamp.FormatCanonicalUtc(UtcTimestamp.NormalizeUtc(r.AsOfUtc))
            }).ToArray()
        };

        var stdout = await RunPythonAsync(JsonSerializer.Serialize(payload), batchMode: true, ct).ConfigureAwait(false);
        var signals = JsonSerializer.Deserialize<QuantSignal[]>(stdout)
            ?? throw new InvalidOperationException("XGBoost service returned null batch QuantSignal array.");

        if (signals.Length != requests.Count)
        {
            throw new InvalidOperationException(
                $"XGBoost batch response length mismatch: expected {requests.Count}, got {signals.Length}.");
        }

        var result = new Dictionary<DateOnly, QuantSignal>(requests.Count);
        for (var i = 0; i < requests.Count; i++)
        {
            result[requests[i].Date] = signals[i];
        }

        return result;
    }

    private async Task<string> RunPythonAsync(string stdinJson, bool batchMode, CancellationToken ct)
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
        if (batchMode)
        {
            psi.ArgumentList.Add("--batch");
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start Python process '{_pythonExecutable}'.");

        await process.StandardInput.WriteAsync(stdinJson).ConfigureAwait(false);
        process.StandardInput.Close();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new TimeoutException($"XGBoost Python service timed out after {_timeout.TotalSeconds:F0}s.");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"XGBoost Python service exited with code {process.ExitCode}. stderr: {stderr.Trim()}");
        }

        return stdout;
    }

    private static object MapBar(MarketBar b) => new
    {
        date = b.Date.ToString(DateFormat, CultureInfo.InvariantCulture),
        open = b.Open,
        high = b.High,
        low = b.Low,
        close = b.Close,
        volume = b.Volume,
        adjusted_close = b.AdjustedClose
    };

    public static string FindRepoRoot()
    {
        var envRoot = Environment.GetEnvironmentVariable("RESEARCH_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot))
        {
            return envRoot;
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MultiAgentTrade.sln"))
                && Directory.Exists(Path.Combine(dir.FullName, "python")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        var cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "MultiAgentTrade.sln")))
        {
            return cwd;
        }

        return AppContext.BaseDirectory;
    }
}
