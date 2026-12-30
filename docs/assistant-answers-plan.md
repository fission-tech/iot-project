# Assistant plan: simple answers, any question, charts

Proposed 28 December 2026 for the requirements in [the brief](iot-ai-assistant.md). The user approved steps 1 and 2 the same day, and they are implemented. The measure for step 2, at least 27 of 30 right, is not met yet: 26 were right over several runs with the larger free model, some of them before the last corrections. A complete run of the final version, and any run with the current model, wait for the daily quota. The other steps start after the user approves them.

## Goal

Someone who is not technical can ask anything about the devices in their own words and get a clear explanation, with a chart when it helps.

## What went wrong before step 1

The saved chats hold 24 answers. Nine were to questions about statistics or comparisons.

| Problem | How often | Cause |
| --- | --- | --- |
| Raw tool output instead of an answer | 4 of 9 | The app prints the raw results when its number check rejects the model's text, or when the model fails or runs out of quota |
| Refused or misunderstood | 2 of 9 | No tool fits the question, and the model may not calculate |
| Correct but hard to read | Most of the rest | Long lists, UTC times, "coverage", "slope" and "r²" in the answer |

## What an answer will look like

Question: "Compare the temperatures of Pump-01 and Pump-02 in the last hour."

**Before:** 249 words of periods, sample counts, "Average unavailable °C" and coverage notes.

**Target** (written by hand from the same readings):

> **Pump-01 was hotter.** It averaged 43.7 °C in the last hour, and Pump-02 averaged 38.8 °C.
>
> Pump-02's reading looks wrong, though. It did not change at all for the whole hour, even though that pump was working harder. This often means the sensor is stuck, so the pump may be hotter than it shows. I would check that sensor first.
>
> *How I worked this out* (closed until clicked)

## Rules for every answer

1. Start with the answer in one sentence.
2. Then explain what it means and why, in everyday words. Say what to check if something looks wrong.
3. Never show tool names, raw results or error codes. Use local time, such as "yesterday at 3 PM".
4. Keep the measurements and data sources behind "How I worked this out". The answer itself names the period, and one line names the manual it used.
5. Every number comes from a query result. The model never works numbers out in its head.
6. If something is unknown, say so in one plain sentence.

## Steps

| Step | Build | Done when |
| --- | --- | --- |
| 1. Simple answers | New answer rules. Remove the raw output. If the number check fails, tell the model exactly what to fix. If that also fails, or the quota runs out, show one plain sentence with the main result. Replace "Tools used" with "How I worked this out" | None of the 24 saved questions shows raw output, and the manager finds the answers easy to read |
| 2. Any calculation | One read-only query tool. The model writes the database query and the database calculates. A failed query goes back to the model to correct | At least 27 of 30 test questions are right, including averages, totals, rankings, medians and "how many hours above 45 °C" |
| 3. Charts | One chart tool for line, bar and scatter charts. The model picks the type and title. The numbers go straight from the query to the page | "Show me" questions draw the right chart with units and dates, and its numbers match the query |
| 4. "What happened?" questions | The app first compares every device with its usual behavior for that period and adds incidents and weather. The model then looks deeper with step 2 and explains the likely reason | It finds the known problems in test weeks, and says "nothing unusual" for quiet weeks |
| 5. Trial | A few real users try it. Fix what confuses them | They get useful answers without help |

Steps 1 and 2 matter most. Each step is tested and gets the independent review required by [AGENTS.md](../AGENTS.md).

## Test questions

Use 30 questions with known correct answers: the ones that failed above, 10 to 15 real ones from the manager, and some that have no answer. Run the same set after every step, and on both the current and a larger model.

## Safety

- The query tool can only read, and only a few prepared views of readings and devices. Hidden test faults stay out of reach.
- Each query has a time limit and a row limit, so a bad one cannot slow the system down.
- The assistant still cannot control any equipment.
- The right calculation can still answer the wrong question, such as the wrong month. Each answer therefore names the device and dates it used.

## Decisions needed

| Decision | Recommendation | Needed before |
| --- | --- | --- |
| Allow queries written by the model, replacing "the model never calculates" | Agreed on 28 December 2026, with rule 5 | Step 2 |
| Paid Groq plan and a larger model | Compare both models on the 30 questions first. The key allows 100 requests a day, and one run of the set needs about 60 to 120 | Step 2 testing |
| Chart library | Download one small, free library and keep it in the project | Step 3 |
| Language | English only, unless the users need another one | Step 1 |

## Not in this plan

Forecasts and machine learning, controlling equipment, and letting the model run its own program code. Phase 4 of [the agentic AI plan](agentic-ai-plan.md) stays separate.
