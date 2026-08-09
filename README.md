<p align="center">
  <img src="assets/icon-256.png" width="128" alt="ntfy Desktop" />
</p>

<h1 align="center">ntfy Desktop</h1>

<p align="center">
  <a href="https://github.com/simoneferrari/ntfy-desktop/actions/workflows/build.yml">
    <img src="https://github.com/simoneferrari/ntfy-desktop/actions/workflows/build.yml/badge.svg" alt="Build" />
  </a>
</p>

A Windows desktop client for [ntfy](https://ntfy.sh) — subscribe to topics across one or more servers, receive Windows toast notifications, and browse your message history from the system tray.

> **Status:** early pre-release (v0.x). Functional and in daily use, but the API surface and data formats may still change.

## Screenshots

<p align="center">
  <img src="screenshots/all-topics-feed.png" width="760" alt="All-topics feed with unread badges and per-message server labels" />
</p>

| | |
|---|---|
| ![Multiple servers and sidebar](screenshots/settings-and-sidebar-with-multiple-servers.png) | ![Single-topic feed](screenshots/topic-feed.png) |
| *Settings, multiple servers, and the sidebar* | *Single-topic feed* |
| ![Unread badges in the rail](screenshots/unread-badges.png) | ![Live connection status](screenshots/connections.png) |
| *Unread badges in the rail* | *Live connection status per topic* |
| ![Global notification pause](screenshots/paused-notifications-banner.png) | ![Add or edit a topic](screenshots/topic-editor.png) |
| *Global notification pause* | *Add or edit a topic* |

## Features

**Servers and topics**
- Subscribe to topics across multiple ntfy servers
- Per-topic server selection
- Topic management from the navigation rail
- Collapsible topic groups and group/topic drag-and-drop ordering
- Optional per-topic display names and server labels

**Notifications**
- Windows toast notifications with priority-based sound and urgency
- Click a toast to open its link, or jump to the topic in-app
- ntfy tags rendered as emoji
- Global and per-topic notification pause (connections stay live)
- Active hours — suppress toasts outside a set time window (global / per-topic override)

**Feed and history**
- In-app feed with per-topic filtering, search, and priority threshold
- Markdown subset rendering in message bodies
- Attachments and inline images
- Message action buttons (`view` / `copy` / `http`), in the feed and on toasts
- Catch-up notification for missed messages after downtime
- Unread badges on the rail, per topic and across all
- Message history with configurable retention

**Security**
- Per-server auth (access token or username/password), encrypted at rest with Windows DPAPI
- Message history database encrypted at rest (SQLite3 Multiple Ciphers)
- Credentials never sent over plain `ws://` / `http://`

**Updates**
- Automatic updates
- Stable and dev channels, switchable in-app

**Application**
- System tray with colour-coded connection status and unread count
- Fluent UI (WPF-UI) that follows the system light/dark theme
- Available in 16 languages, picked automatically from your Windows display language
- Single-instance; runs in the background when closed
- Custom data directory via `--data-path`

## Requirements

| | |
|---|---|
| **OS** | Windows 10 1809 (build 17763) or later |
| **Runtime** | .NET 10 desktop runtime (bundled in published builds) |
| **Build** | .NET 10 SDK |

## Installation

Two options on the [latest release](../../releases/latest) page, both of which keep themselves up to date automatically:

- **Installer (recommended)** — download **`NtfyDesktop-stable-Setup.exe`** and run it. It installs for the current user (no administrator rights required) under `%LocalAppData%\NtfyDesktop`, launches the app, and adds a Start-menu shortcut.
- **Portable (no install)** — download **`NtfyDesktop-stable-Portable.zip`**, extract it anywhere, and run `NtfyDesktop.exe`.

**Updates are automatic.** The app checks GitHub Releases on startup and once a day; when a newer version is available it shows a banner with a **Restart & update** button that downloads the update and relaunches. You never need to re-download. (You can turn the automatic check off, or check manually, in **Settings → Updates**.)

> **Want the latest features early?** Pre-release **dev** builds (`NtfyDesktop-dev-Setup.exe`) are published to the [releases](../../releases) page as features land. They're rougher and may be buggy, but they self-update through every dev build just like the stable channel. Switch between the stable and dev channels in **Settings → Updates** (the app then moves you to the other channel on its next update) — or install the matching Setup directly.

### First run: Windows SmartScreen

The app is not yet code-signed, so the first time you run it Windows SmartScreen may show a *"Windows protected your PC"* dialog. This is expected for unsigned software that has not yet built up a download reputation — it does not indicate a problem with the application. To continue, click **More info**, then **Run anyway**.

If you prefer to verify the download first, every release's notes include a [VirusTotal](https://www.virustotal.com/) scan link for that build; you can also upload the downloaded file to VirusTotal yourself. Code signing is on the roadmap, which will remove this prompt.

## Usage

1. Launch the app — it appears in the system tray.
2. Double-click the tray icon (or click **Show**) to open the window.
3. Open **Settings → Servers**. A default `https://ntfy.sh` server is preconfigured; add or edit servers, authenticating with an access token or username/password as needed.
4. Click **Add topic** in the navigation rail, choose its server, and optionally give it a display name.
5. Messages arrive as Windows toasts and accumulate in the in-app feed.

Settings, history, and the encrypted access tokens are stored under `%AppData%\NtfyDesktop\` by default. Pass `--data-path <dir>` at launch to use a different location.

## Roadmap

Planned, in rough order. Open an issue if you'd like to discuss priorities or propose alternatives.

**Code signing** sits outside the milestone order: we're applying to the free [SignPath Foundation](https://signpath.org/) open-source programme so the installer and updates are signed, removing the Windows SmartScreen prompt on first run (see [First run: Windows SmartScreen](#first-run-windows-smartscreen)). It ships whenever approval lands, independent of the milestones below.

**0.2 — Quick wins** (shipped in v0.2)
- [x] Click-through on toasts (open the message's `click` URL)
- [x] Open the app feed when a toast is clicked
- [x] Render ntfy tags as emoji

**0.3 — Multiple servers** (shipped in v0.3)
- [x] Subscribe to topics across more than one ntfy server (e.g. self-hosted + `ntfy.sh`)
- [x] Per-topic server selection
- [x] Server management UI
- [x] Per-topic display names (friendly labels)

**0.4 — Topic groups & tray unread count**
- [x] Topic groups/folders (collapsible groups in the nav rail, with manual ordering and drag-and-drop)
- [x] Unread count in the tray tooltip (unread total on the tray icon)

**0.5 — Catch up on missed messages** (shipped in v0.5)
- [x] Fetch messages that arrived while the app was closed or offline (ntfy `since=`), backfilling history and the feed on every (re)connect so nothing is missed across restarts — matching the ntfy web client
- [x] Summarise the catch-up in a single "N messages while you were away" notification instead of replaying a toast per missed message

**0.6 — Richer messages**
- [x] Action buttons (`view` / `http` / `copy`) in the feed and on toast notifications, with confirmation before firing an `http` request
- [x] Image attachments inline in the feed

**0.7 — Polish**
- [x] Username/password authentication (in addition to access tokens)
- [x] Markdown subset rendering in message bodies (bold, italic, links, code)
- [x] Automatic updates — Velopack-based self-updating installer and portable build, fed by GitHub Releases, with an in-app banner/notification, a manual check, `stable` / `dev` channels, and in-app channel switching *(shipped early, v0.6.4–0.6.5)*
- [x] Update download progress — a progress bar in the update banner while an update downloads, so large updates don't look stalled
- [x] Encrypt `history.db` at rest

**0.75 — Notification rule engine**
- [x] Phase 1 — the deterministic engine: declarative JSON rule packs that suppress routine noise, correlate paired events (e.g. Zabbix PROBLEM/RESOLVED — both notify, then the closed incident folds out of the feed), and raise heartbeat/absence alerts when expected recurring messages stop arriving; plus AI-assisted authoring (draft a pack from sample messages via a bring-your-own OpenAI-compatible endpoint, with provider presets and a live model list)
- [x] Phase 2 — in-app rule-pack management UI: browse, create, edit, enable/disable, and delete rules and packs without hand-editing JSON, plus preview a pack against your message history and apply it retroactively

**0.8 — Sending, reliability & notification control**
- [ ] Publish messages — a compose window to send a notification to a topic (title, body, priority, tags, `click` URL, action buttons), making the app a full two-way ntfy client rather than receive-only
- [ ] Multiplex topics per server onto a single WebSocket (like the official web client; fewer sockets, avoids per-visitor connection/subscription limits)
- [ ] Per-topic notification sound and icon — choose from a built-in library of sounds and icons, or supply your own file, so a topic can be identified by ear (and at a glance)
- [ ] Timed snooze/mute — silence a topic (or everything) for 1h / 8h / until tomorrow, auto-expiring rather than a manual toggle

**0.9 — Quality-of-life & polish**
- [ ] Mark all as read — clear unread state in bulk, per topic and across all topics
- [x] Selectable message text in the feed (select and copy a message body)
- [ ] Settings import/export
- [ ] Update-experience polish — a manual "check for updates" in the main-window title bar, immediate feedback when checking from the tray, a more frequent background check, and a refined download-progress design
- [x] Unread/read state with per-topic and All-topics badges in the rail *(shipped early)*

**0.10 — Niche & nice-to-haves**
- [ ] Windows Focus Assist integration
- [ ] `ntfy://` URL scheme handler
- [x] Localisation — 16 languages, auto-detected from the Windows display language *(shipped early)*

## Languages

The interface ships in Czech, Dutch, English, French, German, Italian, Japanese, Korean, Polish,
Portuguese (Brazil), Russian, Simplified Chinese, Spanish, Traditional Chinese, Turkish and
Ukrainian. On first run it picks the closest match to your Windows display language — you only
need **Settings → Appearance → Language** if you want something else. Changing it applies
immediately, no restart.

English, Russian and Ukrainian have been read through by someone who speaks them. The others were
produced with machine help and are marked **(unreviewed)** in the picker until someone has. If one
of them is your language, corrections are very welcome — the file is plain JSON, and every string
in the English one carries a note saying where it appears and what it is.

To correct a translation or add a language of your own, drop a JSON file into the `lang` folder
of the data directory (`%AppData%\NtfyDesktop\lang\`, or `<your --data-path>\lang\`):

- Name it after the language tag, e.g. `de.json` or `pt-PT.json`.
- Copy [`Core/Localization/Strings/en.json`](Core/Localization/Strings/en.json) as the starting
  point; any key you leave out falls back to English, so a partial file is fine.
- A file for a language that isn't shipped appears in the picker under the name you give it in
  `_meta.nativeName`.

Restart the app to pick up a new file. Translations contributed back as a PR go in
`Core/Localization/Strings/` — the test suite checks every file against `en.json`.

## Building from source

```bash
git clone https://github.com/simoneferrari/ntfy-desktop.git
cd ntfy-desktop
dotnet build NtfyDesktop.csproj
```

Or open `NtfyDesktop.csproj` directly in Visual Studio 2022 / JetBrains Rider.

To publish a self-contained single-file executable:

```bash
dotnet publish NtfyDesktop.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish/
```

## Architecture

See [ARCHITECTURE.md](ARCHITECTURE.md) for a detailed description of the feature structure, key design decisions, and the connection/notification separation model.

## Contributing

Issues and pull requests are welcome. Please open an issue first for anything beyond a small bug fix.

## License

[MIT](LICENSE)
