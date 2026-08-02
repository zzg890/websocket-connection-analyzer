using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();
builder.Logging.SetMinimumLevel(LogLevel.Trace);

var config = builder.Configuration;
var wsConfig = config.GetSection("WebSocketDiagnostics").Get<WebSocketDiagnosticsConfig>() ?? new WebSocketDiagnosticsConfig();

builder.Services.AddSingleton(wsConfig);
builder.Services.AddSingleton<DiagnosticLogger>();
builder.Services.AddSingleton<ConnectionTracker>();

var app = builder.Build();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(wsConfig.KeepAliveSeconds),
    AllowedOrigins = { "*" }
});

var logger = app.Services.GetRequiredService<DiagnosticLogger>();
var tracker = app.Services.GetRequiredService<ConnectionTracker>();
var appLogger = app.Services.GetRequiredService<ILogger<Program>>();

// ── Health Check ──────────────────────────────────────────────────────
app.MapGet("/health", () => Results.Ok(new
{
    Status = "Healthy",
    Timestamp = DateTime.UtcNow,
    Uptime = Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds,
    ActiveConnections = tracker.ActiveCount,
    TotalConnections = tracker.TotalCount,
    SimulationMode = wsConfig.SimulationMode
}));

// ── Server Info ───────────────────────────────────────────────────────
app.MapGet("/api/server/info", () => Results.Ok(new
{
    Server = "WebSocket Diagnostic Server",
    Version = "2.0.0",
    Port = wsConfig.Port,
    SimulationMode = wsConfig.SimulationMode,
    KeepAliveSeconds = wsConfig.KeepAliveSeconds,
    ExternalHost = wsConfig.ExternalHost,
    MaxLogEntries = wsConfig.MaxLogEntries,
    Environment = Environment.MachineName,
    OS = Environment.OSVersion.ToString(),
    DotNetVersion = Environment.Version.ToString(),
    StartTime = Process.GetCurrentProcess().StartTime.ToUniversalTime()
}));

// ── Simulation Mode Control ───────────────────────────────────────────
app.MapGet("/api/simulation/mode", () => Results.Ok(new
{
    CurrentMode = wsConfig.SimulationMode,
    AvailableModes = Enum.GetNames<SimulationMode>()
}));

app.MapPost("/api/simulation/mode/{mode}", (string mode) =>
{
    if (Enum.TryParse<SimulationMode>(mode, true, out var parsed))
    {
        wsConfig.SimulationMode = parsed;
        logger.Log(new DiagnosticLogEntry
        {
            Type = "CONFIG",
            Level = "INFO",
            Message = $"Simulation mode changed to: {parsed}"
        });
        return Results.Ok(new { Mode = parsed, Message = "Simulation mode updated" });
    }
    return Results.BadRequest(new { Error = $"Invalid mode. Available: {string.Join(", ", Enum.GetNames<SimulationMode>())}" });
});

// ── Configuration Validation ──────────────────────────────────────────
app.MapGet("/api/config/validate", () =>
{
    var issues = new List<string>();

    if (wsConfig.KeepAliveSeconds < 10)
        issues.Add("KeepAliveSeconds is too low (< 10). Recommended: 30-60 seconds");
    if (wsConfig.Port <= 0 || wsConfig.Port > 65535)
        issues.Add($"Invalid port: {wsConfig.Port}");
    if (string.IsNullOrEmpty(wsConfig.ExternalHost))
        issues.Add("ExternalHost is not configured — DNS validation unavailable");

    return Results.Ok(new { Valid = issues.Count == 0, Issues = issues, Config = wsConfig });
});

