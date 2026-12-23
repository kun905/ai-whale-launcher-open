// SPDX-License-Identifier: AGPL-3.0-only
// Copyright 2026 AI Whale contributors.
use std::{fs, path::{Path, PathBuf}, process::Command};
use rusqlite::Connection;
use serde_json::{Value, json};

const RELAY: &str = "model_provider = \"whale1\"\n[model_providers.whale1]\nname = \"AI Whale\"\n";
const THREAD: &str = "01a01579-4a5d-77e3-89c0-751d38ad21fa";
const HEADER: &str = r#"{"type":"session_meta", "payload" : {"cwd":"C:/中 文","id":"01a01579-4a5d-77e3-89c0-751d38ad21fa","history_mode":"paginated","model_provider" : "openai"} }"#;
const BODY: &str = "{\"type\":\"event_msg\",\"payload\":{\"type\":\"user_message\",\"text\":\"fixture-openai-question\"}}\n{\"type\":\"event_msg\",\"payload\":{\"type\":\"agent_message\",\"text\":\"fixture-openai-answer\"}}\n";
const APPEND: &str = "{\"type\":\"event_msg\",\"payload\":{\"type\":\"agent_message\",\"text\":\"another-answer\"}}\n";

struct Fixture {
    _tmp: tempfile::TempDir,
    home: PathBuf,
    parent: PathBuf,
    original: String,
}

impl Fixture {
    fn new() -> Self {
        let tmp = tempfile::tempdir().unwrap();
        let home = tmp.path().join("测试 目录");
        fs::create_dir_all(home.join("sessions")).unwrap();
        let parent = home.join(format!("sessions/rollout-{THREAD}.jsonl"));
        let original = format!("{HEADER}\r\n{BODY}");
        fs::write(&parent, &original).unwrap();
        fs::write(home.join("config.toml"), RELAY).unwrap();
        fs::write(home.join("session_index.jsonl"), "original index\n").unwrap();
        fs::write(home.join(".codex-global-state.json"), "{}").unwrap();
        fs::write(home.join("auth.json"), "fixture-private").unwrap();
        let db = Connection::open(home.join("state_5.sqlite")).unwrap();
        db.execute_batch("CREATE TABLE threads (id TEXT PRIMARY KEY, model_provider TEXT, title TEXT);
            CREATE TABLE thread_spawn_edges(parent_thread_id TEXT,child_thread_id TEXT);").unwrap();
        db.execute("INSERT INTO threads VALUES (?1,'openai','title')", [THREAD]).unwrap();
        Self { _tmp: tmp, home, parent, original }
    }

    fn provider(&self) -> String {
        Connection::open(self.home.join("state_5.sqlite")).unwrap()
            .query_row("SELECT model_provider FROM threads WHERE id=?1", [THREAD], |row| row.get(0)).unwrap()
    }

    fn backup(&self) -> PathBuf {
        self.home.join("backups_state/provider-sync").read_dir().unwrap().next().unwrap().unwrap().path()
    }
}

#[test]
fn preflight_respects_live_legacy_owner_without_mutating_the_lock() {
    let f = Fixture::new();
    let lock = f.home.join("tmp/provider-sync.lock");
    fs::create_dir_all(&lock).unwrap();
    let owner = json!({"pid":std::process::id(), "startedAt":u64::MAX}).to_string();
    fs::write(lock.join("owner.json"), &owner).unwrap();
    call(&f.home, "status", None, "busy");
    assert_eq!(fs::read_to_string(lock.join("owner.json")).unwrap(), owner);
    assert!(!f.home.join("tmp/provider-sync.lifecycle.lock").exists());
    assert_eq!(f.provider(), "openai");
}

fn call(home: &Path, action: &str, provider: Option<&str>, expected: &str) -> Value {
    let mut cmd = Command::new(env!("CARGO_BIN_EXE_WhaleHistory"));
    cmd.env("CODEX_HOME", home.join("ignored-default"))
        .env("CODEX_SQLITE_HOME",home.join("ignored-sqlite"))
        .arg(action).arg(home);
    if let Some(id) = provider { cmd.arg(id); }
    let out = cmd.output().unwrap();
    assert!(out.stderr.is_empty());
    let raw = std::str::from_utf8(&out.stdout).unwrap();
    assert_eq!(raw.lines().count(), 1);
    assert!(!raw.contains("fixture-") && !raw.contains(THREAD) && !raw.contains("测试"));
    let summary: Value = serde_json::from_str(raw).unwrap();
    assert_eq!(summary["code"], expected, "{summary}");
    assert_eq!(summary["ok"], out.status.success());
    summary
}

// Simulate the desktop host at real, synchronous write boundaries. The child
// sees only the disposable fixture. Even a failed job must redact its output.
fn interactive(
    f: &Fixture,
    action: &str,
    expected: &str,
    mut permit: impl FnMut(&str) -> bool,
) -> Vec<String> {
    use std::io::{BufRead, BufReader, Write};
    use std::process::Stdio;
    let mut cmd = Command::new(env!("CARGO_BIN_EXE_WhaleHistory"));
    cmd.arg(action).arg(&f.home).env("CODEX_HOME", f.home.join("ignored-default"));
    if action == "sync-progress" {
        cmd.arg("whale1");
    }
    let mut child = cmd.stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::piped()).spawn().unwrap();
    let mut input = child.stdin.take().unwrap();
    let mut phases = Vec::<String>::new();
    let mut denied = false;
    let mut finished = false;
    for line in BufReader::new(child.stdout.take().unwrap()).lines() {
        let line = line.unwrap();
        assert!(!finished && line.len() < 4096);
        assert!(!line.contains("fixture-") && !line.contains(THREAD) && !line.contains("测试"));
        let event: Value = serde_json::from_str(&line).unwrap();
        match event["phase"].as_str() {
            Some("guard") => {
                assert!(!denied, "a denied worker may not seek another grant");
                denied = !permit(phases.last().map(String::as_str).unwrap_or("start"));
                input.write_all(if denied { b"stop\r\n" } else { b"ok\r\n" }).unwrap();
                input.flush().unwrap();
            }
            Some(phase) => {
                assert!(!denied);
                assert!(event["done"].as_u64().unwrap() <= event["total"].as_u64().unwrap());
                if phases.last().is_none_or(|p| p != phase) {
                    phases.push(phase.into());
                }
            }
            None => {
                assert_eq!(event["code"], expected, "{event} {phases:?}");
                assert_eq!(event["pending"], expected == "pending");
                finished = true;
            }
        }
    }
    let output = child.wait_with_output().unwrap();
    assert!(finished && output.stderr.is_empty());
    assert_eq!(output.status.success(), matches!(expected, "synced" | "ready" | "recovered"));
    phases
}

