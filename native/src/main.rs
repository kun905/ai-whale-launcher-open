// SPDX-License-Identifier: AGPL-3.0-only
// Copyright 2026 AI Whale contributors. Windows-only launcher helper.
#![allow(non_snake_case)]
extern crate self as codex_plus_core;

mod backup;
mod offsets;
mod codex_sqlite;
mod progress;
#[allow(dead_code)]
mod provider_sync;
mod retention_state;
mod session_retention_guard;
mod settings;
mod storage;
#[allow(dead_code)]
mod sync_journal;
mod watcher;
mod windows_integration;

use anyhow::{Context, ensure};
use provider_sync::{ProviderSyncStatus, pending_recovery_journal};
use serde::Serialize;
use std::{ffi::OsString, fs, path::Path, process::ExitCode};

// All production calls below supply an explicit home. Never fall back to a user
// profile if a new upstream code path accidentally asks for the default location.
mod codex_home {
    pub fn default_codex_home_dir() -> std::path::PathBuf {
        panic!("explicit home required")
    }
}

// Discard upstream diagnostics. The launcher receives only the summary below.
mod diagnostic_log {
    pub fn append_diagnostic_log(_: &str, _: serde_json::Value) -> std::io::Result<()> {
        Ok(())
    }
}

#[derive(Default, Serialize)]
struct Summary {
    ok: bool,
    code: &'static str,
    scanned: usize,
    changed: usize,
    rows: usize,
    locked: usize,
    missing: usize,
    compressed: usize,
    preserved: usize,
    pending: bool,
    backup: bool,
    encrypted: bool,
    #[serde(skip_serializing_if = "is_zero")]
    shortfall: u64,
}

fn is_zero(bytes: &u64) -> bool { *bytes == 0 }

impl Summary {
    fn fail(code: &'static str) -> Self {
        Self { code, ..Default::default() }
    }
}

// Refuse reparse points, undeclared SQLite roots and hard-linked databases.
// Do not open a session while counting files (the upstream scanner handles locks).
fn check_tree(dir: &Path, sessions: bool, depth: usize) -> anyhow::Result<usize> {
    ensure!(depth < 96);
    let mut compressed = 0;
    for item in fs::read_dir(dir)? {
        let item = item?;
        let info = item.metadata()?;
        ensure!(!retention_state::metadata_is_link(&info));
        if info.is_dir() {
            compressed += check_tree(&item.path(), sessions, depth + 1)?;
        } else {
            ensure!(info.is_file());
            let name = item.file_name();
            let name = name.to_string_lossy();
            if sessions && name.starts_with("rollout-") && name.ends_with(".jsonl.zst") {
                compressed += 1;
            }
            if !sessions && (name.contains(".sqlite") || name.contains(".db")) {
                single_file(&item.path())?;
            }
        }
    }
    Ok(compressed)
}

fn single_file(path: &Path) -> anyhow::Result<()> {
    use std::os::windows::io::AsRawHandle;
    use windows::Win32::Foundation::HANDLE;
    use windows::Win32::Storage::FileSystem::{
        BY_HANDLE_FILE_INFORMATION, GetFileInformationByHandle,
    };
    let file = fs::File::open(path)?;
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    unsafe { GetFileInformationByHandle(HANDLE(file.as_raw_handle()), &mut info)? };
    ensure!(info.nNumberOfLinks == 1);
    Ok(())
}

fn inspect_home(home: &Path) -> anyhow::Result<usize> {
    session_retention_guard::validate_local_directory(home)?;
    ensure!(home.file_name().is_some());
    for name in [
        "config.toml", ".codex-global-state.json", ".codex-global-state.json.bak",
        "state_5.sqlite", "state_5.sqlite-wal", "state_5.sqlite-shm", "state_5.sqlite-journal",
        "tmp/provider-sync.lifecycle.lock", "tmp/provider-sync.lock/owner.json",
        "tmp/provider-sync-tombstones.json",
    ] {
        let path = home.join(name);
        if retention_state::checked_entry(&path, false)?.is_some() {
            single_file(&path)?;
        }
    }
    let mut compressed = 0;
    for name in ["sessions", "archived_sessions", "sqlite", "backups_state/provider-sync"] {
        let dir = home.join(name);
        if retention_state::checked_entry(&dir, true)?.is_some() {
            compressed += check_tree(&dir, name.ends_with("sessions"), 0)?;
        }
    }
    Ok(compressed)
}

