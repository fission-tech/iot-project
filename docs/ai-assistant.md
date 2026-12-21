# Milestone 3 — MCP and conversational tools

The local assistant uses native model tool calls and the official MCP C# SDK over stdio. It reuses the data functions tested in Milestone 2. No device control, SQL execution, manual search or predictive tools are exposed.

## Projects

| Project | Purpose |
| --- | --- |
| Diagnostics.Lab | Existing UI and Agent Host. Calls the model, executes requested MCP tools, saves conversations and evidence. |
| IoT.McpServer | Small stdio server exposing six read-only tools. |
| IoT.Data | Shared inventory, status, latest/history queries and calculations, used by Data Explorer and MCP. |

The Agent Host owns a short-lived MCP child process during each answer. It discovers tools, uses that connection for the turn and disposes it afterwards. This gives simple failure recovery. No additional container is required.

~~~text
Chat → Agent Host ↔ local llama.cpp model
            ↓ MCP Client
       IoT.McpServer (stdio)
            ↓
         IoT.Data ← Data Explorer
            ↓
      Registry / TimescaleDB
~~~

## Start

~~~powershell
./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry
~~~

The launcher builds the MCP server through its project reference and uses the existing local services. It supplies the SELECT-only database connection through environment variables. Credentials do not go into model messages or command-line arguments. The model runs on loopback port 11439. New model processes enable llama.cpp Jinja tool handling.

