// SPDX-License-Identifier: AGPL-3.0-only
// Copyright 2026 AI Whale contributors.
//! The launcher owns process identity and cancellation checks. A lost pipe or
//! negative reply revokes permission for the rest of the job, including rollback.
use crate::provider_sync::{ProviderSyncProgress, ProviderSyncProgressPhase as Phase};
use std::{cell::Cell, io::{self, BufRead, Read, Write}};

#[derive(Default)]
pub(crate) struct LauncherProgress {
    pub enabled: bool,
    pub stopped: Cell<bool>,
}

impl LauncherProgress {
    pub fn event(&self, phase: &'static str, done: usize, total: usize) {
        if !self.enabled || self.stopped.get() {
            return;
        }
        let mut out = io::stdout().lock();
        if writeln!(out, r#"{{"phase":"{phase}","done":{done},"total":{total}}}"#)
            .and_then(|_| out.flush()).is_err()
        {
            self.stopped.set(true);
        }
    }

    pub fn report(&self, p: ProviderSyncProgress) {
        match p.phase {
            Phase::Scanning => self.event("scan", p.scanned_rollout_files, p.total_rollout_files),
            Phase::Planning => self.event("plan", 0, 0),
            Phase::BackingUp => self.event("backup", 0, 0),
            Phase::Rewriting => self.event("sync", p.applied_rewrite_files, p.planned_rewrite_files),
            Phase::UpdatingIndexes => self.event("index", 0, 0),
            Phase::Verifying => self.event("verify", 0, 0),
            Phase::RollingBack => self.event("recover", 0, 0),
            Phase::Complete => {} // The final, checked summary signals completion.
        }
    }

    pub fn check(&self) -> anyhow::Result<()> {
        if self.enabled && (self.stopped.get() || !approved().unwrap_or(false)) {
            self.stopped.set(true);
            anyhow::bail!("launcher stopped the operation");
        }
        Ok(())
    }
}

fn approved() -> io::Result<bool> {
    {
        let mut out = io::stdout().lock();
        out.write_all(b"{\"phase\":\"guard\"}\n")?;
        out.flush()?;
    }
    let mut line = String::new();
    io::stdin().lock().take(16).read_line(&mut line)?;
    Ok(matches!(line.trim_start_matches('\u{feff}'), "ok\n" | "ok\r\n"))
}
