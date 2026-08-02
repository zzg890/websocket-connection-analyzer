using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace WebSocketDiagnosticClient;

class Program
{
    static async Task<int> Main(string[] args)
    {
        Console.WriteLine("╔═══════════════════════════════════════════════════╗");
        Console.WriteLine("║     WebSocket Diagnostic Client Analyzer v2.0     ║");
        Console.WriteLine("╚═══════════════════════════════════════════════════╝");
        Console.WriteLine();

        var serverUrl = args.Length > 0 ? args[0] : "ws://localhost:5000";
        var reportFormat = args.Length > 1 ? args[1] : "text"; // text or json

        Console.WriteLine($"Target Server: {serverUrl}");
        Console.WriteLine($"Report Format: {reportFormat}");
        Console.WriteLine();

        var analyzer = new WebSocketAnalyzer(serverUrl);
        var report = await analyzer.RunFullDiagnostic();

        // Output report
        if (reportFormat == "json")
        {
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(json);

            // Save to file
            var filename = $"diagnostic-report-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            await File.WriteAllTextAsync(filename, json);
            Console.WriteLine($"\nReport saved to: {filename}");
        }
        else
        {
            PrintTextReport(report);

            // Save to file
            var filename = $"diagnostic-report-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
            using var writer = new StreamWriter(filename);
            WriteTextReport(writer, report);
            Console.WriteLine($"\nReport saved to: {filename}");
        }

        return report.OverallStatus == "PASS" ? 0 : 1;
    }

    static void PrintTextReport(DiagnosticReport report)
    {
        Console.WriteLine("═══════════════════════════════════════════════════");
        Console.WriteLine("  WebSocket Diagnostic Report");
        Console.WriteLine("═══════════════════════════════════════════════════");
        Console.WriteLine($"Timestamp:      {report.Timestamp}");
        Console.WriteLine($"Server:         {report.ServerUrl}");
        Console.WriteLine($"Overall Status: {report.OverallStatus}");
        Console.WriteLine($"Total Duration: {report.TotalDurationMs:F0}ms");
        Console.WriteLine();

        Console.WriteLine("─── Test Results ───────────────────────────────────");
        foreach (var test in report.Tests)
        {
            var icon = test.Status == "PASS" ? "✓" : test.Status == "FAIL" ? "✗" : "⚠";
            Console.WriteLine($"  {icon} {test.Name,-30} {test.Status,-6} {test.DurationMs:F0}ms");
            if (!string.IsNullOrEmpty(test.Details))
                Console.WriteLine($"    {test.Details}");
            if (test.ErrorMessage != null)
                Console.WriteLine($"    Error: {test.ErrorMessage}");
        }
        Console.WriteLine();

        Console.WriteLine("─── Latency Statistics ─────────────────────────────");
        if (report.LatencyStats != null)
        {
            Console.WriteLine($"  Min:     {report.LatencyStats.MinMs:F1}ms");
            Console.WriteLine($"  Max:     {report.LatencyStats.MaxMs:F1}ms");
            Console.WriteLine($"  Avg:     {report.LatencyStats.AvgMs:F1}ms");
            Console.WriteLine($"  P50:     {report.LatencyStats.P50Ms:F1}ms");
            Console.WriteLine($"  P95:     {report.LatencyStats.P95Ms:F1}ms");
            Console.WriteLine($"  P99:     {report.LatencyStats.P99Ms:F1}ms");
            Console.WriteLine($"  Samples: {report.LatencyStats.SampleCount}");
        }
        else
        {
            Console.WriteLine("  No latency data available");
        }
        Console.WriteLine();

        Console.WriteLine("─── Connection Details ─────────────────────────────");
        Console.WriteLine($"  Handshake Time:    {report.ConnectionDetails?.HandshakeMs:F0}ms");
        Console.WriteLine($"  Messages Sent:     {report.ConnectionDetails?.MessagesSent}");
        Console.WriteLine($"  Messages Received: {report.ConnectionDetails?.MessagesReceived}");
        Console.WriteLine($"  Bytes Sent:        {report.ConnectionDetails?.BytesSent}");
        Console.WriteLine($"  Bytes Received:    {report.ConnectionDetails?.BytesReceived}");
        Console.WriteLine();

        if (report.Recommendations.Count > 0)
        {
            Console.WriteLine("─── Recommendations ────────────────────────────────");
            foreach (var rec in report.Recommendations)
            {
                Console.WriteLine($"  • {rec}");
            }
            Console.WriteLine();
        }
    }

