// SPDX-License-Identifier: AGPL-3.0-only
//! Local storage for the image helper. Do not follow links or surface OS paths in errors.
use std::fs::{self, File, OpenOptions};
use std::io::{self, Read, Write};
use std::os::windows::{ffi::OsStrExt, fs::OpenOptionsExt, io::AsRawHandle};
use std::path::{Path, PathBuf};
use uuid::Uuid;
use windows::Win32::Foundation::{BOOLEAN, HANDLE};
use windows::Win32::Storage::FileSystem::{
    BY_HANDLE_FILE_INFORMATION, DELETE, FILE_ATTRIBUTE_DIRECTORY, FILE_ATTRIBUTE_REPARSE_POINT,
    FILE_DISPOSITION_INFO, FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT,
    FILE_GENERIC_WRITE, FILE_LIST_DIRECTORY, FILE_READ_ATTRIBUTES, FILE_RENAME_INFO,
    FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE, FileDispositionInfo, FileRenameInfo,
    GetDriveTypeW, GetFileInformationByHandle, SetFileInformationByHandle,
};
use windows::core::PCWSTR;

fn valid_component(name: &str) -> bool {
    if name.is_empty() || name.ends_with([' ', '.'])
        || name.chars().any(|c| c.is_control() || ":*?\"<>|".contains(c))
    {
        return false;
    }
    let stem = name.split('.').next().unwrap_or_default().trim_end().to_ascii_uppercase();
    if matches!(stem.as_str(), "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$") {
        return false;
    }
    !["COM", "LPT"].iter().any(|prefix| {
        stem.strip_prefix(prefix).is_some_and(|s| {
            s.chars().count() == 1 && "0123456789¹²³".contains(s)
        })
    })
}

// Validate the spelling before Path::components can collapse dot segments.
fn local(path: &Path, folder: bool) -> Result<PathBuf, ()> {
    let text = path.to_str().ok_or(())?.replace('/', "\\");
    let bytes = text.as_bytes();
    if bytes.len() < 3 || !bytes[0].is_ascii_alphabetic() || &bytes[1..3] != b":\\" {
        return Err(());
    }
    let rest = &text[3..];
    let rest = if folder { rest.strip_suffix('\\').unwrap_or(rest) } else { rest };
    if (rest.is_empty() && (!folder || text.len() != 3))
        || (!rest.is_empty() && !rest.split('\\').all(valid_component))
    {
        return Err(());
    }
    let root = [bytes[0] as u16, b':' as u16, b'\\' as u16, 0];
    const DRIVE_FIXED: u32 = 3;
    if unsafe { GetDriveTypeW(PCWSTR(root.as_ptr())) } != DRIVE_FIXED {
        return Err(());
    }
    Ok(PathBuf::from(text))
}

