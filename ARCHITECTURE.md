# Architecture

## Stack

| Layer | Choice |
|---|---|
| Runtime | .NET 10, TFM `net10.0-windows10.0.17763.0` |
| UI | WPF + WPF-UI 4.3.0 (FluentWindow, NavigationView, Mica) |
| MVVM | CommunityToolkit.Mvvm 8.4.0 — `[ObservableProperty]`, `[RelayCommand]`, `[NotifyPropertyChangedFor]` |
| DI / hosting | Microsoft.Extensions.Hosting (Generic Host); singletons for VMs, `BackgroundService` for hosted work |
| Tray | H.NotifyIcon.Wpf 2.4.1 |
| Persistence | Microsoft.Data.Sqlite.Core + SQLite3MC (encrypted history) + System.Text.Json (settings) |
| Security | DPAPI (`ProtectedData`, `CurrentUser`) for access token + Basic-auth password + history-DB key at rest |
| Messaging | In-process event bus (`Core/Messaging`: `IEvent` + `EventBus`, CommunityToolkit `WeakReferenceMessenger` under the hood). UI subscribers marshal via `ThreadOption.UIThread`. See [Messaging (event bus)](#messaging-event-bus). |

## Layout

Everything lives under `Features/<Name>/`, each folder registering its own services via an `Add<Name>()` DI extension (`*Feature.cs`).  
`Domain/` holds types shared across features.

```
NtfyDesktop/
  App.xaml.cs                   — host build, DataPath, tray wiring
  Core/
    Messaging/                  — in-process event bus
    Localization/               — language catalogue + string tables
  Domain/
    NtfyMessage.cs, Priority.cs — cross-feature types
  Features/
    AppCompositionExtensions.cs — composes all features into DI
    Connections/                — WebSocket subscriptions, connection health
    Notifications/              — pause gate, toast delivery
    Topics/                     — topic configuration (CRUD)
    Settings/                   — app-wide settings (server URL, token, defaults)
    History/                    — SQLite message store
    Feed/                       — in-app message list
    Unread/                     — unread-count tracking + rail badges
    Shell/                      — main window, nav rail, tray icon
```

### Connections

`ConnectionManager` owns one `TopicConnection` (WebSocket) per enabled topic.

- `ApplySettingsAsync` — idempotent; adds/removes sockets to match current settings.
- `RestartAllAsync` — hard teardown + re-apply (used when server URL or token changes).
- `GetConnectionStatus()` → `ConnectionStatus { Connected, Degraded, Disconnected }` — pure socket health, no concept of pause.
- `GetTopicStates()` → `IReadOnlyList<TopicConnectionState>` — per-socket status snapshot.
- Publishes `ConnectionStatusChanged` (aggregate) and `TopicConnectionStatusChanged(id, status, error)` (per topic) on the bus; `GetTopicConnectionStatus(id)` exposes a single topic's status. Mutations are serialised (`SemaphoreSlim` + `ConcurrentDictionary`).
- `TopicConnection` refuses to send the `Authorization` header over `ws://` (cleartext). The header value comes from `ServerConfig.GetAuthorizationHeader()` — `Bearer <token>` or `Basic <base64(user:pass)>` depending on the server's `AuthMethod` — the single source of truth for authenticating any request to a server (subscribe socket + attachment download).
- **Catch-up on missed messages:** every connect attempt resumes with ntfy's `?since=<unix-timestamp>` (`HistoryRepository.GetSinceValue`, re-read per attempt via a `Func<string?>`). The server replays cached messages from that time, then streams live on the same socket — so both an app-restart gap and any mid-session reconnect gap backfill automatically. On subscribe, `ConnectionManager` calls `HistoryRepository.EnsureCursor(topicId, now)` to **prime a baseline** for a topic that has none — its first connect pulls no backlog (never `since=all`, which would dump the whole server cache), but it's no longer cursorless, so every gap *after* that first subscription is caught. (Without this a topic that only ever receives messages while the app is closed would stay cursorless forever and never catch up.) Replayed messages are **tagged `IsBackfill`**: ntfy sends no live/replay delimiter, so `TopicConnection` bounds it by time — a message whose `time` predates the attempt's connect instant (captured per attempt) is backlog. Backfill messages still flow to history/feed/unread; instead of one toast each, `ShowToastNotification` records them with `BackfillSummaryNotifier`, which debounces the burst (ntfy sends no end-of-backlog marker) and fires a single **"N messages while you were away"** summary toast — so a reconnect never re-toasts each already-missed message. Only messages that would have notified live are counted (the same pause/priority/active-hours gate is applied first).
- **`since` is a timestamp, not a message id, on purpose.** `since=<id>` only works while that id is still in the server cache (ntfy default ~12h); once it ages out, ntfy can't locate the id and returns **nothing** — so a topic quiet longer than the cache window would never catch up (even brand-new messages wouldn't replay). `since=<timestamp>` degrades gracefully: a stale value just returns whatever's still cached after it. A timestamp `since` is *inclusive* of its boundary second, so it re-delivers already-stored messages — `HistoryRepository.Insert` therefore returns whether the row was genuinely new (`INSERT OR IGNORE` affected a row), and **both** downstream fan-outs are gated on it: `Insert` publishes `MessageInserted` only when new, and `ConnectionManager` publishes `NtfyMessageReceived` only when new. Otherwise the re-delivered boundary message would duplicate a feed row / unread bump and inflate the catch-up summary (neither the feed nor `UnreadTracker` dedupes on message id).
- **The cursor is stored separately from message history** (`topic_cursor` table: `topic_id`, `message_id`, `time`), advanced forward-only on every `Insert` and seeded once from existing history on table creation. It is deliberately *not* derived from `messages`: retention sweeps and user deletes only touch `messages`, so the cursor can't rewind and make the server replay (resurrect) deleted/pruned messages on reconnect. (`DevRewindCursors`, Debug-only, deliberately rewinds it to re-test catch-up.)

