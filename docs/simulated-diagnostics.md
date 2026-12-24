# Simulated diagnostics lab

The lab is a standalone .NET 8 web application for investigating a fictional circulation skid. It runs on the same machine as the operator. SQLite stores replayable observations, evaluation labels and saved conversations. No physical devices or external model accounts are required.

## Local telemetry mode

[Milestone 3](ai-assistant.md) connects local chat to read-only MCP tools for inventory, status, current readings, history, summaries and comparisons.

See [local simulation](local-simulation.md) for editable controls, scenarios, the register map and the minimal history generator.

From the repository root on Windows, set `GROQ_API_KEY`, start Docker Desktop and run `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry`. Use the root Compose `.env` settings (see `.env.example`). The existing TimescaleDB volume must have matching credentials. To download and use the local model, add `-ModelProvider local`.

Open [the assistant](http://127.0.0.1:5400) or [the local registry](http://127.0.0.1:15300/register). Two pumps, a motor and a tank update every 10 seconds. The gateway publishes to a private local broker and the Historian writes to TimescaleDB. Grafana stays off. The assistant uses the existing SELECT-only database login and registry units. It shows the latest retained observation per metric for `lab/lab-gw`, labelled stale after 30 seconds. Check generated answers against this panel on the **Devices and data** tab. Local conversations use `state/assistant/data/local-chats.db`. The [Data Explorer](telemetry-queries.md) supports bounded history, summaries and comparisons.

Stop the launcher with Ctrl+C. To stop data collection too, run the following command. It leaves the shared database running.

```powershell
docker compose -f compose.yaml -f compose.lab.yaml stop lab-gateway lab-simulator lab-historian lab-registry lab-broker
```

## Start a replay conversation

On Windows x64 run `./scripts/Start-DiagnosticsLab.ps1` with `GROQ_API_KEY` to open [the lab](http://127.0.0.1:5400). For an offline model, add `-ModelProvider local`. The first local launch downloads a pinned llama.cpp CPU runtime and approximately 1.12 GB of Qwen2.5-1.5B-Instruct weights, verifies their SHA-256 hashes and keeps them under `state/assistant/runtime`. The local model listens on port 11439. [Model card and license](https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF) · [Runtime](https://github.com/ggml-org/llama.cpp)

Select a run and a cutoff, then ask a question. Each conversation keeps its original run and cutoff. Changing either opens a fresh investigation. The sidebar restores the full saved transcript. The model receives the latest six shortened turns, the selected report, relevant manual passages and a sample of the timeline. It can request one extra bounded history or manual lookup. Explicit requests such as “Compare run 65 with run 62”, “What happened at minute 32?” and “Summarize the fleet” retrieve extra context. The report expands to show exact measurements and reference runs. Direct forecast queries return the calculated horizon and counts verbatim.

Use run 65 at minute 44 to ask “What explains the flow loss? What evidence would distinguish a temporary restriction?” Compare run 66 at minute 44 with a new conversation at minute 79. Ask why the earlier observer could not tell whether the samples would arrive. These examples assume the default seed.

Other operating systems can run a local OpenAI-compatible model server, set `Lab__ModelProvider=local`, `Lab__ModelUrl` to its base URL and `Lab__Model` to its model ID, then run `dotnet run --project src/Diagnostics.Lab`. This invocation defaults its data directory to the project's `state/diagnostics`. To share a database between launch methods, set `Lab__State` to its directory. To generate another corpus, use a fresh state directory and set `Lab__Seed`.

## What the seed represents

The default seed 7261 produces 96 independent 80-minute runs across SK-101, SK-102 and SK-103. Each block of eight contains every scenario once in shuffled order. Onset, progression, baseline demand, severity and measurement noise vary. The three asset identifiers share one equipment design. One observation contains demand, filter differential pressure, flow, bearing vibration, housing temperature and run status.

| Injected condition | Observable evidence | Competing explanation or limit |
|---|---|---|
| Normal operation | Demand oscillates around the run baseline | Small fluctuations are expected |
| Production load step | Demand, flow and temperature rise together | Temperature alone is a weak wear signal |
| Progressive inlet restriction | Pressure differential rises as flow falls | A transient obstruction may clear |
| Bearing friction | Vibration and temperature rise at comparable demand | An isolated temperature increase is ambiguous |
| Transmitter drift | Indicated flow diverges from the matched-demand expectation | An independent flow reference is needed for confirmation |
| Link interruption | Measurements arrive in a batch with older acquisition minutes | During silence the observer cannot localize the interruption |
| Acquisition interruption | Missing source minutes persist through recovery | The observer cannot reconstruct readings from the missing interval |
| Temporary restriction | Early symptoms resemble clogging, then resolve | Early alarms can be false positives |

The simulator stores only acquired samples in `readings`. Delayed samples carry separate acquisition and receipt minutes. Each as-of query excludes anything received later. The evaluator's `evaluation_truth` table contains the injected mechanism, reason and first simulated trip. The chat has no SQL execution tool or label lookup. Manuals describe the possible mechanisms and apply to all runs.

## Retrieval and diagnosis

The corpus contains four original fictional manuals covering the pump, filter, flow transmitter and gateway. Each includes an identifier, revision, scope, units and diagnostic procedures. The index also covers the repository overview and broker-history guide. Section and paragraph retrieval uses weighted keyword overlap, including exact manual identifiers. The app sends short excerpts to the model. The full fictional manuals are available in the UI for checking citations.

The report compares the latest five available observations with the first twelve available baseline minutes, checks paired signals and distinguishes receipt gaps from confirmed stops. Its flow residual uses the manual's clean-flow equation at the observed demand. It reports numeric evidence for a hypothesis. Injected cause labels are available to the evaluator after an investigation. LLM prose can still omit a qualifier, misinterpret a count or suggest an unsupported cause. Use the expanded report for the authoritative numbers.

## Prediction and assessment

The baseline asks a specific prospective question at minute 44. Will a running pump stop during minutes 45–59? A nearest-neighbor estimator compares changes in five signals against earlier training runs, using fixed engineering scales. Four of seven matching runs with an event triggers an alert. A prior observed stop or insufficient fresh data suppresses the estimate. Treat the fraction as a similar-run frequency. Abrupt communication failures have no pre-failure signal in this corpus.

Run the following from the repository root.

```powershell
dotnet build IoT.sln
dotnet run --project src/Diagnostics.Lab -- --evaluate
node tests/IoT.Checks/diagnostics-lab.cjs
```

The first 64 runs train the reference library. The final 32 are evaluated in chronological order. With seed 7261 the result is six detected stops, two missed stops, zero false alerts, 16 correct quiet runs and eight abstentions. Always predicting quiet misses eight stops. Coverage is 24/32. All three skids and all eight mechanisms appear in training. These figures measure repeatability within this generator. An independent reviewer can use another seed, record reports before opening labels, check every cited measurement and section, then score supported hypotheses, false alarms, abstentions and unsupported causal claims separately. Compare stronger local models on the same transcripts and time cutoffs.

## Use the existing .NET telemetry path

To replay the physical signals, run `./scripts/Start-DiagnosticsLab.ps1 -ReplayRun 71` on a fresh launch. With the existing .NET registry and gateway running locally, execute `./scripts/Register-DiagnosticsSkid.ps1` once. It creates a loopback Modbus TCP interface on port 15020 and a device with six holding registers. Reuse that registration for later runs. A port or ID conflict returns an error and preserves existing configuration. One source minute advances every three wall-clock seconds. At the end of 80 minutes the replay server stops. The gateway polls at one-second intervals and assigns actual acquisition timestamps.

The gateway publishes these signals through its existing Sparkplug B and Mosquitto path to the historian. Seeded link delays and acquisition gaps are reproduced on the lab's historical timeline. Replaying registers drives physical signals only. To test actual broker outages, use the repository's existing resilience scenario in an isolated demo environment. Wall-clock gateway polls and seeded virtual-time samples have different identities and timestamps.

Select **Include live .NET demo** to attach a read-only snapshot of recent wire messages and monitored devices from Demo.Control. Set `Lab__Historian` to a read-only TimescaleDB connection string to include up to twelve recent metric values from the last day. Live evidence carries its own observation time. An unavailable source is reported as such. Leave live context unchecked for blind replay assessments.

## Implementation plan

| Milestone | Deliverable and acceptance check |
|---|---|
| Seed and observe · implemented | Generate the eight scenarios reproducibly. Prove an observer at minute 44 cannot read a queued measurement received at minute 50. |
| Ground the conversation · implemented | Retrieve manual sections, calculate diagnostics, display reports and restore saved chats. Verify an ambiguous case permits more than one cause. |
| Predict and evaluate · implemented | Run the fixed-horizon baseline on later episodes. Count false alerts, missed events and abstentions against an always-quiet baseline. |
| Challenge generalization · next | Reserve new seeds and a fourth skid design before tuning. Include simultaneous faults, unseen thresholds, missing instruments and a change in operating regime. Have a reviewer grade blinded reports and validate citations. |
| Expand historical investigation · next | Add asset- and time-filtered TimescaleDB tools for long windows and broker-outage queries. Score findings against a wall-clock replay through Modbus, Mosquitto and the historian. |
| Extend forecasting · next | Add a labeled target for loss of telemetry and simulated precursors such as rising latency and retry counts. Evaluate precision, recall, alert lead time and probability calibration per fault family. |
| Add assets and reports · next | Onboard a second equipment family through a registry mapping, versioned manual, normal envelope and fault generator. Validate the same assistant against it, then schedule shift reports and measure duplicate alerts. |

## How the vendor platforms generalize

HiveMQ Act lets you configure agents that subscribe to MQTT, query databases and APIs, and reason with rules or an LLM. Its optional contextualization layer and the data you expose supply the meaning of incoming signals. Cumulocity supplies a tenant asset model, device measurements, alarms, events and the operator's context through permissioned tools. Teams can configure additional agents and tools on either platform. A new payload becomes diagnosable when its identity, units, operating regime, relevant history and failure signatures are available. The same principle applies here. [HiveMQ Act](https://docs.hivemq.com/hivemq-platform/act/act-overview.html) · [Cumulocity data and context](https://cumulocity.com/docs/ai-intro/data-and-context/)
