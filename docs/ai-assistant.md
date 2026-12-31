# Milestone 3 — MCP and conversational tools

The local assistant uses native model tool calls and the official MCP C# SDK over stdio. It reuses the data functions tested in Milestone 2 and adds analysis tools for reasoned answers. No device control or predictive tools are exposed. The model may write one kind of query, which can only read prepared readings.

## Projects

| Project | Purpose |
| --- | --- |
| Diagnostics.Lab | Existing UI and Agent Host. Calls the model, executes requested MCP tools, saves conversations and evidence. |
| IoT.McpServer | Small stdio server exposing read-only tools. |
| IoT.Data | Shared inventory, status, latest/history queries, period comparison, trends, correlation and incident search, used by Data Explorer and MCP. |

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

Open [the assistant](http://127.0.0.1:5400). Expand **How I worked this out** beneath an answer to see in plain words what was read, for which period and with which figures. **Technical details** inside it holds the arguments, actual tool result, execution time and error state. Data Explorer remains available on the **Devices and data** tab for independent verification.

Set `GROQ_API_KEY` in the process or Windows user environment and run `./scripts/Start-DiagnosticsLab.ps1 -LocalTelemetry`. Groq is the default and uses `openai/gpt-oss-20b`. Add `-ModelProvider local` for local Qwen, or `-Port 5410` to run alongside an existing assistant. For replay, omit `-LocalTelemetry`. The key is added only to the HTTPS authorization header. The launcher skips the local inference runtime in Groq mode.

### Live device investigations

The live assistant checks its triggers every five seconds by default. Triggers are saved with the incidents and are created, edited, enabled and disabled in the browser. [Triggers, alerts and the scout](triggers.md) explains every type, the default set, outages and scheduled reviews. This section covers the built-in signatures and the investigation.

Signatures use consecutive, fresh, good-quality samples aligned by acquisition time. Historical MQTT samples, seed data and missing measurements do not qualify. Each device tracks its own incident and recovery.

| Device | Default signature | Settings |
| --- | --- | --- |
| Pump-01, Pump-02 | Three running samples show flow at least 12 L/min below expected and outlet pressure at least 0.4 bar above expected at steady load. | `Samples`, `FlowDeficit`, `PressureExcess`, `MaxLoadSpread` (5 percentage points) |
| Motor-01 | Four running samples show temperature variation at most 0.2 °C as load changes by at least 15 percentage points and current changes at least 1 A in the same direction. | `Samples`, `MaximumFrozenSpread`, `MinimumLoadChange`, `MinimumCurrentChange` |
| Tank-01 | Three samples show level variation at most 0.3 percentage points while net flow stays at least 6 L/min in one direction and level stays away from empty and full. | `Samples`, `MaximumFrozenSpread`, `MinimumNetFlow` |

Change these under **Triggers**. `Samples` accepts 3–12. Settings under `Lab:Monitoring:Devices:<device>` in the launch environment only supply the first values, when the triggers are created. Set `Lab__Monitoring__PollSeconds` to 1–60 to change how often triggers are checked.

A frozen motor or tank incident also closes once the reading moves clearly away from its frozen value, even if load or flow stays steady.

The app saves trigger evidence first and runs model investigations one at a time, for every trigger type and any registered device. Pending work is saved with the incident. A failed investigation is retried after 1, 5, 15 and 60 minutes, then 3, 6 and 16 hours, including after a restart. After eight failures the card says so and keeps the trigger-based report. Reviewing an incident or disabling its trigger stops its investigation. The model receives the finding, up to 12 aligned readings and up to three recent reviews for the same device and trigger name. It chooses up to three follow-up tools in a 45-second budget. It can read any metric of the device before or through the trigger, compare a metric with its usual range at the same load and outdoor temperature, inspect recorded device and gateway events, or read the matching simulated guide. A gateway incident has events only. The incident stores the tool arguments, results and durations. The host fixes the cutoff when the incident opens.

Each model report states an outcome: likely fault, likely false alarm or inconclusive.

Open **Investigation evidence** to inspect the reads. The trigger-based report remains available until a model report replaces it. **Approve report**, **Save correction** and **Reject report** record human review. A correction or rejection needs a reason. Later investigations of the same device and trigger name receive the reason, without the rejected or corrected text. Existing Pump-01 cases in `pump-incidents.db` are migrated with their IDs and reviews. All devices use the same model client. An alternative model needs support for the tool-call protocol used by the client.

For end-to-end verification, point `IOT_ASSISTANT_URL` at a live telemetry instance with fresh incident state and run `node tests/deployment/pump-monitor.test.cjs`. The check exercises a normal load change, restriction, recovery, feedback reuse and approval, then restores the simulator controls. `tests/deployment/sensing-live.test.cjs` checks triggers, an outage and the scout in the same way.

The model requests tools and arguments. The .NET host checks the request against the allowed schema, executes it locally over MCP and returns the result to the model. Groq receives the question, tool descriptions and selected simulated evidence. The local registry, Historian and MCP server stay on the lab host.

## Tools

| Tool | Purpose |
| --- | --- |
| list_devices | Registered devices, types and metric names/units |
| get_device_status | Reporting count, running/stopped/unknown and polling state |
| get_latest_readings | Latest readings, units, quality and timestamps |
| get_metric_summary | Average/min/max, first/last change and coverage |
| get_metric_history | Individual observations, limited to 1–40 per call |
| compare_devices | Matching metric across 2–8 devices for the same window |
| compare_periods | One metric in two periods, with a same-load comparison and the share of the change explained by another metric |
| get_trend | Averages per hour, day or week with a slope, up to 62 points |
| correlate_metrics | Relationship between two metrics, also with load held constant. For two devices it says in words whether anything remains once each device's own workload and the weather are taken into account |
| review_period | What stood out in a period of up to 92 days, for all or the named devices: every measurement against usual at the same workload and weather, missing readings, incidents and weather. Named devices are also compared with each other |
| calculate | Any other number: totals, rankings, medians, counts, hours above a value, values per month or hour. The model writes the query and the database calculates. With `chart` set to line, bar or scatter, the page draws the result |
| search_incidents | Past and current incident reports with review notes, 1–8 per call |
| search_documents | Optional. Used when the MCP server offers it |

[Period analysis](telemetry-queries.md#period-analysis) and [Queries written by the model](telemetry-queries.md#queries-written-by-the-model) explain the calculations. The host requires every tool above except `search_documents`.

Device and metric names ignore case, spaces, punctuation and leading zeros. A metric needs no device when only one device has it. Errors list the valid names, and the host asks the model to try again once before it gives up.

Historical tools accept relative minutes or explicit timezone-aware fromUtc/toUtc timestamps. All of them read [one history](local-simulation.md#one-history) with a reading every 15 minutes. Relative minutes and periods that the gateway captured use its 10-second readings, so short periods are seen in detail. A period written as dates, also as midnight UTC on both sides, means midnight in the user's timezone. Any other time stays as written. The maximum window is 366 days. A follow-up about another device or metric reuses the previous window when the duration matches and the window ended less than 15 minutes ago. The answer says so. Asking about the same device and metric again reads a current window, as does refresh=true.

Example questions:

- Which devices are reporting? Which equipment is stopped?
- What is Pump-01's latest temperature?
- What was Pump-01's average temperature over the last ten minutes?
- And Pump-02?
- Compare Pump-01 and Pump-02 temperature over the last ten minutes.
- Which metrics does Tank-01 support?
- How does Motor-01 temperature in January compare with now? Is the weather affecting it?
- Is Pump-01 flow falling over the last month?
- Did anything unusual happen last week?
- How was Pump-01 doing compared to Pump-02 on 13 August 2026?
- How many hours was Pump-01 above 45 °C in January 2026? Which month was the hottest?
- Has Pump-01 had flow problems before?
- How does data flow through this application?

## Answer flow and bounds

The model receives tool descriptions, current UTC/local time and bounded conversation context. It selects functions and arguments. The host validates allowed names and argument schemas, calls MCP and sends the results back. This replaces the earlier status-question regex and unrestricted latest-reading prompt.

The readers are older, non-technical people. The model writes the answer in everyday words: first the answer itself, then a short explanation of what it means, the likely reason and what to check. Tool names, raw results, UTC times and words such as coverage, slope or correlation do not belong in an answer. All calculations happen in SQL or C#. The model may write the SQL for `calculate`, but it never works out a number itself.

For a comparison the host writes the first sentence itself, such as "Pump-01 had the higher average temperature in the last hour: 43.7 °C, compared with 38.8 °C for Pump-02." It removes a repetition of that sentence from the model's text, but only if the repetition adds no new word or figure. When the model gives a reason for a difference, the host adds that this is likely, not proven. Answers, pages and manuals do not call the equipment or its readings simulated. That is a decision of the user, and an offline check covers it. Citations such as `[D1]` are checked and then shown as a source line below the answer.

**How I worked this out** names the period, the figures and any missing readings. The host writes it from the saved tool results, so it also works for older conversations.

Small models can misquote correct results, so the host checks the text before showing it:

| Checked | Rule |
| --- | --- |
| Numbers | Must match a tool result after rounding, with a matching unit. Simple differences between the same statistic are allowed. Numbers typed by the user or chosen as tool arguments are not evidence for a measurement. A limit used in a query may be repeated in the same direction, such as "above 45 °C", but not as an average. Numbers from a person's incident report may only be quoted as a past report |
| Dates, times and durations | Must match a returned time, or the length of a queried window. A clock time must be the user's local time unless it says UTC |
| Device names, counts and states | Names must exist in the results. Counts must match a listed set of results. Running, stopped and reporting must agree with the status result |
| Citations | `[D1]` must be a returned passage. A number found only in a document must cite that passage. If the model forgot the citation, the correction request names the passage. The host never adds a citation itself, because a limit from a manual could then pass as a reading. The host prints the document, section and page |
| Normal ranges and limits | Need a passage from a manual. Without one the answer cannot say that a value is outside or within its normal range. When the user asks whether something is normal, safe or too hot, the host sends the model to the manuals once |
| How often or how long | Averages, lowest and highest values cannot show that something was hot "more often". A `calculate` result can |
| Calculations | Each number belongs to the device, month or weekday of its row or column, and must be quoted for that one. A value that covers only some readings, such as those at a high load, needs its condition in the same sentence, next to that value: "pumped 900 litres and was above 55 °C for 5 hours" is refused if only the litres above 55 °C were counted. Its limit must be named with a comparison, so "during July" or "between 1 and 31 July" is not enough. A value of one day must be quoted for that day. "The highest was 61 °C" must name the highest value of the result if the result has one measured column, and "rose from 38 to 52 °C" must follow the order of its two dates. "Warmer than", "the hottest", "running" and "most of the month" must agree with the result. Months, weekdays and hours without a number must be in the result or the question |
| Period reviews | "Nothing unusual", "stopped", "higher than usual" and "did better" must agree with the review of that device. An answer must name every device that stood out and both devices of a comparison, and say when much of the period was not recorded. A difference from a device's own usual cannot be quoted as a difference between two devices. A cause that a person confirmed counts only for that device. The time of day of a finding is not checked |
| Charts | "The chart shows" needs a chart that was drawn |
| Causes | After a correlation, a comparison or a calculation, a sentence that states a cause must say probably, may or similar |
| Tool names | Must not appear |
| Hard words | Technical words that the user did not use lead to one request for simpler wording. If that does not help, the correct answer is still shown |

If a check fails, the model gets one chance to correct the answer. If that fails too, the host shows the text up to the first paragraph with an unsupported value and says that the answer is not complete. If that is the first paragraph or a row of a list, or if the model becomes unavailable after its tool calls, the answer is the main result in one or two plain sentences written by the host. Raw results never replace an answer. An answer that uses only earlier results in the conversation says so.

The check cannot judge reasoning, and it cannot tell whether a query asks the right question. A sentence that names no device can also borrow the wrong one from the sentence before it. **How I worked this out** therefore names the devices, measurements, period and limits of a calculation, and its technical details hold the query. A correct number can still be used for the wrong period, device or direction, and wording without numbers is mostly unchecked. The difference between two months can be quoted the wrong way round when the sentence does not follow the form "from … to …". Swapped values can pass in rare wordings, such as "Pump-02 (46.4 °C) was close to Motor-01 (45.3 °C)". If the name of a result column does not say what was measured, a missing condition is not noticed. "Lowest" and "highest" are not checked when a result has several measured columns, or when the query itself returned only a top list. Some correct wordings are rejected, and then the host's own sentence appears. For comparisons, the host therefore states the outcome itself, above the model's text. If the two disagree, trust the first sentence. Effects of weather and load are estimates. Equipment that is still warming up counts as running at the same load. A long list of readings can match a wrong number by chance. Tool selection can also be wrong, so the visible evidence remains important.

## Charts

A chart is a calculation that the page draws, so the same query rules and number checks apply. The model chooses line, bar or scatter and writes the query. The host copies every point from the rows of the result and writes the title, units, device, period and notes itself. The device, period and source are the ones that were read. The title and unit follow from the column names in the model's query, so a wrongly named column gives a wrong title. `wwwroot/charts.js` draws it as SVG without a library.

- One chart has one unit and at most 6 lines or bar colours, or 3 groups of dots. A result with another shape goes back to the model with a hint.
- Bars start at zero. Hours of the day, weekdays, days, weeks, months and quarters without a value keep their place, unless the query left them out, as in "the three hottest months". The chart then says so, and a gap in the readings is a gap in the line.
- **Show the numbers** below each chart lists all values. The arrow keys read single values.
- A chart may have 1,200 rows. From more than 36 rows the model reads only the first, last, highest and lowest, so it can only quote those.
- If the user asks for a chart and none was drawn, the host asks the model once more. If that fails too, the answer says that no chart could be drawn.

## Limits of a turn

Each turn allows six calls, a 120-second total timeout and 8,000 characters of evidence. Large requests receive a message to narrow the question. When Groq reports a rate limit with a wait of up to 45 seconds, the host waits and retries that request once. It also retries once when Groq refuses the model's reply with status 400, which happens with malformed tool calls. An empty or unreadable reply is asked for once more. A period that ends in the future, such as all of December during December, ends now.

A question with one tool call sends about 14,000 to 16,000 characters over two requests. That is an estimated 4,000 to 5,000 tokens, plus the written answer. A correction adds about 1,300 tokens. Earlier turns add up to 1,700 per request. On a free tier of 8,000 tokens per minute, that is roughly one question a minute. Unknown tools and arguments are rejected. Failed tools do not authorize invented answers.

The host retains complete prior tool-call/result groups, up to two recent turns within its context budget. The model's own verified answer is retained too. A short marker replaces formatted tool output, which would only repeat the results. SQLite stores the protocol groups in agent_turns and the visible answers in turns. Reloading restores transcripts and tool evidence. Incomplete exchanges are not reused as partial protocol messages.

Requests to control equipment get a fixed refusal, or a line saying that nothing was changed. Code recognises them by their wording. After unusual wording such as "Pause Pump-01", a false claim like "the pump is paused" can still appear if the model also used a tool. No tool can change equipment.

One local answer runs at a time. Concurrent submissions receive a retry message. Model/MCP failures and timeouts return controlled errors, and the next turn creates a clean MCP connection.

## Verification

~~~powershell
./scripts/Test-Assistant.ps1
./scripts/Test-Telemetry.ps1
node tests/deployment/calculation-live.test.cjs
node tests/deployment/telemetry-api.test.cjs
node tests/IoT.Checks/diagnostics-lab.cjs
~~~

Scripted-model tests use actual stdio MCP and a SELECT-only connection. They cover discovery, invocation, follow-ups, corrected and rejected answers, persistence, invalid/forbidden calls, bounds, call limits, malformed output, timeout and recovery. `dotnet run --project tests/Diagnostics.Checks` covers the answer checks offline. Real-model checks separately verify native tool selection and answers against evidence.

`calculation-live.test.cjs` asks the running assistant 30 calculation questions with known answers, three of which have no data. `Test-Assistant.ps1` runs a correct query for the other 27 without a model. `assistant-tools.test.cjs` takes 1, 2 or 3 as an argument to run one third, so that the parts can run at the same time. One run with a real model needs about 70 requests, most of the free daily quota.

`period-questions.json` holds 20 more questions: ten periods and ten about two or more devices. Set `IOT_QUESTION_FILE` to its path to ask these instead. `Test-Assistant.ps1` checks the reviews behind 16 of them without a model. The script marks answers by pattern, so read each answer before counting it: it accepted two wrong answers and refused one correct answer on 31 December.

With the local assistant running, use `node tests/deployment/assistant-live.test.cjs` for real-model checks. This temporarily stops Pump-01 to verify stopped versus reporting, then restores its controls. It also creates saved test conversations. Run it while the local model is otherwise idle.

Original replay mode remains available without -LocalTelemetry. It uses the preserved runs and fictional manuals. Its experimental forecast remains outside the current assistant scope.

References include the [official C# SDK](https://github.com/modelcontextprotocol/csharp-sdk), [stdio transport](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/transports/transports.md) and [llama.cpp function calling](https://github.com/ggml-org/llama.cpp/blob/master/docs/function-calling.md). SDK version 1.0.0 is pinned and explicitly targets .NET 8.