    static void WriteTextReport(TextWriter writer, DiagnosticReport report)
    {
        writer.WriteLine("WebSocket Diagnostic Report");
        writer.WriteLine("═══════════════════════════════════════════════════");
        writer.WriteLine($"Timestamp:      {report.Timestamp}");
        writer.WriteLine($"Server:         {report.ServerUrl}");
        writer.WriteLine($"Overall Status: {report.OverallStatus}");
        writer.WriteLine($"Total Duration: {report.TotalDurationMs:F0}ms");
        writer.WriteLine();

        writer.WriteLine("Test Results:");
        foreach (var test in report.Tests)
        {
            writer.WriteLine($"  [{test.Status}] {test.Name} ({test.DurationMs:F0}ms)");
            if (!string.IsNullOrEmpty(test.Details))
                writer.WriteLine($"    {test.Details}");
            if (test.ErrorMessage != null)
                writer.WriteLine($"    Error: {test.ErrorMessage}");
        }
        writer.WriteLine();

        if (report.LatencyStats != null)
        {
            writer.WriteLine("Latency Statistics:");
            writer.WriteLine($"  Min: {report.LatencyStats.MinMs:F1}ms, Max: {report.LatencyStats.MaxMs:F1}ms, Avg: {report.LatencyStats.AvgMs:F1}ms");
            writer.WriteLine($"  P50: {report.LatencyStats.P50Ms:F1}ms, P95: {report.LatencyStats.P95Ms:F1}ms, P99: {report.LatencyStats.P99Ms:F1}ms");
            writer.WriteLine();
        }
    }
}

public class WebSocketAnalyzer
{
    private readonly string _serverUrl;
    private readonly List<TestResult> _results = new();

    public WebSocketAnalyzer(string serverUrl) => _serverUrl = serverUrl;

    public async Task<DiagnosticReport> RunFullDiagnostic()
    {
        var sw = Stopwatch.StartNew();

        Console.WriteLine("Running diagnostic tests...\n");

        // Test 1: HTTP Health Check
        await RunTest("Health Check", async () =>
        {
            var httpUrl = _serverUrl.Replace("ws://", "http://").Replace("wss://", "https://");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var response = await client.GetAsync($"{httpUrl}/health");
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync();
            return new TestResult { Name = "Health Check", Details = content[..Math.Min(100, content.Length)] };
        });

        // Test 2: Server Info
        await RunTest("Server Info", async () =>
        {
            var httpUrl = _serverUrl.Replace("ws://", "http://").Replace("wss://", "https://");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var response = await client.GetAsync($"{httpUrl}/api/server/info");
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync();
            return new TestResult { Name = "Server Info", Details = content[..Math.Min(100, content.Length)] };
        });

        // Test 3: WebSocket Connection
        ConnectionDetails? connDetails = null;
        await RunTest("WebSocket Connection", async () =>
        {
            connDetails = await TestWebSocketConnection($"{_serverUrl}/ws/echo", 5);
            return new TestResult
            {
                Name = "WebSocket Connection",
                Details = $"Handshake: {connDetails.HandshakeMs:F0}ms, Messages: {connDetails.MessagesSent} sent / {connDetails.MessagesReceived} received"
            };
        });

        // Test 4: Latency Test
        LatencyStats? latencyStats = null;
        await RunTest("Latency Test", async () =>
        {
            latencyStats = await MeasureLatency($"{_serverUrl}/ws/echo", 50);
            return new TestResult
            {
                Name = "Latency Test",
                Details = $"Avg: {latencyStats.AvgMs:F1}ms, P95: {latencyStats.P95Ms:F1}ms, P99: {latencyStats.P99Ms:F1}ms"
            };
        });

        // Test 5: Message Size Test
        await RunTest("Message Sizes", async () =>
        {
            var sizes = new[] { 100, 1024, 4096, 16384, 65536 };
            var results = new List<string>();

            foreach (var size in sizes)
            {
                var ms = await MeasureSingleMessageLatency($"{_serverUrl}/ws/echo", size);
                results.Add($"{size}B: {ms:F1}ms");
            }

            return new TestResult { Name = "Message Sizes", Details = string.Join(", ", results) };
        });

        // Test 6: Simulation Mode Test
        await RunTest("Simulation Modes", async () =>
        {
            var httpUrl = _serverUrl.Replace("ws://", "http://").Replace("wss://", "https://");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            // Get current mode
            var response = await client.GetAsync($"{httpUrl}/api/simulation/mode");
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync();
            return new TestResult { Name = "Simulation Modes", Details = content[..Math.Min(100, content.Length)] };
        });

        // Test 7: Connection Stats
        await RunTest("Connection Stats", async () =>
        {
            var httpUrl = _serverUrl.Replace("ws://", "http://").Replace("wss://", "https://");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var response = await client.GetAsync($"{httpUrl}/api/connections/stats");
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync();
            return new TestResult { Name = "Connection Stats", Details = content[..Math.Min(100, content.Length)] };
        });

        // Test 8: Stress Test
        await RunTest("Stress Test (100 msgs)", async () =>
        {
            var sw2 = Stopwatch.StartNew();
            await StressTest($"{_serverUrl}/ws/echo", 100);
            sw2.Stop();
            var rate = 100.0 / sw2.Elapsed.TotalSeconds;
            return new TestResult { Name = "Stress Test", Details = $"100 messages in {sw2.ElapsedMilliseconds}ms ({rate:F0} msg/s)" };
        });

        sw.Stop();

        // Build report
        var overallStatus = _results.All(r => r.Status == "PASS") ? "PASS" :
                           _results.Any(r => r.Status == "FAIL") ? "FAIL" : "WARN";

        var recommendations = GenerateRecommendations();

        return new DiagnosticReport
        {
            Timestamp = DateTime.UtcNow,
            ServerUrl = _serverUrl,
            OverallStatus = overallStatus,
            TotalDurationMs = sw.Elapsed.TotalMilliseconds,
            Tests = _results,
            LatencyStats = latencyStats,
            ConnectionDetails = connDetails,
            Recommendations = recommendations
        };
    }

