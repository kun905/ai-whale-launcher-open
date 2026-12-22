// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from CodexPlusPlus 65938ce by AI Whale. See ../README.md.
use std::{fs::{self, Metadata}, io::ErrorKind, path::Path};
use anyhow::{Context, ensure};

pub(crate) fn metadata_is_link(metadata: &Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        metadata.file_attributes() & 0x400 != 0 // FILE_ATTRIBUTE_REPARSE_POINT
    }
    #[cfg(not(windows))]
    metadata.file_type().is_symlink()
}

pub(crate) fn checked_entry(path: &Path, directory: bool) -> anyhow::Result<Option<Metadata>> {
    for ancestor in path
        .ancestors()
        .skip(1)
        .filter(|p| !p.as_os_str().is_empty())
        .collect::<Vec<_>>()
        .into_iter()
        .rev()
    {
        if let Some(metadata) = entry_metadata(ancestor)? {
            ensure!(metadata.is_dir(), "not a directory: {}", ancestor.display());
        } else {
            return Ok(None);
        }
    }
    let entry = entry_metadata(path)?;
    if let Some(metadata) = &entry {
        ensure!(
            if directory {
                metadata.is_dir()
            } else {
                metadata.is_file()
            },
            "unexpected file type: {}",
            path.display()
        );
    }
    Ok(entry)
}

fn entry_metadata(path: &Path) -> anyhow::Result<Option<Metadata>> {
    match fs::symlink_metadata(path) {
        Ok(metadata) => {
            ensure!(
                !metadata_is_link(&metadata),
                "linked path: {}",
                path.display()
            );
            Ok(Some(metadata))
        }
        Err(err) if err.kind() == ErrorKind::NotFound => Ok(None),
        Err(err) => Err(err).with_context(|| format!("cannot inspect {}", path.display())),
    }
}
