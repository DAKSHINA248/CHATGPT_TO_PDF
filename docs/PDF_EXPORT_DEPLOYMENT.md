# Conversation PDF Export — Playwright/Chromium Pipeline

This document explains the migrated conversation PDF export pipeline and the steps required
to deploy it (in particular to Windows/IIS, which is the environment this backend targets).

## 1. How it works

```
share link ──> ConversationProviders.TryDetect  (host + share path → provider)
                     │
                     ▼
        IConversationExtractor (Chromium, shared browser, rendered DOM)
        ├─ ChatGptConversationExtractor
        ├─ GeminiConversationExtractor
        └─ GrokConversationExtractor     (scroll + collect, virtualised transcript)
                     │  List<ChatMessage> (one unit per turn, Markdown content)
                     │  ChatGPT only: fallback share API JSON → share page HTML → reader proxy
                     │  every source is cleaned (ConversationContentCleaner)
                     │  and validated (ConversationValidator) before acceptance
                     ▼
        ChatGptContentParser ..................... component tree (grid/box/row/AsyncImage/…)
                     │
                     ▼
        PdfImageFetcher .......................... resolve + download images (allowlisted https hosts)
                     │  Dictionary<url, bytes>
                     ▼
        ConversationDocumentHtml ................. self-contained HTML document (print stylesheet)
                     ▼
        HtmlPdfGeneratorService / PlaywrightPdfEngine
                     │  Chromium prints the document to PDF (A4, backgrounds, recurring footer)
                     ▼
                byte[] pdf  ──> SavePdfAsync (wwwroot/pdfs) ──> database + download endpoint
```

Key properties:

- One extractor per provider, selected automatically from the submitted URL
  (`chatgpt.com|chat.openai.com|openai.com`, `gemini.google.com|share.gemini.google`,
  `grok.com`). After navigation the final URL must still belong to that provider's trusted
  hosts, so a redirect can move between its own hosts (share.gemini.google →
  gemini.google.com) but never leave them.
- Conversation extraction reads the page as Chromium rendered it: each provider's transcript
  container is scrolled from the first message to the last and turns are converted DOM-aware
  (code from its `<code>`/`<pre>` element, tables from their rows, images and links
  preserved, controls, citation chips and hydration comments dropped). Raw page markup cannot
  reach the PDF.
  - ChatGPT: `li[data-message-role]` / `[data-message-author-role]` /
    `article[data-testid^="conversation-turn"]`.
  - Gemini: `share-turn-viewer` → `user-query-content .query-text` for the prompt and
    `message-content` for the answer.
  - Grok: `[data-testid="user-message"]` / `[data-testid="assistant-message"]`, content root
    `.response-content-markdown`. Grok's transcript is virtualised, so messages are merged by
    transcript row id while scrolling instead of being read once at the end.
- Extraction is logged per provider: detected provider, original and final URL, navigation and
  transcript readiness, rendered turns, scroll rounds, message counts (user/assistant),
  content blocks, validation result, PDF size/page count and elapsed time. Cookies, tokens and
  storage are never logged.
- Every extraction source is validated before use: at least one message, only user and
  assistant roles, non-empty content, no duplicated ids, and no page markup outside code
  blocks. A source that fails is skipped (with a warning) and the next is tried; when all
  fail the request returns a descriptive extraction error instead of an incomplete PDF.
- The public API contract is unchanged: `POST /api/chat/process` still returns the same DTO,
  and `GET /api/chat/download/{id}` still streams the PDF.
- All conversation text is HTML-escaped by the renderer; message content can be displayed,
  never executed (no `<script>` is ever emitted, and Playwright's page uses no conversation
  JavaScript).
- Every network request from the browser is aborted: images are embedded as `data:` URIs that
  the API itself downloaded first (host allowlist, https-only, size/MIME limits), so
  conversation content cannot make the renderer fetch arbitrary URLs (no SSRF).
- One Chromium instance is shared by all exports (created lazily). Exports are throttled with
  `PdfSettings:MaxConcurrentRenders` (default 2); excess requests queue instead of spawning
  unlimited browser processes. Each export gets its own page, which is closed afterwards.
- Rendering is time-bounded; a missing browser produces a descriptive error instead of a
  crash. Image failures render as explicit, clean "Image unavailable" placeholders and are
  logged; they never silently disappear.

## 2. Files involved