fn check_config(home: &Path, provider: &str) -> anyhow::Result<()> {
    ensure!(matches!(provider, "openai" | "whale1"));
    let config = fs::read_to_string(home.join("config.toml"))?;
    let config = config.trim_start_matches('\u{feff}').parse::<toml::Table>()?;
    if let Some(sqlite) = config.get("sqlite_home") {
        let sqlite = Path::new(sqlite.as_str().context("invalid sqlite_home")?);
        ensure!(sqlite == home);
    }
    match config.get("model_provider") {
        Some(value) => ensure!(value.as_str() == Some(provider)),
        None => ensure!(provider == "openai"),
    };
    Ok(())
}

fn run(args: &[OsString]) -> anyhow::Result<Summary> {
    let [verb, directory, rest @ ..] = args else { anyhow::bail!("arguments") };
    let verb = verb.to_str().context("verb")?;
    let home = Path::new(directory);
    let (verb, enabled) = match verb {
        "sync-progress" => ("sync", true),
        "recover-progress" => ("recover", true),
        other => (other, false),
    };
    let progress = progress::LauncherProgress { enabled, ..Default::default() };
    let provider = match (verb, rest) {
        ("sync", [name]) => name.to_str().context("provider")?,
        ("status" | "recover", []) => "",
        _ => anyhow::bail!("arguments"),
    };
    let compressed = inspect_home(home)?;
    let mut summary = Summary { compressed, ..Default::default() };
    if let Some(path) = pending_recovery_journal(home) {
        summary.code = "pending";
        summary.pending = true;
        if verb == "recover" && path.file_name().is_some_and(|name| name == "recovery-journal.json") {
            let backup = path.parent().context("backup")?;
            // Do not take over jobs started by a different installation/tool.
            let owned = fs::read(backup.join("metadata.json")).ok()
                .and_then(|bytes| serde_json::from_slice::<serde_json::Value>(&bytes).ok())
                .is_some_and(|v| v["aiWhaleHistory"].as_bool() == Some(true));
            if owned {
                progress.event("recover", 0, 0);
            }
            let recovered = owned && progress.check().is_ok()
                && provider_sync::recover_with_guard(home, backup, &|| progress.check())
                .is_ok_and(|r| r.completed && r.remaining_rollout_files == 0);
            summary.pending = pending_recovery_journal(home).is_some();
            if recovered && !summary.pending {
                summary.code = "recovered";
                summary.ok = true;
            }
        }
        return Ok(summary);
    }
    if verb != "sync" {
        // Do not let a second manager's live (or indeterminate) owner reach
        // the host's configuration commit. Acquisition still checks again.
        use provider_sync::ProviderSyncLockState::{Held, Indeterminate};
        if matches!(provider_sync::inspect_provider_sync_lock(Some(home)), Held { .. } | Indeterminate) {
            return Ok(Summary::fail("busy"));
        }
        summary.ok = true;
        summary.code = "ready";
        return Ok(summary);
    }

    check_config(home, provider)?;
    if progress.check().is_err() {
        return Ok(Summary::fail("guard"));
    }
    let result = provider_sync::run_guarded_sync(home, provider, &progress);
    summary.pending = pending_recovery_journal(home).is_some();
    summary.scanned = result.repair_audit.scanned_rollout_files;
    summary.changed = result.changed_session_files;
    summary.preserved = result.repair_audit.preserved_rollout_files;
    summary.rows = result.sqlite_rows_updated;
    summary.locked = result.skipped_locked_rollout_files.len();
    summary.missing = result.repair_audit.catalog_only_without_recovery_source;
    summary.backup = result.backup_dir.is_some();
    summary.encrypted = result.encrypted_content_warning.is_some();
    summary.shortfall = result.space_shortfall;
    summary.code = match result.status {
        _ if summary.pending => "pending",
        _ if progress.stopped.get() => "guard",
        _ if summary.shortfall > 0 => "space",
        _ if summary.locked != 0 => "busy",
        ProviderSyncStatus::Synced => "synced",
        ProviderSyncStatus::Skipped if result.message.starts_with("Provider sync lock exists") => "busy",
        ProviderSyncStatus::Skipped => "skipped",
        ProviderSyncStatus::PartialFailure => "partial",
        _ => "failed",
    };
    summary.ok = summary.code == "synced";
    Ok(summary)
}

fn main() -> ExitCode {
    std::panic::set_hook(Box::new(|_| {}));
    let result = std::panic::catch_unwind(|| run(&std::env::args_os().skip(1).collect::<Vec<_>>()));
    let summary = match result {
        Ok(Ok(value)) => value,
        Ok(Err(_)) => Summary::fail("invalid"),
        Err(_) => Summary::fail("failed"),
    };
    println!("{}", serde_json::to_string(&summary).unwrap());
    if summary.ok { ExitCode::SUCCESS } else { ExitCode::FAILURE }
}