#[test]
fn guarded_pipeline_reports_real_phases_and_skips_clean_work() {
    let f = Fixture::new();
    let phases = interactive(&f, "sync-progress", "synced", |_| true);
    assert_eq!(phases, ["scan", "plan", "backup", "sync", "index", "verify"]);
    assert_eq!(f.provider(), "whale1");
    let phases = interactive(&f, "sync-progress", "synced", |_| true);
    assert_eq!(phases, ["scan", "plan", "verify"]);
    assert!(interactive(&f, "recover-progress", "ready", |_| true).is_empty());
}

#[test]
fn refuses_unattended_or_denied_write_and_recovers_after_each_boundary() {
    let unattended = Fixture::new();
    let out = Command::new(env!("CARGO_BIN_EXE_WhaleHistory"))
        .arg("sync-progress").arg(&unattended.home).arg("whale1").output().unwrap();
    assert!(!out.status.success());
    assert!(String::from_utf8(out.stdout).unwrap().contains(r#""code":"guard""#));
    assert!(!unattended.home.join("backups_state").exists());
    for stop in ["start", "backup", "sync", "index", "verify"] {
        let f = Fixture::new();
        let pending = matches!(stop, "sync" | "index" | "verify");
        let expected = if pending { "pending" } else { "guard" };
        interactive(&f, "sync-progress", expected, |phase| phase != stop);
        assert_eq!(f.provider(), if stop == "verify" { "whale1" } else { "openai" });
        let partial = fs::read_to_string(&f.parent).unwrap();
        assert_eq!(partial.contains("whale1"), matches!(stop, "index" | "verify"));
        if pending {
            call(&f.home, "status", None, "pending");
            call(&f.home, "sync", Some("whale1"), "pending");
            fs::write(&f.parent, format!("{partial}{APPEND}")).unwrap();
            let sibling = f.home.join("sessions/rollout-new.jsonl");
            fs::write(&sibling, &f.original).unwrap();
            let db = Connection::open(f.home.join("state_5.sqlite")).unwrap();
            db.execute("INSERT INTO threads VALUES ('new','whale1','new')", []).unwrap();
            interactive(&f, "recover-progress", "pending", |_| false);
            assert_eq!(fs::read_to_string(&f.parent).unwrap(), format!("{partial}{APPEND}"));
            let phases = interactive(&f, "recover-progress", "recovered", |_| true);
            assert_eq!(phases, ["recover"]);
            assert_eq!(fs::read_to_string(&f.parent).unwrap(), format!("{}{APPEND}", f.original));
            assert_eq!(fs::read_to_string(sibling).unwrap(), f.original);
            assert_eq!(db.query_row("SELECT model_provider FROM threads WHERE id='new'", [],
                |r| r.get::<_,String>(0)).unwrap(), "whale1");
        } else {
            assert!(!f.home.join("backups_state").exists());
            assert_eq!(partial, f.original);
        }
        call(&f.home, "status", None, "ready");
        assert_eq!(f.provider(), "openai");
    }
}

#[test]
fn exclusive_file_lock_before_scan_or_rewrite_never_commits_an_index_change() {
    use std::os::windows::fs::OpenOptionsExt;
    for stop in ["start", "backup", "sync"] {
        let f = Fixture::new();
        let mut held = None;
        interactive(&f, "sync-progress", "busy", |phase| {
            if stop == phase && held.is_none() {
                held = Some(fs::OpenOptions::new().read(true).share_mode(0).open(&f.parent).unwrap());
            }
            true
        });
        assert!(held.is_some());
        drop(held);
        assert_eq!(f.provider(), "openai");
        assert_eq!(fs::read_to_string(&f.parent).unwrap(), f.original);
        call(&f.home, "status", None, "ready");
    }
}

#[test]
fn index_failure_restores_headers_before_reporting_failure() {
    let f = Fixture::new();
    let db = Connection::open(f.home.join("state_5.sqlite")).unwrap();
    db.execute_batch("CREATE TRIGGER denied BEFORE UPDATE ON threads
        BEGIN SELECT RAISE(ABORT, 'fixture-write-denied'); END;").unwrap();
    let phases = interactive(&f, "sync-progress", "failed", |_| true);
    assert_eq!(phases.last().unwrap(), "recover");
    assert_eq!(f.provider(), "openai");
    assert_eq!(fs::read_to_string(&f.parent).unwrap(), f.original);
    call(&f.home, "status", None, "ready");
}

#[test]
fn changed_index_during_verification_stays_blocked_until_conflict_is_resolved() {
    let f = Fixture::new();
    let db = Connection::open(f.home.join("state_5.sqlite")).unwrap();
    interactive(&f, "sync-progress", "pending", |phase| {
        if phase == "verify" {
            db.execute("UPDATE threads SET model_provider='other',title='edited'", []).unwrap();
        }
        true
    });
    assert_eq!(f.provider(), "other");
    interactive(&f, "recover-progress", "pending", |_| true);
    assert_eq!(f.provider(), "other");
    call(&f.home, "status", None, "pending");
    db.execute("UPDATE threads SET model_provider='whale1'", []).unwrap();
    interactive(&f, "recover-progress", "recovered", |_| true);
    assert_eq!(f.provider(), "openai");
    assert_eq!(db.query_row("SELECT title FROM threads", [], |r| r.get::<_,String>(0)).unwrap(), "edited");
}

#[test]
fn switches_in_place_without_moving_branch_boundaries_or_paginated_data() {
    let f = Fixture::new();
    let child = f.home.join("archived_sessions/rollout-child.jsonl");
    fs::create_dir_all(child.parent().unwrap()).unwrap();
    let child_header = json!({"type":"session_meta","payload":{
        "id":"child","model_provider":"openai","history_mode":"paginated",
        "history_base":{"thread_id":THREAD,"end_byte_offset":f.original.len(),"end_ordinal_exclusive":3}
    }});
    let child_text = format!("{child_header}\n{BODY}");
    fs::write(&child, &child_text).unwrap();
    let pages = f.home.join("thread_history_1.sqlite");
    let db = Connection::open(&pages).unwrap();
    db.execute_batch("CREATE TABLE pages(id TEXT,ordinal INTEGER,body TEXT);
        INSERT INTO pages VALUES ('parent',1,'question'),('parent',2,'answer'),('child',3,'reply')").unwrap();
    drop(db);
    let original_db = fs::read(&pages).unwrap();
    let r = call(&f.home, "sync", Some("whale1"), "synced");
    assert_eq!((r["scanned"].as_u64(),r["changed"].as_u64()),(Some(2),Some(2)));
    assert_eq!(r["backup"],true);
    assert_eq!(r["preserved"],0);
    assert_eq!(f.provider(),"whale1");
    let actual = fs::read_to_string(&f.parent).unwrap();
    assert_eq!(actual,f.original.replacen("\"openai\"","\"whale1\"",1));
    assert_eq!(actual.len(), f.original.len());
    assert_eq!(fs::read_to_string(&child).unwrap(),child_text.replacen("\"openai\"","\"whale1\"",1));
    assert_eq!(fs::read(&pages).unwrap(),original_db);
    assert_eq!(fs::read_to_string(f.home.join("session_index.jsonl")).unwrap(),"original index\n");
    assert_eq!(fs::read_to_string(f.home.join("auth.json")).unwrap(),"fixture-private");
    let backup = f.backup();
    assert!(!backup.join("auth.json").exists() && !backup.join("config.toml").exists());
    assert!(backup.join("db/state_5.sqlite").is_file());
    assert!(backup.join(".codex-global-state.json").is_file());
    assert_eq!(call(&f.home, "sync", Some("whale1"), "synced")["changed"],0);
    call(&f.home, "recover", None, "ready");
    assert_eq!(f.provider(),"whale1");
    fs::write(&f.parent, format!("{actual}{APPEND}")).unwrap();
    fs::write(f.home.join("config.toml"), "").unwrap();
    call(&f.home, "sync", Some("openai"), "synced");
    assert_eq!(f.provider(),"openai");
    assert_eq!(fs::read_to_string(f.parent).unwrap(),format!("{}{APPEND}",f.original));
    assert_eq!(fs::read_to_string(child).unwrap(),child_text);
    assert_eq!(fs::read(pages).unwrap(),original_db);
}

#[test]
fn leaves_non_equivalent_and_compressed_headers_alone_and_updates_sqlite() {
    let f = Fixture::new();
    let old = f.original.replacen("\"openai\"","\"ai-whale\"",1);
    fs::write(&f.parent,&old).unwrap();
    let compressed = f.home.join("sessions/rollout-extra.jsonl.zst");
    let zst = zstd::stream::encode_all(old.as_bytes(),1).unwrap();
    fs::write(&compressed,&zst).unwrap();
    let r = call(&f.home, "sync", Some("whale1"), "synced");
    assert_eq!(r["preserved"],1);
    assert_eq!(r["compressed"],1);
    assert_eq!(r["changed"],0);
    assert_eq!(f.provider(),"whale1");
    assert_eq!(fs::read_to_string(&f.parent).unwrap(),old);
    assert_eq!(fs::read(compressed).unwrap(),zst);
}

#[test]
fn compensates_incomplete_journal_and_keeps_appended_reply() {
    let f = Fixture::new();
    call(&f.home,"sync",Some("whale1"),"synced");
    let path = f.backup().join("recovery-journal.json");
    let mut journal: Value = serde_json::from_slice(&fs::read(&path).unwrap()).unwrap();
    // Simulate a crash between the durable data commits and journal.complete().
    journal["state"] = json!("prepared");
    fs::write(path, serde_json::to_vec(&journal).unwrap()).unwrap();
    let updated = fs::read_to_string(&f.parent).unwrap();
    fs::write(&f.parent,format!("{updated}{APPEND}")).unwrap();
    assert_eq!(call(&f.home,"status",None,"pending")["pending"],true);
    call(&f.home,"sync",Some("whale1"),"pending");
    call(&f.home,"recover",None,"recovered");
    assert_eq!(f.provider(),"openai");
    assert_eq!(fs::read_to_string(f.parent).unwrap(),format!("{}{APPEND}",f.original));
    assert_eq!(fs::read_to_string(f.home.join("config.toml")).unwrap(),RELAY);
    call(&f.home,"status",None,"ready");
}

#[test]
fn refuses_other_providers_relative_homes_external_db_and_hardlinked_state() {
    let f = Fixture::new();
    call(&f.home,"sync",Some("unlisted"),"invalid");
    call(&f.home,"sync",Some("openai"),"invalid");
    call(Path::new("relative-path"),"status",None,"invalid");
    fs::write(f.home.join("config.toml"),format!("sqlite_home=\"../other\"\n{RELAY}")).unwrap();
    call(&f.home,"sync",Some("whale1"),"invalid");
    fs::write(f.home.join("config.toml"),RELAY).unwrap();
    fs::hard_link(f.home.join("state_5.sqlite"),f.home.join("other.sqlite")).unwrap();
    call(&f.home,"sync",Some("whale1"),"invalid");
    assert_eq!(f.provider(),"openai");
    assert_eq!(fs::read_to_string(f.parent).unwrap(),f.original);
    assert!(!f.home.join("backups_state").exists());
}

#[test]
fn preserves_existing_catalog_when_rollout_path_or_preview_is_unavailable() {
    let f = Fixture::new();
    let db = Connection::open(f.home.join("state_5.sqlite")).unwrap();
    db.execute_batch("ALTER TABLE threads ADD COLUMN rollout_path TEXT;
        ALTER TABLE threads ADD COLUMN preview TEXT;
        ALTER TABLE threads ADD COLUMN archived INTEGER DEFAULT 0;
        UPDATE threads SET rollout_path='sessions/rollout-stale-reference.jsonl',preview='kept';
        INSERT INTO threads(id,model_provider,rollout_path,preview) VALUES
            ('missing-preview','openai','sessions/rollout-extra.jsonl',NULL),
            ('compressed','openai','sessions/rollout-extra.jsonl','compressed history'),
            ('never-visible','openai','sessions/missing.jsonl','no local data'),
            ('external','openai','../other/rollout-fake.jsonl','not in this home');
        CREATE TABLE local_thread_catalog(
            host_id TEXT, thread_id TEXT, display_title TEXT,
            source_created_at REAL, source_updated_at REAL,
            cwd TEXT, source_kind TEXT, source_detail TEXT,
            model_provider TEXT, git_branch TEXT, observation_sequence INTEGER,
            missing_candidate INTEGER DEFAULT 0, thread_source TEXT,
            PRIMARY KEY(host_id,thread_id));
        CREATE TABLE local_thread_catalog_hosts(host_id TEXT PRIMARY KEY,host_kind TEXT);
        INSERT INTO local_thread_catalog_hosts VALUES ('local','local');
        CREATE TABLE local_thread_catalog_metadata(id INTEGER PRIMARY KEY,catalog_revision INTEGER DEFAULT 0);
        INSERT INTO local_thread_catalog_metadata VALUES(1,0);
        INSERT INTO local_thread_catalog(host_id,thread_id,model_provider,observation_sequence,thread_source)
            SELECT 'local',id,'openai',1,'user' FROM threads WHERE id NOT IN('compressed','external','never-visible');").unwrap();
    let compressed = f.home.join("sessions/rollout-extra.jsonl.zst");
    fs::write(&compressed,zstd::stream::encode_all(f.original.as_bytes(),1).unwrap()).unwrap();
    let sibling = f.home.parent().unwrap().join("other");
    fs::create_dir(&sibling).unwrap();
    fs::write(sibling.join("rollout-fake.jsonl"), &f.original).unwrap();
    call(&f.home,"sync",Some("whale1"),"synced");
    let ids: Vec<String> = db.prepare("SELECT thread_id FROM local_thread_catalog ORDER BY thread_id").unwrap()
        .query_map([],|row| row.get(0)).unwrap().map(Result::unwrap).collect();
    assert_eq!(ids, vec![THREAD,"compressed","missing-preview"]);
}
