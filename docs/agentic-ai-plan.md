# Agentic AI plan

Proposed 22 December 2026 for the direction in [the brief](iot-ai-assistant.md). Phase 0 was approved the same day and is implemented. Phases 1 to 3 were then approved and are implemented. Phase 4 remains a proposal until the user confirms it. All equipment, weather, documents and incidents are fictional.

## The loop

| Stage | What it does here |
| --- | --- |
| Sense | Triggers and a scheduled scout watch live MQTT data, history and device events |
| Reason | The agent gathers readings, manuals and past incidents, then forms a hypothesis or says "inconclusive" |
| Act | It opens an incident report and alerts a human. It never controls equipment |
| Learn | Human feedback becomes reviewed lessons used in later investigations |

## Phases

| Phase | Build | Done when |
| --- | --- | --- |
| 0. Foundation | Twelve months of generated history with daily and seasonal weather that affects equipment temperature. Hidden fault labels and fictional past incidents. Fix investigation retry, incidents that never close, and missing Reject and "inconclusive" outcomes | January can be compared with today, and a failed investigation resumes after a restart |
| 1. Knowledge | Detailed PDFs for pump, motor, tank and gateway, plus maintenance procedures. Extract text and tables, index by section, search by keyword with several phrasings per question. Expose `search_documents` over MCP | A fixed question set returns the right document, section and page, and unsupported questions are declined |
| 2. Analyst chat | MCP tools for period comparison, trends, correlation with weather or load, and incident search. Let the model write reasoned answers. Host code checks the numbers against tool results | "Compare January with now. Is it weather?" returns correct numbers, a labelled hypothesis and its limits |
| 3. Sensing | Trigger types: threshold, rate of change, no data or outage, deviation from usual, stuck reading, MQTT event, schedule. Set up in the UI and stored in the database. A scout reviews compact summaries on a schedule and may open its own investigation | Each trigger type fires and recovers correctly, and the scout finds a fault that has no rule |
| 4. Investigate and learn | One investigator using all the tools above. Feedback: approve, correct or reject, plus the confirmed cause. Similar reviewed cases are retrieved for new incidents. The agent may propose trigger changes, which a human approves | A correction demonstrably changes the next similar report, and a wrong approval can be withdrawn |

A scorecard runs from phase 0: hidden scenarios measure missed faults, false alarms, detection time, correct cause and citation accuracy.

## Shared definitions from phase 0

| Item | Definition |
| --- | --- |
| History | View `device_history`, one reading every 15 minutes. It replaced the separate table `simulated_history` on 31 December |
| Weather | Device `Weather-01`, metric `OutdoorTemperature`, live and in the history |
| Hidden faults | Table `simulation_private.faults`. The assistant's login cannot read it. `reported` marks faults that have a past incident |
| Incidents | SQLite table `device_incidents`. `origin` is `live` or `generated`, `outcome` is `likely_fault`, `likely_false_alarm` or `inconclusive`, and `decision` is `approved`, `corrected` or `rejected` |

## Boundaries for phases 1 to 3

| Agent | Owns | Provides to the others |
| --- | --- | --- |
| Knowledge | PDFs, extraction, `document_sections` table in PostgreSQL, `DocumentTools.cs` in IoT.McpServer | MCP tool `search_documents(queries, device?, limit?)` returning `{results:[{document,title,revision,section,page,text}],note}` |
| Analyst | `ToolAgent`, `ToolAnswer`, long-period queries in IoT.Data, `AnalysisTools.cs` in IoT.McpServer, chat UI | MCP tools `compare_periods`, `get_trend`, `correlate_metrics`, `search_incidents` |
| Sensing | Monitor, rules, triggers, scout, incidents store and incident UI | Triggers stored in the incidents SQLite database. Incidents keep the columns defined above |

## Results so far