    async Task RunTest(string name, Func<Task<TestResult>> testFunc)
    {
        Console.Write($"  Testing {name}... ");
        var sw = Stopwatch.StartNew();

        try
        {
            var result = await testFunc();
            sw.Stop();
            result.DurationMs = sw.Elapsed.TotalMilliseconds;
            result.Status = "PASS";
            _results.Add(result);
            Console.WriteLine($"PASS ({sw.ElapsedMilliseconds}ms)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            var result = new TestResult
            {
                Name = name,
                Status = "FAIL",
                DurationMs = sw.Elapsed.TotalMilliseconds,
                ErrorMessage = ex.Message
            };
            _results.Add(result);
            Console.WriteLine($"FAIL ({sw.ElapsedMilliseconds}ms): {ex.Message}");
        }
    }

    async Task<ConnectionDetails> TestWebSocketConnection(string url, int messageCount)
    {
        using var ws = new ClientWebSocket();
        var sw = Stopwatch.StartNew();
        await ws.ConnectAsync(new Uri(url), CancellationToken.None);
        sw.Stop();

        var details = new ConnectionDetails { HandshakeMs = sw.Elapsed.TotalMilliseconds };

        for (int i = 0; i < messageCount; i++)
        {
            var msg = Encoding.UTF8.GetBytes($"Test message {i}");
            await ws.SendAsync(new ArraySegment<byte>(msg), WebSocketMessageType.Text, true, CancellationToken.None);
            details.MessagesSent++;
            details.BytesSent += msg.Length;

            var buffer = new byte[4096];
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
            details.MessagesReceived++;
            details.BytesReceived += result.Count;
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Diagnostic complete", CancellationToken.None);
        return details;
    }

    async Task<LatencyStats> MeasureLatency(string url, int sampleCount)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(url), CancellationToken.None);

        var latencies = new List<double>();

        for (int i = 0; i < sampleCount; i++)
        {
            var msg = Encoding.UTF8.GetBytes($"latency-{i}-{DateTime.UtcNow.Ticks}");
            var sw = Stopwatch.StartNew();

            await ws.SendAsync(new ArraySegment<byte>(msg), WebSocketMessageType.Text, true, CancellationToken.None);

            var buffer = new byte[4096];
            await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
            sw.Stop();

            latencies.Add(sw.Elapsed.TotalMilliseconds);
            await Task.Delay(10); // Small delay between samples
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Diagnostic complete", CancellationToken.None);

        latencies.Sort();
        return new LatencyStats
        {
            MinMs = latencies.Min(),
            MaxMs = latencies.Max(),
            AvgMs = latencies.Average(),
            P50Ms = GetPercentile(latencies, 50),
            P95Ms = GetPercentile(latencies, 95),
            P99Ms = GetPercentile(latencies, 99),
            SampleCount = sampleCount
        };
    }

    async Task<double> MeasureSingleMessageLatency(string url, int size)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(url), CancellationToken.None);

