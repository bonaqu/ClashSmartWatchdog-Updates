## 14.9.65 (2026-12-15) — Проверки маршрута, история и сохранность правок

- Защита тестового маршрута и проверка закрепления. Управление очередью, проверка кандидатов и объяснение охвата.
- События замеров с привязкой к группе и сохранением старых снимков. Общая выборка для синхронных рядов и независимый подсчёт средних.
- Раздельные черновики параметров, проверка импорта и конфликтов при откате правил.
- Обновлены соединения, диагностика, DNS, журнал, трей, помощь и проверка выпусков. Подробности в [заметках выпуска](RELEASE_NOTES.md).

## 14.9.64 (2026-12-15) — Managed speed checks with bounded Windows curl recovery

- Prefer .NET for built-in probes. Send the actual Watchdog product and version with Accept */* and identity encoding. Start with the last successful server or Hetzner DE and FI. Paired diagnostics linked the stall to a missing HTTP User-Agent on Hetzner DE. The user's diagnostic tested a curl product string. Acceptance of the Watchdog identifier on any particular network remains to be confirmed.
- Resolve system curl only after a failed managed pass. Share the existing time and payload limits, including partial reads. Limit curl to three sequential downloads including refinement. The first compatibility check may start one extra process. Preserve isolated probe selection, recheck before handoff and after success, and keep transport-specific statistics. Custom URLs remain managed only.
- Wake the engine on a manual request and when the sample finishes. Show the transport in the speed tooltip. Preserve the active eight-second cap, ping, route, DNS, scoring rules and fixed window size.

## 14.9.63 (2026-12-15) — Use verified working Windows curl speed transport

- The deep user diagnostic observed a complete 1 MiB Hetzner DE range via Windows curl HTTP (0.366 s) on the same sampled node as a .NET timeout before headers (8.013 s). Cloudflare/OVH TLS failures also reproduced in independent clients. The exact low-level difference is not established.
- Use only the system Windows curl >= 8.4 for built-in endpoints when available. Start with the demonstrated Hetzner HTTP paths, then alternate SOCKS5h and original HTTPS endpoints, sequentially within the same existing deadline. Preserve custom URLs and legacy .NET fallback when the system executable is unavailable or too old.
- Explicit loopback proxy, certificate validation, no user curlrc, no shell, no redirects or disk payload. Require full byte count, valid HTTPS/range metadata and bounded transfer; account for unknown bytes conservatively on cancellation. Separate transport identities in stored speed evidence. Measure body interval from curl's first-response-byte and completion times, mark too-short samples approximate.
- Add deterministic report replay and Windows system-curl loopback regressions. Real-network effectiveness of the integrated update still needs confirmation. Keep DNS, UI geometry, Smart profile weights and configured traffic limits unchanged.

## 14.9.62 (2026-12-14) — Earlier small-range fallback and truthful timeout detail

- If an original endpoint fails TLS, start the verified 256 KiB Hetzner range during the main measurement pass instead of spending the main deadline on a large range there. Retry only other failure classes with the smaller sample; do not retry an identical TLS failure at the same endpoint within one measurement. Preserve the same-endpoint refinement rules and aggregate byte/time limits.
- Distinguish timeout during connection/response headers from timeout during body transfer, including counted payload bytes. Remove a duplicate generic timeout prefix. Keep certificate validation, isolated selector confirmation and custom URLs unchanged.
- Add a regression fixture with two TLS failures, an unresponsive large Hetzner range, a delayed valid small range, and all-endpoint TLS failures. Real-network effectiveness remains to be verified; the fixture does not establish why a public endpoint stalled.

## 14.9.61 (2026-12-14) — Timely speed degradation confirmation and dynamic profile regression

- A first reliable throughput drop in Speed or Balanced schedules a confirmation after 15 seconds (when the route is active and the network permits testing), instead of waiting another full 3–5 minute interval. Inconclusive samples clear the pending confirmation; no switch based on one bad sample.
- Preserve the pre-drop comparison baseline through successive reliable measurements at the same endpoint, so a first slow sample cannot hide the second one by lowering its own historical threshold.
- Add an isolated, loopback-only integration suite that drives the actual engine tick and selector against dynamic health and paced speed responses; cover all five profiles, 400-node inventory, dwell, repeated optimizer confirmations, lost advantage, traffic/game protection, emergency recovery and manual pin. Scheduler timestamps are accelerated; network transfers and measured execution times are real.
- Keep user speed sample caps, DNS, Clash profile, fixed UI geometry, certificate checks and normal profile weights unchanged.

## 14.9.60 (2026-12-14) — Adaptive, comparable speed measurements

- All built-in speed probes use Cloudflare, OVH and both Hetzner HTTPS endpoints, remembering a successful endpoint briefly and preferring the current comparison endpoint. Custom speed URLs remain isolated; TLS certificate checks remain enabled.
- Routine background probes consume at most 1 MiB of application-read payload; manual and shortlisted candidate probes start at 1 MiB and may refine a too-short sample up to the configured cap (maximum 4 MiB total). Interrupted reads count toward that cap. The manual and background short probe deadlines remain at most eight seconds, including selector checks and retries.
- Measure payload after an initial warmup; mark very short measurements as approximate and do not replace trusted ranking history with them. A full 1 MiB sample can qualify from 20 ms of timed payload (small samples still require 50 ms), allowing a configured 1 MiB cap to capture typical 200–300 Mbps rates without extra downloads. Retain legacy readings for display, not for new throughput comparisons. Require matching endpoint and fresh evidence for speed-based comparisons.
- Explicit Speed reviews use a bounded candidate shortlist (default five, maximum twelve), include the active node, and rotate an exploration slot. Background refresh revisits stale measurements with backoff. Latency, Gaming and Stability initial calibration does not download unnecessary speed samples; sustained throughput-based switching is limited to Speed and Balanced.
- Tests cover alternate endpoints, aggregate payload caps, paced body timing, invalid/partial bodies, approximate evidence isolation and 400-node shortlist rotation. DNS, bundled Clash rules, certificate validation and fixed window geometry are unchanged.

## 14.9.59 (2026-12-14) — Backup integrity

- Verify both pre-change YAML snapshots against the loaded profile before recording a transaction.
- Store SHA-256 for both backup files; validate both before automatic rollback, interrupted recovery and last-success undo. Restore from the verified in-memory bytes, rather than reopening the backup files.
- Preserve compatibility for older journals that have neither checksum; reject mismatched or partial new checksum records. This does not reconstruct previously missing DNS policies.
- Mandatory real-Mihomo regression tests corrupt each backup file and require that both active files and journal remain unchanged.
- Manual Proxy-tab speed test confirms the isolated probe selector, keeps the original eight-second maximum (or a shorter configured limit) for selector confirmation and every download attempt combined, and retries the built-in endpoints with a 256 KiB sample only within the remaining time. Detailed endpoint or selector failures reach the dialog; cancelled or failed tests do not overwrite existing measurements.
- Complete fast transfers are no longer discarded solely for taking under 50 ms. Default HTML/JSON error pages are not measured. The combined endpoint deadline and strict OVH range validation remain in force.
- Mandatory Windows loopback tests cover a real loopback transfer, wrong selector confirmation, smaller fallback, the shared eight-second deadline, slow selector cancellation, error details and cancellation. The two intentionally changed protected code hashes are refreshed; all other protected hashes remain identical.
- Fixed window geometry, automatic route-selection policy, and bundled Clash profile settings remain unchanged.

## 14.6.0 (2026-10-24) — End-to-end Windows UI hardening

- Moved bounded 512 KiB journal reads off the WinForms STA into one coalesced background read. Reject stale results when the journal rotates, disappears or changes while being read.
- Debounced settings (160 ms) and journal (150 ms) search to prevent synchronous grid rebuilds and RichTextBox formatting on every key. Kept immediate category changes, safe modal edits and reset/recovery paths.
- Protected the **Изменить** toolbar action against delayed row-reorder/tab-switch races, matching the existing double-click identity guard.
- Coalesced unchanged native tray icon caption, status/menu text, colors, and checked states instead of reassigning 2 Hz; mitigates taskbar/context menu repaint while monitoring in tray.
- Contained exceptions and disposed-window races in queued tray-restore refreshes; no uncaught BeginInvoke callback can propagate through application event loop.
- Serialized Smart route PUTs across main, compact, sidebar and tray UI and serialized unmatched traffic changes, with bounded 10-second timeouts. Watchdog's routing engine itself is unchanged.
- Extended structural Windows regressions; same-commit Windows .NET 10, isolated Mihomo and installer tests, and WinApp CLI required before release.

## 14.5.0 (2026-10-24) — Runtime UI stability and low-churn monitoring

- Removed repeated full node-grid rebuilds on unchanged snapshots; quarantine countdown continues updating at visible 0.1-minute boundaries.
- Kept WinForms Connections selection, focus and scroll stable when virtual row ID order has not changed; changed ordering still restores by Mihomo ID.
- Disabled destructive single-connection actions when the Mihomo API is offline and bounded requests to 10 seconds.
- Made event-list repaint exception safe and retryable, preventing permanent frozen ListView updates.
- Coalesced duplicate responsive layout passes with identical size/DPI/mode, backed by Windows STA regression checks.
- Deferred/coalesced active-page UI refresh until after page shell navigation; skipped expensive offscreen Dashboard layout measurement.
- Avoided repeated assignment of unchanged status colors and tooltips.
- Watchdog score, failover, Mihomo routing, Clash rules, subscription and transactional installer are unchanged.
- Release gated by exact-commit Windows .NET 10 CI, WinForms UI loop, WinApp CLI and installer checks.

## 14.4.2 (2026-10-24) — Atomic WinForms Navigation / UI Responsiveness

- Atomically switch only outgoing/incoming buffered page surfaces instead of hiding all eight pages.
- Split page-specific header sizing from full responsive layout; avoid redundant whole-window reflows when navigating.
- Coalesce rapid page preference writes (650 ms), flush state when hiding to tray and on disposal.
- Exercise single visible page, Z-order and idempotent clicks at four WinForms test viewport sizes.
- Preserve engine/Mihomo/routing/installer behavior; gate with Windows CI and WinApp UI.

## 14.4.1 (2026-10-24) — Selectors, Sidebar, Connections

- Protected open ComboBox selections from timer polling; changed route, profile and unmatched callbacks to user-committed selections only. Closed fields no longer render a persistent selected-row fill.
- Removed the Mihomo GLOBAL/rule command from the UI and hid its legacy configuration switch.
- Added a sidebar quick-settings flyout for Smart route, behavior profile and main traffic, without changing engine score/failover logic.
- Enabled explanatory tooltips in diagnostics service menus, refined selector row heights and constrained maximized compact controls.
- Added confirm-before-close-all (`DELETE /connections`) plus active/recently-closed tabs; closed history is session-local and bounded, not supplied by Mihomo.
- Added 14.4.1 regression contracts and release version alignment. Windows UI/CI approval remains mandatory before promotion.

## 14.3.22 (2026-10-23) — UI Scope & Responsive Safety

- Fixed compile-blocking `settingsTabs` scoping bug (moved from `BuildHeader()` local into a MainForm field); settings edit button accesses actual selected tab.
- Proxy node selection page now scrolls vertically instead of clipping mode cards, grid or action bar at the minimum window size and higher DPI.
- Settings command bar reserves a multi-line height, allows button wrapping and scrolling.
- Dashboard metric captions and font sizes adapt to narrower workspace widths.
- Global shell colors use a shared dark palette; headline/tooltips provide bounded fallback for long descriptions.
- Wrapped external route/traffic async UI actions in centralized exception handling.
- Added Windows UI layout assertions and negative mutation guards in preflight and test_visual_contract.py.
- Smart failover, Mihomo API, scoring, SQLite, and all Clash profile files remain unchanged.

## 14.3.21 (2026-10-23) — Complete visual mockup implementation pass

- Sidebar now spans the entire application window height; workspace status/header stays on the right.
- Overview contains five non-wrapping metric cards, charts/events and live quick-setting cards (preset, manual node, unmatched routing).
- Proxy mode tiles are interactive and reflect the actual manual/automatic state, including a pending manual choice; manual routing still requires confirmation.
- Settings have a dedicated edit-selected-parameter button, in addition to the safe double-click dialog.
- Dark owner-drawn event headers/rows replace the legacy light ListView header.
- DPI-aware panel sizes, scrolling workspace, full-height navigation and stricter staged layout checks.
- No source changes to WatchdogEngine, Mihomo, SQLite, TelemetryPump, Models or Clash profiles.

## 14.3.20 (2026-10-22) — Visual Shell Implementation

- Общая оболочка интерфейса переработана ближе к одобренным макетам: обновлены палитра, боковая навигация, карточки, кнопки, таблицы и визуальная иерархия.
- Страница «Прокси» переведена на новый layout: блоки режима работы, статусный баннер, акцентированный список нод и нижняя панель действий.
- Логика failover, маршрутизация Mihomo/Clash, SQLite-история и механизм ручной фиксации ноды не переписывались по смыслу; изменение сфокусировано на UI-shell без намеренного вмешательства в core.

## 14.3.19 (2026-10-22) — Selection & Settings Stability
- Proxy table preserves the explicitly selected node by immutable full name across periodic sorting/refresh; clears selection if the node disappears.
- Manual pin button never uses a potentially stale `CurrentRow`; validates the selected row and current snapshot before confirmation.
- Selection mode indicator and buttons update independently of node telemetry changes; command buttons disable while applying.
- Preset dialog uses an exact config key (`UiOption.Key`) instead of reverse parsing Russian display labels; preset selection is safe for custom names.
- Node name column gets higher fill priority, without changing scoring/failover/Mihomo API.
- Windows CI and package integrity checks remain mandatory; interactive Windows smoke test still required.

## 14.3.18 (2026-10-22)
- Modal safe settings editor replaces DataGridView re-entrant edit lifecycle.
- Manual node pin and automatic resume inside current Smart group with live validation and serialized routing changes.
- Proxy grid prioritizes legible full node names.

## 14.3.16

- Windows .NET 10 CI с обязательными изолированными WinForms self-tests, таймаутами и fail-closed артефактами.
- Более единый тёмный UI: поля, навигация, карточки, отступы.
- DPI-scaled responsive sizes, обработчик смены DPI и clamp сохранённого окна к экранам.
- Дифференциальное обновление текста, подсказок, badge, grids/events.
- UI-hang.json с последней операцией и состоянием; engine/Mihomo/Clash не изменены.

## V14.3.15 — UI polish / atomic hide-to-tray
- Correct FormClosing and minimized Resize order: hide full form FIRST, then change ShowInTaskbar when already hidden. Avoid visible RecreateHandle in WinForms; guard reentrancy.
- Restore WindowState before showing form from tray. Persist restored geometry for minimized forms.
- Improve visual consistency: buffered main shell, softly outlined card and header surfaces, coherent navigation and button hover/pressed states.
- No global WS_EX_COMPOSITED, expensive transparency, engine/network/SQLite changes or Clash profile modifications.
- Added preflight lifecycle regression guard (verified by positive and negative source mutation tests).
- Windows dotnet publish and interactive graphics/tray smoke test still must run on the target Windows machine.

## V14.3.14 — Preflight false positive / layout-contract reconciliation
- Fix a proven installer preflight contradiction: the V14.3.13 header intentionally removed `MeasureWrappedFlowHeight`, but legacy V14.2 preflight still required its presence. This blocked installation before the .NET build.
- Verify the actual responsive `TableLayoutPanel` contract instead: three selector columns, a separate spanned actions row, two-row layout, and width-dependent header height.
- Keep the obsolete flow height helper removed; never fake a PASS by restoring unused code or disabling preflight.
- Add a regression audit with both positive checks and deliberate source mutations to ensure guards fail when structural elements disappear.
- Engine, UI runtime, Clash files, installer transaction/rollback are unchanged. Windows build, staged 5,000-connections test and real UI still need validation on the target machine.

## V14.3.13 — Bounded virtual connections and coherent header layout
- Fix potential permanent UI starvation on Connections: never call Rows.Clear()/Rows.Add() for every Mihomo connection on each one-second refresh. Use VirtualMode/CellValueNeeded with an immutable, top-350 connection view and a 2.4-second refresh cadence. Actual engine telemetry remains complete.
- Preserve selection by connection ID so a changing sort order cannot close a different connection accidentally. Show the full total when truncation is necessary.
- Do not regenerate invisible Nodes/Diagnostics/History grids on every visible-page tick.
- Guard dark grid custom scrollbar against recursive layout/metric calculations; skip hidden controls and unchanged bounds.
- Reorganize top selectors into three dedicated labeled dark panels on a fixed grid and place action buttons in a separate row, avoiding the mixed FlowLayoutPanel wrapping from previous builds.
- Strengthen pre-commit staged UI test: open the real window, switch to Connections with 5,000 synthetic records, verify a bounded virtual grid and then close cleanly. No Mihomo API or routing engine changes.
- Windows dotnet publish and user-visible responsiveness still require on-machine validation; a static/package PASS does not prove the hang is eliminated.

## V14.3.12 — Form-independent message loop for tray
- Use Application.Run(ApplicationContext) in normal and staged UI paths; do not implicitly show or minimize the MainForm during startup.
- Create the form handle while hidden and process a queued callback after the message pump starts; explicitly open UI for interactive launch.
- Exit the context only after a permitted FormClosed, preserving close-to-tray behavior.
- Staged test exercises the same lifecycle, verifies persisted heartbeat, multiple timer pulses, and tray-opening; no weaker PASS rules.
- The actual reason timers stalled in V14.3.11 cannot be conclusively proven without an on-machine UI-thread stack trace; the new design removes the visibility/message-loop coupling.
- No changes to Clash profile/routing engine. Windows compilation and runtime validation remain required.

## V14.3.11 — Hidden Tray UI Timer Lifecycle
- Arm heartbeat/refresh/chart timers from the first confirmed WinForms message-loop callback, not from Form.Shown (unreliable for minimized/hidden windows).
- Add a 22-second independent ThreadPool timeout for the staged WinForms self-test so a frozen STA cannot silently consume the installer timeout; JSON indicates whether the UI loop or clean exit stalled.
- Require heartbeat timer armed in staged result, and print staged application log on failure.
- Routing, network rules, compatibility names and rollback kept unchanged.
- Windows runtime test is still required.

## 14.3.10 — UI heartbeat and startup diagnostics
- Independent STA pulse sampling, async persistence with explicit error logging.
- Live UI pulse growth required during post-install stability hold.
- Staged startup exercises current user settings in isolated root.
- No Clash routing changes.

## V14.3.9 Tray Interaction / UI Responsiveness Hardening

- Restored known-good hidden WinForms lifecycle without making UI_READY depend on `Shown`.
- Hidden mode uses a lightweight refresh path instead of rebuilding full UI every tick.
- Added UI-loop heartbeat and installer freshness checks.
- Staged UI-loop test now requires sustained pulses and exercises hidden -> visible tray-open behavior.
- Added tray interaction logging and removed the now-unused forced-hide startup hook.

# Changelog

## V14.3.8 Self-Test Clean Exit Hotfix

- Fixed the V14.3.7 staged UI-loop false failure: the probe wrote `ok=true`, but `Application.ExitThread()` caused MainForm closing and the normal hide-to-tray policy cancelled that close, so the installer eventually returned timeout code 124.
- Added an explicit `RequestSelfTestExit()` path that authorizes one controlled form close for the staged lifecycle test while leaving normal user close-to-tray behavior unchanged.
- Installer still treats a non-terminating staged process as a failure even if readiness JSON is true, and now reports that lifecycle mismatch explicitly.
- Added preflight guards preventing `Application.ExitThread()` from being reintroduced into this test path.

## V14.3.7 Startup / UI READY Hardening

- Fixed the real Windows runtime smoke-test failure where V14.3.6 started the engine but never emitted `UI_READY` during `--tray` startup.
- Hidden startup no longer minimizes/hides MainForm inside its constructor before the WinForms message loop starts.
- `UI_READY` is now emitted only from a callback executed by the live MainForm message loop, with handle + tray readiness checked at that point.
- `Shown` is retained only as an informational lifecycle checkpoint and is no longer the sole readiness gate.
- Added startup checkpoints for MainForm construction, engine dispatch, message-loop readiness and Shown observation to make future launch failures diagnosable from `watchdog.log`.
- Preserved the V14.3.6 engine, SQLite, networking, telemetry, dead-code cleanup and Clash profile behavior unchanged.

## V14.3.6 Deep Audit / Modernization

- Fixed empty Smart-group handling so the engine never creates a ghost node with an empty name.
- Preserved cancellation through network/maintenance paths for faster, deterministic shutdown.
- Removed provably unused methods, state fields and duplicate top-level preset settings.
- Fixed one-time legacy config migration and restored case-insensitive preset lookup after JSON load.
- Cached configurable SmartRegex with a finite timeout instead of recompiling it in the hot loop.
- Mihomo HTTP requests now resolve the current local API/secret at request time and parse JSON from a stream.
- Snapshot node data is cloned before publication; event subscribers are isolated from the engine.
- Added WebSocket message bounds, coalesced custom-scrollbar layout work and bounded log-tail reads.
- Modernized self-restart using ProcessStartInfo.ArgumentList + --wait-for-pid instead of cmd/ping.
- Hardened staged preflight with dynamic version identity and byte-for-byte SourceBundle verification.
- SQLite history failures are isolated from routing decisions; native DB access is rechecked inside the synchronization lock during shutdown.
- Runtime self-heal now watches the engine's in-process publish heartbeat instead of trusting a writable `runtime.json`, preventing false self-kills on transient disk/AV errors.
- Current state/config corruption no longer resurrects stale legacy V11 data; legacy import is first-run-only.
- WebSocket normal closes now clear online state and back off before reconnecting; unexpected binary frames are rejected explicitly.
- Cached chart/onboarding GDI resources reduce repeated Font/Pen allocation; unused drawing brushes and dead proxy fields were removed.
- Task Scheduler diagnostics no longer redirect unread stdout/stderr, eliminating a possible pipe-buffer wait edge case.

## V14.3.5 Compile / Serialization Hotfix

- Fixed the real Windows .NET 10 publish failure `WFO1000` on `DarkVScrollBar.Value` by explicitly marking runtime-only WinForms control state as hidden from designer serialization.
- Added the same explicit designer policy to `DarkTabHost.TabCount` and `SelectedIndex` for future-proofing.
- Fixed the nullable dereference warning in `DarkMenuRenderer.OnRenderArrow`.
- Added V14.3.5 preflight guards for the designer-serialization policy and nullable arrow renderer.
- Installer staged self-test, UI self-test, failure archive names and runtime READY validation now read the expected version from `manifest.json` instead of duplicating patch-version literals.
- Smart engine, routing decisions and Clash Rules/Script/DNS/Merge are unchanged from V14.3.4.

## V14.3.4 UI Theme / Fullscreen Hardening

- Replaced native WinForms TabControl surfaces on History, Diagnostics and Settings with a custom dark tab host.
- Replaced native DataGridView vertical scrollbars on primary tables with a custom dark scrollbar host.
- Added a dark ToolStrip renderer for Diagnostics, settings-choice and tray context menus.
- Disabled native DataGridView cell tooltips; all hover help is routed through the application tooltip layer.
- Tooltips are now disabled whenever the Watchdog window is inactive, hidden or minimized, preventing stale labels over fullscreen games.
- Rebuilt Settings table sizing: fixed row height, deterministic column widths, responsive hiding of explanatory columns, dark editing surface.
- Added owner-drawn dark ComboBox dropdown items and optional Windows dark control theme hint.
- Fixed overview chart header collisions: current value is suppressed on tiny charts when it would overlap the caption.
- Last-events ListView columns now resize to the available width to avoid the white horizontal scrollbar.
- Smart engine, route logic, profile behavior and Clash configuration are unchanged from V14.3.3.

## V14.3.3 Installer / Self-Test Hardening

- Fixed staged WinExe self-test orchestration: installer now uses Start-Process + WaitForExit + explicit timeout instead of relying on direct invocation / LASTEXITCODE.
- Staged binary/UI tests run against an isolated temporary data root, not the live `%LOCALAPPDATA%\ClashSmartWatchdogV13`.
- Added deterministic stdout/stderr capture and mandatory JSON/version validation.
- Added deep UI construction assertions: page count, settings grids, tray configuration.
- Pre-commit failures are now archived under `ClashSmartWatchdogBackups\failed-tests`.
- Runtime startup failures are archived under `ClashSmartWatchdogBackups\failed-startups`.
- `LAST_FAILURE_PATH.txt` always points to the newest preserved failure package.
- Added emergency logging fallback to `%TEMP%\ClashSmartWatchdog-emergency.log`.
- Centralized the C# runtime version in `BuildInfo.Version` to reduce version drift.

## V14.3.2 Startup / Tray Integrity Hotfix

- Fixed the installer false-positive where engine `runtime.json` could become READY before MainForm/tray finished constructing.
- MainForm is now constructed before WatchdogEngine is allowed to emit READY.
- Added `startup.json` with PID, version, unique launch token, UI phase and tray readiness.
- Installer validates matching PID/version/token + UI_READY + runtime READY + non-empty watchdog.log.
- Added a 5-second process stability hold after readiness.
- Added staged `--ui-self-test` before the old Watchdog is stopped.
- `watchdog.log` now gets an immediate STARTUP entry on every process launch.
- UI-thread/AppDomain fatal exceptions are persisted to `crash.log`.
- Tray icon is made visible only after icon, menu and handlers are fully configured.
- Settings choice editors are now lazy menus created only on interaction instead of embedded DataGridViewComboBoxCell objects at startup.
- If V14.3.2 commit fails and the previous snapshot is V14.3.0, rollback prefers an older saved Watchdog snapshot before falling back to legacy V11.3.

## V14.3.0 UX Final Polish

- Compact: fixed clipped current-node text by correcting the row-height mismatch.
- Compact: added permanently visible captions for Smart route and main traffic selectors.
- Settings: both Simple settings and All parameters are editable.
- Settings: removed native PropertyGrid and replaced it with a dark DataGridView editor.
- Settings: bool/profile values open a dropdown on double-click instead of cycling immediately.
- Settings: validates numeric/string values and shows saved/unsaved state.
- History/Diagnostics/Settings: owner-drawn dark tabs.
- History: taller summary cards prevent average values from being clipped.
- Proxy tables: wrapped/auto-sized headers; smoothed latency is shown as a two-line header.
- Terminology: clear definition of node as a single proxy/server.
- Overview: added a direct Compare proxies action and clearer automatic-selection explanation.
- Preserved V14.2 responsive layout, tooltips, Clash files, updater and rollback protections.

## V14.2.1 — Tooltip Compile Hotfix

- Исправлена ошибка C#-компиляции V14.2.0: `DataGridViewRow` не имеет свойства `ToolTipText`.
- Подсказка диагностической строки теперь назначается каждой `DataGridViewCell` этой строки.
- Добавлен точный preflight regression guard для запрещённой конструкции `Rows[i].ToolTipText`.
- Валидные конструкции `Rows[i].Cells[n].ToolTipText` остаются разрешёнными.
- Весь responsive layout / tooltip UX V14.2.0 сохранён.
- Clash Rules / Script / DNS / Merge не менялись по смыслу.

## V14.2.0 — Layout & Tooltip Hardening

- Исправлена системная причина обрезания страниц: header и body теперь находятся в явном двухстрочном layout-контейнере и больше не могут перекрывать друг друга из-за Dock/Z-order.
- Высота wrapping-панели верхних элементов измеряется по фактическим контролам; перенос на вторую/третью строку увеличивает шапку вместо обрезания кнопок.
- Переключатели «Простой / Расширенный / Компактный» получили гарантированные 32 px строки.
- Компактный режим получил отдельную строку выбора и отдельную строку действий; «Диагностика» и «Развернуть» больше не конкурируют за одну переносимую строку.
- Все стандартные кнопки получили одинаковую высоту 30 px и вычисляемую ширину по тексту.
- Диагностические/настроечные таблицы адаптируются к узкому окну без горизонтальной полосы; вторичные столбцы прокси скрываются только на действительно узкой странице, полный набор остаётся в tooltip строки.
- Добавлен автоматический fallback-tooltip для каждого Button / ComboBox / DataGridView / TabControl / PropertyGrid / ListView без явной подсказки.
- Добавлены конкретные подсказки быстрым действиям в «Помощи», кнопкам настроек, диагностике, истории, compact-view и tray-меню.
- Tooltip одновременно записывается в AccessibleDescription.
- Исправлен stale AutoScroll бокового меню: когда прокрутка не нужна, она сбрасывается и верхние пункты больше не исчезают.

## V14.1.0 — Responsive UI / usability fix

- Полностью переработана адаптивная компоновка для окон примерно от 760×520 и выше; сценарий 960×540 (четверть Full HD) является целевым.
- Верхняя панель больше не зависит от абсолютных координат: блоки статуса, badges и быстрые действия автоматически перераспределяются.
- Навигация слева переделана без искусственных padding/offset, чтобы пункты «Обзор» и «Прокси» не исчезали.
- Длинные пояснения теперь переносятся на новую строку вместо обрезания через ellipsis.
- Основной трафик переведён с toggle-кнопки на явный список «Напрямую / Через VPN» с зелёной подтверждённой и мигающей жёлтой pending-точкой.
- Компактный режим полностью переведён на TableLayout; значения задержки/скорости/надёжности больше не обрезаются.
- Диагностика получила отдельную вкладку со всеми прокси текущей Smart-группы: ping, скорость, надёжность, score, fail streak, quarantine.
- Диагностические строки переносят длинный текст и сохраняют полный tooltip.
- История переработана в понятный экран: объяснение назначения, сводные средние показатели и один крупный график за раз.
- Настройки разделены на «Понятные настройки» и «Все параметры», вместо перегруженного одновременно summary + PropertyGrid.
- Помощь переведена на адаптивную табличную компоновку без фиксированных координат.
- В коротком окне dashboard автоматически скрывает второстепенные нижние графики, оставляя важное above-the-fold.

## V14.0.0 — UI/UX Redesign

- Полностью переработан MainForm без изменения smart-failover алгоритма.
- Добавлены Простой / Расширенный / Компактный режимы.
- Добавлено первое обучение из 4 шагов.
- Добавлены tooltips на ключевые элементы.
- Разделены статус приложения, качество сети и уверенность решения.
- Добавлены человеческие «Что происходит» и «Что делать тебе».
- Internal switch reasons преобразуются в понятный русский текст.
- На Overview в Простом режиме убраны технические графики и логи.
- В Расширенном Overview оставлены два главных графика и Event Timeline.
- Улучшена таблица нод и скрыты технические колонки в Простом режиме.
- Улучшен tray: status/network/route/preset/UI mode.
- Добавлена Help page и короткая ежедневная шпаргалка.
- Advanced PropertyGrid получил русские категории/описания для ключевых настроек.
- Графики получили более спокойную визуальную отрисовку.
- Актуальные Clash-файлы продублированы под именами V14.
- V13 aliases и V11.3/V12 rollback сохранены.

## V13.0.5 Ultimate Final Compile Clean

- Fixed the final compiler error reported by the real Windows .NET 10 build:
  `MainForm.cs(120): string -> System.Drawing.Color`.
- The missed `ForeColor=Text` assignment is now `ForeColor=TextColor`.
- Added a package preflight regression check that rejects any future
  `ForeColor=Text` / `BackColor=Text` use in `MainForm`.
- Rebuilt deterministic `Payload/SourceBundle.zip`.
- Re-audited all previously observed compiler regressions.

## V13.0.4 Ultimate Final Compile Fixed

Fixed errors confirmed by the real Windows .NET compiler:
- `MainForm.Text` collision removed: UI color field renamed to `TextColor`.
- `FlatStyle=Flat` corrected to `FlatStyle.Flat`.
- `TimeSeriesPanel.Caption`, `Unit`, and `LineColor` now explicitly use
  `DesignerSerializationVisibility.Hidden` + `Browsable(false)` to satisfy WFO1000.
- Removed the unused `_lastSwitch` field warning.
- Installer now keeps full compiler output in a log but shows only a concise compiler-error summary.
- Installer exits cleanly on pre-commit failure instead of dumping a PowerShell exception stack.
- Added preflight regression checks for all compiler failures above.

## V13.0.3 Ultimate Final Hardened — deterministic build staging

- Build no longer compiles directly from the Desktop/package folder.
- Installer derives its package root from its own script location and ignores stale caller roots.
- C# source is duplicated into a SHA256-protected `Payload/SourceBundle.zip`.
- `.NET publish` always builds from a clean `%TEMP%\ClashSmartWatchdogV13-*\source` tree.
- Project existence and C# file count are checked immediately before `dotnet publish`.
- Build output is persisted to `%LOCALAPPDATA%\ClashSmartWatchdogBackups\last-v13-dotnet-publish.log` on failure.
- Build/self-test failures happen before commit and no longer perform a fake legacy rollback.
- Legacy watchdog is stopped only after publish + staged binary self-test pass.
- START_HERE no longer passes a potentially ambiguous trailing-backslash `PackageRoot`.

## V13.0.2 Ultimate Final — installer runtime hotfix

- Fixed Windows PowerShell 5.1 preflight crash caused by incorrect `[PSVersionTable]::PSVersion` usage.
- `$PSVersionTable.PSVersion` is now used correctly.
- Added a regression guard that rejects future type-style PSVersionTable misuse in installer scripts.
- Preflight failures no longer trigger an unnecessary legacy rollback because no installation mutation has happened yet.
- Re-audited installer encoding, Clash YAML, Clash Script syntax, XML project files, package identity, and SHA256 manifest.

## V13.0.1 Ultimate Final — audited package

- standalone C#/.NET 10 LTS WinForms application;
- native tray/dashboard;
- state machine + NodeScore;
- 10m/1h/24h rolling reliability;
- latency/jitter/speed/stability/history scoring;
- passive traffic telemetry and `/connections` fallback;
- adaptive throughput verification + post-switch rollback;
- SQLite history and time-of-day affinity;
- Stability/Balanced/Latency/Speed/Gaming presets;
- live Connections tab;
- Diagnostics Center;
- provider inventory tracking;
- Task Scheduler startup/self-heal;
- last-known-good configuration;
- local ZIP updater;
- automatic rollback to previous V13 on failed update;
- manual previous-V13 rollback;
- V11.3/V12.1 preserved.

- fresh production-node throughput baseline is forced into initial calibration shortlist;
- orphan vendor RULE-SET rules are skipped defensively if a future subscription removes their provider;
- package-level SHA256 manifest and final static audit added.
- live overview traffic charts (download/upload) and 5-minute history range;
- same-tick post-switch speed probing suppressed so a newly selected route can settle before throughput verification;
- post-switch state refresh prevents a stale quarantined node reference from overriding the new route status;
- clean-install failure rollback can reinstall the bundled proven V11.3 watchdog;
- installed V13 copy now also preserves Legacy_Archives;
- Task Scheduler restart-on-failure retries increased to 10.
