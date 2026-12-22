// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from CodexPlusPlus 65938ce by AI Whale. See ../README.md.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ProcessInstanceState {
    NotRunning,
    Running {
        started_at_secs: Option<u64>,
        birth_id: Option<String>,
    },
    Unknown,
}

#[cfg(windows)]
pub fn inspect_process_instance(process_id: u32) -> ProcessInstanceState {
    if process_id == 0 {
        return ProcessInstanceState::NotRunning;
    }
    let Ok(processes) = crate::windows_integration::checked_process_snapshot() else {
        return ProcessInstanceState::Unknown;
    };
    if processes.is_empty() {
        return ProcessInstanceState::Unknown;
    }
    if !processes
        .iter()
        .any(|process| process.0 == process_id)
    {
        return ProcessInstanceState::NotRunning;
    }
    let birth_id = crate::windows_integration::process_birth_id(process_id);
    ProcessInstanceState::Running {
        started_at_secs: birth_id
            .and_then(crate::windows_integration::process_started_at_secs_from_birth_id),
        birth_id: birth_id.map(|birth_id| birth_id.to_string()),
    }
}

#[cfg(any(windows, test))]
pub(crate) fn is_windows_desktop_app_executable_name(name: &str) -> bool {
    // 小写 codex.exe 通常是独立 CLI，不据此阻塞清理或接管桌面应用。
    name == "Codex.exe"
        || name.eq_ignore_ascii_case("ChatGPT.exe")
        || name.eq_ignore_ascii_case("ChatGPT (Beta).exe")
}

pub fn find_session_index_cleanup_blocking_processes() -> Vec<u32> {
    crate::windows_integration::checked_process_snapshot().map(|processes|
        processes.into_iter()
            .filter(|(_, name)| is_windows_desktop_app_executable_name(name))
            .map(|(pid, _)| pid).collect()
    ).unwrap_or_else(|_| vec![std::process::id()])
}