// ── Network Connectivity Check ────────────────────────────────────────
app.MapGet("/api/network/check", async () =>
{
    var results = new Dictionary<string, object>();

    var ipGlobalProperties = IPGlobalProperties.GetIPGlobalProperties();
    var tcpListeners = ipGlobalProperties.GetActiveTcpListeners();
    results["ListeningPorts"] = tcpListeners.Select(l => l.Port).Distinct().OrderBy(p => p).ToArray();
    results["WebSocketPortOpen"] = tcpListeners.Any(l => l.Port == wsConfig.Port);

    try
    {
        if (!string.IsNullOrEmpty(wsConfig.ExternalHost))
        {
            var addresses = await Dns.GetHostAddressesAsync(wsConfig.ExternalHost);
            results["DnsResolution"] = new { Host = wsConfig.ExternalHost, Addresses = addresses.Select(a => a.ToString()).ToArray(), Success = true };
        }
    }
    catch (Exception ex)
    {
        results["DnsResolution"] = new { Success = false, Error = ex.Message };
    }

    if (OperatingSystem.IsWindows())
    {
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = "advfirewall firewall show rule name=all dir=in",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            process.Start();
            var output = await process.StandardOutput.ReadToEndAsync();
            process.WaitForExit();

            var wsRules = output.Split("\n\n")
                .Where(rule => rule.Contains(wsConfig.Port.ToString()))
                .ToArray();

            results["FirewallRules"] = new { Found = wsRules.Length > 0, RuleCount = wsRules.Length, Sample = wsRules.FirstOrDefault()?.Trim() };
        }
        catch (Exception ex)
        {
            results["FirewallRules"] = new { Error = ex.Message };
        }
    }

    return Results.Ok(results);
});

// ── Connection Stats ──────────────────────────────────────────────────
app.MapGet("/api/connections/stats", () => Results.Ok(new
{
    ActiveConnections = tracker.ActiveCount,
    TotalConnections = tracker.TotalCount,
    TotalMessages = tracker.TotalMessages,
    TotalErrors = tracker.TotalErrors,
    ConnectionsByType = tracker.GetConnectionsByType(),
    RecentDisconnections = tracker.GetRecentDisconnections(10)
}));

// ── Logs ──────────────────────────────────────────────────────────────
app.MapGet("/api/logs", (int? last = 50, string? level = null, string? type = null) =>
{
    var logs = logger.GetRecentLogs(last ?? 50);
    if (!string.IsNullOrEmpty(level))
        logs = logs.Where(l => l.Level.Equals(level, StringComparison.OrdinalIgnoreCase)).ToList();
    if (!string.IsNullOrEmpty(type))
        logs = logs.Where(l => l.Type.Equals(type, StringComparison.OrdinalIgnoreCase)).ToList();

    return Results.Ok(new { Count = logs.Count, Logs = logs });
});

app.MapPost("/api/logs/clear", () =>
{
    logger.ClearLogs();
    return Results.Ok(new { Message = "Logs cleared" });
});

// ── WebSocket Middleware ──────────────────────────────────────────────
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/ws/echo")
    {
        await HandleEchoEndpoint(context, wsConfig, logger, tracker);
    }
    else if (context.Request.Path == "/ws/test")
    {
        await HandleTestEndpoint(context, wsConfig, logger, tracker);
    }
    else if (context.Request.Path == "/ws/simulate")
    {
        await HandleSimulationEndpoint(context, wsConfig, logger, tracker);
    }
    else
    {
        await next();
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

appLogger.LogInformation("═══════════════════════════════════════════════════");
appLogger.LogInformation("  WebSocket Diagnostic Server v2.0");
appLogger.LogInformation("  Port: {Port}  |  Mode: {Mode}", wsConfig.Port, wsConfig.SimulationMode);
appLogger.LogInformation("  Endpoints: /ws/echo  /ws/test  /ws/simulate");
appLogger.LogInformation("═══════════════════════════════════════════════════");

app.Run();

// ══════════════════════════════════════════════════════════════════════
// WebSocket Handlers
// ══════════════════════════════════════════════════════════════════════

static async Task HandleEchoEndpoint(HttpContext context, WebSocketDiagnosticsConfig config, DiagnosticLogger logger, ConnectionTracker tracker)
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("Expected WebSocket request");
        return;
    }

    var connectionId = Guid.NewGuid().ToString("N")[..8];
    tracker.ConnectionOpened("echo", connectionId);

    logger.Log(new DiagnosticLogEntry
    {
        Type = "CONNECTION", Level = "INFO", ConnectionId = connectionId,
        Message = $"Echo connection from {context.Connection.RemoteIpAddress}"
    });

    try
    {
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        tracker.ConnectionHandshakeComplete(connectionId);

        logger.Log(new DiagnosticLogEntry
        {
            Type = "HANDSHAKE", Level = "INFO", ConnectionId = connectionId,
            Message = "Echo handshake complete",
            Details = new { SubProtocol = ws.SubProtocol, State = ws.State.ToString() }
        });

        var buffer = new byte[4096];
        while (ws.State == WebSocketState.Open)
        {
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                tracker.ConnectionClosed(connectionId, result.CloseStatus?.ToString() ?? "Unknown");
                logger.Log(new DiagnosticLogEntry
                {
                    Type = "DISCONNECT", Level = "INFO", ConnectionId = connectionId,
                    Message = $"Client closed: {result.CloseStatus} - {result.CloseStatusDescription}"
                });
                await ws.CloseAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None);
            }
            else
            {
                tracker.MessageReceived(connectionId);
                logger.Log(new DiagnosticLogEntry
                {
                    Type = "MESSAGE", Level = "DEBUG", ConnectionId = connectionId,
                    Message = $"Echo {result.Count} bytes",
                    Details = new { MessageType = result.MessageType.ToString(), EndOfMessage = result.EndOfMessage }
                });

                await ws.SendAsync(new ArraySegment<byte>(buffer, 0, result.Count), result.MessageType, result.EndOfMessage, CancellationToken.None);
                tracker.MessageSent(connectionId);
            }
        }
    }
    catch (WebSocketException ex)
    {
        tracker.ConnectionError(connectionId);
        logger.Log(new DiagnosticLogEntry
        {
            Type = "ERROR", Level = "ERROR", ConnectionId = connectionId,
            Message = $"WebSocket error: {ex.Message}",
            Details = new { ErrorCode = ex.WebSocketErrorCode }
        });
    }
    catch (Exception ex)
    {
        tracker.ConnectionError(connectionId);
        logger.Log(new DiagnosticLogEntry
        {
            Type = "ERROR", Level = "ERROR", ConnectionId = connectionId,
            Message = $"Unexpected error: {ex.Message}"
        });
    }
}

