# License and acknowledgements

AI Whale Launcher, Copyright © 2026 AI Whale contributors.
SPDX-License-Identifier: AGPL-3.0-only. This program is distributed without warranty. See LICENSE for the complete terms.

This Windows launcher is an independent third-party project. It is not affiliated with or endorsed by OpenAI, Microsoft or the contributors to CodexPlusPlus. Product names and marks belong to their respective owners. No Codex desktop binaries, ChatGPT credentials or plugin bundles are distributed with this launcher.

The corresponding source archive for this version is `AI-Whale-Launcher-0.6.0-source.zip`. It contains the source, build and installer scripts, license texts and build instructions in README.md and native/README.md. The project repository is https://github.com/kun905/ai-whale-launcher-open.

AI Whale contributors added opt-in offline Chinese support in 0.5.0 beta 1. The launcher uses a private child-process pipe and its embedded resources/offline-zh.js to request the desktop application's own translations when the translation flag is unavailable. The launcher ships no Codex language packs or modified desktop binaries.

In 0.6.0, AI Whale contributors added independent update checks for managed Codex desktop installations, per-version reminders, explicit download confirmation and an optional launch after verification.

In 0.5.1, AI Whale contributors updated local image helper startup, authorization checks, Windows path handling and launch failure recovery. The image provider and billing protocol are unchanged.

The v0.5.0 release combines language selection and optional offline loading in one confirmation. Offline loading remains off by default. On supported installations, a successful launch keeps the translation helper available for page reloads in that window until the window is destroyed, even after the launcher exits. The launcher closes its active pipe endpoints after the startup check. Users can save the language preference alone on unsupported installations, restore the previous language or keep later manual changes. Existing upstream revisions and licenses are unchanged.

AI Whale contributors added a device-scoped local image helper, background file delivery, device identification and pilot controls on 2026-12-25.

AI Whale contributors, 2026-12-23: added read-only per-conversation diagnostics, synthetic pagination checks and a dedicated Windows launch mode. The diagnostics use the existing adapted history reader and manager UI. No upstream revision change in this beta.

Beta 2 adds desktop metadata handling, message identity checks and anonymous read errors. The adapted HistoryFile.cs exposes optional line error details and a size limit to the diagnostic reader. Existing sync callers retain the original limits and exceptions.

Version 0.2.2 beta 1 adds local preflight checks and progress reporting to the launcher. The adapted provider_sync.rs and sync_journal.rs now check for interrupted work, validate changed files and index rows, and guard writes and recovery. AI Whale added progress.rs, test-only write fault injection and isolated recovery tests. Existing upstream provenance and licenses are unchanged.

Version 0.2.3 beta 1 extends Windows installation discovery, validation of desktop resources and selection of a specific executable. The launcher now distinguishes pending and verified accounts and checks the active workspace after switching. These are local changes to the host, UI and tests. No upstream code revision has changed.

Version 0.2.4 beta 1 adds local receipt freshness and device binding for the AI Whale balance and usage view. It checks permitted groups before and after a change and distinguishes account-wide daily spending from device authorization. The implementation is local. No upstream code or service revision was merged.

Version 0.3.0 beta 1 adds a local read-only project path preview, a standalone preview window, and finer diagnostic counts for missing index rows. The existing adapted ProjectSource.cs and project UI now support read-only inspection. Directory, session and shard checks were compared with CodexPlusPlus v2.9.17 (41b791b). No upstream relocation or repair writer was imported. Existing component baselines and license terms are unchanged.

Version 0.3.1 beta 1 adds local Markdown export and a previewable, allowlisted diagnostic report. AI Whale extended the existing conversation picker and diagnostic reader. We compared the upstream Markdown and diagnostic handling through CodexPlusPlus v2.9.18 (4b939a2). The Windows exporter, branch checks and report formatting are local implementations. Existing upstream revision pins are unchanged.

