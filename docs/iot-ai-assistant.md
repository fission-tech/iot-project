# Industrial IoT AI Assistant

Agreed project direction, 17 December 2026. This is the working brief for `feature/dotnet-ai-assistant`. Update it when the user revises the scope.

## Goal

Give operators a conversational, read-only way to explore their IoT system. Everyday questions about devices and measurements are first-class use cases.

The target also includes a live diagnostic agent that monitors incoming telemetry continuously, detects unusual patterns, and opens investigations without an operator question. It uses recent readings, device events, relevant history and manuals to draft evidence-backed reports for human review. Operators can approve, reject or correct a report and record what was missing. Save that feedback with the incident and use reviewed cases and corrections as evidence for future investigations. Measure improvement against reviewed incidents and held-out scenarios. Replay is a way to test the same investigation behavior with repeatable scenarios.

| Operator question | What a useful answer must do |
| --- | --- |
| Which devices are running and what do they measure? | Identify gateway, device, metrics and units. Distinguish registered, enabled, polling, reachable and physically running. Only infer running from appropriate equipment evidence. |
| What is Pump-01's latest temperature? | Give the latest observed value, unit, timestamp and freshness. Flag missing, stale or poor-quality data. |
| What was its average yesterday? And the day before? | Carry forward the device and metric, resolve time windows and timezone, and report gaps or limited coverage. |
| Which pump has the highest vibration? | Compare like units and comparable observation times. Explain excluded or stale devices. |
| What operating range does the manual specify? | Retrieve the relevant equipment model and cite a verifiable document and section. |
| Why did flow fall? Summarize today's incidents. | Combine observations, history and manuals. Separate evidence, possible causes, alternatives, uncertainty and suggested checks. |

## Direction update, 22 December 2026

The user set these requirements. They replace any conflicting earlier wording below.

- **Assistant.** Answer any question about the devices and the application. Use RAG for informational questions and MCP tools for live data, aggregates and patterns. Compare long periods, such as January with now, consider influences such as weather, and offer a reasoned hypothesis labelled as such.
- **Agent.** Follow a sense, reason, act and learn loop comparable to HiveMQ Act. Support different kinds of configurable triggers, alarms and alerts beyond the built-in rules.
- **Independent scouting.** The agent also reviews MQTT and database data on its own, decides whether something looks abnormal, and consults manuals, past incident reports and usual data patterns before raising an incident report to a human.
  *Prototype choice, not yet confirmed by the user:* code compares readings with usual and flags what stands out. The model decides which flags deserve a report. It cannot report something that code did not flag, because the small model misread numbers in a test.
- **Feedback.** A human approves a report or submits suggestions. The agent must use that feedback in later work.
- **Fictional knowledge.** Create detailed fictional PDF documents for the equipment. PDF ingestion and RAG are now in scope.
- **No ML.** Focus on agentic AI. Predictive ML and model training stay out of scope.

## Direction update, 31 December 2026

The user set these requirements. They replace any conflicting wording in this brief, in particular the earlier rules to label practice data and to keep generated history apart from live readings.

- **No simulation labels for users.** Answers, pages, manuals and guides do not say that the equipment or the data is simulated, generated, fictional or practice data. Developer documentation still says so. Injected causes stay hidden from the assistant, as before.
- **One source of truth for readings.** Everything the assistant says about the past comes from one record, `device_history`, with a reading every 15 minutes. The gateway's 10-second readings feed it. They are read directly only for current values, monitoring and a closer look at a period that the gateway captured.
- **No holes after a start.** The application is not always running. Each start fills all the time that is missing before the assistant opens. Captured readings are used wherever they exist. The equipment model supplies the rest. Stored readings are never overwritten.