| Area | Files |
| --- | --- |
| Provider detection | `Backend/ChatGptToPdf.API/Services/Extraction/ConversationProvider.cs` |
| Extractor contract | `Backend/ChatGptToPdf.API/Services/Extraction/IConversationExtractor.cs` |
| Shared Chromium host | `Backend/ChatGptToPdf.API/Services/Extraction/ChatBrowserHost.cs` |
| Shared DOM → Markdown | `Backend/ChatGptToPdf.API/Services/Extraction/DomMarkdownScript.cs` |
| Shared navigation/scroll loop | `Backend/ChatGptToPdf.API/Services/Extraction/RenderedSharePageExtractor.cs` |
| Provider extractors (rendered DOM) | `ChatGptConversationExtractor.cs`, `GeminiConversationExtractor.cs`, `GrokConversationExtractor.cs` |
| Content cleaning / validation | `ConversationContentCleaner.cs`, `ConversationValidator.cs` |
| Rendering entry points | `Backend/ChatGptToPdf.API/Services/Implementations/HtmlPdfGeneratorService.cs` |
| Browser lifecycle | `Backend/ChatGptToPdf.API/Services/Rendering/PlaywrightPdfEngine.cs` |
| Content → HTML | `Backend/ChatGptToPdf.API/Services/Helpers/ConversationHtmlRenderer.cs` |
| Document template + print CSS | `Backend/ChatGptToPdf.API/Services/Helpers/ConversationDocumentHtml.cs` |
| Syntax highlighting | `Backend/ChatGptToPdf.API/Services/Helpers/CodeHighlighter.cs` |
| Design tokens | `Backend/ChatGptToPdf.API/Services/Helpers/MarkdownTheme.cs` |
| Parsing (unchanged) | `ChatGptContentParser.cs`, `ChatParserHelper.cs`, `PdfImageFetcher.cs` |
| Registration | `Program.cs` (PlaywrightPdfEngine + ChatBrowserHost singletons, three `IConversationExtractor` registrations, HtmlPdfGeneratorService) |

The QuestPDF packages and the obsolete QuestPDF renderer files were removed — conversation
export was the app's only QuestPDF usage.

## 3. Installation

### 3.1 NuGet

`Microsoft.Playwright` is already referenced by the API project. Restoring packages does
**not** install the browser binaries.

### 3.2 Chromium browser binaries (required)

On a machine with the repo checked out (dev, CI, or the deployment host):

```powershell
# from the Backend folder; the runner script is created next to the built assemblies
dotnet build ChatGptToPdf.API/ChatGptToPdf.API.csproj
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

If `pwsh` is unavailable, the classic path also works:

```
dotnet bin/Debug/net10.0/Microsoft.Playwright.Program.dll install chromium
```

CI/Linux additionally needs OS dependencies:

```powershell
pwsh bin/Debug/net10.0/playwright.ps1 install-deps chromium
```

### 3.3 Windows / IIS specifics

1. **Browser location.** By default Playwright looks in `%LOCALAPPDATA%\ms-playwright`
   (of the *running* identity) or a common `%USERPROFILE%`-independent path configured with
   the `PLAYWRIGHT_BROWSERS_PATH` environment variable. For IIS (app pool identity, no user
   profile), set a machine-level environment variable:

   ```powershell
   setx /M PLAYWRIGHT_BROWSERS_PATH "C:\inetpub\playwright-browsers"
   ```

   Run the install command above under that setting (or use the Playwright CLI on the
   deployment machine with the same variable set) so the revision-specific `chromium-*`
   folder lands there.

2. **Permissions.** Grant the application pool identity read + execute on
   `C:\inetpub\playwright-browsers`, and read/write on:
   - the app's `wwwroot\pdfs` output folder,
   - the temp folder used by Chromium (`%TEMP%` of the app pool or a dedicated path).

3. **Keep versions in sync.** The Chromium revision is tied to the NuGet version
   (1.55.0 ⇒ chromium-1187). After upgrading the package, re-run the browser install on the
   deployment host; a mismatch yields a descriptive `InvalidOperationException` at export
   time, and an outdated cache can be refreshed with `playwright.ps1 install chromium`.

4. **App settings.** `PdfSettings:MaxConcurrentRenders` controls how many exports run in
   Chromium at once. Two concurrent full documents spend roughly 300–500 MB each; size the
   worker process accordingly for your traffic.

5. **Process hygiene.** Chromium child-processes live and die inside the export call; pages
   and contexts are closed in `finally` blocks. Restarting the app pool recycles the whole
   browser (the engine is rebuilt lazily on the next export).

6. **No other configuration or database changes are required.**
