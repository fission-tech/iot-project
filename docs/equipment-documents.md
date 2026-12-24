# Equipment documents and search

Six fictional PDF manuals describe the simulated equipment. The assistant searches them through the read-only MCP tool `search_documents` and cites document, section and page.

| Document | Covers |
| --- | --- |
| [EQ-PUMP](equipment/EQ-PUMP.pdf) | Pump-01 and Pump-02 |
| [EQ-MOTOR](equipment/EQ-MOTOR.pdf) | Motor-01 |
| [EQ-TANK](equipment/EQ-TANK.pdf) | Tank-01 |
| [EQ-GATEWAY](equipment/EQ-GATEWAY.pdf) | Gateway, Modbus, MQTT, data quality and retention |
| [EQ-SITE](equipment/EQ-SITE.pdf) | Weather-01, climate, weather effects and usual load pattern |
| [EQ-MAINT](equipment/EQ-MAINT.pdf) | Procedures MP-01 to MP-12, planned work and calendar |

Everything in them is invented. Performance tables, weather and default monitoring settings match the simulator. Limits, part numbers and procedures exist only in the documents. They describe general failure modes and never say which faults were injected or when.

## Load the documents

With TimescaleDB running:

```powershell
./scripts/Import-EquipmentDocuments.ps1
```

This reads the PDFs and replaces the `document_sections` table in one transaction. Run it once on a new database, and again after a PDF changes. The assistant's login can only read the table.

## Change a document

1. Edit the Markdown in `docs/equipment/source`. Raise the revision and date.
2. Run `dotnet run --project src/IoT.Documents -- generate` on Windows (it uses Arial). Every run also changes the timestamps inside all six PDFs, so commit only the ones you edited.
3. Run `dotnet run --project tests/Diagnostics.Checks`. It fails if a PDF does not match its source or a table no longer matches the simulator.
4. Run the import script.

`dotnet run --project src/IoT.Documents -- read` prints the text extracted from the PDFs.

## How it works

- **Reading.** `src/IoT.Documents` reads the PDF pages with PdfPig. Headings come from the font size and tables from their ruled lines. Each section becomes one passage of up to 800 characters with its page number. Longer sections, and sections that cross a page, become several.
- **Searching.** The model sends one to four phrasings. PostgreSQL full-text search reduces words to their stems. A passage is returned only if it contains at least 60% of the words of one phrasing, where rare words count more. Otherwise the tool says that nothing relevant was found.
- **Device.** An optional device leaves out manuals for other equipment. An unknown device is an error that lists the known ones.
- **Links.** The assistant page lists the PDFs. `/documents/EQ-PUMP.pdf#page=5` opens a cited page.

## Search quality

Measured on 22 December 2026 with 52 fixed questions in `tests/Diagnostics.Checks/document-questions.json`. A result counts only if document, section and page are all right. Set A was seen while the search was improved. Set B was written by a separate agent and measured afterwards, with no further search changes. A third agent, which had not seen the documents, wrote the phrasings.

| Set and input | Right in first three | Right as first result | Unsupported questions declined |
| --- | --- | --- | --- |
| A, question only | 10 of 20 | 10 of 20 | 6 of 6 |
| A, plus three phrasings | 16 of 20 | 16 of 20 | 6 of 6 |
| B, question only | 9 of 20 | 7 of 20 | 6 of 6 |
| B, plus three phrasings | 17 of 20 | 16 of 20 | 4 of 6 |

- Before the improvements, set A scored 10 of 20 with the question only and 15 of 20 with phrasings, and declined 5 of 6 each time.
- Several phrasings matter. With the question only, none of the 16 everyday-language questions found its section. With phrasings, 11 did.
- Two unsupported questions in set B returned related passages, for example the spare parts table for a question about price. The model must still check that a passage answers the question.
- These sets are small, and the phrasings came from a Claude model, not from the Groq model the assistant uses.

Semantic search (pgvector) is not needed to start. The current TimescaleDB image already includes pgvector 0.7.2, so adding it later would not need a new image. It would need an embedding model, which is a download to approve. Consider it if real operator questions often return nothing.

To repeat the measurement, set `TELEMETRY_TEST_ADMIN` and `TELEMETRY_TEST_READER` to connections on a test server and run `dotnet run --project tests/Diagnostics.Checks -- --documents`. It creates and drops its own database.

## Packages

PdfPig 0.1.16 (Apache-2.0) reads the PDFs. PDFsharp-MigraDoc 6.2.4 (MIT) writes them. Only `src/IoT.Documents` uses them.