### Notifications

`NotificationGate` (singleton) owns all pause read/write.

- Global pause: `PauseAll()` / `ResumeAll()` / `IsGloballyPaused`.
- Per-topic pause: `PauseTopic(name)` / `ResumeTopic(name)` / `IsTopicPaused(name)`.
- Writes through to `AppSettings.IsPaused` and `TopicSettings.IsPaused`.
- Publishes `NotificationsStatusChanged` (global) and `TopicNotificationsStatusChanged(id, isPaused)` (per topic) on the bus.

`ShowToastNotification` handles `NtfyMessageReceived` and gates delivery through `NotificationGate`. If the gate says suppressed, the message is still written to history — only the toast is dropped.

### Connection ↔ Notification separation

These are intentionally independent axes. Key invariants:

- `ConnectionManager` has no knowledge of pause; it never calls into `NotificationGate`.
- `NotificationGate` has no knowledge of sockets.
- Pause does **not** stop WebSocket connections — sockets stay live, messages keep arriving, only toast delivery is suppressed.
- UI composes both axes: connection pip (green/amber/red) + separate pause badge/button.
- `TopicConnectionState` has no `IsPaused` field. Pause is queried separately via the gate.
- Zero topics → `ConnectionStatus.Disconnected` (not `Degraded`).

### Topics