// Only for the process executable/cwd returned by Windows. A verbatim drive
// prefix is common after canonicalization. Validate the raw remainder before
// Path can fold dot segments. Never relax the rules for RPC or stored paths.
pub fn process_path(path: &Path, folder: bool) -> Result<PathBuf, ()> {
    let text = path.to_str().ok_or(())?;
    let drive = text.strip_prefix(r"\\?\").unwrap_or(text);
    if drive.contains('/') { return Err(()); }
    local(Path::new(drive), folder)
}

fn handle(file: &File) -> HANDLE {
    HANDLE(file.as_raw_handle())
}

fn inspect(file: &File, folder: bool) -> Result<BY_HANDLE_FILE_INFORMATION, ()> {
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    unsafe { GetFileInformationByHandle(handle(file), &mut info) }.map_err(|_| ())?;
    if info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT.0 != 0
        || (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY.0 != 0) != folder
        || (!folder && info.nNumberOfLinks != 1)
    {
        return Err(());
    }
    Ok(info)
}

fn check(file: &File, folder: bool) -> Result<(), ()> {
    inspect(file, folder).map(|_| ())
}

// Keep ancestor handles without FILE_SHARE_DELETE through the entire operation.
// Open the reparse point itself before inspecting the handle, not its target.
fn parents(folder: &Path, create: bool) -> Result<Option<Vec<File>>, ()> {
    let mut guards = Vec::new();
    for dir in folder.ancestors().collect::<Vec<_>>().into_iter().rev() {
        let open = || OpenOptions::new()
            .access_mode((FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES).0)
            .share_mode((FILE_SHARE_READ | FILE_SHARE_WRITE).0)
            .custom_flags((FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT).0)
            .open(dir);
        let file = match open() {
            Ok(file) => file,
            Err(error) if error.kind() == io::ErrorKind::NotFound => {
                if !create {
                    return Ok(None);
                }
                if let Err(e) = fs::create_dir(dir) {
                    if e.kind() != io::ErrorKind::AlreadyExists {
                        return Err(());
                    }
                }
                open().map_err(|_| ())?
            }
            Err(_) => return Err(()),
        };
        check(&file, true)?;
        guards.push(file);
    }
    Ok(Some(guards))
}

pub fn directory(path: &Path, create: bool) -> Result<(), ()> {
    parents(&local(path, true)?, create)?.map(|_| ()).ok_or(())
}

fn existing(path: &Path) -> Result<Option<File>, ()> {
    let file = match OpenOptions::new().read(true).share_mode(FILE_SHARE_READ.0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0).open(path)
    {
        Ok(f) => f,
        Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(None),
        Err(_) => return Err(()),
    };
    check(&file, false)?;
    Ok(Some(file))
}

pub fn read(path: &Path, max: usize) -> Result<Option<Vec<u8>>, ()> {
    let path = local(path, false)?;
    let Some(_parents) = parents(path.parent().ok_or(())?, false)? else { return Ok(None) };
    let Some(file) = existing(&path)? else { return Ok(None) };
    read_bytes(file, max).map(Some)
}

fn read_bytes(file: File, max: usize) -> Result<Vec<u8>, ()> {
    let size = file.metadata().map_err(|_| ())?.len();
    if size > max as u64 {
        return Err(());
    }
    let mut bytes = Vec::new();
    file.take(size.saturating_add(1)).read_to_end(&mut bytes).map_err(|_| ())?;
    if bytes.len() as u64 != size {
        return Err(());
    }
    Ok(bytes)
}

fn same_id(a: &BY_HANDLE_FILE_INFORMATION, b: &BY_HANDLE_FILE_INFORMATION) -> bool {
    a.dwVolumeSerialNumber == b.dwVolumeSerialNumber
        && (a.nFileIndexHigh != 0 || a.nFileIndexLow != 0)
        && a.nFileIndexHigh == b.nFileIndexHigh && a.nFileIndexLow == b.nFileIndexLow
}

// An alternate case spelling must resolve to the very same guarded file,
// including on systems that enable case-sensitive directories.
pub fn helper_bytes(exe: &Path, expected: &Path) -> Result<Vec<u8>, ()> {
    const LIMIT: usize = 8 * 1024 * 1024;
    if exe == expected { return read(exe, LIMIT)?.ok_or(()); }
    if !exe.as_os_str().eq_ignore_ascii_case(expected.as_os_str()) { return Err(()); }
    let original = local(exe, false)?;
    let target = local(expected, false)?;
    let _source = parents(original.parent().ok_or(())?, false)?.ok_or(())?;
    let _target = parents(target.parent().ok_or(())?, false)?.ok_or(())?;
    let file = existing(&original)?.ok_or(())?;
    let approved = existing(&target)?.ok_or(())?;
    if !same_id(&inspect(&file, false)?, &inspect(&approved, false)?) { return Err(()); }
    read_bytes(file, LIMIT)
}

// The launcher replaces grants atomically. Capture the file identity even
// when another process denies read sharing. Close the metadata handle at
// once: keeping it across retries can prevent revocation on Windows.
pub struct GrantFile {
    path: PathBuf,
    original: BY_HANDLE_FILE_INFORMATION,
}

impl GrantFile {
    pub fn capture(root: &Path) -> Result<Self, ()> {
        let path = local(&root.join("image-access.dpapi"), false)?;
        let _parents = parents(path.parent().ok_or(())?, false)?.ok_or(())?;
        let file = OpenOptions::new().access_mode(0)
            .share_mode((FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE).0)
            .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0).open(&path).map_err(|_| ())?;
        let original = inspect(&file, false)?;
        if original.nFileIndexHigh == 0 && original.nFileIndexLow == 0 { return Err(()); }
        Ok(Self { path, original })
    }

    pub fn read(&self) -> Result<Vec<u8>, ()> {
        let _parents = parents(self.path.parent().ok_or(())?, false)?.ok_or(())?;
        let file = existing(&self.path)?.ok_or(())?;
        let now = inspect(&file, false)?;
        let old = &self.original;
        if !same_id(&now, old)
            || now.ftCreationTime != old.ftCreationTime || now.ftLastWriteTime != old.ftLastWriteTime
            || now.nFileSizeHigh != old.nFileSizeHigh || now.nFileSizeLow != old.nFileSizeLow
        {
            return Err(());
        }
        read_bytes(file, 16 * 1024)
    }
}

