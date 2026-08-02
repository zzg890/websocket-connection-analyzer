# WebSocket Diagnostic Tool

A two-part WebSocket diagnostic application for investigating connection issues on virtual machines.

## Architecture

```
┌─────────────────────────────────────┐     ┌─────────────────────────────────────┐
│     Server (deployed on VM)         │     │     Client (runs on local PC)       │
│                                     │     │                                     │
│  • WebSocket echo/test/simulate     │◄───►│  • Connection testing               │
│  • Error simulation modes           │     │  • Latency measurement (P50/95/99)  │
│  • Connection logging & tracking    │     │  • Stress testing                   │
│  • Health check & diagnostic APIs   │     │  • Message size testing             │
│  • Configurable behavior            │     │  • Detailed reports (text/JSON)     │
│  • Web UI for interactive testing   │     │  • Automated recommendations        │
└─────────────────────────────────────┘     └─────────────────────────────────────┘
```

## Quick Start

### Server (on VM)

```bash
cd /path/to/server
dotnet run
# Server starts on http://0.0.0.0:5000
```

### Client (on local PC)

```bash
cd /path/to/Client
dotnet run -- ws://vm-ip:5000
# Run diagnostics and generate report
```

---

## Server Component

### Features

- **Three WebSocket endpoints:**
  - `/ws/echo` — Echoes back any message (basic connectivity)
  - `/ws/test` — Sends various test payloads (sizes, unicode, JSON)
  - `/ws/simulate` — Behavior changes based on simulation mode
- **Six simulation modes:**
  - `Normal` — Standard echo behavior
  - `RejectConnection` — Returns HTTP 503 (simulates firewall block)
  - `DelayedHandshake` — 5-second delay before accepting (simulates slow server)
  - `DropAfterHandshake` — Accepts then immediately drops (simulates timeout)
  - `IntermittentErrors` — 33% random error rate (simulates instability)
  - `SlowResponse` — 3-second delay on each response (simulates latency)
- **Connection tracking** — Active connections, message counts, error counts
- **Diagnostic logger** — All events logged with timestamps and connection IDs
- **Health check** — `/health` endpoint for monitoring
- **Web UI** — Interactive testing at `http://server:5000/`

### Configuration

Edit `appsettings.json`:

```json
{
  "Urls": "http://0.0.0.0:5000",
  "WebSocketDiagnostics": {
    "Port": 5000,
    "KeepAliveSeconds": 30,
    "ExternalHost": "your-domain.com",
    "EnableDetailedLogging": true,
    "MaxLogEntries": 1000,
    "SimulationMode": "Normal"
  }
}
```

### API Endpoints

| Endpoint | Method | Description |
|----------|--------|-------------|
| `/health` | GET | Health check with connection stats |
| `/api/server/info` | GET | Server version, OS, .NET version, uptime |
| `/api/simulation/mode` | GET | Current simulation mode |
| `/api/simulation/mode/{mode}` | POST | Change simulation mode |
| `/api/config/validate` | GET | Configuration validation |
| `/api/network/check` | GET | Port, DNS, firewall diagnostics |
| `/api/connections/stats` | GET | Active/total connections, errors |
| `/api/logs?last=50&level=ERROR` | GET | Filtered diagnostic logs |
| `/api/logs/clear` | POST | Clear all logs |

### Changing Simulation Mode

```bash
# Via API
curl -X POST http://vm-ip:5000/api/simulation/mode/SlowResponse

# Via config file (requires restart)
# Edit appsettings.json → SimulationMode
```

---

## Client Component

### Usage

```bash
# Basic diagnostic (text report)
dotnet run -- ws://vm-ip:5000

# JSON report (machine-readable)
dotnet run -- ws://vm-ip:5000 json

# With custom server URL
dotnet run -- ws://my-server.example.com:8080
```

### Diagnostic Tests

The client runs these tests automatically:

1. **Health Check** — Verifies server is reachable via HTTP
2. **Server Info** — Retrieves server metadata
3. **WebSocket Connection** — Tests basic WebSocket handshake and message exchange
4. **Latency Test** — Measures round-trip time (50 samples, calculates P50/P95/P99)
5. **Message Sizes** — Tests 100B, 1KB, 4KB, 16KB, 64KB messages
6. **Simulation Modes** — Queries available simulation modes
7. **Connection Stats** — Retrieves server-side connection statistics
8. **Stress Test** — Sends 100 messages rapidly, measures throughput

### Report Output