`TopicManager` coordinates topic lifecycle — `AddOrUpdate`, `Remove(topic, deleteHistory)`, `ToggleEnabled` — persisting to `AppSettings` and publishing `TopicAdded` / `TopicUpdated` / `TopicDeleted` on the event bus (the connection side reacts to those; see [Messaging](#messaging-event-bus)). Topic CRUD is surfaced in the nav rail (not on a dedicated settings page). Removal prompts the user to keep the topic's history (still browsable under "All topics") or delete it, mirroring server removal. `TopicSettings.GroupName` (nullable) assigns a topic to a rail folder, set via an editable combo in the topic editor.

Ordering is manual and lives in `TopicArrangement`: the `AppSettings.Topics` list order is the source of truth for topic order *within a section* (a group, or the ungrouped set), and `AppSettings.GroupOrder` for the folder order. A one-time `Migrate()` seed (gated by `OrderInitialized`) sorts both alphabetically so the first launch matches the old alphabetical rail. `TopicArrangement` exposes `MoveTopicWithinGroup`/`MoveTopicToGroup`/`MoveGroup` (+ `Can…` guards), drag-drop placement (`MoveTopicRelativeTo` / `MoveGroupRelativeTo`), and `SyncGroupOrder` (reconciles `GroupOrder` with groups actually in use). Reorders persist and publish `TopicMoved` / `GroupMoved`; the rail applies them by repositioning the single affected item/folder in place (no full rebuild). Surfaced two ways: right-click menus (topic: Move up/down, Move to group; folder: Move up/down) and in-rail drag-and-drop — each rail item is both a drag source (threshold-gated `DoDragDrop` so clicks still select) and a drop target, with the payload being the topic id (`Guid`) or group name (`string`). Indicators are adorners — an insertion line for reordering, a highlight for "drop into group" / dropping onto "All topics" to ungroup. Folder before/after is decided by `GroupOrder` position, not cursor pixels (an expanded folder's height includes its children).

### Settings

`AppSettings` owns JSON serialisation and DPAPI-wrapped token storage (`GetAccessToken` / `SetAccessToken`). The `SettingsViewModel` uses snapshot-based dirty tracking: a `FormSnapshot` is taken on `Load()`; `IsDirty` is recomputed on every property change by comparing against the snapshot.

The Velopack updater (Features/Updates) follows a user-selectable channel: `AppSettings.UpdateChannel` (empty = follow the channel this build was installed from, derived from the running version's pre-release suffix). `UpdateService` pins `UpdateManager` to it via `ExplicitChannel` + `AllowVersionDowngrade` (a dev→stable switch is a downgrade, applied through the same explicit "Restart & update" path). Switching is surfaced in Settings → Updates on installed builds only.

### History

`HistoryRepository` wraps SQLite. `HistoryRetentionService` (BackgroundService) sweeps old rows hourly. The database is **encrypted at rest** via SQLite3 Multiple Ciphers (default ChaCha20-Poly1305): the `Microsoft.Data.Sqlite.Core` + `SQLite3MC.PCLRaw.bundle` packages replace the bundled plaintext SQLite, and every connection is unlocked with `PRAGMA key` (not the `Password` connection-string keyword — that doesn't round-trip with SQLite3MC's default cipher; `PRAGMA key` must be the first statement on each connection). The key is a per-install random passphrase wrapped with DPAPI (`CurrentUser`) in `settings.json` (`AppSettings.GetOrCreateHistoryKey`, via the same `TokenProtector` as the access token). A pre-encryption (plaintext) database is migrated in place on first launch via `PRAGMA rekey` (`HistoryRepository.MigrateToEncryptedIfNeeded`, run in the constructor before any keyed connection): it probes the file with no key, and rekeys it if the read succeeds (an already-encrypted file throws and is left alone). A second table, `topic_cursor`, holds the per-topic ntfy `since=` catch-up cursor (a Unix timestamp) — separate from `messages` precisely so retention/deletes don't rewind it (see Connections → Catch-up). The `messages.read` column (0/1) backs unread tracking; on first add it marks all existing rows read so upgraders don't see a badge flood. The `messages.attachment` column stores the raw ntfy `attachment` JSON object (`{ name, type, size, expires, url }`) as a single forward-compatible blob, added via the `EnsureColumn` migration helper (see Feed → Attachments). The repository publishes `MessageInserted` (always) and `MessagesDeleted(topicId, source, attachmentUrls)` (after any delete — `source` ∈ {Feed, Removal, Retention} lets a consumer ignore deletes it originated; `attachmentUrls`, gathered just before the rows go, lets the attachment cache drop their files) on the bus, so consumers stay in sync without coupling to each caller.

### Feed

`FeedViewModel` backs both the per-topic and combined **All topics** message lists; `FeedPage` renders them in a virtualizing (recycling) `ListBox`.

- **Attachments.** A message's image attachment is rendered inline; a non-image attachment shows a compact link chip. Image-ness is by MIME `type`, falling back to the file extension of the name/URL when ntfy omits `type` (it does for an external `Attach:` URL). Images are fetched by `AttachmentImageService` (singleton), triggered from `FeedViewModel.EnsureAttachmentLoaded` as messages enter the feed (initial load + live insert) rather than from a XAML event — the virtualizing `ListBox` recycles containers without re-raising `Loaded`, which made an element-level trigger unreliable. `EnsureAttachmentLoaded` is idempotent (per-message guard) and the service caps concurrent downloads (`SemaphoreSlim`) so a feed full of images doesn't stampede the server. The service caches twice — decoded, downscaled (`DecodePixelWidth`), frozen `BitmapImage`s in memory, and the raw bytes on disk under `App.DataPath\attachments\` keyed by a SHA-256 of the URL — so images survive scrolling, restart, and the ntfy server's short attachment retention. `AttachmentCacheSweepService` (BackgroundService, in the Feed feature so History needn't depend on Feed) ages out stale cache files hourly using the same retention window as message history. Downloads attach the server's bearer token **only** for an attachment URL that is same-origin (scheme+host+port) with the topic's configured server and is https — a publisher can't point `attachment.url` at their own host to harvest the token, and it's never sent over cleartext. Clicking any attachment (inline image or file chip) downloads it via `EnsureFileAsync` to the cache *with its real extension* (derived from filename → URL path → MIME type) and opens the local file with the OS default app — so server-hosted files authenticate (a browser couldn't) and Windows picks the right handler instead of prompting. Executable/script extensions are never shell-opened (they'd run); those, and any download failure, fall back to opening the URL through `SafeUrl`.

- **Action buttons.** A message's ntfy `actions` (up to three) render as a button row, parsed and persisted exactly like attachments — a single forward-compatible `actions` JSON column on `messages` (via `EnsureColumn`), carried on `NtfyMessage.Actions` / `HistoryMessage.Actions`. All execution funnels through `MessageActionInvoker` (singleton) so the safety rules live in one place: `view` opens the URL through `SafeUrl` (scheme allow-list), `copy` writes the value to the clipboard, and `http` — a publisher-controlled request — shows a confirmation dialog with the method + URL and only fires on approval, **never attaching the server bearer token** (the URL is arbitrary; injecting the token would leak it). `broadcast` is Android-only and anything unsupported renders as a disabled button with an explanatory tooltip. The same actions also appear on the **Windows toast** (`ToastNotifier` emits an `<actions>` block, schema order visual → actions → audio). Every button activates through our own `ntfy-desktop://` scheme rather than launching a URL directly — a toast-activated app receives the foreground grant, so when *it* opens the browser the page comes to the foreground, whereas a raw URL handed to the shell only flashes in the taskbar. A `view` button carries its URL (`ntfy-desktop://view?url=<url>`, self-contained, no history needed): the freshly-launched second instance opens it and exits (it holds the foreground grant), and on cold start the first instance opens it from `DispatchActivation`. `http`/`copy` buttons carry `ntfy-desktop://action?msg=<id>&i=<index>` and need the running instance: `App.DispatchActivation` resolves the message via `HistoryRepository.GetByMessageId`, takes `Actions[index]`, and runs it through the same `MessageActionInvoker` (so `http` is still confirmed — the app is brought forward for that dialog — while `copy` stays silent). All toast `arguments` go through `SafeUrl`/scheme validation; `broadcast`/unsupported actions are omitted from the toast.

- **Auto-download (opt-in).** ntfy servers keep attachments only briefly, so on-demand fetching can miss the window. When `AppSettings.AutoDownloadAttachments` is on, `AttachmentPrefetchHandler` (`IEventHandler<MessageInserted>`, auto-registered, fires for every new stored message regardless of the open feed) prefetches each attachment to the cache on arrival, skipping ones whose server-reported size exceeds `AutoDownloadMaxFileMb` (unknown sizes are bounded by the same cap during download). Off by default. Both prefetched and on-demand files share one disk cache governed by a single budget: `EnforceQuota` keeps the cache dir under `AttachmentCacheMaxMb` by evicting least-recently-used files (oldest modified time; cache hits `Touch` the file so in-use files stay fresh), exempting the just-written file so opening a large attachment can't delete it before the OS reads it. The service's hard `MaxBytes` (25 MB) caps any single download; larger files fall back to the browser. When messages are deleted, `AttachmentCacheCleanupHandler` (`IEventHandler<MessagesDeleted>`) drops the removed rows' cached files via `RemoveFromCache` (matched by URL hash) so a deleted message doesn't leave attachments behind.

- **Markdown bodies (subset).** When ntfy flags a message `text/markdown` (the `content_type` field, set by the `Markdown:` publish header), the feed renders a deliberately small subset — **bold, italic, inline code, fenced code blocks, links, and line breaks** — via a hand-written renderer (`Features/Feed/Markdown/MarkdownRenderer.cs`); no CommonMark library, so the dependency footprint stays nil. Headings, lists, tables and blockquotes are out of scope and pass through as plain text. The renderer is a recursive-descent inline parser (anything that isn't a *valid* span is emitted as literal text, so a stray `*` or unmatched `[` never eats content) that produces WPF block elements; `_` emphasis honours the CommonMark intraword rule so `snake_case`/`_filename_` tokens inside a markdown body aren't italicised, and a link only becomes a clickable `Hyperlink` when its URL passes `SafeUrl` (others render as inert label text). The row body is a `StackPanel` filled by the `MarkdownBody` attached properties (`Text` + `IsMarkdown`), re-rendering when a virtualized row recycles onto a new message; **rendering is gated on the `content_type` flag and never auto-detected** in a plain body (auto-detecting would mangle plain text like `_underscored_filenames_`). `content_type` rides through the pipeline like the other message fields (`NtfyMessage` → a `content_type` column on `messages` via `EnsureColumn` → `HistoryMessage.IsMarkdown`). Toasts still show the raw text — the Windows toast template can't render markdown — so this is a feed-only enrichment.

### Unread

`UnreadTracker` (singleton) owns unread counts surfaced as rail badges. It caches per-topic counts in memory, updating incrementally on the bus `MessageInserted` event and re-seeding (`GetUnreadCounts`) on `MessagesDeleted`; it publishes `UnreadCountChanged` for the rail badges and tray. (It no longer depends on `ConnectionManager` — topic-set changes that affect counts always go through a delete.) A topic is marked read only in the context of **its own** feed — navigating to that topic's feed, a message arriving for it while that feed is active and focused, or the window regaining focus while that feed is active (`SetActiveView` / `SetWindowActive` / `MarksRead`, all keyed on a concrete `TopicId`). The combined **All topics** feed is a passive overview and marks nothing read: otherwise opening the app — which lands on All topics — would wipe every unread badge and hide which messages were missed during catch-up. Bulk clearing is therefore explicit: a per-topic **Mark as read** (rail context menu) and **Mark all read** (the All-topics item's context menu), calling `MarkTopicRead` / `MarkAllRead`. The badge itself is a `BadgeAdorner` overlaid on each `NavigationViewItem`'s icon — the Icon slot only accepts an `IconElement`, so an adorner is the only way to sit a count bubble on top of the glyph. `MainWindow.xaml` wraps its content in an `AdornerDecorator` to guarantee an adorner layer.

### Rules

The notification rule engine (`Features/Rules/`) suppresses noise, folds paired problem/resolved events, and raises heartbeat/absence alerts. Rules live as **declarative JSON packs** under `App.DataPath\rules\*.json` — the format is the API shared by the AI draft dialog, the manager UI, and a future community library. `PackParser` reads packs (tolerating unknown fields — fail open); `RuleEngine.Evaluate` returns a `RuleVerdict` (toast-suppression and feed-hiding are separate axes), with the only persisted axis being the `messages.suppressed` flag. See the design specs for the engine internals.

**Phase 2 — the in-app pack manager** (`Features/Rules/Editor/`) lets users browse/create/edit/enable-disable/delete packs and rules without touching JSON, launched from Settings → Rules ("Manage rule packs…").

- **`enabled` + stable `id` on the pack JSON.** Each pack and rule carries an `enabled` flag (absent ⇒ `true`, so Phase-1 packs are unchanged) and each rule a stable `id` (absent ⇒ the legacy `pack#index`, synthesised on load; a real id is minted when the manager first saves the rule). The id keys `IncidentStore`/`ExpectationStore` state, so editing/reordering no longer orphans it.
- **`PackStore` has two views.** `Packs` (engine-facing) is filtered to *enabled packs, enabled rules only*, so `RuleEngine`/`ExpectationMonitor` stay oblivious to disable state; `GetEditablePacks()` returns everything with file paths for the editor. `Overwrite`/`Delete` mutate a specific file and reload.
- **`PackWriter`** is the inverse of `PackParser` — canonical serialisation (behaviourally-inert fields and comments are not preserved). Editor view-models (`PackViewModel`/`RuleViewModel` subtypes/`MatcherViewModel`) validate before save.
- **Guided authoring (editor VMs).** The forms don't make users write regex. A shared `MatcherViewModel` exposes each title/body field as text + a `MatchMode` (**Contains** / **Equals** / **Regex**); Contains/Equals are `Regex.Escape`-d into the stored pattern, Regex is raw (and how a loaded pack is shown, since an escape can't be reversed). Topic is a dropdown of subscribed topics labelled `Group / DisplayName` but storing the raw ntfy name. `ExpectRuleViewModel` durations are a number + unit (`DurationUnit`) so they're valid by construction. `CorrelateRuleViewModel` keys have a `KeyMode`: **Simple** builds `label\s*(?<key>id)` from a "text before the id" field + an id-shape (`Number`/`Word`/`Anything`), **Regex** is raw. A **"Pick…"** button (`SampleMessagePickerWindow`) fills a field from a recent stored message, and `RuleTemplates` seeds pre-filled starter rules. All VMs `TryValidate` before save (regex compiles, required fields), and `PackViewModel.ToJson` goes through `PackWriter`.
- **Preview & apply against history.** `PackHistorySimulator` runs one pack over an ordered history slice (reusing the engine's static `RuleEngine.EvaluateAgainst` + an `InMemoryIncidentStore`) to show what it *would* do, including detected `expect` absence windows; results surface in a dedicated `RulePreviewWindow` (effect-badged rows + a gaps section). `RulePackHistoryService.Apply` is an **additive backfill**: it re-runs the selected pack and OR-s its hide/fold into the stored `suppressed` flag (via `SuppressMessage`), never clearing it, never touching toasts, skipping `expect`. There is deliberately no auto-undo (a full recompute/reset is deferred). Preview and apply share one **scope** (topic + row-limit, default **All**) so the previewed count is exactly what apply commits. The manager footer separates **Apply** (save, keep editing) from **Save** (save and close).

### Shell

`MainWindow` is a three-row grid: TitleBar · caution strip (visible only when paused) · NavigationView. The nav rail has:

- "All topics" → FeedPage
- "Add topic" action item (opens `TopicEditorDialog`; does not navigate)
- Dynamic per-topic items: connection pip · label · pause glyph · three-dot menu
- Footer: Connections, Settings

`RebuildTopicItems` lays out the dynamic topic items by `TopicSettings.GroupName`: ungrouped topics first at the top level, then one collapsible folder per group (a non-navigating `NavigationViewItem` with the group's topics as child `MenuItems`). Folders carry an aggregate unread badge and persist their expand/collapse state in `AppSettings.CollapsedGroups` (watched via a `DependencyPropertyDescriptor` on `IsExpanded`, detached on `Unloaded`). With zero groups this is just a flat alphabetical list. Which server a topic is on is shown only as a subtitle, gated by `AppSettings.ShowServerLabel` (the old by-server *grouping* was replaced by user groups; the legacy `RailServerDisplay` enum survives only to migrate into `ShowServerLabel`).

`TrayIconHost` drives the tray icon colour from `ConnectionStatus` only. The tooltip composes all three axes ("connected, notifications paused, N unread") — the unread total comes from `UnreadTracker.Total`. (An on-icon count badge was tried but dropped: illegible at the tray's effective 16px size.)

## Localisation

`Core/Localization` holds one flat JSON file per language (`Strings/<code>.json`), embedded as a
resource. `LocalizationManager` is a singleton because XAML has to reach it without a
DataContext.

- **Keys** are dotted PascalCase (`Settings.Language.Title`) and are never written as string
  literals in C#. A source generator turns `en.json` into `LocKeys`, so a call site says
  `LocKeys.Settings.Language.Title` and a rename that misses a spot fails the build instead of
  showing a raw key in the window. The generator also fails the build when a translation's key
  set has drifted from `en.json` — that check is here rather than in a test because a missing key
  quietly falls back to English at runtime, and nobody would notice for months.
- **`en.json` is the only file with `context`**, one note per key: where the string appears and
  what it is. Translations stay bare strings. It exists because the translator is reading the
  file, not the window: "Open" is a verb on one button and an adjective on another, and a message
  with arguments can't be translated at all without knowing what they are. The generator copies
  each note onto its constant as an XML doc, so the note shows up in IntelliSense too.
- **Messages** are [ICU MessageFormat](https://unicode-org.github.io/icu/userguide/format_parse/messages/),
  parsed by `MessageFormat` — the subset the app actually uses: positional arguments, `plural`,
  `selectordinal`, `select`, nesting, `#`, and apostrophe quoting. A malformed pattern returns
  itself rather than throwing. Note that ICU has no equivalent of `string.Format`'s `{0:g}`: the
  call site formats dates and numbers before handing them over.
- **XAML** uses `{loc:Tr Some.Key}` for a fixed key, `{loc:TrBind SomeProperty}` for one that
  comes from a view model. Both expand to a *binding* that includes
  `LocalizationManager.Revision`, not to a plain string — that's what makes a language change
  apply in place instead of on restart.
- **View models** hold a `LocalizedText` (a key plus its arguments), never a finished string.
  A property that stored `"Connected"` would be holding text in whatever language was current
  when it ran, and a language switch would leave it stale until something happened to recompute
  it — invisible in review, and visible to the user as a half-translated window. Text that isn't
  translatable at all (a topic name, a file name) goes in as `LocalizedText.Literal`.
- **Code** that needs a finished string right now — a message box, a toast, a native menu —
  uses `Loc.T(key)` / `Loc.T(key, args)`.
- **The tray menu** is the one thing that subscribes to `LocalizationManager.LanguageChanged`,
  because it's a native menu with no bindings to re-evaluate. **A handler that throws stops the
  ones registered after it**, and WPF swallows exceptions thrown from a binding setter, so the
  symptom is a half-translated window with no error — keep handlers trivial.
- **Enums** bound straight into combo boxes render through implicit `DataTemplate`s in `App.xaml`
  keyed `Enum.<Type>.<Value>`, so no call site changes.
- **Plural categories** come from `PluralRules` (CLDR `zero`/`one`/`two`/`few`/`many`/`other`);
  an absent one falls back to `other`, and an exact `=0` branch beats the category. This is why
  counts don't use `StringFormat`.
- **Resolution**: `AppSettings.Language` empty means "follow Windows" —
  `AppLanguages.Detect` walks the culture's tag → parent → any shipped variant of the same
  language, so `pt-PT` lands on `pt-BR` rather than English. Chinese is chosen by script, not
  region. Applied in `App.OnStartup` after the host is built but before anything is resolved
  from it, since view models and the tray read their text at construction time. Only
  `CurrentUICulture` moves: dates and numbers keep following the user's regional settings.
- A file in `<data folder>\lang\<code>.json` is layered over the embedded one (same idea as
  `providers.json`), so a user can fix a string — or add a language — without a rebuild.

Only `en`, `ru` and `uk` are marked `Reviewed` in `AppLanguages.All`; the rest were produced with
machine help and say "(unreviewed)" in the picker until a speaker has read one through.

`TranslationFileTests` covers what the generator can't see at build time: malformed patterns,
plural forms a language can't produce, `{0:g}`-style specifiers ICU would silently drop, and the
handful of keys that are built from a value at runtime instead of a `LocKeys` constant.

## Messaging (event bus)

Cross-component communication goes through an in-process bus in `Core/Messaging`
(`EventBus`, backed by CommunityToolkit `WeakReferenceMessenger`). It replaced
FastEndpoints and the older per-class CLR events.

- **Events** implement `IEvent` (one per file under each feature's `Events/`
  folder). Publish with the extension: `new SomeEvent(...).PublishAsync()`.
- **UI consumers** (rail/`MainWindow`, `FeedViewModel`, `ConnectionsViewModel`,
  `MainWindowViewModel`, tray) subscribe via
  `EventBus.Subscribe<TEvent>(recipient, handler, ThreadOption.UIThread)` — the
  bus marshals to the UI thread, so handlers mutate bound state directly (no
  `Dispatcher.Invoke`). Recipients are weakly referenced.
- **Service consumers** (e.g. `ConnectionManager` reacting to topic lifecycle)
  are DI-resolved `IEventHandler<TEvent>` classes on the publisher thread.
- Three tiers, each with its own update strategy:
  - **Structural / display** (low-frequency, user-initiated) → targeted
    single-item UI mutations, **never a full rebuild** (a rebuild discards rail
    selection, folder expansion, scroll, and re-creates badge adorners). A rail
    rebuild is reserved for the rare cross-container case (`ServerDisplayChanged`,
    `ServerDeleted`) and first-load init.
  - **Status / count** (high-frequency, socket-driven) → O(1) targeted updates,
    never a rebuild, never a full `GetTopicStates()`.
  - **Aggregate** (app-wide: `ConnectionStatusChanged`,
    `NotificationsStatusChanged`) → coarse parameterless signal + a cheap re-read.

### Event index

Publisher → event. Consumer reactions follow the tier rules above; the handlers
themselves are the source of truth (rail/`MainWindow`, `FeedViewModel`,
`ConnectionsViewModel`, `MainWindowViewModel`, `TrayIconHost`, and the
DI-resolved `ConnectionManager`).

| Publisher | Events |
|---|---|
| `TopicManager` | `TopicAdded(TopicSettings)`, `TopicUpdated(TopicSettings)`, `TopicDeleted(Guid)` |
| `TopicArrangement` | `TopicMoved(Guid)`, `GroupMoved(string)` |
| `ConnectionManager` | `ConnectionStatusChanged()` (aggregate), `TopicConnectionStatusChanged(Guid, TopicConnectionStatus, string?)` |
| `NotificationGate` | `NotificationsStatusChanged()` (global), `TopicNotificationsStatusChanged(Guid, bool)` |
| `HistoryRepository` | `MessageInserted(HistoryMessage)`, `MessagesDeleted(Guid?, MessageDeletionSource)` — `Source ∈ {Feed, Removal, Retention}` lets a consumer ignore deletes it originated |
| `AppSettings` / server logic | `ServerDisplayChanged()` (rename / `ShowServerLabel` toggle), `ServerDeleted(Guid, IReadOnlyList<Guid>)` (carries cascade-removed topic ids; no per-topic `TopicDeleted`) |
| `UnreadTracker` | `UnreadCountChanged(Guid?)` |

> **Gotcha:** `PublishAsync` infers the bus envelope from the **static** type, so
> publishing through a base-typed `IEvent` variable yields `EventEnvelope<IEvent>`
> and matches no `Subscribe<Concrete>` recipient (a silent no-op). Always publish
> the concrete type.

## Event flow

The message pipeline specifically:

```
TopicConnection (WebSocket, resumed with ?since=<cursor timestamp>)
  └─ ConnectionManager.OnMessageReceived
       ├─ HistoryRepository.Insert — INSERT-OR-IGNORE; advances cursor; returns isNew
       │     └─ (if new) MessageInserted — Feed appends row; UnreadTracker bumps the badge
       └─ if isNew → NtfyMessageReceived (IsBackfill = replayed catch-up)
            └─ ShowToastNotification — gate (pause/priority/hours); live→toast,
                                       backfill→BackfillSummaryNotifier (debounced summary)
```

Both fan-outs fire **only for genuinely-new rows**. An inclusive `since=<timestamp>`
re-delivers each topic's boundary message on every reconnect; gating on `Insert`'s novelty
result is what stops that from showing a phantom "while you were away" summary or a duplicate
feed row.

## Security posture

| Concern | Current state |
|---|---|
| Credentials at rest | Access token and Basic-auth password DPAPI-encrypted (`CurrentUser` scope) in `settings.json` (username stored plaintext) |
| Credentials over cleartext | `TopicConnection` refuses the `Authorization` header (Bearer or Basic) over `ws://` / `http://` |
| Attachment downloads | `Authorization` header (Bearer or Basic) sent only to a same-origin (scheme+host+port) **https** attachment URL on the topic's server — never to a publisher-supplied external host, never over cleartext (`AttachmentImageService.ResolveAuthHeader`) |
| History database | Encrypted at rest (SQLite3MC, ChaCha20-Poly1305); per-install key is DPAPI-wrapped (`CurrentUser`) in `settings.json`. Plaintext DBs migrate in place via `PRAGMA rekey` on first launch |
| Exception output | `ex.ToString()` may include local paths — decision deferred |