// Publish by handle, keeping the temporary file exclusively open throughout.
// FILE_RENAME_INFO ends in a variable-length UTF-16 name. Use an aligned,
// zero-initialized buffer with room for the name and a trailing NUL.
fn publish(file: &File, path: &Path, replace: bool) -> Result<(), ()> {
    let name: Vec<u16> = path.as_os_str().encode_wide().collect();
    if name.len() >= 32767 {
        return Err(());
    }
    let len = std::mem::size_of_val(&name[..]);
    let size = size_of::<FILE_RENAME_INFO>() + len;
    let mut buffer = vec![FILE_RENAME_INFO::default(); size.div_ceil(size_of::<FILE_RENAME_INFO>())];
    buffer[0].Anonymous.ReplaceIfExists = BOOLEAN(replace as u8);
    buffer[0].FileNameLength = len as u32;
    let ptr = buffer.as_mut_ptr().cast::<u8>();
    unsafe {
        let start = ptr.add(std::mem::offset_of!(FILE_RENAME_INFO, FileName));
        std::ptr::copy_nonoverlapping(name.as_ptr().cast::<u8>(), start, len);
        SetFileInformationByHandle(handle(file), FileRenameInfo, ptr.cast(), size as u32)
    }.map_err(|_| ())
}

pub fn write(path: &Path, bytes: &[u8], replace: bool) -> Result<(), ()> {
    let path = local(path, false)?;
    let parent = path.parent().ok_or(())?;
    let _parents = parents(parent, true)?.ok_or(())?;
    let previous = existing(&path)?;
    if !replace && previous.is_some() {
        return Err(());
    }
    let temp = parent.join(format!(".image-{}.tmp", Uuid::new_v4().simple()));
    let mut file = OpenOptions::new().write(true).create_new(true)
        .access_mode((FILE_GENERIC_WRITE | FILE_READ_ATTRIBUTES | DELETE).0)
        .share_mode(0).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0)
        .open(&temp).map_err(|_| ())?;
    let result = (|| {
        check(&file, false)?;
        file.write_all(bytes).map_err(|_| ())?;
        file.sync_all().map_err(|_| ())?;
        // Keep the previous target pinned until the rename. Win32 requires
        // the last ordinary reader to close before replacing a file.
        let overwrite = replace && previous.is_some();
        if let Some(old) = &previous {
            check(old, false)?;
        }
        drop(previous);
        publish(&file, &path, overwrite)
    })();
    if result.is_err() {
        // Delete only our own file; never unlink a name after releasing it.
        let disposition = FILE_DISPOSITION_INFO { DeleteFile: BOOLEAN(1) };
        let _ = unsafe {
            SetFileInformationByHandle(handle(&file), FileDispositionInfo,
                std::ptr::from_ref(&disposition).cast(), size_of::<FILE_DISPOSITION_INFO>() as u32)
        };
    }
    result
}