        var msg = new byte[size];
        Random.Shared.NextBytes(msg);
        var sw = Stopwatch.StartNew();

        await ws.SendAsync(new ArraySegment<byte>(msg), WebSocketMessageType.Binary, true, CancellationToken.None);

        var buffer = new byte[size + 256];
        await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
        sw.Stop();

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        return sw.Elapsed.TotalMilliseconds;
    }

    async Task StressTest(string url, int messageCount)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri(url), CancellationToken.None);

        for (int i = 0; i < messageCount; i++)
        {
            var msg = Encoding.UTF8.GetBytes($"stress-{i}");
            await ws.SendAsync(new ArraySegment<byte>(msg), WebSocketMessageType.Text, true, CancellationToken.None);

            var buffer = new byte[4096];
            await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Stress test complete", CancellationToken.None);
    }

    static double GetPercentile(List<double> sortedValues, int percentile)
    {
        if (sortedValues.Count == 0) return 0;
        int index = (int)Math.Ceiling(percentile / 100.0 * sortedValues.Count) - 1;
        return sortedValues[Math.Max(0, index)];
    }

    List<string> GenerateRecommendations()
    {
        var recs = new List<string>();

        var latencyTest = _results.FirstOrDefault(r => r.Name == "Latency Test");
        if (latencyTest?.Status == "PASS" && latencyTest.DurationMs > 100)
        {
            recs.Add("High latency detected. Check network connectivity and server load.");
        }

        var connTest = _results.FirstOrDefault(r => r.Name == "WebSocket Connection");
        if (connTest?.Status == "PASS" && connTest.DurationMs > 1000)
        {
            recs.Add("Slow WebSocket handshake. Verify DNS resolution and firewall rules.");
        }

        var stressTest = _results.FirstOrDefault(r => r.Name == "Stress Test (100 msgs)");
        if (stressTest?.Status == "FAIL")
        {
            recs.Add("Stress test failed. Server may have connection or message limits.");
        }

        if (_results.Any(r => r.Status == "FAIL"))
        {
            recs.Add("Some tests failed. Check server logs at /api/logs for details.");
            recs.Add("Verify firewall rules allow WebSocket traffic on the configured port.");
            recs.Add("Ensure reverse proxy (if any) forwards Upgrade and Connection headers.");
        }

        return recs;
    }
}

// ── Models ──────────────────────────────────────────────────────────────

public class DiagnosticReport
{
    public DateTime Timestamp { get; set; }
    public string ServerUrl { get; set; } = "";
    public string OverallStatus { get; set; } = "";
    public double TotalDurationMs { get; set; }
    public List<TestResult> Tests { get; set; } = new();
    public LatencyStats? LatencyStats { get; set; }
    public ConnectionDetails? ConnectionDetails { get; set; }
    public List<string> Recommendations { get; set; } = new();
}

public class TestResult
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = "";
    public double DurationMs { get; set; }
    public string? Details { get; set; }
    public string? ErrorMessage { get; set; }
}

public class LatencyStats
{
    public double MinMs { get; set; }
    public double MaxMs { get; set; }
    public double AvgMs { get; set; }
    public double P50Ms { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public int SampleCount { get; set; }
}

public class ConnectionDetails
{
    public double HandshakeMs { get; set; }
    public int MessagesSent { get; set; }
    public int MessagesReceived { get; set; }
    public long BytesSent { get; set; }
    public long BytesReceived { get; set; }
}
