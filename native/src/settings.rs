// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from CodexPlusPlus 65938ce by AI Whale. See ../README.md.
use std::{fs::{self, File}, io::Write, path::{Path, PathBuf}};
use anyhow::Context;

// Unit tests inject a single Windows I/O failure after writing a temporary
// file. No switch, environment variable or fault path exists in production.
#[cfg(test)]
pub(crate) mod write_fault {
    use std::cell::Cell;
    thread_local! {
        static FAULT: Cell<Option<(usize, i32)>> = const { Cell::new(None) };
    }
    pub fn arm(skip: usize, code: i32) { FAULT.set(Some((skip, code))); }
    pub fn fired() -> bool { FAULT.get().is_none() }
    pub fn check() -> std::io::Result<()> {
        match FAULT.take() {
            Some((0, code)) => return Err(std::io::Error::from_raw_os_error(code)),
            Some((skip, code)) => FAULT.set(Some((skip - 1, code))),
            None => {}
        }
        Ok(())
    }
}

pub fn atomic_write(path: &Path, bytes: &[u8]) -> anyhow::Result<()> {
    atomic_write_with(path, |file| file.write_all(bytes))
}

/// 流式原子写入：内容由 `write_contents` 直接写进临时文件，调用方不必先把
/// 完整字节拼在内存里。大文件（如历史会话的 rollout JSONL）走这条路径。
pub fn atomic_write_with(
    path: &Path,
    write_contents: impl FnOnce(&mut File) -> std::io::Result<()>,
) -> anyhow::Result<()> {
    atomic_write_stream(path, write_contents, false)
}

pub(crate) fn atomic_write_stream(
    path: &Path,
    write_contents: impl FnOnce(&mut File) -> std::io::Result<()>,
    _preserve_windows_dacl: bool,
) -> anyhow::Result<()> {
    // The launcher never follows a link outside the selected Codex directory.
    crate::retention_state::checked_entry(path, false)?;
    let target = path;
    if let Some(parent) = target.parent() {
        fs::create_dir_all(parent)
            .with_context(|| format!("failed to create directory {}", parent.display()))?;
    }

    // 保留原文件权限：临时文件默认权限不一定和它一致。
    let existing_permissions = match fs::metadata(target) {
        Ok(metadata) => Some(metadata.permissions()),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => None,
        Err(error) => {
            return Err(error)
                .with_context(|| format!("failed to read permissions for {}", target.display()));
        }
    };
    let temp_path = temp_path_for(target);
    let mut options = fs::OpenOptions::new();
    options.write(true).create_new(true);
    #[cfg(unix)]
    if let Some(permissions) = &existing_permissions {
        use std::os::unix::fs::{OpenOptionsExt, PermissionsExt};
        options.mode(permissions.mode() & 0o600);
    }
    // 创建失败时临时路径不属于本次写入，不能进入下方的失败清理。
    let mut temp_file = options.open(&temp_path)
        .with_context(|| format!("failed to create temp file {}", temp_path.display()))?;
    let write_result = (|| -> std::io::Result<()> {
        #[cfg(windows)]
        if _preserve_windows_dacl && let Err(error) = copy_file_dacl(target, &temp_path) {
            use std::os::windows::io::AsRawHandle;
            use windows::Win32::Foundation::HANDLE;
            use windows::Win32::Storage::FileSystem::GetVolumeInformationByHandleW;

            // 只有卷明确不支持持久 ACL 时，才允许不复制权限。
            const FILE_PERSISTENT_ACLS: u32 = 0x0000_0008;
            let mut flags = 0;
            let volume = unsafe {
                GetVolumeInformationByHandleW(
                    HANDLE(temp_file.as_raw_handle()),
                    None,
                    None,
                    None,
                    Some(&mut flags),
                    None,
                )
            };
            if volume.is_err() || flags & FILE_PERSISTENT_ACLS != 0 {
                return Err(error);
            }
        }
        write_contents(&mut temp_file)?;
        temp_file.flush()?;
        #[cfg(test)]
        write_fault::check()?;
        if let Some(permissions) = existing_permissions {
            temp_file.set_permissions(permissions)?;
        }
        // rename 前必须落盘：只 flush 时内容可能还在页缓存里，断电或蓝屏后会留下
        // 已经替换成功、内容却全是 NUL 的 config.toml（#2450）。
        temp_file.sync_all()?;
        Ok(())
    })();
    drop(temp_file);
    if let Err(error) = write_result {
        let _ = fs::remove_file(&temp_path);
        return Err(error)
            .with_context(|| format!("failed to write temp file {}", temp_path.display()));
    }
    if let Err(error) = replace_file(&temp_path, target) {
        let _ = fs::remove_file(&temp_path);
        return Err(error).with_context(|| {
            format!(
                "failed to replace {} with {}",
                target.display(),
                temp_path.display()
            )
        });
    }
    Ok(())
}

