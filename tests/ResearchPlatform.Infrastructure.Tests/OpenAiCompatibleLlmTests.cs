using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ResearchPlatform.Application.Services;
using ResearchPlatform.Domain.Entities;
using ResearchPlatform.Infrastructure.Persistence;
using ResearchPlatform.Infrastructure.Python;

namespace ResearchPlatform.Infrastructure.Tests;

/// <summary>
/// End-to-end .NET tests for the default OpenAI-compatible LLM provider against a fake
/// loopback HTTP/1.1 server (zero external network calls, zero real API keys).
/// </summary>
public sealed class OpenAiCompatibleLlmTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 1, 6, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AdapterAndLedger_KeylessLocalAndKeyedPricedEndpoints_RecordMetadataAndNeverLeakKey()
    {
        using var server = new FakeOpenAiHttpServer();
        using var db = new TempSqliteDatabase();
        await db.InitializeAsync();

        var costRepo = new SqliteLlmCostRepository(db.ConnectionFactory);
        var guard = new LlmBudgetGuard(costRepo);

        var news = new NewsItem(
            "n-compat-1",
            NowUtc.AddHours(-2),
            NowUtc.AddHours(-1),
            "synthetic_test_only",
            ["SPY"],
            "Normal liquidity",
            "ETF flows balanced.");

        // 1. Keyless local server with explicit 0/0 pricing (and poisoned OPENAI env vars).
        var keylessEnv = new Dictionary<string, string?>
        {
            ["LLM_PROVIDER"] = null, // default must be openai_compatible
            ["LLM_BASE_URL"] = server.BaseUrl,
            ["LLM_API_KEY"] = "",
            ["LLM_MODEL"] = "local-keyless-model",
            ["LLM_INPUT_USD_PER_1M"] = "0",
            ["LLM_OUTPUT_USD_PER_1M"] = "0",
            ["OPENAI_API_KEY"] = "sk-poisoned-outer-key",
            ["OPENAI_BASE_URL"] = "https://api.openai.com/v1",
            ["TRADINGAGENTS_LLM_PROVIDER"] = "openai",
            ["TRADINGAGENTS_DEEP_THINK_BACKEND_URL"] = "https://api.openai.com/v1",
            ["TRADINGAGENTS_QUICK_THINK_BACKEND_URL"] = "https://api.openai.com/v1"
        };
        var keylessAdapter = new PythonTradingAgentsAdapter(environmentOverrides: keylessEnv);
        var keylessService = new LlmAssessmentService(keylessAdapter, costRepo, guard);

        var keylessRes = await keylessService.RunAssessmentAsync(Guid.NewGuid(), "SPY", NowUtc, [news]);
        Assert.Equal("OK", keylessRes.Assessment.Status);
        Assert.False(keylessRes.IsStub);
        Assert.Equal("openai_compatible", keylessRes.Provider);
        Assert.Equal(server.HostHeader, keylessRes.Assessment.EndpointHost);
        Assert.Equal("local-keyless-model", keylessRes.Assessment.Model);
        Assert.Equal(0m, keylessRes.Assessment.InputUsdPer1M);
        Assert.Equal(0m, keylessRes.Assessment.OutputUsdPer1M);
        Assert.Equal(0m, keylessRes.Assessment.CostUsd);
        Assert.NotEmpty(server.Requests);
        Assert.All(server.Requests, r => Assert.Equal("Bearer EMPTY", r.Authorization));

        // 2. Keyed server with explicit non-zero pricing.
        server.Requests.Clear();
        const string secretKey = "sk-dotnet-secret-test-777";
        var keyedEnv = new Dictionary<string, string?>
        {
            ["LLM_PROVIDER"] = "openai_compatible",
            ["LLM_BASE_URL"] = server.BaseUrl,
            ["LLM_API_KEY"] = secretKey,
            ["LLM_MODEL"] = "priced-dotnet-model",
            ["LLM_INPUT_USD_PER_1M"] = "2.5",
            ["LLM_OUTPUT_USD_PER_1M"] = "10.0"
        };
        var keyedAdapter = new PythonTradingAgentsAdapter(environmentOverrides: keyedEnv);
        var keyedService = new LlmAssessmentService(keyedAdapter, costRepo, guard);

        var keyedRes = await keyedService.RunAssessmentAsync(Guid.NewGuid(), "SPY", NowUtc, [news]);
        Assert.Equal("OK", keyedRes.Assessment.Status);
        Assert.False(keyedRes.IsStub);
        Assert.Equal(server.HostHeader, keyedRes.Assessment.EndpointHost);
        Assert.Equal("priced-dotnet-model", keyedRes.Assessment.Model);
        Assert.Equal(2.5m, keyedRes.Assessment.InputUsdPer1M);
        Assert.Equal(10.0m, keyedRes.Assessment.OutputUsdPer1M);

        var callCount = server.Requests.Count;
        Assert.True(callCount >= 4);
        var expectedCost = Math.Round((((callCount * 100m) / 1_000_000m) * 2.5m) + (((callCount * 50m) / 1_000_000m) * 10.0m), 6);
        Assert.Equal(expectedCost, keyedRes.Assessment.CostUsd);
        Assert.All(server.Requests, r => Assert.Equal($"Bearer {secretKey}", r.Authorization));
        Assert.DoesNotContain(secretKey, JsonSerializer.Serialize(keyedRes), StringComparison.Ordinal);

        // Verify persisted SQLite ledger rows carry endpoint_host, model, prices, and zero secret leakage.
        var entries = await costRepo.GetRecentEntriesAsync(10);
        Assert.Equal(2, entries.Count);
        var pricedEntry = Assert.Single(entries, e => e.Model == "priced-dotnet-model");
        Assert.Equal(server.HostHeader, pricedEntry.EndpointHost);
        Assert.Equal(2.5m, pricedEntry.InputUsdPer1M);
        Assert.Equal(10.0m, pricedEntry.OutputUsdPer1M);
        Assert.Equal(expectedCost, pricedEntry.CostUsd);

        var rawDbText = await File.ReadAllTextAsync(db.DbPath);
        Assert.DoesNotContain(secretKey, rawDbText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemoteEndpointWithoutPrices_FailsLoudlyWithZeroCost()
    {
        var env = new Dictionary<string, string?>
        {
            ["LLM_PROVIDER"] = "openai_compatible",
            ["LLM_BASE_URL"] = "https://remote-llm.example.com/v1",
            ["LLM_API_KEY"] = "sk-remote-never-logged",
            ["LLM_MODEL"] = "remote-model",
            ["LLM_INPUT_USD_PER_1M"] = "",
            ["LLM_OUTPUT_USD_PER_1M"] = ""
        };
        var adapter = new PythonTradingAgentsAdapter(environmentOverrides: env);
        var res = await adapter.AssessAsync(Guid.NewGuid(), "SPY", NowUtc, []);

        Assert.Equal("INVALID", res.Assessment.Status);
        Assert.False(res.IsStub);
        Assert.Equal("remote-llm.example.com", res.Assessment.EndpointHost);
        Assert.Equal(0m, res.Assessment.CostUsd);
        Assert.Contains(res.Assessment.Reasons, r => r.Contains("LLM_INPUT_USD_PER_1M", StringComparison.Ordinal));
        Assert.DoesNotContain("sk-remote-never-logged", JsonSerializer.Serialize(res), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperatorCli_LlmSmokeTest_PassesAgainstFakeLocalServerAndPersistsLedgerMetadata()
    {
        using var server = new FakeOpenAiHttpServer();
        var dbPath = Path.Combine(Path.GetTempPath(), $"mat_smoke_cli_{Guid.NewGuid():N}.db");
        try
        {
            var cliDll = typeof(ResearchPlatform.Cli.Program).Assembly.Location;
            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(cliDll);
            psi.ArgumentList.Add("llm-smoke-test");
            psi.ArgumentList.Add("--db");
            psi.ArgumentList.Add(dbPath);
            psi.Environment["LLM_PROVIDER"] = "openai_compatible";
            psi.Environment["LLM_BASE_URL"] = server.BaseUrl;
            psi.Environment["LLM_MODEL"] = "smoke-cli-model";
            psi.Environment["LLM_API_KEY"] = "";
            psi.Environment["LLM_INPUT_USD_PER_1M"] = "1.0";
            psi.Environment["LLM_OUTPUT_USD_PER_1M"] = "4.0";

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start CLI process.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            Assert.True(proc.ExitCode == 0, $"CLI failed (exit {proc.ExitCode}): {stderr}\n{stdout}");
            using var doc = JsonDocument.Parse(stdout);
            Assert.True(doc.RootElement.GetProperty("Ok").GetBoolean());
            Assert.Equal(server.HostHeader, doc.RootElement.GetProperty("EndpointHost").GetString());
            Assert.True(doc.RootElement.GetProperty("QuickBaseUrlVerified").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("DeepBaseUrlVerified").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("ToolCallingOk").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("StructuredOutputOk").GetBoolean());

            var connStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
            var costRepo = new SqliteLlmCostRepository(new SqliteConnectionFactory(connStr));
            var entries = await costRepo.GetRecentEntriesAsync(5);
            var entry = Assert.Single(entries);
            Assert.Equal("SMOKE_TEST", entry.Symbol);
            Assert.Equal(server.HostHeader, entry.EndpointHost);
            Assert.Equal("smoke-cli-model", entry.Model);
            Assert.Equal(1.0m, entry.InputUsdPer1M);
            Assert.Equal(4.0m, entry.OutputUsdPer1M);
            Assert.True(entry.CostUsd > 0m);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
            if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal");
            if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm");
        }
    }

    private sealed record RecordedRequest(string Path, string? Authorization);

    private sealed class FakeOpenAiHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _acceptLoop;

        public string BaseUrl { get; }
        public string HostHeader { get; }
        public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

        public FakeOpenAiHttpServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            HostHeader = $"127.0.0.1:{port}";
            BaseUrl = $"http://{HostHeader}/v1";
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                var headerBytes = new List<byte>();
                var buf = new byte[1];
                while (await stream.ReadAsync(buf.AsMemory(0, 1)).ConfigureAwait(false) == 1)
                {
                    headerBytes.Add(buf[0]);
                    var n = headerBytes.Count;
                    if (n >= 4 && headerBytes[n - 4] == '\r' && headerBytes[n - 3] == '\n' && headerBytes[n - 2] == '\r' && headerBytes[n - 1] == '\n')
                    {
                        break;
                    }
                }

                if (headerBytes.Count == 0) return;

                var headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var reqParts = lines[0].Split(' ');
                var path = reqParts.Length > 1 ? reqParts[1] : "/";
                string? auth = null;
                var contentLength = 0;
                foreach (var line in lines.Skip(1))
                {
                    var colon = line.IndexOf(':', StringComparison.Ordinal);
                    if (colon <= 0) continue;
                    var name = line[..colon].Trim();
                    var value = line[(colon + 1)..].Trim();
                    if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) auth = value;
                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(value, out contentLength);
                }

                var bodyBuf = new byte[contentLength];
                var read = 0;
                while (read < contentLength)
                {
                    var chunk = await stream.ReadAsync(bodyBuf.AsMemory(read, contentLength - read)).ConfigureAwait(false);
                    if (chunk == 0) break;
                    read += chunk;
                }
                var bodyText = Encoding.UTF8.GetString(bodyBuf, 0, read);
                Requests.Enqueue(new RecordedRequest(path, auth));

                var toolNames = new HashSet<string>(StringComparer.Ordinal);
                var hasToolReply = false;
                var model = "local-test-model";
                if (!string.IsNullOrWhiteSpace(bodyText))
                {
                    using var reqDoc = JsonDocument.Parse(bodyText);
                    if (reqDoc.RootElement.TryGetProperty("model", out var mProp) && mProp.ValueKind == JsonValueKind.String)
                    {
                        model = mProp.GetString() ?? model;
                    }
                    if (reqDoc.RootElement.TryGetProperty("tools", out var tProp) && tProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in tProp.EnumerateArray())
                        {
                            if (t.TryGetProperty("function", out var fn) && fn.TryGetProperty("name", out var nm) && nm.GetString() is { } s)
                            {
                                toolNames.Add(s);
                            }
                        }
                    }
                    if (reqDoc.RootElement.TryGetProperty("messages", out var msgProp) && msgProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var m in msgProp.EnumerateArray())
                        {
                            if (m.TryGetProperty("role", out var rProp) && string.Equals(rProp.GetString(), "tool", StringComparison.Ordinal))
                            {
                                hasToolReply = true;
                            }
                        }
                    }
                }

                object messageObj;
                var finishReason = "stop";
                if (toolNames.Contains("PortfolioDecision"))
                {
                    messageObj = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = "call_pm_1",
                                type = "function",
                                function = new
                                {
                                    name = "PortfolioDecision",
                                    arguments = JsonSerializer.Serialize(new
                                    {
                                        rating = "Buy",
                                        executive_summary = "Balanced liquidity supports a sized long position.",
                                        investment_thesis = "Point-in-time news indicates steady ETF flows.",
                                        price_target = (double?)null,
                                        time_horizon = "1-2 weeks"
                                    })
                                }
                            }
                        }
                    };
                    finishReason = "tool_calls";
                }
                else if (toolNames.Contains("ResearchPlan"))
                {
                    messageObj = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = "call_rm_1",
                                type = "function",
                                function = new
                                {
                                    name = "ResearchPlan",
                                    arguments = JsonSerializer.Serialize(new
                                    {
                                        recommendation = "Buy",
                                        rationale = "Constructive news backdrop.",
                                        strategic_actions = "Maintain sized allocation."
                                    })
                                }
                            }
                        }
                    };
                    finishReason = "tool_calls";
                }
                else if (toolNames.Contains("TraderProposal"))
                {
                    messageObj = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = "call_tr_1",
                                type = "function",
                                function = new
                                {
                                    name = "TraderProposal",
                                    arguments = JsonSerializer.Serialize(new
                                    {
                                        action = "Buy",
                                        reasoning = "Aligned with research plan.",
                                        entry_price = (double?)null,
                                        stop_loss = (double?)null,
                                        position_sizing = "20%"
                                    })
                                }
                            }
                        }
                    };
                    finishReason = "tool_calls";
                }
                else if (toolNames.Contains("get_news") && !hasToolReply)
                {
                    messageObj = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = new[]
                        {
                            new
                            {
                                id = "call_news_1",
                                type = "function",
                                function = new
                                {
                                    name = "get_news",
                                    arguments = JsonSerializer.Serialize(new
                                    {
                                        start_date = "2026-01-01",
                                        end_date = "2026-01-06"
                                    })
                                }
                            }
                        }
                    };
                    finishReason = "tool_calls";
                }
                else
                {
                    messageObj = new
                    {
                        role = "assistant",
                        content = "**Rating**: Buy\nETF liquidity is normal based on point-in-time news."
                    };
                }

                var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    id = "chatcmpl-dotnet-fake-1",
                    @object = "chat.completion",
                    created = 1767657600,
                    model,
                    choices = new[] { new { index = 0, message = messageObj, finish_reason = finishReason } },
                    usage = new { prompt_tokens = 100, completion_tokens = 50, total_tokens = 150 }
                });

                var responseHeader = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {jsonBytes.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(responseHeader).ConfigureAwait(false);
                await stream.WriteAsync(jsonBytes).ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
            _cts.Dispose();
        }
    }
}
