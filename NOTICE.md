# License and acknowledgements

AI Whale Launcher, Copyright © 2026 AI Whale contributors.
SPDX-License-Identifier: AGPL-3.0-only. This program is distributed without warranty. See LICENSE for the complete terms.

This Windows launcher is an independent third-party project. It is not affiliated with or endorsed by OpenAI, Microsoft or the contributors to CodexPlusPlus. Product names and marks belong to their respective owners. No Codex desktop binaries, ChatGPT credentials or plugin bundles are distributed with this launcher.

Source for this build, including scripts and installation instructions, is available at https://github.com/kun905/ai-whale-launcher-open/tree/v0.1.4-beta.1 and on the matching release page.

## CodexPlusPlus

Portions copyright © 2026 BigPizzaV3 and CodexPlusPlus contributors. Licensed under AGPL-3.0-only. The original license is included as LICENSE.
Upstream https://github.com/BigPizzaV3/CodexPlusPlus/tree/52538d963f30740ac0fb37fa6a0eccdf5168d210

Modified for AI Whale on 2026-12-19.

The paginated history repair in src/Timeline.cs and src/TimelineStore.cs uses the verified-source and missing-row checks in [session_index_repair.rs](https://github.com/BigPizzaV3/CodexPlusPlus/blob/eea63e0369d20677ef600727d78433bc6a170e4f/crates/codex-plus-data/src/session_index_repair.rs) as a reference. AI Whale separately rebuilds a disposable local copy with the installed Codex binary, checks parent offsets across providers, and imports missing messages into the selected managed profile. The original profile remains read-only.

| Upstream file | Integration |
| --- | --- |
| apps/codex-plus-manager/src/native-auth-model.ts | ui/codex-plus.js includes nativeAuthSelection, savedAuthLabel and loginIdentityArgs with types removed and official account selection only. |
| apps/codex-plus-manager/src/NativeAuthControls.tsx and GatewayProviders.tsx | src/Actions.cs adapts the request generation, pending selection, cancellation and completion guards to the official Codex CLI. |
| apps/codex-plus-manager/src/gateway-model.ts | src/Official.cs ports maskToken and maskEmail. Only a masked address, plan and display workspace are retained. |
| assets/inject/renderer-inject/00-prelude.js | src/Language.cs ports the managed locale and rollback logic in syncOfficialLocaleSetting. The desktop configuration is written using Codex app-server. |
| crates/codex-plus-core/src/plugin_marketplace.rs | src/CuratedMarket.cs ports local marketplace validation, archive staging, safe path checks and directory replacement. Uses a pinned public snapshot with hash checks and both catalogs. |
| crates/codex-plus-core/src/app_paths.rs | src/Discovery.cs and src/Desktop.cs adapt Windows desktop and package discovery, directory selection and launch paths. |
| crates/codex-plus-data/src/provider_sync.rs | src/History.cs, src/HistorySources.cs and src/HistoryFile.cs adapt the rollout scanner, provider metadata rewrite, progress and backup logic to separate local launcher profiles. This port compares complete records before extending a copy, retains creator fields, and uses Codex app-server for native indexing and archive operations. |

The 2026-12-19 project integration additionally uses [CodexPlusPlus at eea63e0](https://github.com/BigPizzaV3/CodexPlusPlus/blob/eea63e0369d20677ef600727d78433bc6a170e4f/crates/codex-plus-core/src/codex_app_state.rs) under the same AGPL-3.0-only terms. ProjectSource.cs and ProjectSidebar.cs adapt the desktop path normalization, deduplication, partial state checks, selection of project keys and current-first merge in codex_app_state.rs. ProjectReader.cs and ProjectSync.cs handle Windows SQLite, native project operations and the separate profile ID mapping for AI Whale. The launcher does not transplant account containers, approvals or queued work.

## Other components

- Codex App Manager, Wangnov, commit 1d3da7d42f2191d4d4a0b40689f9f99fd386ee76. The Windows install logic was ported to C#. This release also adapts crates/codex-win-engine/src/sys.rs and portable.rs from [61094c6](https://github.com/Wangnov/Codex-App-Manager/tree/61094c697f55a7acef5ac0de8d818bfdff3d4218) in src/Deployment.cs, src/Packages.cs, src/Discovery.cs and src/Desktop.cs. See licenses/Codex-App-Manager.txt.
- Tomlyn 0.19.0 and Microsoft.Web.WebView2 1.0.4402.50. See licenses/Tomlyn.txt and licenses/WebView2.txt. The Microsoft Edge WebView2 runtime is a separate system dependency.
- [Json.NET 13.0.4](https://github.com/JamesNK/Newtonsoft.Json/tree/13.0.4), MIT license. See licenses/Newtonsoft.Json.txt.
- [Zstandard 1.5.7](https://github.com/facebook/zstd/tree/v1.5.7), BSD 3-Clause license. See licenses/Zstandard.txt.
- NSIS 3.11 builds the optional installer. See licenses/NSIS.txt for the applicable license terms.
- The optional marketplace repair action retrieves the official openai/plugins repository only after confirmation. Its contents remain subject to their respective authors' terms.