#[cfg(windows)]
fn copy_file_dacl(source: &Path, target: &Path) -> std::io::Result<()> {
    use windows::Win32::Foundation::ERROR_INSUFFICIENT_BUFFER;
    use windows::Win32::Security::{
        DACL_SECURITY_INFORMATION, GetFileSecurityW, GetSecurityDescriptorControl,
        PROTECTED_DACL_SECURITY_INFORMATION, PSECURITY_DESCRIPTOR, SE_DACL_PROTECTED,
        SetFileSecurityW, UNPROTECTED_DACL_SECURITY_INFORMATION,
    };
    use windows::core::HSTRING;

    let source = HSTRING::from(source);
    let target = HSTRING::from(target);
    let mut len = 0;
    // 先取安全描述符大小；用 DWORD 对齐的缓冲区接收自相对描述符。
    unsafe {
        if !GetFileSecurityW(
            &source,
            DACL_SECURITY_INFORMATION.0,
            PSECURITY_DESCRIPTOR::default(),
            0,
            &mut len,
        )
        .as_bool()
        {
            let error = std::io::Error::last_os_error();
            if error.raw_os_error() != Some(ERROR_INSUFFICIENT_BUFFER.0 as i32) {
                return Err(error);
            }
        }
        let mut storage = vec![0u32; (len as usize).div_ceil(std::mem::size_of::<u32>())];
        let descriptor = PSECURITY_DESCRIPTOR(storage.as_mut_ptr().cast());
        GetFileSecurityW(&source, DACL_SECURITY_INFORMATION.0, descriptor, len, &mut len)
            .ok()
            .map_err(std::io::Error::other)?;
        let (mut control, mut revision) = (0, 0);
        GetSecurityDescriptorControl(descriptor, &mut control, &mut revision)
            .map_err(std::io::Error::other)?;
        let inheritance = if control & SE_DACL_PROTECTED.0 != 0 {
            PROTECTED_DACL_SECURITY_INFORMATION
        } else {
            UNPROTECTED_DACL_SECURITY_INFORMATION
        };
        SetFileSecurityW(&target, DACL_SECURITY_INFORMATION | inheritance, descriptor)
            .ok()
            .map_err(std::io::Error::other)
    }
}

#[cfg(not(windows))]
fn replace_file(source: &Path, target: &Path) -> anyhow::Result<()> {
    fs::rename(source, target)?;
    Ok(())
}

#[cfg(windows)]
fn replace_file(source: &Path, target: &Path) -> anyhow::Result<()> {
    use std::os::windows::ffi::OsStrExt;
    use windows::Win32::Storage::FileSystem::{
        MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH, MoveFileExW,
    };
    use windows::core::PCWSTR;

    let source = source
        .as_os_str()
        .encode_wide()
        .chain(std::iter::once(0))
        .collect::<Vec<_>>();
    let target = target
        .as_os_str()
        .encode_wide()
        .chain(std::iter::once(0))
        .collect::<Vec<_>>();
    // Codex 客户端 / 杀毒软件可能短暂持有目标文件的读句柄，MoveFileExW 会以
    // ERROR_ACCESS_DENIED / ERROR_SHARING_VIOLATION 失败。一次失败就让整次
    // 供应商切换报错对用户表现为「无法切换和保存供应商」（#2601 / #2500 /
    // #2612）。短退避重试几次，仍失败再把错误上抛。
    let mut last_error = None;
    for attempt in 0..6 {
        match unsafe {
            MoveFileExW(
                PCWSTR(source.as_ptr()),
                PCWSTR(target.as_ptr()),
                MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
            )
        } {
            Ok(()) => return Ok(()),
            Err(error) => last_error = Some(error),
        }
        std::thread::sleep(std::time::Duration::from_millis(50 * (attempt + 1)));
    }
    Err(last_error
        .map(anyhow::Error::from)
        .unwrap_or_else(|| anyhow::anyhow!("替换文件失败")))
}

fn temp_path_for(path: &Path) -> PathBuf {
    static NEXT_TEMP_SEQ: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(1);
    let seq = NEXT_TEMP_SEQ.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
    let pid = std::process::id();
    let mut temp_path = path.to_path_buf();
    let extension = path.extension().and_then(|value| value.to_str());
    temp_path.set_extension(match extension {
        Some(extension) => format!("{extension}.{pid}.{seq}.tmp"),
        None => format!("{pid}.{seq}.tmp"),
    });
    temp_path
}
