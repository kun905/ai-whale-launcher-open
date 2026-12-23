# WhaleHistory

WhaleHistory is a Windows x64 helper for the AI Whale launcher. It runs the Rust provider synchronization and recovery code from [CodexPlusPlus 65938ce](https://github.com/BigPizzaV3/CodexPlusPlus/tree/65938ce359fd35f09d85bab198020d4157adbc2c) directly. Copyright 2026 BigPizzaV3 and CodexPlusPlus contributors. Modifications by AI Whale contributors on 2026-12-22. Distributed under [AGPL-3.0-only](../LICENSE) without warranty. See [third-party notices](THIRD_PARTY_NOTICES.txt).

## Scope

The launcher must stop Codex before starting a write, verify its selected local home and prepare the selected provider. The helper receives an explicit home with a valid config.toml. It does not select accounts or handle credentials, custom provider configuration, network connections or billing.

- `WhaleHistory.exe status "ABSOLUTE_HOME"` checks for pending recovery and an active or indeterminate provider-sync lock without claiming ownership.
- `WhaleHistory.exe sync "ABSOLUTE_HOME" openai` and `WhaleHistory.exe sync "ABSOLUTE_HOME" whale1` are the only supported targets. The target must match the active config.
- `WhaleHistory.exe recover "ABSOLUTE_HOME"` requests conditional rollback of an interrupted AI Whale sync in this home. Completed jobs are left intact. A pending job belonging to a different application must be recovered there.

Use an isolated disposable home when testing. Each command above returns one JSON object. Success has exit code 0 and `ok: true`. A nonzero exit or invalid output must block launch. A busy result may indicate an unavailable rollout or a held lock. Wait for local writers to finish before retrying. Never kill the helper during an update.

## M2 host protocol

The launcher uses `sync-progress "ABSOLUTE_HOME" openai|whale1` and `recover-progress "ABSOLUTE_HOME"` with redirected pipes. Each stdout line is a JSON object. The final line is the same summary as before. Earlier lines carry a `phase` and nonnegative `done` and `total` counters. Known phases are `scan`, `plan`, `backup`, `sync`, `index`, `verify` and `recover`. A zero total means that only the phase is available. Stages with no work can be skipped.

The worker also sends `{"phase":"guard"}` at write boundaries. The host rechecks desktop process identity and the intended operation before replying with one flushed `ok` line. Any other reply or a closed pipe stops further writes. An interrupted job may require explicit recovery. Never approve all requests automatically in production.

Locked or changed rollout files stop the update before the index commits. The worker rechecks backup space using the selected headers, database files and largest replacement. A `space` result includes a byte deficit in `shortfall`. It verifies the hashes of changed files and final images of touched index rows before marking the journal complete. Recovery compensates only matching changes. A pending journal blocks the next switch, including after a failed recovery.

## Upstream source map

| Files here | Origin under upstream crates | Changes |
| --- | --- | --- |
| src/provider_sync.rs, src/sync_journal.rs | codex-plus-data/src | Full provider scan, SQLite and catalog repair, locks, backups, journals and conditional rollback. See adaptations below. |
| src/storage.rs, src/backup.rs, src/retention_state.rs | codex-plus-data/src | Relevant storage, validation and private file functions only. |
| src/codex_sqlite.rs, src/settings.rs, src/session_retention_guard.rs | codex-plus-core/src | Local database discovery, atomic writes and Windows path validation. Explicit local home only. No link following. |
| src/watcher.rs, src/windows_integration.rs | codex-plus-core/src | Windows process identities and lock ownership using the upstream checked snapshot and executable-name check from app_paths.rs. |
| src/main.rs, src/progress.rs, src/offsets.rs, tests/launcher.rs | AI Whale | Restricted command interface, guarded progress protocol, sanitized counters, offset-preserving metadata update and end-to-end fixtures. |

The launcher uses six-byte provider identifiers `openai` and `whale1`. Only the provider literal in session metadata is replaced. Other bytes, including whitespace, paginated body data and branch offsets, stay intact. A rollout with an unsupported header stays untouched and increments `preserved`. The selected SQLite provider still updates. The helper also counts `.jsonl.zst` files separately in `compressed`. Ordinary synchronization leaves these compressed files intact. The native paginated message store is reused and missing message text is never synthesized. The scan counts files and index changes, not verified conversation turns.

The catalog check recognizes a compressed counterpart and preserves existing rows when the preview or original path is missing. It avoids probing unknown external paths. Hidden, archived or explicitly non-user entries continue to be filtered. The helper checks links and rejects an external SQLite home. It ignores inherited database and home variables. It writes no diagnostic text containing paths or message content.

Upstream synchronization makes online SQLite copies, state backups, the original metadata lines and a recovery journal beneath `backups_state/provider-sync` before changes. The history helper omits the credential-bearing config from its backups. Retention applies only to marked AI Whale backups, keeping five completed backups and preserving pending jobs. The upstream tests use an equal-length provider in two switch fixtures.

## Build and test

Use Rust edition 2024 and a Windows x64 toolchain with a C compiler for SQLite and Zstandard. From this directory, run `cargo build --release --locked` and `cargo test --release --locked` before the launcher build. The executable is `target/release/WhaleHistory.exe`. The ignored upstream timing benchmark requires a separate explicit fixture and is not needed for correctness testing.

The local GNU build used Rust 1.100.1 x86_64-pc-windows-gnu and llvm-mingw 20261215 msvcrt x86_64. Put the Rust and llvm-mingw bin directories on PATH. Use Rust's LLD linker to keep the generated Windows import libraries compatible.

```powershell
$rustRoot = rustc --print sysroot
$env:CC = "x86_64-w64-mingw32-gcc.exe"
$env:AR = "x86_64-w64-mingw32-ar.exe"
$env:CARGO_TARGET_X86_64_PC_WINDOWS_GNU_LINKER = Join-Path $rustRoot 'lib/rustlib/x86_64-pc-windows-gnu/bin/rust-lld.exe'
$env:RUSTFLAGS = "-Clink-self-contained=yes -Clinker-flavor=ld.lld --remap-path-prefix=$env:USERPROFILE=/build"
$env:CFLAGS = "-ffile-prefix-map=$env:USERPROFILE=/build"
cargo build --locked --release
cargo test --locked --release
```
