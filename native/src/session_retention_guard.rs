// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from CodexPlusPlus 65938ce by AI Whale. See ../README.md.
use std::{fs::{self, Metadata}, path::{Component, Path}};
use anyhow::{Context, ensure};

pub(crate) fn metadata_is_link(metadata: &Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        use windows::Win32::Storage::FileSystem::FILE_ATTRIBUTE_REPARSE_POINT;
        metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT.0 != 0
    }
    #[cfg(not(windows))]
    metadata.file_type().is_symlink()
}

pub(crate) fn validate_local_directory(path: &Path) -> anyhow::Result<()> {
    ensure!(
        path.is_absolute() && !path.components().any(|part| part == Component::ParentDir),
        "expected an absolute native directory"
    );
    #[cfg(windows)]
    {
        use std::os::windows::ffi::OsStrExt;
        use std::path::Prefix;
        use windows::Win32::Storage::FileSystem::GetDriveTypeW;
        use windows::core::PCWSTR;

        let Some(Component::Prefix(prefix)) = path.components().next() else {
            anyhow::bail!("missing local drive prefix");
        };
        ensure!(
            matches!(prefix.kind(), Prefix::Disk(_) | Prefix::VerbatimDisk(_)),
            "UNC, WSL and device paths are unsupported"
        );
        let root = prefix
            .as_os_str()
            .encode_wide()
            .chain([b'\\' as u16, 0])
            .collect::<Vec<_>>();
        const DRIVE_FIXED: u32 = 3;
        ensure!(
            unsafe { GetDriveTypeW(PCWSTR(root.as_ptr())) } == DRIVE_FIXED,
            "not a fixed local drive"
        );
    }
    for ancestor in path.ancestors().collect::<Vec<_>>().into_iter().rev() {
        let metadata = fs::symlink_metadata(ancestor)
            .with_context(|| format!("cannot inspect directory {}", ancestor.display()))?;
        ensure!(
            metadata.is_dir() && !metadata_is_link(&metadata),
            "linked or non-directory path: {}",
            ancestor.display()
        );
    }
    Ok(())
}