static async Task HandleTestEndpoint(HttpContext context, WebSocketDiagnosticsConfig config, DiagnosticLogger logger, ConnectionTracker tracker)
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("Expected WebSocket request");
        return;
    }

    var connectionId = Guid.NewGuid().ToString("N")[..8];
    tracker.ConnectionOpened("test", connectionId);

    logger.Log(new DiagnosticLogEntry
    {
        Type = "CONNECTION", Level = "INFO", ConnectionId = connectionId,
        Message = "Test connection established"
    });

    try
    {
        using var ws = await context.WebSockets.AcceptWebSocketAsync();
        tracker.ConnectionHandshakeComplete(connectionId);

        var tests = new (string Name, string Data)[]
        {
            ("Small (100B)", new string('A', 100)),
            ("Medium (4KB)", new string('B', 4096)),
            ("Large (64KB)", new string('C', 65536)),
            ("Unicode", "Hello 世界 🌍 Привет مرحبا"),
            ("JSON payload", JsonSerializer.Serialize(new { test = true, timestamp = DateTime.UtcNow, values = new[] { 1, 2, 3 } }))
        };

        foreach (var (name, data) in tests)
        {
            if (ws.State != WebSocketState.Open) break;

            var payload = JsonSerializer.Serialize(new { Test = name, Data = data, Size = data.Length, Timestamp = DateTime.UtcNow });
            var bytes = Encoding.UTF8.GetBytes(payload);

            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None);
            tracker.MessageSent(connectionId);

            logger.Log(new DiagnosticLogEntry
            {
                Type = "TEST", Level = "INFO", ConnectionId = connectionId,
                Message = $"Sent: {name} ({bytes.Length} bytes)"
            });

            await Task.Delay(300);
        }

        var buffer = new byte[4096];
        while (ws.State == WebSocketState.Open)
        {
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                tracker.ConnectionClosed(connectionId, result.CloseStatus?.ToString() ?? "Unknown");
                await ws.CloseAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None);
            }
            else
            {
                tracker.MessageReceived(connectionId);
            }
        }
    }
    catch (Exception ex)
    {
        tracker.ConnectionError(connectionId);
        logger.Log(new DiagnosticLogEntry
        {
            Type = "ERROR", Level = "ERROR", ConnectionId = connectionId,
            Message = $"Test error: {ex.Message}"
        });
    }
}

