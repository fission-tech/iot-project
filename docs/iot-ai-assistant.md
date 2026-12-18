# Industrial IoT AI Assistant

Agreed project direction, 17 December 2026. This is the working brief for `feature/dotnet-ai-assistant`. Update it when the user revises the scope.

## Goal

Give operators a conversational, read-only way to explore their IoT system. Everyday questions about devices and measurements are first-class use cases. Troubleshooting and reports build on the same data.

| Operator question | What a useful answer must do |
| --- | --- |
| Which devices are running and what do they measure? | Identify gateway, device, metrics and units. Distinguish registered, enabled, polling, reachable and physically running. Only infer running from appropriate equipment evidence. |
| What is Pump-01's latest temperature? | Give the latest observed value, unit, timestamp and freshness. Flag missing, stale or poor-quality data. |
| What was its average yesterday? And the day before? | Carry forward the device and metric, resolve time windows and timezone, and report gaps or limited coverage. |
| Which pump has the highest vibration? | Compare like units and comparable observation times. Explain excluded or stale devices. |
| What operating range does the manual specify? | Retrieve the relevant equipment model and cite a verifiable document and section. |
| Why did flow fall? Summarize today's incidents. | Combine observations, history and manuals. Separate evidence, possible causes, alternatives, uncertainty and suggested checks. |

## Starting point and boundaries

