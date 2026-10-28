# Pagination refinement — handoff state

Follow-up to the QuestPDF → Playwright + Chromium migration (completed and verified in
the API path; see `Backend/ChatGptToPdf.API/Services/Reducers/ConversationRenderer.cs`
and `ConversationSharpEngine.cs`). This session refined how large blocks break across
pages.

## What was found
The previous stylesheet made almost every visual component unbreakable
(`break-inside: avoid` on tables, code blocks, grids, and every decorated box with
2+ children, plus row hosts). Any such block that started near a page bottom was pushed
whole to the next page, leaving trapped whitespace.

## What changed
- `Backend/ChatGptToPdf.API/Services/Helpers/ConversationDocumentHtml.cs`
  - Added `orphans: 3; widows: 3` to `html, body`.
  - Code: default breakable; `.c-code-sm` keeps short blocks intact; `.c-code-line { break-inside: avoid }` so long listings split cleanly at line boundaries.
  - Tables: `thead { display: table-header-group }` so headers repeat on every fragment; `tr { break-inside: avoid }`.
  - Grids fragment row-by-row (`break-inside: avoid` only on `.c-grid-item` and on `.c-grid.c-keep`).
  - `.cf-msg-head` gained `break-after: avoid` (speaker header never strands alone).
- `Backend/ChatGptToPdf.API/Services/Helpers/ConversationHtmlRenderer.cs`
  - Added `EstimateNodeLines` / `EstimateGridLines` + `SmallKeepBudgetLines` (~20 text lines ≈ 300pt).
  - `c-keep` on boxes / grids / row hosts is now only emitted when content fits the budget; larger blocks render unbreakable-free so they continue on the current page.
  - Code blocks: `c-code-sm` (≤10 lines) vs `c-code-long` (>10 lines, breakable).
  - Tables: `c-keep` only when ≤ 8 rows; longer tables fragment with repeating headers.

## Verified so far
- `dotnet build` clean.
- Regenerated the regression conversation from `scratch/share-new.html` →
  `scratch/out-pw-target.pdf` (previous output preserved as
  `scratch/out-pw-target-before.pdf` for before/after page images).

## Completed in this session
- Regenerated the conversation PDF: 63 → 58 pages, verified page-by-page.
- Eight-row component table now splits across pages 17–18 with the header row repeating
  on the fragment; the previous half-page trapped gap on page 18 is gone.
- ADR card (bordered) starts near the page-25 bottom and continues on page 26 with side
  rails intact, no duplicated top border, clean close.
- Fixed a crash on header-only tables (`TableRows.Max()` on an empty sequence) — now
  guarded.
- `dotnet test`: **45/45 pass**.
- Content regression: 0 duplicated section headings; ADR/section probes each appear on
  exactly one page.

## Remaining
- None known for this dataset. The page-16 near-full-page question card trade-off noted
  in earlier sessions still applies (intentional `break-inside: avoid` for wizard-style
  form cards).

# Session: icons, page frame and footer redesign

## Changes
- New [PrintIcons.cs](Backend/ChatGptToPdf.API/Services/Helpers/PrintIcons.cs): a central inline-SVG
  icon registry (Feather/Lucide-style stroke geometry) wired into avatars, component `<icon>`
  spans, citation markers, document header/outline brand marks, image-fallback boxes and
  checkbox components. `PrintIcons.Resolve` maps the historical icon-name vocabulary; the
  `"user"` avatar mapping and an initial `"checkbox-checked"/"checkbox-empty"/"checkbox-crossed"`
  set were added after render review.
- `c-checkbox` components no longer emit unicode ☑/☐ font glyphs; they emit the registered
  SVG icons (teal checked, muted empty). Body-text ☑/☐/☒ glyphs are decorated via
  `EscapeBodyText` (text nodes only; attribute escaping stays pure).
- Added the recurring page frame `.cf-pageframe` in
  [ConversationDocumentHtml.cs](Backend/ChatGptToPdf.API/Services/Helpers/ConversationDocumentHtml.cs):
  a `position:fixed` hairline border repeated on every printed page; body padding keeps
  content inside the frame.
- `FooterTemplate` redesign: the footer is now only the centered page number ("Page N of M"),
  attending the page frame — "Exported from ChatGPT" (and the sparkle/glyph footer) removed.
- `HtmlPdfGeneratorService` (Playwright path) uses the same template; the shared UI identity
  icons in the header/outline come from the registry.

## Verification
- Regenerated from `scratch/share-new.html` → `scratch/out-pw-target.pdf` (64 pages,
  was 62): 0 pages contain "Exported from", the only remaining glyphs are literal `→`
  arrows in source sentences (pages 42/43/55), 0 words overflow the frame edge across all
  pages, and all section/card/identifier probes pass.
- Page images: `scratch/audit-final/index.html` (full contact sheet); avatar/checkbox crops
  in `scratch/avatar-p1d.png`, `scratch/audit-r9/page-44.png`.
- `dotnet test`: 45/45 pass. Updated two tests that asserted the old contract: the footer
  no longer contains "Exported from Google Gemini", and icon declarations render as
  inline `<svg>` instead of the unicode arrow glyph.

## Round: tables, frame radius, quiz feature (Oct 23, 2026)
- Tables render a full ruled grid: `TableRule` token added to `MarkdownTheme`
  (#D4D4D8 / #DADCE0), `th`/`td` borders at 0.6pt, tinted header background
  (`TableHeaderBg` now actually used), header row repeats across fragments.
- Page frame gets a soft 14pt corner radius (`.cf-pageframe`).
- Quiz feature: new `Services/Helpers/QuizAnswerDetector.cs` (detection layer only)
  + quiz rendering in `ConversationHtmlRenderer.RenderQuizMessageBody` and
  `RenderQuizStatusPanel` + `.cf-quiz-*` stylesheet block.
  Evidence hierarchy: explicit statements and resolvable prose explanations confirm
  (green Correct Answer panel, correct option row highlighted); unconfirmed adds a
  neutral "Answer not confirmed in conversation" panel; conflicts add an amber
  "Answer unclear" panel with both keys. The user's picked option is never rendered.
- Fixture PDF exercising all states: `scratch/quiz-fixture.md` ->
  `scratch/out-quiz-fixture.pdf` (page images `scratch/quiz-verify2/`).
- Main deliverable regenerated: `scratch/out-pw-target.pdf` (64 pages); audit sweep:
  0 issues; pages 8/20 confirm ruled tables, radius frame, footer.
- `dotnet test`: 62/62 pass (17 new QuizAnswerDetectorTests).