Open [the assistant](http://127.0.0.1:5400). Expand **Tools used** beneath an answer to inspect arguments, actual tool result, execution time and error state. Data Explorer remains available for independent verification.

Set `GROQ_API_KEY` in the process or Windows user environment and run `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry`. Groq is the default and uses `openai/gpt-oss-20b`. Add `-ModelProvider local` for local Qwen, or `-Port 5410` to run alongside an existing assistant. For replay, omit `-LocalTelemetry`. The key is added only to the HTTPS authorization header. The launcher skips the local inference runtime in Groq mode.

### Live device investigations

The live assistant polls every five seconds by default. Detectors use consecutive, fresh, good-quality samples aligned by acquisition time. Historical MQTT samples, seed data and missing measurements do not qualify. Each device tracks its own incident and recovery.

| Device | Default trigger | Per-device settings under `Lab:Monitoring:Devices:<device>` |
| --- | --- | --- |
| Pump-01, Pump-02 | Three running samples show flow at least 12 L/min below expected and outlet pressure at least 0.4 bar above expected at steady load. | `Enabled`, `Samples`, `FlowDeficit`, `PressureExcess`, `MaxLoadSpread` (5 percentage points) |
| Motor-01 | Four running samples show temperature variation at most 0.2 °C as load changes by at least 15 percentage points and current changes at least 1 A in the same direction. | `Enabled`, `Samples`, `MaximumFrozenSpread`, `MinimumLoadChange`, `MinimumCurrentChange` |
| Tank-01 | Three samples show level variation at most 0.3 percentage points while net flow stays at least 6 L/min in one direction and level stays away from empty and full. | `Enabled`, `Samples`, `MaximumFrozenSpread`, `MinimumNetFlow` |

Set `Lab__Monitoring__PollSeconds` to 1–60 and per-device `Samples` to 3–12 in the launch environment. The Monitoring rules panel shows active rules and polling cadence. Changes are read at startup. This PowerShell example sets an 18 L/min trigger for Pump-02 and disables the tank rule.

```powershell
Set-Item Env:Lab__Monitoring__Devices__Pump-02__FlowDeficit 18
Set-Item Env:Lab__Monitoring__Devices__Tank-01__Enabled false
./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry
```

The app saves trigger evidence first and queues model investigations one at a time. The model receives aligned readings and up to three recent reviews for the same device and fault pattern. It chooses up to three follow-up tools in a 45-second budget. It can read metrics before or through the trigger, inspect that device's recorded lifecycle events and gateway events, or read the matching simulated guide. The incident stores the tool arguments, results and durations. The host fixes the cutoff when the incident opens.

Open **Investigation evidence** to inspect the reads. If the model is unavailable, tool reads fail, or the investigation queue is full, the trigger-based report remains available. **Approve report** and **Save correction** record human review. Existing Pump-01 cases in `pump-incidents.db` are migrated with their IDs and reviews. All four devices use the same model client. An alternative model needs support for the tool-call protocol used by the client.

For end-to-end verification, point `IOT_ASSISTANT_URL` at a live telemetry instance with fresh incident state and run `node tests/deployment/pump-monitor.test.cjs`. The check exercises a normal load change, restriction, recovery, feedback reuse and approval, then restores the simulator controls.

The model requests tools and arguments. The .NET host checks the request against the allowed schema, executes it locally over MCP and returns the result to the model. Groq receives the question, tool descriptions and selected simulated evidence. The local registry, Historian and MCP server stay on the lab host.

## Tools

| Tool | Purpose |
| --- | --- |
| list_devices | Registered devices, types and metric names/units |
| get_device_status | Reporting count, running/stopped/unknown and polling state |
| get_latest_readings | Latest retained live readings, units, quality and timestamps |
| get_metric_summary | Average/min/max, first/last change and coverage |
| get_metric_history | Individual observations, limited to 1–40 per call |
| compare_devices | Matching metric across 2–8 devices for the same source/window |

Historical tools accept relative minutes or explicit timezone-aware fromUtc/toUtc timestamps. Source defaults to mqtt. Seed data requires an explicit request. The maximum historical window remains 31 days. A follow-up with the same duration/source reuses the prior verified time window unless refresh=true is requested. Explicit dates or a different duration/source select a new window.

Example questions:

- Which devices are reporting? Which equipment is stopped?
- What is Pump-01's latest temperature?
- What was Pump-01's average temperature over the last ten minutes?
- And Pump-02?
- Compare Pump-01 and Pump-02 temperature over the last ten minutes.
- Which metrics does Tank-01 support?

For seed questions, supply its available time window from Data Explorer. A period with no seed observations should remain missing rather than being replaced with another period.

## Answer flow and bounds

The model receives tool descriptions, current UTC/local time and bounded conversation context. It selects functions and arguments. The host validates allowed names and argument schemas, calls MCP and sends the results back. This replaces the earlier status-question regex and unrestricted latest-reading prompt.

The model selects tools and arguments and handles conversational follow-ups. The host formats verified tool results into the answer, preserving values, units, windows, coverage and status labels. This is formatting by six tool schemas, not separate code for each possible question. Testing the small local model showed that its own prose could misstate correct comparison results. It does not calculate database averages or access the database directly. Tool selection can still be wrong, so the visible evidence remains important; manual-based explanations and diagnosis are later work.

Each turn allows six calls, a 120-second total timeout and bounded evidence size. Large requests receive a message to narrow the question. Unknown tools and arguments are rejected. Failed tools do not authorize invented answers.

The host retains complete prior tool-call/result groups, up to two recent turns within its context budget. A short completion marker avoids duplicating the full formatted answer in the model's next prompt. SQLite stores the protocol groups in agent_turns and the visible answers in turns. Reloading restores transcripts and tool evidence. Incomplete exchanges are not reused as partial protocol messages.

One local answer runs at a time. Concurrent submissions receive a retry message. Model/MCP failures and timeouts return controlled errors, and the next turn creates a clean MCP connection.

## Verification

~~~powershell
./scripts/Test-Assistant.ps1
./scripts/Test-Telemetry.ps1
node tests/deployment/telemetry-api.test.cjs
node tests/IoT.Checks/diagnostics-lab.cjs
~~~

Scripted-model tests use actual stdio MCP and a SELECT-only connection. They cover discovery, invocation, follow-ups, persistence, invalid/forbidden calls, bounds, call limits, malformed output, timeout and recovery. Real-model checks separately verify native tool selection and answers against evidence.

With the local assistant running, use `node tests/deployment/assistant-live.test.cjs` for real-model checks. This temporarily stops Pump-01 to verify stopped versus reporting, then restores its controls. It also creates saved test conversations. Run it while the local model is otherwise idle.

Original replay mode remains available without -LocalTelemetry. It uses the preserved runs and fictional manuals. Its experimental forecast remains outside the current assistant scope.

References include the [official C# SDK](https://github.com/modelcontextprotocol/csharp-sdk), [stdio transport](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/transports/transports.md) and [llama.cpp function calling](https://github.com/ggml-org/llama.cpp/blob/master/docs/function-calling.md). SDK version 1.0.0 is pinned and explicitly targets .NET 8.