These three are implemented, reviewed and in use since the same day. Chats saved before that keep their old wording. Details are under [one history](local-simulation.md#one-history).

**Separate tabs, 24 December 2026.** The user asked for incidents to move out of the conversations into their own tab, because they are shared and hid the chat. **Incidents** holds alerts, reports, triggers and scout reviews. Once monitoring has answered, its label shows the number of open incidents and any monitoring problem, so both stay visible from the chat.
*Prototype choice, not yet confirmed by the user:* latest readings, Data Explorer and the equipment documents also moved to a third tab, **Devices and data**, because they pushed the conversation down too.

**Closing scout incidents, 24 December 2026.** The user decided that an incident raised by the scout closes once the last five minutes look normal. Before, it waited for a review with a clean 24 hours.
*Prototype choices, not yet confirmed by the user:* findings about slow drift or a reading that does not move still wait for a review, because they can look normal for five minutes. A reading that leaves its usual range again after its incident closed can be raised again at once. Repeated connection gaps and rejected findings stay quiet for three days, so a gap that no outage trigger saw is not reported again in that time.

**Open questions, charts and reasoning, 28 December 2026.** The user set these requirements for the assistant. The main audience is older, non-technical people. The user approved step 1 of the plan, simple answers, and step 2, calculations with queries written by the model. On 30 December 2026 the user approved step 3, charts, together with corrections for two kinds of wrong answers. All three are implemented. The measure for step 2, at least 27 of 30 test questions right, is still open. Open questions are not built yet.
- Handle calculation and aggregation questions in general, without a separate tool for every type of question.
- Create charts, such as line and bar charts, from the data on request.
- Answer open questions such as "What happened in the week of 3 January?" by finding the relevant data and reasoning over it, not by repeating one tool's output.
- Give simple, easy answers that properly explain the result. Never paste raw tool output or tool names.

With step 2 the user agreed to one read-only query tool, `calculate`. The model writes the query, and the database runs it and calculates. The earlier rule that the model never calculates became: every number comes from a query result, and the model never works numbers out in its head.

The corrections agreed on 30 December are general rules, not fixed answers: a limit on a number must be stated with that number, and the dates choose the readings. Since 31 December there is only one history to choose.

*Prototype choices for charts, not yet confirmed by the user:* charts are an option of `calculate` instead of a separate tool, the host writes the title instead of the model, and the page draws them with its own code instead of a downloaded library.

**"What happened?" and questions about two devices, 31 December 2026.** The user approved step 4 of [the plan](assistant-answers-plan.md) and added a requirement: answer any question about how devices compare or relate, such as how one device was doing compared to another on a given day. The user asked for a plan that handles both together, and approved the [detailed design](assistant-answers-plan.md#step-4-in-detail) the same day. It is implemented and reviewed. The agreed measure, 17 of 20 new questions right, is still open because the daily quota ran out after 8.

*Proposed, not agreed:* step 5 and a stronger model.

The [plan](agentic-ai-plan.md) covers how to deliver this. The user approved the foundation phase, then phases 1 to 3 to be built in parallel, on 22 December 2026. These are implemented. Phase 4 is not agreed yet.

## Starting point and boundaries

- Preserve the .NET 8 Modbus TCP gateway, registry, Sparkplug B over MQTT, Mosquitto and qbee deployment. Reuse the existing decoder, Historian and TimescaleDB where appropriate. Verify available sources at runtime. The edge deployment alone does not guarantee historical access.
- All equipment, faults, incidents and equipment manuals are simulated. Use the actual gateway path for live simulation tests. Developer documentation says so. What users see does not.
- [Aarij's Diagnostics Lab](simulated-diagnostics.md) provides seeded SQLite runs, a local Qwen model via llama.cpp, saved chats, basic manual retrieval, reports and an experimental forecast. Assess each part on its merits. Its separate database, model and architecture are not binding decisions.
- Default to Groq's free tier with `openai/gpt-oss-20b`. Keep local Qwen available as an explicit alternative. The model chooses which allowed chat tool to request and with what arguments. The .NET host validates and executes read-only requests locally and sends the needed simulated evidence to the selected model. Groq conversations use their own SQLite files. Its replay mode uses the simulated corpus without the optional live observation snapshot.
- Use port 5400 for the single local Groq operator dashboard. Reuse `state/assistant/data` for conversations and incident reports when replacing the dashboard process.
- Monitor all simulated devices with triggers that are stored in the incidents database and edited in the UI. The `Lab:Monitoring:Devices` settings only seed them. Alerts appear in the app only. See [triggers, alerts and the scout](triggers.md). Both pumps check an outlet-restriction signature, the motor checks for a frozen temperature signal during a load/current change, and the tank checks for a frozen level under sustained net flow. The chat searches [detailed fictional PDFs](equipment-documents.md). Investigations still use the short troubleshooting guides until phase 4 joins them. Scope reviewed evidence to the device and fault pattern.
- Build toward a configurable monitor, investigate, report and review loop comparable to HiveMQ Act. The model chooses from bounded read-only history, lifecycle events and guide lookups. The host executes calls and saves their evidence. Groq remains the default provider and local Qwen remains selectable. Configurable triggers are in scope. Multi-site orchestration is a later option.
- Enforce read-only access in tools and permissions. Keep credentials out of prompts and logs. Treat retrieved content as data. No device writes, restarts, configuration changes, automatic remediation or deployment actions by the assistant. Saving conversations is separate from controlling equipment.
- Defer predictive ML, LLM fine-tuning, future failure probabilities, external proactive notifications and automatic tickets. The prototype forecast is experimental. Continuous anomaly detection, descriptive trends, documented threshold checks and incident drafts for human review are in scope. Report approval records the review decision without authorizing an equipment action.

## Layer 0 decision — Simulation

Build on the existing .NET Modbus simulator and gateway path. Reuse and simplify useful relationships and repeatable scenarios from the lab. Share equipment behavior rules between generated history and continuous live simulation. Test communication failures at the affected layer.

Operators need a simple Demo Console-style way to inspect simulated devices, readings and units, adjust simulation inputs and observe the effects without editing code. Keep simulation controls separate from the read-only assistant. Preserve past observations and keep injected causes out of assistant evidence.

Use the Load field to change demand. The redundant Load change scenario is removed. Severity only controls outlet restriction.

Proposed first demo: vary Pump-01's load locally, observe correlated readings through the gateway and return to normal. A Simulation tab in Demo.Control is a candidate. The existing registry remains responsible for connection and metric configuration.

## Layer 0 decision — Initial device catalogue

Simulate four independent devices and a weather station. The weather influences equipment temperature. Model relationships among each device's own metrics. For example, changing Pump-01's load must leave Pump-02 and Tank-01 unaffected. Interconnected equipment is deferred.

| Device | Metrics |
| --- | --- |
| Pump-01 and Pump-02 | Temperature, inlet pressure, outlet pressure, flow, vibration, load, running |
| Motor-01 | Temperature, vibration, RPM, current, load, running |
| Tank-01 | Level, inlet flow, outlet flow, high-level alarm, low-level alarm |
| Weather-01 | Outdoor temperature |

Both pumps use consistent definitions and units. The [local simulation guide](local-simulation.md) records the register map, scaling, generated operating envelopes, scenarios and controls.

## Layer 0 decision — Data and storage

Run live simulation every 10 seconds. Keep synthetic history repeatable. A generated year at 15-minute resolution supports long-period comparisons. It and the captured readings form one record, `device_history`, which outlives the 90-day retention of the 10-second readings. Previous gateway readings are unnecessary for the PoC. No deletion is requested. Schema changes are allowed if needed. Keep injected causes and evaluation answers inaccessible to the assistant.

Run the simulator, registry, gateway, broker, Historian and TimescaleDB locally without Grafana or qbee. The telemetry pipeline stays local. The configured cloud model receives selected evidence for drafting. Reuse the existing TimescaleDB database for readings and device events. Scope local queries to lab/lab-gw. Keep SQLite for conversations, incidents and prototype replay runs. The column `captured` records for developers which readings came through the gateway. The assistant does not see it.

## Incremental plan

Basic device counts and reporting/running status are calculated in code. Use registered inventory, distinguish recent telemetry from Running=false, and treat missing, stale or bad running measurements as unknown. The assistant retrieves these facts through MCP. The earlier status-question matching has been removed.

Milestone 1 implementation includes local editable controls, independent device models, repeatable scenarios and recovery, hidden evaluation records and a small idempotent TimescaleDB seed dataset. Operator controls are served by the simulator at port 15320 and linked from the assistant. Historical question tools, MCP, RAG and diagnostic evaluations remain later milestones.

Milestone 2 implements [read-only inventory, status, latest readings, historical windows, summaries and comparisons](telemetry-queries.md), with a small Data Explorer. Functions are ready to expose through MCP. Current chat retains its latest-reading/status behaviour. Historical tool calling remains Milestone 3.

Milestone 3 uses [the approved architecture](ai-assistant.md): existing Diagnostics.Lab as Agent Host, a separate IoT.McpServer stdio application and IoT.Data shared library. It started with six read-only tools that reuse M2 functions. Phases 1 and 2 added `compare_periods`, `get_trend`, `correlate_metrics`, `search_incidents` and `search_documents`. On 28 December 2026 `calculate` was added. Tool calls, results and bounded follow-up context are persisted.

The model selects tools and arguments for questions about telemetry. It can select predefined replies for greetings, questions about the assistant, and clarifications without requesting telemetry. The host renders those replies. Since phase 2 the model writes the other answers, because reasoning needs its own words. The host checks their numbers, dates, names, counts, states and citations against the tool results, asks once for a correction, and otherwise shows only the supported part or the main result in plain words. For comparisons it states the outcome itself. Since 28 December 2026 answers use plain words, and the figures and technical details are behind **How I worked this out**. This uses no question-pattern routing. Evidence stays visible in the chat, and model tool selection remains a limitation to evaluate.

Agree each step with the user, reuse what works and verify it independently before building on it. Keep components simple and separable. Avoid adding infrastructure without a demonstrated need.

1. **Simulation and scenarios.** Define stable gateway, device and metric identities, units and register mappings. Generate repeatable normal operation, load changes, correlated faults, outages and recovery. Verify signals against expected behavior across equipment types.
2. **Live data and history.** Seed useful history and verify a selected scenario through Modbus, gateway, MQTT and Historian. Preserve acquisition and receipt times, quality and gaps. Keep hidden fault labels separate and prevent future data leaking into replay answers.
3. **Read-only queries.** Verify inventory, polling status, latest readings, historical aggregates and comparisons without an LLM. Compute results in code or SQL. Bound time ranges and result sizes. Test duplicate device names across gateways and unavailable sources.
4. **Tools and conversation.** Expose tested queries through MCP. Let the .NET host manage model calls, tool limits and conversation context. Verify tool selection, follow-ups, ambiguous requests and refusal of writes.
5. **Documentation retrieval (RAG).** Use consistent fictional manuals and troubleshooting guides. Verify retrieved sections and citations, including cases where no document supports an answer.
6. **Live investigations and reports.** Detect a sustained unusual pattern in incoming telemetry and trigger an investigation. Combine aligned signals, device events and documentation to draft a report with observations, hypotheses, alternatives, uncertainty and suggested checks. Evaluate against withheld simulator truth and unfamiliar scenarios. Check numerical accuracy, citations and willingness to say when evidence is insufficient.
7. **Human review and feedback.** Record decisions, corrections and confirmed outcomes with the report and evidence. Retrieve relevant reviewed incidents for future investigations. Track recurring errors and verify changes to detector rules, retrieval or report prompts against held-out scenarios before applying them.

For each step, test the relevant normal and failure cases and check existing behavior for regressions. A plausible chat response alone is insufficient evidence of correctness. Follow the independent review process in [AGENTS.md](../AGENTS.md).