static async Task HandleSimulationEndpoint(HttpContext context, WebSocketDiagnosticsConfig config, DiagnosticLogger logger, ConnectionTracker tracker)
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        await context.Response.WriteAsync("Expected WebSocket request");
        return;
    }

    var connectionId = Guid.NewGuid().ToString("N")[..8];
    var mode = config.SimulationMode;
    tracker.ConnectionOpened("simulate", connectionId);

    logger.Log(new DiagnosticLogEntry
    {
        Type = "CONNECTION", Level = "INFO", ConnectionId = connectionId,
        Message = $"Simulation connection (mode: {mode})"
    });

    try
    {
        switch (mode)
        {
            case SimulationMode.RejectConnection:
                logger.Log(new DiagnosticLogEntry { Type = "SIMULATION", Level = "WARN", ConnectionId = connectionId, Message = "Rejecting connection" });
                context.Response.StatusCode = 503;
                await context.Response.WriteAsync("Connection rejected by simulation mode");
                tracker.ConnectionClosed(connectionId, "Rejected");
                return;

            case SimulationMode.DelayedHandshake:
                logger.Log(new DiagnosticLogEntry { Type = "SIMULATION", Level = "WARN", ConnectionId = connectionId, Message = "Delaying handshake 5s" });
                await Task.Delay(5000);
                break;

            case SimulationMode.DropAfterHandshake:
                using (var ws = await context.WebSockets.AcceptWebSocketAsync())
                {
                    tracker.ConnectionHandshakeComplete(connectionId);
                    logger.Log(new DiagnosticLogEntry { Type = "SIMULATION", Level = "WARN", ConnectionId = connectionId, Message = "Dropping after handshake" });
                    await Task.Delay(1000);
                    // Just return — connection drops abruptly
                }
                tracker.ConnectionClosed(connectionId, "Dropped");
                return;

            case SimulationMode.IntermittentErrors:
                {
                    using var ws = await context.WebSockets.AcceptWebSocketAsync();
                    tracker.ConnectionHandshakeComplete(connectionId);
                    var rng = new Random();
                    var buffer = new byte[4096];
                    int msgCount = 0;

                    while (ws.State == WebSocketState.Open)
                    {
                        var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await ws.CloseAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None);
                        }
                        else
                        {
                            msgCount++;
                            if (rng.Next(0, 3) == 0) // 33% chance of error
                            {
                                logger.Log(new DiagnosticLogEntry { Type = "SIMULATION", Level = "ERROR", ConnectionId = connectionId, Message = "Simulated intermittent error" });
                                tracker.ConnectionError(connectionId);
                                await ws.CloseAsync(WebSocketCloseStatus.InternalServerError, "Simulated error", CancellationToken.None);
                                break;
                            }

                            var response = Encoding.UTF8.GetBytes($"Echo #{msgCount}: {Encoding.UTF8.GetString(buffer, 0, result.Count)}");
                            await ws.SendAsync(new ArraySegment<byte>(response), WebSocketMessageType.Text, true, CancellationToken.None);
                        }
                    }
                }
                tracker.ConnectionClosed(connectionId, "IntermittentError");
                return;

            case SimulationMode.SlowResponse:
                {
                    using var ws = await context.WebSockets.AcceptWebSocketAsync();
                    tracker.ConnectionHandshakeComplete(connectionId);
                    var buffer = new byte[4096];

                    while (ws.State == WebSocketState.Open)
                    {
                        var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await ws.CloseAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None);
                        }
                        else
                        {
                            logger.Log(new DiagnosticLogEntry { Type = "SIMULATION", Level = "WARN", ConnectionId = connectionId, Message = "Delaying response 3s" });
                            await Task.Delay(3000);
                            await ws.SendAsync(new ArraySegment<byte>(buffer, 0, result.Count), result.MessageType, result.EndOfMessage, CancellationToken.None);
                        }
                    }
                }
                tracker.ConnectionClosed(connectionId, "SlowResponse");
                return;

            case SimulationMode.Normal:
            default:
                {
                    using var ws = await context.WebSockets.AcceptWebSocketAsync();
                    tracker.ConnectionHandshakeComplete(connectionId);
                    var buffer = new byte[4096];

                    while (ws.State == WebSocketState.Open)
                    {
                        var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            await ws.CloseAsync(result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription, CancellationToken.None);
                        }
                        else
                        {
                            var response = Encoding.UTF8.GetBytes($"[Normal] {Encoding.UTF8.GetString(buffer, 0, result.Count)}");
                            await ws.SendAsync(new ArraySegment<byte>(response), WebSocketMessageType.Text, true, CancellationToken.None);
                        }
                    }
                }
                break;
        }
    }
    catch (Exception ex)
    {
        tracker.ConnectionError(connectionId);
        logger.Log(new DiagnosticLogEntry
        {
            Type = "ERROR", Level = "ERROR", ConnectionId = connectionId,
            Message = $"Simulation error: {ex.Message}"
        });
    }

    tracker.ConnectionClosed(connectionId, "Completed");
}