// A worker owns this file from claim through publication. Create a fresh
// file only, so DELETE_ON_CLOSE can never remove an existing link or file.
pub fn lease(path: &Path) -> Result<File, ()> {
    use windows::Win32::Storage::FileSystem::FILE_FLAG_DELETE_ON_CLOSE;
    let path = local(path, false)?;
    let _parents = parents(path.parent().ok_or(())?, true)?.ok_or(())?;
    OpenOptions::new().read(true).write(true).create_new(true).share_mode(0)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0 | FILE_FLAG_DELETE_ON_CLOSE.0)
        .open(path).map_err(|_| ())
}

pub fn lock(path: &Path) -> Result<File, ()> {
    let path = local(path, false)?;
    let _parents = parents(path.parent().ok_or(())?, true)?.ok_or(())?;
    // Share mode zero gives a nonblocking cross-process lock without stale
    // owner records. Dropping the handle or exiting releases it automatically.
    let file = OpenOptions::new().read(true).write(true).create(true).truncate(false)
        .share_mode(0).custom_flags(FILE_FLAG_OPEN_REPARSE_POINT.0)
        .open(&path).map_err(|_| ())?;
    check(&file, false)?;
    Ok(file)
}

#[cfg(test)]
mod tests {
    use super::*;
    use tempfile::tempdir;

    #[test]
    fn nested_bounded_roundtrip_and_replace() {
        let temp = tempdir().unwrap();
        let parent = temp.path().join("鲸鱼 目录").join("sub");
        let file = parent.join("result.png");
        assert_eq!(read(&file, 0), Ok(None));
        assert!(directory(&parent, false).is_err());
        directory(&parent, true).unwrap();
        directory(&parent, false).unwrap();
        write(&file, b"abc", false).unwrap();
        assert!(read(&file, 2).is_err());
        assert!(write(&file, b"conflict", false).is_err());
        assert_eq!(read(&file, 3).unwrap().unwrap(), b"abc");
        write(&file, b"next", true).unwrap();
        assert_eq!(read(&file, 4).unwrap().unwrap(), b"next");
        assert_eq!(fs::read_dir(&parent).unwrap().count(), 1);
        assert!(directory(&file, true).is_err());
        assert!(read(&parent, 10).is_err());
    }

    #[test]
    fn process_drive_prefix_does_not_enable_namespaces_or_unsafe_paths() {
        let temp = tempdir().unwrap();
        let root = temp.path().to_str().unwrap();
        let extended = PathBuf::from(format!(r"\\?\{root}"));
        assert_eq!(process_path(&extended, true).unwrap(), temp.path());
        assert!(local(&extended, true).is_err());
        for path in [
            r"\\?\UNC\localhost\share", r"\\?\GLOBALROOT\Device\HarddiskVolume1", r"\\.\C:\folder",
            r"\\?\C:\folder\..\file", r"\\?\C:\folder\.\file", r"\\?\C:\file:stream",
            r"\\?\C:\file.", r"\\?\C:\file ", r"\\?\C:\CON", r"\\?\C:\bad/file",
        ] {
            assert!(process_path(Path::new(path), true).is_err());
        }
    }

    #[test]
    fn reject_nonlocal_ambiguous_and_device_names_before_access() {
        for invalid in [
            r"foo", r"\foo", r"\\localhost\share\file", r"\\?\C:\file",
            r"\\.\NUL", "C:relative", r"C:\..\file", "C:/a/./b",
            r"C:\file:stream", r"C:\a\\b", r"C:\NUL.png", r"C:\com¹.jpg",
            r"C:\conout$", r"C:\bad. ", r"C:\LPT9 .a", "C:/bad\0path",
        ] {
            assert!(local(Path::new(invalid), false).is_err(), "{invalid}");
            assert!(local(Path::new(invalid), true).is_err(), "{invalid}");
        }
    }

