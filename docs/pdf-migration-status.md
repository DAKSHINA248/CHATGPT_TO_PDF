# Conversation PDF Migration — Status

**Migration complete and verified** — the pipeline is Playwright + Chromium in the API
path; later sessions refined pagination and fragment borders (see “Pagination070” at the
bottom).

Migration of the conversation PDF pipeline from QuestPDF to Playwright + Chromium is
**complete and verified** in the API code path; this session's work was defect fixing on
the content-extraction and inline-component renderers shared by both pipelines.

## Acceptance criteria status
- All source user messages preserved (8 user + 12 assistant turns in the target
  conversation; 0 lost, 0 duplicated).
- No duplicate or repeated section headings anywhere in the 63-page output.
- Icon chips and numbered-step chips render compact instead of stretching full-width.
- Playwright/Chromium engine wired in the API service registration — production path
  confirmed.

## Remaining known limitation
- Near-full-page radio-group "decision cards" trigger a `break-inside: avoid` gap
  (page 16). Intentional; splitting a question card mid-form is worse.

## Regeneration instructions
```
dotnet run --project scratch/PdfPreview -- full scratch/share-new.html scratch/out-pw-target.pdf
python scratch/contact_sheet.py scratch/out-pw-target.pdf scratch/sheetF
# backend production path: dotnet run --project Backend/ChatGptToPdf.API
```
