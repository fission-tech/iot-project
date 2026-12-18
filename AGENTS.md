# Industrial IoT AI Assistant

For assistant work in this repository, read [the project brief](docs/iot-ai-assistant.md) before planning, implementing or reviewing changes. Treat the Diagnostics Lab as a prototype. The brief records the agreed goals and scope.

When the user changes a requirement or decision, update the brief in the same task. Update these instructions if the review process changes. Keep proposed options separate from agreed decisions.

## Independent review

The user explicitly requests an independent subagent for every assistant implementation, including changes to its integration with the gateway, storage or UI. Follow this standing request unless the user changes it.

1. Implement and test the smallest agreed step. Identify the acceptance criteria and evidence for it.
2. Before declaring it complete or rolling it out, have a separate reviewer subagent read the brief, the latest user direction, the actual diff and test results. Ask it to check correctness, scope, regressions, missing tests and unnecessary complexity. Have it independently verify relevant behavior where practical, without modifying shared state or deploying.
3. Resolve material findings, rerun affected checks and have the reviewer recheck fixes. Summarize verified behavior and remaining limitations to the user.
4. If delegation is unavailable or disallowed in a session, explicitly disclose that independent review is pending. Perform a separate self-review and never describe it as subagent verification.

Review does not authorize a push, deployment or changes to shared infrastructure.
