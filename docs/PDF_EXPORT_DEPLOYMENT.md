# Conversation PDF Export — Playwright/Chromium Pipeline

This document explains the migrated conversation PDF export pipeline and the steps required
to deploy it (in particular to Windows/IIS, which is the environment this backend targets).

## 1. How it works

```
share link ──> ChatService (Playwright fetch + ChatParserHelper parse)
                     │  List<ChatMessage> (markdown + DIL component markup)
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
| Rendering entry points | `Backend/ChatGptToPdf.API/Services/Implementations/HtmlPdfGeneratorService.cs` |
| Browser lifecycle | `Backend/ChatGptToPdf.API/Services/Rendering/PlaywrightPdfEngine.cs` |
| Content → HTML | `Backend/ChatGptToPdf.API/Services/Helpers/ConversationHtmlRenderer.cs` |
| Document template + print CSS | `Backend/ChatGptToPdf.API/Services/Helpers/ConversationDocumentHtml.cs` |
| Syntax highlighting | `Backend/ChatGptToPdf.API/Services/Helpers/CodeHighlighter.cs` |
| Design tokens | `Backend/ChatGptToPdf.API/Services/Helpers/MarkdownTheme.cs` |
| Parsing (unchanged) | `ChatGptContentParser.cs`, `ChatParserHelper.cs`, `PdfImageFetcher.cs` |
| Registration | `Program.cs` (PlaywrightPdfEngine singleton + HtmlPdfGeneratorService) |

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
