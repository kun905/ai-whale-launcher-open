// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from CodexPlusPlus 65938ce by AI Whale. See ../README.md.
use std::ffi::OsStr;
use std::fs;
use std::io::ErrorKind;
use std::path::{Path, PathBuf};

use anyhow::{Context, ensure};
use rusqlite::{Connection, OpenFlags};

use crate::session_retention_guard::{metadata_is_link, validate_local_directory};

/// 读取已打开 SQLite 文件的稳定身份。
/// 采集期间源文件可能被替换或轮转，路径和创建时间不足以区分，优先使用系统文件身份。
pub fn opened_file_identity(file: &fs::File) -> std::io::Result<(u64, u64)> {
    #[cfg(windows)]
    {
        use std::os::windows::io::AsRawHandle;
        use windows::Win32::Foundation::HANDLE;
        use windows::Win32::Storage::FileSystem::{
            BY_HANDLE_FILE_INFORMATION, GetFileInformationByHandle,
        };

        let mut info = BY_HANDLE_FILE_INFORMATION::default();
        unsafe {
            GetFileInformationByHandle(HANDLE(file.as_raw_handle()), &mut info)
                .map_err(|_| std::io::Error::last_os_error())?;
        }
        Ok((
            u64::from(info.dwVolumeSerialNumber),
            (u64::from(info.nFileIndexHigh) << 32) | u64::from(info.nFileIndexLow),
        ))
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::MetadataExt;
        let metadata = file.metadata()?;
        Ok((metadata.dev(), metadata.ino()))
    }
    #[cfg(not(any(windows, unix)))]
    {
        let _ = file;
        Err(std::io::Error::new(
            std::io::ErrorKind::Unsupported,
            "opened file identity is unavailable on this platform",
        ))
    }
}

pub fn codex_session_db_paths_from_home(home: &Path) -> Vec<PathBuf> {
    let sqlite_home = resolve_sqlite_home_home_or_default(home);
    codex_session_db_paths_in_home(&sqlite_home)
}


/// 保留原有 UI 发现逻辑；自动维护使用此完整、失败即退出的只读探测。
pub fn checked_session_db_paths_from_home(home: &Path) -> anyhow::Result<Vec<PathBuf>> {
    validate_local_directory(home)?;
    let mut homes = vec![home.to_path_buf()];
    let config = home.join("config.toml");
    if let Some(metadata) = checked_metadata(&config)? {
        ensure!(metadata.is_file(), "Codex config.toml must be a regular file");
        let config = fs::read_to_string(config)?;
        let config = config
            .trim_start_matches('\u{feff}')
            .parse::<toml_edit::DocumentMut>()
            .map_err(|_| anyhow::anyhow!("cannot parse Codex config.toml for SQLite discovery"))?;
        if let Some(item) = config.get("sqlite_home") {
            homes.push(PathBuf::from(item.as_str().context("invalid sqlite_home")?));
        }
    }

    let mut directories = std::collections::BTreeMap::new();
    for home in homes {
        validate_local_directory(&home)?;
        let sqlite = home.join("sqlite");
        if checked_metadata(&sqlite)?.is_some() {
            validate_local_directory(&sqlite)?;
            directories.entry(fs::canonicalize(&sqlite)?).or_insert(sqlite);
        }
        directories.entry(fs::canonicalize(&home)?).or_insert(home);
    }

    let mut paths = Vec::new();
    let mut identities = std::collections::HashSet::new();
    for directory in directories.into_values() {
        for entry in fs::read_dir(&directory)
            .with_context(|| format!("cannot enumerate SQLite directory {}", directory.display()))?
        {
            let path = entry?.path();
            if !path
                .extension()
                .and_then(OsStr::to_str)
                .is_some_and(|extension| {
                    ["db", "sqlite", "sqlite3"]
                        .iter()
                        .any(|expected| extension.eq_ignore_ascii_case(expected))
                })
            {
                continue;
            }
            let metadata = checked_metadata(&path)?.context("SQLite candidate disappeared")?;
            ensure!(
                metadata.is_file() && metadata.len() > 0,
                "invalid SQLite candidate: {}",
                path.display()
            );
            for suffix in ["-wal", "-shm", "-journal"] {
                let mut name = path.file_name().expect("candidate file name").to_os_string();
                name.push(suffix);
                if let Some(metadata) = checked_metadata(&path.with_file_name(name))? {
                    ensure!(metadata.is_file(), "invalid SQLite sidecar for {}", path.display());
                }
            }
            let file = fs::File::open(&path)?;
            ensure!(
                identities.insert(opened_file_identity(&file)?),
                "ambiguous SQLite aliases: {}",
                path.display()
            );
            let has_session_table = || -> rusqlite::Result<bool> {
                let db = Connection::open_with_flags(
                    &path,
                    OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NOFOLLOW,
                )?;
                db.busy_timeout(std::time::Duration::ZERO)?;
                db.query_row(
                    "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type = 'table' \
                     AND name IN ('threads', 'automation_runs', 'inbox_items'))",
                    [],
                    |row| row.get(0),
                )
            };
            if has_session_table()
                .with_context(|| format!("cannot probe SQLite schema {}", path.display()))?
            {
                paths.push(path);
            }
        }
    }
    paths.sort_unstable();
    Ok(paths)
}

