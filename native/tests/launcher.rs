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