// ══════════════════════════════════════════════════════════════════════
// Models
// ══════════════════════════════════════════════════════════════════════

public enum SimulationMode
{
    Normal,
    RejectConnection,
    DelayedHandshake,
    DropAfterHandshake,
    IntermittentErrors,
    SlowResponse
}

public class WebSocketDiagnosticsConfig
{
    public int Port { get; set; } = 5000;
    public int KeepAliveSeconds { get; set; } = 30;
    public string? ExternalHost { get; set; }
    public bool EnableDetailedLogging { get; set; } = true;
    public int MaxLogEntries { get; set; } = 1000;
    public SimulationMode SimulationMode { get; set; } = SimulationMode.Normal;
}

public class DiagnosticLogEntry
{
    public string Type { get; set; } = "";
    public string Level { get; set; } = "INFO";
    public string? ConnectionId { get; set; }
    public string Message { get; set; } = "";
    public object? Details { get; set; }
    public double? Duration { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public class DiagnosticLogger
{
    private readonly ConcurrentQueue<DiagnosticLogEntry> _logs = new();
    private readonly WebSocketDiagnosticsConfig _config;

    public DiagnosticLogger(WebSocketDiagnosticsConfig config) => _config = config;

    public void Log(DiagnosticLogEntry entry)
    {
        _logs.Enqueue(entry);
        while (_logs.Count > _config.MaxLogEntries) _logs.TryDequeue(out _);
        Console.WriteLine($"[{entry.Timestamp:HH:mm:ss.fff}] [{entry.Level}] [{entry.Type}] {entry.Message}");
    }

    public List<DiagnosticLogEntry> GetRecentLogs(int count) => _logs.TakeLast(count).Reverse().ToList();
    public void ClearLogs() { while (_logs.TryDequeue(out _)) { } }
}

public class ConnectionTracker
{
    private int _totalCount;
    private int _activeCount;
    private long _totalMessages;
    private int _totalErrors;
    private readonly ConcurrentDictionary<string, ConnectionInfo> _connections = new();
    private readonly ConcurrentQueue<DisconnectionRecord> _recentDisconnections = new();

    public int ActiveCount => _activeCount;
    public int TotalCount => _totalCount;
    public long TotalMessages => Interlocked.Read(ref _totalMessages);
    public int TotalErrors => _totalErrors;

    public void ConnectionOpened(string type, string connectionId)
    {
        Interlocked.Increment(ref _totalCount);
        Interlocked.Increment(ref _activeCount);
        _connections[connectionId] = new ConnectionInfo { Id = connectionId, Type = type, ConnectedAt = DateTime.UtcNow };
    }

    public void ConnectionHandshakeComplete(string connectionId)
    {
        if (_connections.TryGetValue(connectionId, out var info))
            info.HandshakeComplete = true;
    }

    public void ConnectionClosed(string connectionId, string reason)
    {
        Interlocked.Decrement(ref _activeCount);
        _recentDisconnections.Enqueue(new DisconnectionRecord { ConnectionId = connectionId, Reason = reason, Timestamp = DateTime.UtcNow });
        while (_recentDisconnections.Count > 100) _recentDisconnections.TryDequeue(out _);
        _connections.TryRemove(connectionId, out _);
    }

    public void ConnectionError(string connectionId) => Interlocked.Increment(ref _totalErrors);
    public void MessageReceived(string connectionId) => Interlocked.Increment(ref _totalMessages);
    public void MessageSent(string connectionId) => Interlocked.Increment(ref _totalMessages);

    public Dictionary<string, int> GetConnectionsByType() =>
        _connections.Values.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => g.Count());

    public List<DisconnectionRecord> GetRecentDisconnections(int count) =>
        _recentDisconnections.TakeLast(count).Reverse().ToList();
}

public class ConnectionInfo
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime ConnectedAt { get; set; }
    public bool HandshakeComplete { get; set; }
}

public class DisconnectionRecord
{
    public string ConnectionId { get; set; } = "";
    public string Reason { get; set; } = "";
    public DateTime Timestamp { get; set; }
}