    #[test]
    fn hard_links_are_never_consumed_or_overwritten() {
        let temp = tempdir().unwrap();
        let path = temp.path().join("first");
        let alias = temp.path().join("other");
        fs::write(&path, b"private").unwrap();
        fs::hard_link(&path, &alias).unwrap();
        assert!(lock(&alias).is_err());
        assert!(read(&alias, 64).is_err());
        assert!(write(&alias, b"new", true).is_err());
        assert_eq!(fs::read(&path).unwrap(), b"private");
        assert_eq!(fs::read(&alias).unwrap(), b"private");
    }

    #[test]
    fn lock_is_nonblocking_and_released_on_drop() {
        let temp = tempdir().unwrap();
        let lock_path = temp.path().join("storage").join("lock");
        let first = lock(&lock_path).unwrap();
        assert!(lock(&lock_path).is_err());
        assert!(write(&lock_path, b"data", true).is_err());
        drop(first);
        assert!(lock(&lock_path).is_ok());
    }

    #[test]
    fn failed_rename_leaves_old_file_and_no_temporary_record() {
        let temp = tempdir().unwrap();
        let path = temp.path().join("journal");
        fs::write(&path, b"original").unwrap();
        let held = existing(&path).unwrap().unwrap();
        assert!(write(&path, b"update", true).is_err());
        drop(held);
        assert_eq!(fs::read_dir(temp.path()).unwrap().count(), 1);
        assert_eq!(fs::read(&path).unwrap(), b"original");
    }

    #[test]
    fn only_one_concurrent_writer_can_publish_a_new_image() {
        use std::sync::Barrier;
        let temp = tempdir().unwrap();
        let path = temp.path().join("outputs").join("result.png");
        let start = Barrier::new(8);
        let winners = std::thread::scope(|scope| {
            let threads: Vec<_> = (1..=8u8).map(|n| {
                let path = &path;
                let start = &start;
                scope.spawn(move || {
                    start.wait();
                    write(path, &[n; 4096], false).ok().map(|_| n)
                })
            }).collect();
            threads.into_iter().filter_map(|t| t.join().unwrap()).collect::<Vec<_>>()
        });
        assert_eq!(winners.len(), 1);
        assert_eq!(fs::read(&path).unwrap(), vec![winners[0]; 4096]);
        assert_eq!(fs::read_dir(path.parent().unwrap()).unwrap().count(), 1);
    }

    #[test]
    fn junction_cannot_redirect_any_operation() {
        use std::os::windows::process::CommandExt;
        let temp = tempdir().unwrap();
        let target = temp.path().join("outside");
        let junction = temp.path().join("junction");
        fs::create_dir(&target).unwrap();
        fs::write(target.join("original"), b"unchanged").unwrap();
        // Creating a junction does not require the symbolic link privilege.
        let shell = PathBuf::from(std::env::var_os("SystemRoot").unwrap())
            .join(r"System32\WindowsPowerShell\v1.0\powershell.exe");
        let status = std::process::Command::new(shell)
            .creation_flags(0x08000000)
            .args(["-NoProfile", "-NonInteractive", "-Command",
                "New-Item -ItemType Junction -Path $env:WHALE_TEST_LINK -Target $env:WHALE_TEST_TARGET -ErrorAction Stop | Out-Null"])
            .env("WHALE_TEST_LINK", &junction)
            .env("WHALE_TEST_TARGET", &target)
            .status().unwrap();
        assert!(status.success());
        assert!(directory(&junction, false).is_err());
        assert!(directory(&junction.join("subfolder"), true).is_err());
        assert!(read(&junction.join("original"), 64).is_err());
        assert!(write(&junction.join("original"), b"changed", true).is_err());
        assert!(lock(&junction.join("lock")).is_err());
        assert_eq!(fs::read(target.join("original")).unwrap(), b"unchanged");
        assert_eq!(fs::read_dir(&target).unwrap().count(), 1);
        fs::remove_dir(junction).unwrap();
    }
}