**Text format** (default):
```
═══════════════════════════════════════════════════
  WebSocket Diagnostic Report
═══════════════════════════════════════════════════
Timestamp:      8/2/2026 9:30:00 AM
Server:         ws://10.0.0.5:5000
Overall Status: PASS
Total Duration: 3421ms

─── Test Results ───────────────────────────────────
  ✓ Health Check                   PASS   12ms
  ✓ Server Info                    PASS    8ms
  ✓ WebSocket Connection           PASS  145ms
  ✓ Latency Test                   PASS 1823ms
  ✓ Message Sizes                  PASS  534ms
  ✓ Simulation Modes               PASS   11ms
  ✓ Connection Stats               PASS    9ms
  ✓ Stress Test (100 msgs)         PASS  879ms

─── Latency Statistics ─────────────────────────────
  Min:     2.1ms
  Max:     18.3ms
  Avg:     4.7ms
  P50:     3.9ms
  P95:     12.1ms
  P99:     16.8ms
  Samples: 50
```

**JSON format** — saved to `diagnostic-report-{timestamp}.json`

### Exit Codes

- `0` — All tests passed
- `1` — One or more tests failed

---

## Deployment Guide

### Deploy Server to Windows VM

1. **Install .NET 10 Runtime** on the VM
2. **Publish the server:**
   ```bash
   dotnet publish -c Release -o ./publish
   ```
3. **Copy** the `publish/` folder to the VM
4. **Open firewall port:**
   ```powershell
   New-NetFirewallRule -DisplayName "WebSocket Diagnostics" -Direction Inbound -Protocol TCP -LocalPort 5000 -Action Allow
   ```
5. **Run as service:**
   ```powershell
   sc.exe create WebSocketDiagnostics binPath="C:\path\to\WebSocketDiagnostics.exe"
   sc.exe start WebSocketDiagnostics
   ```

### Deploy Server to Linux VM

1. **Install .NET 10 Runtime**
2. **Publish and copy** to VM
3. **Create systemd service:**
   ```ini
   [Unit]
   Description=WebSocket Diagnostic Server

   [Service]
   WorkingDirectory=/opt/websocket-diagnostics
   ExecStart=/usr/bin/dotnet WebSocketDiagnostics.dll
   Restart=always
   User=www-data

   [Install]
   WantedBy=multi-user.target
   ```
4. **Enable and start:**
   ```bash
   sudo systemctl enable websocket-diagnostics
   sudo systemctl start websocket-diagnostics
   sudo ufw allow 5000/tcp
   ```

### Azure VM — NSG Configuration

In Azure Portal → NSG → Inbound security rules:
| Priority | Name | Port | Protocol | Action |
|----------|------|------|----------|--------|
| 1000 | WebSocket-Diagnostics | 5000 | TCP | Allow |

---

## Troubleshooting Guide

### Common Issues & How to Diagnose

| Symptom | Diagnostic Step | Likely Cause |
|---------|----------------|--------------|
| Connection refused | Client: Health Check fails | Server not running, wrong port, firewall blocking |
| Handshake timeout | Client: WebSocket Connection test slow | DNS issue, proxy buffering, slow server |
| Connection drops | Server: set mode to `DropAfterHandshake` to reproduce | Proxy timeout, keep-alive mismatch |
| High latency | Client: Latency Test shows P95 > 100ms | Network congestion, server load, geographic distance |
| Messages lost | Server: check `/api/logs?level=ERROR` | Proxy stripping headers, message size limits |
| Intermittent failures | Server: set mode to `IntermittentErrors` to test client resilience | Unstable network, server restarts |

### Step-by-Step Debugging

1. **Run client diagnostic** — identifies which layer fails
2. **Check server health** — `curl http://vm:5000/health`
3. **Check server logs** — `curl http://vm:5000/api/logs?last=20`
4. **Test with simulation** — switch modes to reproduce issues
5. **Verify network** — `curl http://vm:5000/api/network/check`
6. **Check Azure NSG** — ensure port 5000 is allowed inbound

### Reverse Proxy Configuration

If behind Nginx, ensure WebSocket headers are forwarded:

```nginx
location / {
    proxy_pass http://localhost:5000;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header Host $host;
    proxy_read_timeout 3600s;
}
```

---

## Project Structure

```
websocket-connection-analyzer/
├── WebSocketConnectionAnalyzer.sln        # Solution file
├── README.md                              # This file
├── Server/
│   ├── WebSocketDiagnostics.csproj        # Server project file
│   ├── Program.cs                         # Server application
│   ├── appsettings.json                   # Server configuration
│   └── wwwroot/
│       └── index.html                     # Server web UI
└── Client/
    ├── WebSocketDiagnosticClient.csproj   # Client project file
    └── Program.cs                         # Client analyzer
```
