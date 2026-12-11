<div align="center">

<img src="./src/assets/PROX-logo.png" alt="PROX" width="144">

# PROX

PROX is a Windows desktop app and single-file web dashboard for managing providers, credentials, quotas, and logs on a CLIProxyAPI server.

[![Backend: v8](https://img.shields.io/badge/Backend-v8-5865F2?style=flat-square)](https://github.com/router-for-me/CLIProxyAPI)
[![Single-file build](https://img.shields.io/badge/Build-single_HTML-0F766E?style=flat-square)](#deployment)
[![License: MIT](https://img.shields.io/badge/License-MIT-64748B?style=flat-square)](LICENSE)

[Get started](#quick-start) · [Features](#features) · [Development](#development) · [Releases](https://github.com/Ayush-hui/PROX/releases)

</div>

---

## One place to manage your instance

From everyday configuration to troubleshooting, keep the essentials close at hand.

| Configure | Connect | Observe |
| --- | --- | --- |
| Edit settings visually or in YAML, with a diff before saving. | Manage provider keys, auth files, and OAuth flows. | Check instance status, provider quotas, and request logs. |

> [!IMPORTANT]
> PROX requires **CLIProxyAPI v8 or newer** and connects to an instance you run. It uses the **v8 Management API** (`/v8/management`) and v8 configuration layout, with no v0 fallback. Plugin resources and custom extensions retain their backend-declared paths.

## Quick start

### Windows app

Download `PROX-Setup-vX.Y.Z-x64.exe` or `PROX-Setup-vX.Y.Z-arm64.exe` from [PROX releases](https://github.com/Ayush-hui/PROX/releases). Double-click it and follow the PROX setup wizard. Find PROX in Windows Search, pin it to the taskbar, or choose the desktop shortcut at the end of setup.

The first launch opens the dashboard for setup. PROX downloads the verified, official CLIProxyAPI executable when needed. Choose a management key and use it to sign in. By default, the proxy listens on `127.0.0.1:8317`, with its settings, accounts, and desktop sign-in stored under `%LOCALAPPDATA%\PROX\backend`.

> **After setup, one click on pinned PROX, or one launch from its desktop shortcut, quietly starts the proxy in the background.**
>
> **Click pinned PROX again, launch the desktop shortcut again, or double-click the PROX tray icon by the clock to open the dashboard.** Windows usually uses a double-click to launch desktop shortcuts.

**X** hides the dashboard and keeps the proxy running for your tools. **Quit Proxy** in the dashboard or tray menu stops the server. If the dashboard is open, use **Start Proxy** to bring it back online.

You can also run a newer installer directly. Setup keeps your program folder and shortcuts, settings, connected accounts, and desktop sign-in.

PROX checks for both PROX and CLIProxyAPI releases on startup and every six hours, including while it runs in the tray. If either has an update, the sidebar icon opens **About PROX**. Each version card also has a **Check for updates** button.

Choose **Build** on the PROX card to install the new dashboard, or **Update CLIProxyAPI** on the backend card to update the proxy. The two updates run separately and preserve your settings, OAuth accounts, and desktop sign-in. If a new executable fails its startup checks, PROX restores the version it replaced. Each successful update keeps a single previous executable. **Restore previous build** on the backend card lets you swap back later. Provider availability and the live model list can change with the backend release.

To keep using an existing standalone CLIProxyAPI v8 installation, stop it and select **Use an existing CLIProxyAPI installation** on the **Install location** screen. If Setup finds it, confirm the suggested folder and local HTTP port. You can also browse to the folder containing `config.yaml` and `cli-proxy-api.exe`. PROX uses the same folder and config, and you can sign in with its existing management key. The standalone installation must be writable by your Windows account.

If CLIProxyAPI cannot start after an update, wait for **Stopped** and close the dashboard. Copy `cli-proxy-api.previous.exe` over `cli-proxy-api.exe` in the backend directory, then launch PROX.

### Browser UI

1. Build PROX or download `management.html` from [PROX releases](https://github.com/Ayush-hui/PROX/releases).
2. Put `management.html` in the CLIProxyAPI static directory. Set `management.disable-auto-update-panel: true` to keep the local PROX page.
3. Start your CLIProxyAPI service.
4. Open `http://<host>:<api_port>/management.html`.
5. Enter your **management key** and connect.

The API address is detected from the page URL and can be changed manually.

> [!NOTE]
> The **management key** signs you into this UI. Client keys in `access.api-keys` authorize requests to the proxy itself.

<details>
<summary><strong>Connection settings & remote access</strong></summary>

The UI accepts addresses such as `localhost:8317`, `https://example.com:8317`, or `http://example.com:8317/v8/management`; the management suffix is removed automatically.

Management requests use `Authorization: Bearer <MANAGEMENT_KEY>`. Remote access may require `management.allow-remote: true` on the server. See the [backend documentation](https://github.com/router-for-me/CLIProxyAPI) for authentication rules and server-side limits.

</details>

<details>
<summary><strong>Upgrading from v7</strong></summary>

Upgrade the backend first and back up `config.yaml`. The backend returns the v8 configuration layout on reads; a successful v8 configuration write migrates the stored file. The editor only writes v8 fields:

- `access.api-keys`: client keys for accessing the proxy.
- Top-level `api-keys`: upstream provider groups.

</details>

## Features

| Area | What you can do |
| --- | --- |
| **Dashboard** | See connection status, server version, build date, and model availability at a glance. |
| **Configuration** | Edit common settings and client keys visually, or use the YAML editor with search, highlighting, and a save diff preview. |
| **AI providers** | Configure Gemini, Codex, Claude, Vertex, and OpenAI-compatible providers; manage keys, headers, proxies, and model mappings. |
| **Auth files & OAuth** | Upload, download, and organize credentials; connect supported providers with OAuth or device flows; manage model aliases and exclusions. |
| **Quotas** | Inspect quota and usage information for supported providers, including Claude, Antigravity, Codex, Kimi, and xAI/Grok. |
| **Logs** | Follow logs with auto-refresh, search, hide management traffic, and download request error logs. |
| **Plugins** | Access plugin management when the connected backend advertises support. |
| **System** | Check for updates, inspect available models, and clear local login data. |

Supports **English, Simplified Chinese, Traditional Chinese, Russian, Vietnamese, Korean, and Turkish**, with browser-language detection and a manual language switch. Responsive layouts support desktop, tablet, and mobile use in modern Chrome, Firefox, Safari, and Edge.

## Deployment

To build your own single-file UI, use **Bun 1.4.3**:

```bash
bun install --frozen-lockfile
bun run build
```

The output is **`dist/index.html`**, with JavaScript, CSS, fonts, and logos inlined. The release workflow publishes it as `management.html` and embeds the same build in the Windows app. To build the x64 and ARM64 setup files in `dist`, run the following on Windows with the .NET 10 SDK.

```powershell
./windows/Build-Setup.ps1
```

Use `bun run preview` to serve the build locally.

<details>
<summary><strong>Release details</strong></summary>

- Tags matching `vX.Y.Z` trigger [the release workflow](.github/workflows/release.yml).
- The UI version is injected at build time from `VERSION`, then git tags, then the package version, with `dev` as the final fallback.
- Hash routing and an ES2020 build target keep deployment simple.

</details>

## Development

```bash
bun install --frozen-lockfile
bun run dev
```

Open `http://localhost:5173` and connect to your backend instance.

**Built with** React 19 · TypeScript 6 · Vite 8 · Zustand · Axios · React Router 7 · Motion · CodeMirror 6 · SCSS Modules · i18next.

| Command | Purpose |
| --- | --- |
| `bun run dev` | Start the Vite dev server |
| `bun run build` | TypeScript compilation + production build |
| `bun run preview` | Serve the build locally |
| `bun run test` | Run Bun tests |
| `bun run lint` | Run ESLint; warnings are not treated as failures |
| `bun run type-check` | Run `tsc --noEmit` |
| `bun run verify` | Run tests, lint, and build |
| `bun run format` | Format source files with Prettier |

Issues and PRs are welcome. Include reproduction steps, backend and UI versions, screenshots for UI changes, and verification results. See [AGENTS.md](AGENTS.md) for repository conventions.

## Security

Treat the management key as a secret. When **remember password** is enabled, it is persisted in browser storage using reversible obfuscation — **not encryption**.

Use a trusted device or dedicated browser profile. Enable remote management only after evaluating the exposure of your server.

## Troubleshooting

<details>
<summary><strong>Connection or authentication problems</strong></summary>

- **Cannot connect / 401:** check the API address and management key. Remote connections may require remote management to be enabled.
- **Repeated authentication failures:** the server may temporarily block remote IPs.

</details>

<details>
<summary><strong>Missing pages, unsupported features, or failed tests</strong></summary>

- **Logs page missing:** enable “Logging to file” in Basic Settings.
- **Feature unsupported:** check the backend version and whether the relevant endpoint is enabled. Some capabilities depend on backend support.
- **Model list unavailable:** querying `/v1/models` requires at least one proxy API key.
- **OpenAI provider test fails:** this test runs in the browser and depends on the provider's network reachability and CORS policy. Failure does not necessarily mean the backend cannot reach it.

</details>

---

<div align="center">

Built on [CLIProxyAPI](https://github.com/router-for-me/CLIProxyAPI) and the [upstream management UI](https://github.com/router-for-me/Cli-Proxy-API-Management-Center).

[Report a PROX issue](https://github.com/Ayush-hui/PROX/issues) · [MIT License](LICENSE)

</div>
