# chat2pdf — browser extension

A browser extension for the **chat2pdf** project that turns public
**ChatGPT / Gemini / Grok** conversation share links into clean, print-ready
**PDFs**, using this repository's own backend for extraction and rendering.

```
Extension/
├── manifest.json
├── background.js              # service worker: context menus, keyboard command, opener
├── popup.html / popup.css / popup.js
├── converter.html / converter.css / converter.js
├── options.html / options.css / options.js
├── content/
│   └── share-button.js        # floating "Save as PDF" button on /share/ pages
├── lib/                        # shared JS modules (API client, providers, storage…)
├── css/                        # shared design tokens + components
├── assets/                     # icons + bundled fonts
└── tools/
    └── make-icons.mjs          # regenerates the PNG icons
```

No build step — plain ES modules, loaded unpacked by Chrome/Edge/Brave.

---

## What it does

- **Floating “Save as PDF” button** on public share pages
  (`chatgpt.com/share/*`, `gemini.google.com/share/*`, `grok.com/share/*`).
- **Toolbar popup** with live API status, auto-detected share links, message
  preview, progress, error handling and local recents.
- **Full converter page** (`converter.html?url=<share-link>&autostart=1`) with the
  same flow plus a library of previous conversions.
- **Keyboard shortcut** `Alt+Shift+P` — converts the active tab's share link.
- **Context menus** — right-click a provider chat → *chat2pdf → Convert to PDF*.

Everything reuses the existing backend endpoints:

| Purpose | Endpoint |
| --- | --- |
| Health check | `GET /api/health` |
| Preview (plain text) | `POST /api/chat/preview` |
| Extract + render PDF | `POST /api/chat/process` |
| Fetch PDF | `GET /api/chat/download/{id}` |
| Library | `GET /api/chat/history` |

The frontend flow mirrors `Frontend/ChatGptToPdf.Web/js/app.js` (preview →
process → download), with the previewed messages passed into `/api/chat/process`
to avoid a second extraction.

---

## Install (Chrome / Edge / Brave — Manifest V3, unpacked)

1. Build / run the backend (see below) or point the extension at any reachable
   chat2pdf API.
2. Open `chrome://extensions` (or `edge://extensions` / `brave://extensions`).
3. Enable **Developer mode**.
4. **Load unpacked** → select this `Extension/` folder.
5. Pin the extension to the toolbar, open a public ChatGPT / Gemini / Grok share
   page and click **Save as PDF**.

### Firefox

Firefox does not support the Chrome MV3 service worker yet. Load the folder as
a **temporary** Add-on via `about:debugging`, and either:

- change `background.service_worker` → `background.scripts: ["background.js"]` and
  add `"browser_specific_settings"` with an `gecko` id, and
- replace `chrome.*` calls with their `browser.*` equivalents, or
- keep the MV3 background as a single bundled module (Firefox 121+ supports MV3
  with event pages, not service workers).

`browser.*` namespaces are required for Firefox; the current code uses `chrome.*`.

---

## Backend setup

From the repository root:

```bash
dotnet run --project Backend/ChatGptToPdf.API
```

The API expects SQL Server (connection string in
`Backend/ChatGptToPdf.API/appsettings.json`) and a one-time Playwright Chromium
download for extraction + PDF rendering:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

The backend listens on `http://localhost:5195` by default (see
`Backend/ChatGptToPdf.API/Properties/launchSettings.json`). If you started it
with the HTTPS profile it may redirect to `https://localhost:7147` — put that URL
in the extension's settings and trust the dev certificate.

## Extension settings

| Setting | Default | Notes |
| --- | --- | --- |
| API base URL | `http://localhost:5195` | Change when the API runs elsewhere. |
| Theme | `dark` | `dark` / `light` / `system`. |
| Download automatically | on | Save the PDF as soon as it is ready. |
| Name files from chat title | on | Auto-name from the conversation title. |
| “Save as PDF” button on share pages | on | Floating button visibility. |
| Notify when a PDF is ready | on | Desktop notification when the tab is hidden. |

The **Options** page (`chrome://extensions → chat2pdf → Options`) covers all of
these, tests the API connection and can grant host access to a custom origin.

---

## Permissions used

- `storage` — settings + local recents.
- `downloads` — saving the generated PDF.
- `notifications` — completion notification.
- `contextMenus` — right-click menu.
- `activeTab` — short-lived access when opened from the current tab.
- Host permissions — `http(s)://localhost:5195/*` (your own API) plus the
  provider share hosts for the on-page button.

## Security notes

- The extension only sends **public share links** to your own backend; private
  conversation URLs (`/c/...`) are not offered for conversion.
- No analytics, no third-party PDF service, no remote code — plain ES modules.
- Share links are handed to `localhost:5195` (or whatever you configure), where
  Chromium extracts and renders them.

## Troubleshooting

- **“Can't reach the API.”** — start the backend; check the URL in Settings; if
  the API runs on HTTPS with a self-signed dev cert, trust it in the browser.
- **503 on `/api/health`** — the API is up but SQL Server is not.
- **Conversion fails / no messages found** — make sure the link is a public
  `/share/` link and Chromium is installed for the backend.
- **Popup too small** — Chrome caps popups at 800×600; the UI scrolls internally.
- **Logs** — `chrome://extensions → chat2pdf → Service worker → Inspect views → Console`.

---

## Development

```bash
node Extension/tools/make-icons.mjs     # regenerate icons (dependency-free PNG encoder)
```

All surfaces share `Extension/lib/*` modules, so UI fixes only land once.
