// SPDX-License-Identifier: AGPL-3.0-only
//! Local opt-in is separate from the device session. An old process never
//! adopts a later opt-in or a different account, even after a quick switch.
use super::files;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::{Path, PathBuf};
use windows::Win32::Foundation::{HLOCAL, LocalFree};
use windows::Win32::Security::Cryptography::{
    CRYPT_INTEGER_BLOB, CRYPTPROTECT_UI_FORBIDDEN, CryptProtectData, CryptUnprotectData,
};
use windows::Win32::System::Com::CoTaskMemFree;
use windows::Win32::UI::Shell::{FOLDERID_LocalAppData, KF_FLAG_DONT_VERIFY, SHGetKnownFolderPath};

pub fn hash(data: &[u8]) -> String {
    format!("{:x}", Sha256::digest(data))
}

pub fn hex(value: &str, size: usize) -> bool {
    value.len() == size && value.bytes().all(|c| c.is_ascii_hexdigit() && !c.is_ascii_uppercase())
}

// Match .NET ProtectedData with CurrentUser, no optional entropy or UI.
pub fn dpapi(bytes: &[u8], protect: bool) -> Result<Vec<u8>, ()> {
    if bytes.is_empty() {
        return Err(());
    }
    let input = CRYPT_INTEGER_BLOB {
        cbData: bytes.len().try_into().map_err(|_| ())?,
        pbData: bytes.as_ptr().cast_mut(),
    };
    let mut out = CRYPT_INTEGER_BLOB::default();
    // SAFETY: DPAPI borrows input only for the call, allocates the output
    // with LocalAlloc on success and returns its length in cbData.
    unsafe {
        if protect {
            CryptProtectData(&input, None, None, None, None, CRYPTPROTECT_UI_FORBIDDEN, &mut out)
        } else {
            CryptUnprotectData(&input, None, None, None, None, CRYPTPROTECT_UI_FORBIDDEN, &mut out)
        }.map_err(|_| ())?;
        if out.pbData.is_null() {
            return Err(());
        }
        let data = std::slice::from_raw_parts_mut(out.pbData, out.cbData as usize);
        let result = data.to_vec();
        data.fill(0);
        let _ = LocalFree(HLOCAL(out.pbData.cast()));
        Ok(result)
    }
}

fn app_root() -> Result<PathBuf, ()> {
    // Use the Windows known folder, not a process-controlled LOCALAPPDATA override.
    unsafe {
        let path = SHGetKnownFolderPath(&FOLDERID_LocalAppData, KF_FLAG_DONT_VERIFY, None)
            .map_err(|_| ())?;
        let text = path.to_string();
        CoTaskMemFree(Some(path.0.cast()));
        Ok(PathBuf::from(text.map_err(|_| ())?).join("AIWhale").join("Launcher"))
    }
}

#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Grant {
    pub version: u32,
    pub provider: String,
    pub device_id: i64,
    pub group_id: i64,
    pub session_sha256: String,
    pub activation: String,
    pub helper_sha256: String,
    pub model: Option<String>,
}

fn protected(root: &Path, name: &str) -> Result<Vec<u8>, ()> {
    let bytes = files::read(&root.join(name), 16 * 1024)?.ok_or(())?;
    dpapi(&bytes, false)
}

fn read_grant(root: &Path) -> Result<Grant, ()> {
    let grant: Grant = serde_json::from_slice(&protected(root, "image-access.dpapi")?).map_err(|_| ())?;
    // Version 1 did not record the approved billing group. Never infer it
    // from a later status response or substitute one of the chat tiers.
    if grant.version != 2 || grant.provider != "sub2api" || grant.device_id <= 0
        || grant.group_id <= 0 || matches!(grant.group_id, 3 | 6 | 25)
        || !hex(&grant.activation, 32) || !hex(&grant.helper_sha256, 64) || !hex(&grant.session_sha256, 64)
    {
        return Err(());
    }
    Ok(grant)
}

pub struct Binding {
    root: PathBuf,
    origin: PathBuf,
    pub workspace: PathBuf,
    pub grant: Grant,
    pub folder: PathBuf,
    pub scope: String,
}

impl Binding {
    pub fn installed() -> Result<Self, ()> {
        let exe = std::env::current_exe().map_err(|_| ())?;
        Self::verify(app_root()?, exe)
    }

    pub(super) fn verify(root: PathBuf, exe: PathBuf) -> Result<Self, ()> {
        if !exe.starts_with(root.join("ImageMcp")) {
            return Err(());
        }
        let grant = read_grant(&root)?;
        let expected = root.join("ImageMcp")
            .join(format!("v{}-{}", super::VERSION, grant.helper_sha256))
            .join("WhaleImageMcp.exe");
        if exe != expected || hash(&files::read(&exe, 8 * 1024 * 1024)?.ok_or(())?) != grant.helper_sha256 {
            return Err(());
        }
        Self::bind(root, grant)
    }

    pub(super) fn bind(root: PathBuf, grant: Grant) -> Result<Self, ()> {
        let workspace = std::env::current_dir().map_err(|_| ())?;
        Self::scoped(root, grant, workspace)
    }

    // The host does not chdir across concurrent jobs. Each worker independently
    // derives the same local scope as the stdio process owning this workspace.
    pub fn for_workspace(&self, workspace: PathBuf) -> Result<Self, ()> {
        Self::scoped(self.root.clone(), self.grant.clone(), workspace)
    }

    fn scoped(root: PathBuf, grant: Grant, workspace: PathBuf) -> Result<Self, ()> {
        let origin = std::env::current_dir().map_err(|_| ())?;
        files::directory(&workspace, false)?;
        let scope = hash(&serde_json::to_vec(&(
            &grant.provider, grant.device_id, grant.group_id, &grant.session_sha256, &workspace
        )).map_err(|_| ())?);
        let folder = root.join("ImageTasks").join(&scope[..24]);
        let binding = Self { root, origin, workspace, grant, folder, scope };
        binding.session()?;
        Ok(binding)
    }

    pub fn session(&self) -> Result<String, ()> {
        if std::env::current_dir().map_err(|_| ())? != self.origin
            || read_grant(&self.root)? != self.grant
        {
            return Err(());
        }
        let bytes = protected(&self.root, "device.dpapi")?;
        if hash(&bytes) != self.grant.session_sha256 {
            return Err(());
        }
        let session = String::from_utf8(bytes).map_err(|_| ())?;
        if !session.strip_prefix("awdev_").is_some_and(|v| hex(v, 64)) {
            return Err(());
        }
        Ok(session)
    }

    // The idle host only needs to notice a change, not repeatedly decrypt a
    // session or retain its plaintext. A worker always calls session() afresh.
    pub fn grant_stamp(&self) -> Result<(String, String), ()> {
        let stamp = |name: &str| -> Result<String, ()> {
            let bytes = files::read(&self.root.join(name), 16 * 1024)?.ok_or(())?;
            Ok(hash(&bytes))
        };
        Ok((stamp("image-access.dpapi")?, stamp("device.dpapi")?))
    }
}