Version 0.3.1 beta 2 extends the adapted marketplace repair workflow, local result paging and the Windows CLI adapter. AI Whale added Windows directory identity checks, archive and manifest validation, guarded rollback, response limits and isolated fault tests. The upstream marketplace path handling and pagination were compared through [CodexPlusPlus v2.9.19](https://github.com/BigPizzaV3/CodexPlusPlus/tree/0f04f14eac8df0bb9d19b0f7decfd80dc4aaa1d3). No change to the imported revision or the pinned plugin snapshot.

Version 0.3.3 adds a home screen update banner with animated waves, particles and reduced-motion support. The banner uses the existing verified update flow.

Version 0.3.2 adds a Windows launcher update worker, download progress, cancellation, in-place portable updates and silent installation of verified releases. These are local AI Whale changes. The build uses the existing release verification key and NSIS packaging. The test-only update simulation generates a temporary signing key in memory.

## CodexPlusPlus

Portions copyright © 2026 BigPizzaV3 and CodexPlusPlus contributors. Licensed under AGPL-3.0-only. The original license is included as LICENSE.

### CodexPlusPlus 2.9.16

[Upstream revision 65938ce359fd35f09d85bab198020d4157adbc2c](https://github.com/BigPizzaV3/CodexPlusPlus/tree/65938ce359fd35f09d85bab198020d4157adbc2c). Modified by AI Whale contributors on 2026-12-22.

| Upstream files | Modifications in this build |
| --- | --- |
| apps/codex-plus-manager/src/AppSidebar.tsx, cx-layout.tsx, styles.css and cursor-ui.css | ui/index.html and ui/style.css adapt the layout, sidebar, controls, cards, tabs, light and dark themes to the Windows WebView2 host. AI Whale supplies the account, billing and installation views. |
| apps/codex-plus-manager/src/side-indicator.ts | ui/codex-plus.js retains the sidebar position and easing calculations with a DOM adapter for WebView2. |
| crates/codex-plus-data/src/provider_sync.rs and sync_journal.rs | native/src compiles the Rust provider synchronization, index maintenance, locking, backup and recovery code into WhaleHistory.exe. The launcher embeds this helper. Its interface accepts an explicit local home and only the official and AI Whale provider targets. AI Whale added byte-offset-preserving edits for recognized session headers. |
| Selected storage, backup, retention, SQLite, settings, path and Windows process helpers from codex-plus-data and codex-plus-core | See native/README.md in the source archive for the file map, scope, changes and build instructions. Rust dependency notices are in native/THIRD_PARTY_NOTICES.txt in source and licenses/CodexPlusNative.txt in the Windows packages. |

AI Whale's .NET Framework host retains the device authorization, billing integration, desktop installation, updates and WebView2 bridge. src/SharedAuth.cs uses the installed Codex app-server's account APIs for browser sign-in and for switching sessions where supported. src/SharedConfig.cs manages the provider block in the shared Codex home and saves the configuration separately from history backups. Native provider changes reuse this home's local conversation and project records.

### Earlier ports retained in this build

[Upstream revision 52538d963f30740ac0fb37fa6a0eccdf5168d210](https://github.com/BigPizzaV3/CodexPlusPlus/tree/52538d963f30740ac0fb37fa6a0eccdf5168d210). Modified for AI Whale on 2026-12-19 and adapted to the shared home on 2026-12-22.

The paginated history repair in src/Timeline.cs and src/TimelineStore.cs uses the verified-source and missing-row checks in [session_index_repair.rs](https://github.com/BigPizzaV3/CodexPlusPlus/blob/eea63e0369d20677ef600727d78433bc6a170e4f/crates/codex-plus-data/src/session_index_repair.rs) as a reference. The optional legacy importer rebuilds a disposable local copy with the installed Codex binary, checks parent offsets and imports eligible records from read-only legacy profiles into the shared home. Existing native conversation IDs take precedence.

| Upstream file | Integration |
| --- | --- |
| apps/codex-plus-manager/src/native-auth-model.ts | ui/codex-plus.js includes nativeAuthSelection, savedAuthLabel and loginIdentityArgs with types removed and official account selection only. |
| apps/codex-plus-manager/src/NativeAuthControls.tsx and GatewayProviders.tsx | src/Actions.cs adapts the request generation, pending selection, cancellation and completion guards to the official Codex CLI. |
| apps/codex-plus-manager/src/gateway-model.ts | src/Official.cs ports maskToken and maskEmail. Only a masked address, plan and display workspace are retained. |
| assets/inject/renderer-inject/00-prelude.js | src/Language.cs ports the managed locale and rollback logic in syncOfficialLocaleSetting. The desktop configuration is written using Codex app-server. |
| crates/codex-plus-core/src/plugin_marketplace.rs | src/CuratedMarket.cs and src/MarketArchive.cs port local marketplace validation, archive staging, safe path checks and directory replacement. Uses a pinned public snapshot with hash checks and both catalogs. |
| crates/codex-plus-core/src/app_paths.rs | src/Discovery.cs and src/Desktop.cs adapt Windows desktop and package discovery, directory selection and launch paths. |
| crates/codex-plus-data/src/provider_sync.rs | src/History.cs, src/HistorySources.cs and src/HistoryFile.cs adapt the rollout scanner, provider metadata rewrite, progress and backup logic to separate local launcher profiles. The optional legacy importer uses these components to add missing conversations to the shared home. It leaves existing native conversations intact. |

The 2026-12-19 project integration additionally uses [CodexPlusPlus at eea63e0](https://github.com/BigPizzaV3/CodexPlusPlus/blob/eea63e0369d20677ef600727d78433bc6a170e4f/crates/codex-plus-core/src/codex_app_state.rs) under the same AGPL-3.0-only terms. ProjectSource.cs and ProjectSidebar.cs adapt the desktop path normalization, deduplication, partial state checks, selection of project keys and current-first merge in codex_app_state.rs. ProjectReader.cs and ProjectSync.cs handle Windows SQLite, native project operations and the separate profile ID mapping for AI Whale. The legacy import does not transfer old sidebar settings, account containers, approvals or queued work.

## Other components

- Codex App Manager, Wangnov, commit 1d3da7d42f2191d4d4a0b40689f9f99fd386ee76. The Windows install logic was ported to C#. This release also adapts crates/codex-win-engine/src/sys.rs and portable.rs from [61094c6](https://github.com/Wangnov/Codex-App-Manager/tree/61094c697f55a7acef5ac0de8d818bfdff3d4218) in src/Deployment.cs, src/Packages.cs, src/Discovery.cs and src/Desktop.cs. See licenses/Codex-App-Manager.txt.
- Tomlyn 0.19.0 and Microsoft.Web.WebView2 1.0.4402.50. See licenses/Tomlyn.txt and licenses/WebView2.txt. The Microsoft Edge WebView2 runtime is a separate system dependency.
- [Json.NET 13.0.4](https://github.com/JamesNK/Newtonsoft.Json/tree/13.0.4), MIT license. See licenses/Newtonsoft.Json.txt.
- [Zstandard 1.5.7](https://github.com/facebook/zstd/tree/v1.5.7), BSD 3-Clause license. See licenses/Zstandard.txt.
- NSIS 3.11 builds the optional installer. See licenses/NSIS.txt for the applicable license terms.
- The optional marketplace repair action retrieves the official openai/plugins repository only after confirmation. Its contents remain subject to their respective authors' terms.