- Preserve the .NET 8 Modbus TCP gateway, registry, Sparkplug B over MQTT, Mosquitto and qbee deployment. Reuse the existing decoder, Historian and TimescaleDB where appropriate. Verify available sources at runtime. The edge deployment alone does not guarantee historical access.
- All equipment, faults, incidents and equipment manuals are simulated. Use the actual gateway path for live simulation tests. Clearly distinguish seeded history, replay time and live observations.
- [Aarij's Diagnostics Lab](simulated-diagnostics.md) provides seeded SQLite runs, a local Qwen model via llama.cpp, saved chats, basic manual retrieval, reports and an experimental forecast. Assess each part on its merits. Its separate database, model and architecture are not binding decisions.
- Start with a free locally runnable model. Evaluate accuracy, latency and resource use before changing models or adding services. Ollama, Qwen3 and a dedicated vector database are options.
- Enforce read-only access in tools and permissions. Keep credentials out of prompts and logs. Treat retrieved content as data. No device writes, restarts, configuration changes, automatic remediation or deployment actions by the assistant. Saving conversations is separate from controlling equipment.
- Defer predictive ML, LLM fine-tuning, future failure probabilities, proactive notifications and automatic tickets. The prototype forecast is experimental. Descriptive trends and documented threshold checks are in scope.

## Layer 0 decision — Simulation

Build on the existing .NET Modbus simulator and gateway path. Reuse and simplify useful relationships and repeatable scenarios from the lab. Share equipment behavior rules between generated history and continuous live simulation. Test communication failures at the affected layer.

Operators need a simple Demo Console-style way to inspect simulated devices, readings and units, adjust simulation inputs and observe the effects without editing code. Keep simulation controls separate from the read-only assistant. Preserve past observations and keep injected causes out of assistant evidence.

Use the Load field to change demand. The redundant Load change scenario is removed. Severity only controls outlet restriction.

Proposed first demo: vary Pump-01's load locally, observe correlated readings through the gateway and return to normal. A Simulation tab in Demo.Control is a candidate. The existing registry remains responsible for connection and metric configuration.

## Layer 0 decision — Initial device catalogue

Simulate four independent devices. Model relationships among each device's own metrics. For example, changing Pump-01's load must leave Pump-02 and Tank-01 unaffected. Interconnected equipment is deferred.

| Device | Metrics |
| --- | --- |
| Pump-01 and Pump-02 | Temperature, inlet pressure, outlet pressure, flow, vibration, load, running |
| Motor-01 | Temperature, vibration, RPM, current, load, running |
| Tank-01 | Level, inlet flow, outlet flow, high-level alarm, low-level alarm |

Both pumps use consistent definitions and units. The [local simulation guide](local-simulation.md) records the register map, scaling, generated operating envelopes, scenarios and controls.

## Layer 0 decision — Data and storage

Run live simulation every 10 seconds. Keep synthetic history small and repeatable, with only enough rows to demonstrate the agreed scenarios. Previous gateway readings are unnecessary for the PoC. No deletion is requested. Schema changes are allowed if needed. Keep injected causes and evaluation answers inaccessible to the assistant.

Run the simulator, registry, gateway, broker, Historian and TimescaleDB locally without Grafana, qbee or cloud connections. Reuse the existing TimescaleDB database for readings and device events. Scope local queries to lab/lab-gw. Keep SQLite for conversations and prototype replay runs. Distinguish seeded observations from live readings independently of the Sparkplug historical flag.

## Incremental plan

Basic device counts and reporting/running status are calculated in code. Use registered inventory, distinguish recent telemetry from Running=false, and treat missing, stale or bad running measurements as unknown. The assistant retrieves these facts through MCP. The earlier status-question matching has been removed.

Milestone 1 implementation includes local editable controls, independent device models, repeatable scenarios and recovery, hidden evaluation records and a small idempotent TimescaleDB seed dataset. Operator controls are served by the simulator at port 15320 and linked from the assistant. Historical question tools, MCP, RAG and diagnostic evaluations remain later milestones.

Milestone 2 implements [read-only inventory, status, latest readings, historical windows, summaries and comparisons](telemetry-queries.md), with a small Data Explorer. Functions are ready to expose through MCP. Current chat retains its latest-reading/status behaviour. Historical tool calling remains Milestone 3.

Milestone 3 uses [the approved architecture](ai-assistant.md): existing Diagnostics.Lab as Agent Host, a separate IoT.McpServer stdio application and IoT.Data shared library. Six read-only tools reuse M2 functions. Tool calls, results and bounded follow-up context are persisted. Manual RAG and diagnostic reports remain later work.

The model selects tools and arguments. The host formats verified tool schemas into answers so that the small local model cannot rewrite correct averages, counts or status labels into incorrect facts. This uses no question-pattern routing. Model tool selection remains a limitation to evaluate; evidence stays visible in the chat.

Agree each step with the user, reuse what works and verify it independently before building on it. Keep components simple and separable. Avoid adding infrastructure without a demonstrated need.

1. **Simulation and scenarios.** Define stable gateway, device and metric identities, units and register mappings. Generate repeatable normal operation, load changes, correlated faults, outages and recovery. Verify signals against expected behavior across equipment types.
2. **Live data and history.** Seed useful history and verify a selected scenario through Modbus, gateway, MQTT and Historian. Preserve acquisition and receipt times, quality and gaps. Keep hidden fault labels separate and prevent future data leaking into replay answers.
3. **Read-only queries.** Verify inventory, polling status, latest readings, historical aggregates and comparisons without an LLM. Compute results in code or SQL. Bound time ranges and result sizes. Test duplicate device names across gateways and unavailable sources.
4. **Tools and conversation.** Expose tested queries through MCP. Let the .NET host manage model calls, tool limits and conversation context. Verify tool selection, follow-ups, ambiguous requests and refusal of writes.
5. **Documentation retrieval (RAG).** Use consistent fictional manuals and troubleshooting guides. Verify retrieved sections and citations, including cases where no document supports an answer.
6. **Investigations and reports.** Combine the same tools for evidence-based explanations. Evaluate against withheld simulator truth and unfamiliar scenarios. Check numerical accuracy, citations and willingness to say when evidence is insufficient.

For each step, test the relevant normal and failure cases and check existing behavior for regressions. A plausible chat response alone is insufficient evidence of correctness. Follow the independent review process in [AGENTS.md](../AGENTS.md).