| Phase | Measured |
| --- | --- |
| 1. Knowledge | 6 PDFs, 131 passages. With several phrasings, 33 of 40 supported questions returned the right document, section and page, and 10 of 12 unsupported ones returned nothing. With only the question as asked, 19 of 40. The chat must still judge whether a passage answers the question |
| 2. Analyst chat | The January question returns correct numbers, a labelled hypothesis and its limits with the real Groq model. The host prints the key figures of a comparison itself. The model's reasoning can still be wrong |
| 3. Sensing | See the scorecard below, and [the trigger guide](triggers.md) for trigger types and the scout. With the real Groq model the scout raised a frozen Pump-02 temperature by itself and named a stuck sensor as one possible cause. The investigation that followed wrongly called it a likely false alarm, so a human review stays necessary |

## Scorecard

`dotnet run -c Release --project tests/Diagnostics.Checks -- --scorecard` runs the default triggers over generated years and compares them with 12 hidden faults each. It takes a few minutes. Add start dates to measure other years.

| Year starting | Built-in rules only | All default triggers | False alarms |
| --- | --- | --- | --- |
| 22 December 2025 | 5 | 12 | 1 |
| 3 June 2024 | 5 | 11 | 1 |
| 14 September 2023 | 5 | 12 | 1 |
| 17 March 2022 | 5 | 12 | 1 |
| 5 October 2021 | 5 | 12 | 1 |
| 2 May 2019, never used during development | 5 | 12 | 1 |
| 20 January 2018, never used during development | 5 | 12 | 1 |

Outages are found in about a minute and frozen sensors in 1 to 5 hours. Gradual restrictions take 3 to 4 days instead of 8 to 10. The false alarm is always a tank level alarm just after its frozen sensor recovers, when the tank really is full or empty. The missed fault is a motor temperature sensor frozen for 14 hours in July 2024.

Each year has the same kinds of faults in the same order, so this does not show how other faults would be handled. Correct cause is not measured yet.

## Parallel work

Phase 0 comes first because the others share its data and tables. Phases 1, 2 and 3 can then run at the same time, one agent each, in separate worktrees. Phase 4 joins them. Agree the shared tool and table definitions at the end of phase 0. Each piece gets the independent review required by [AGENTS.md](../AGENTS.md).

| Agent | Owns |
| --- | --- |
| Knowledge | PDFs, ingestion, document search |
| Analyst | Data queries, MCP data tools, chat answers |
| Sensing | Triggers, outage detection, scout, alerts UI |

## Technical choices

| Topic | Proposal | Reason |
| --- | --- | --- |
| Document search | PostgreSQL text search in the existing database. Search by meaning is deferred | No new database. pgvector 0.7.2 is available in the current image, but search by meaning also needs an embedding model download, which the user has not approved. It would mainly help questions in everyday words |
| Agent runtime | Keep the current .NET loop. Phase 0 saves retryable work with each incident in SQLite, because the assistant's PostgreSQL login is read-only. Reconsider Microsoft Agent Framework at phase 4 | The missing piece was saved, retryable work, which needed no new framework |
| Asset context | A small table linking each device to its type, manuals, location, limits and related devices | Lets rules and tools work by equipment type instead of hardcoded names. The i3X standard is a later option |
| Finding abnormal data | Compare with the usual range for the same load, hour and season, using plain statistics. The model judges what the summaries mean | No ML, and far fewer model calls |
| Learning | Reviewed lessons retrieved by device type and symptom | No model training. Lessons stay visible and reversible |

## Limits to plan around

- The model cannot read every MQTT message. The key used for testing allows 100 requests a day for this model, measured on 22 December 2026. A chat question takes two to four requests, a scout review one and an investigation about three to five, so chat, scout and investigations together can use up a day quickly. Code watches everything, and the model sees summaries. Check the account's own limits.
- The generated data makes weather effects discoverable because the simulator puts them there. Results do not prove performance on real equipment.
- Correlation does not prove cause. Answers must say so.