fn checked_metadata(path: &Path) -> anyhow::Result<Option<fs::Metadata>> {
    match fs::symlink_metadata(path) {
        Ok(metadata) => {
            ensure!(
                !metadata_is_link(&metadata),
                "linked SQLite path: {}",
                path.display()
            );
            Ok(Some(metadata))
        }
        Err(error) if error.kind() == ErrorKind::NotFound => Ok(None),
        Err(error) => Err(error).with_context(|| format!("cannot inspect {}", path.display())),
    }
}

pub(crate) fn codex_session_db_paths_in_home(home: &Path) -> Vec<PathBuf> {
    let mut paths = codex_sqlite_dir_session_dbs(home);
    let legacy = legacy_state_db_path(home);
    if !paths.iter().any(|path| path == &legacy) {
        paths.push(legacy);
    }
    paths
}

pub fn codex_thread_reference_db_paths_from_home(home: &Path) -> Vec<PathBuf> {
    let sqlite_home = resolve_sqlite_home_home_or_default(home);
    let mut paths = codex_sqlite_dir_thread_reference_dbs(&sqlite_home);
    let legacy = legacy_state_db_path(&sqlite_home);
    if !paths.iter().any(|path| path == &legacy) {
        paths.push(legacy);
    }
    paths
}


pub fn codex_sqlite_sidecar_paths(db_path: &Path) -> [PathBuf; 3] {
    [
        db_path.to_path_buf(),
        PathBuf::from(format!("{}-wal", db_path.to_string_lossy())),
        PathBuf::from(format!("{}-shm", db_path.to_string_lossy())),
    ]
}


pub(crate) fn resolve_sqlite_home_home_or_default(home: &Path) -> PathBuf {
    home.to_path_buf()
}

fn legacy_state_db_path(home: &Path) -> PathBuf {
    home.join("state_5.sqlite")
}

fn codex_sqlite_dir_session_dbs(home: &Path) -> Vec<PathBuf> {
    codex_sqlite_dir_dbs_with_tables(home, &["threads", "automation_runs", "inbox_items"])
}

fn codex_sqlite_dir_thread_reference_dbs(home: &Path) -> Vec<PathBuf> {
    codex_sqlite_dir_dbs_with_tables(
        home,
        &[
            "threads",
            "local_thread_catalog",
            "automation_runs",
            "inbox_items",
            "sessions",
            "messages",
            "thread_dynamic_tools",
            "thread_goals",
            "thread_spawn_edges",
            "stage1_outputs",
            "agent_job_items",
        ],
    )
}

fn codex_sqlite_dir_dbs_with_tables(home: &Path, tables: &[&str]) -> Vec<PathBuf> {
    let sqlite_dir = home.join("sqlite");
    let Ok(entries) = fs::read_dir(sqlite_dir) else {
        return Vec::new();
    };
    let mut candidates = entries
        .filter_map(Result::ok)
        .map(|entry| entry.path())
        .filter(|path| path.is_file())
        .filter(|path| is_sqlite_candidate(path))
        .filter(|path| has_any_table(path, tables))
        .collect::<Vec<_>>();
    sort_sqlite_candidates(&mut candidates);
    candidates
}

fn sort_sqlite_candidates(candidates: &mut [PathBuf]) {
    candidates.sort_by_key(|path| {
        (
            path.file_name()
                .map(|name| name != OsStr::new("codex-dev.db"))
                .unwrap_or(true),
            path.file_name().map(|name| name.to_os_string()),
        )
    });
}

fn is_sqlite_candidate(path: &Path) -> bool {
    matches!(
        path.extension().and_then(OsStr::to_str),
        Some("db") | Some("sqlite") | Some("sqlite3")
    )
}

fn has_any_table(path: &Path, tables: &[&str]) -> bool {
    tables.iter().any(|table| sqlite_has_table(path, table))
}

fn sqlite_has_table(path: &Path, table: &str) -> bool {
    let Ok(db) = Connection::open_with_flags(path, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)
    else {
        return false;
    };
    db.query_row(
        "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?1 LIMIT 1",
        [table],
        |_| Ok(()),
    )
    .is_ok()
}
