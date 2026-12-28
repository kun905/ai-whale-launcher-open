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
    let bytes = local_read(|| files::read(&root.join(name), 16 * 1024))?.ok_or(())?;
    dpapi(&bytes, false)
}

// Retry local access only. Never wrap a request, dispatch, or job transition.
fn local_read<T>(read: impl FnMut() -> Result<T, ()>) -> Result<T, ()> {
    read_with_delays(&[30, 90, 180], read)
}

fn read_with_delays<T>(delays: &[u64], mut read: impl FnMut() -> Result<T, ()>) -> Result<T, ()> {
    for &ms in delays {
        if let Ok(data) = read() { return Ok(data); }
        std::thread::sleep(std::time::Duration::from_millis(ms));
    }
    read()
}

fn read_grant(root: &Path) -> Result<Grant, ()> {
    decode_grant(&protected(root, "image-access.dpapi")?)
}

fn decode_grant(bytes: &[u8]) -> Result<Grant, ()> {
    let grant: Grant = serde_json::from_slice(bytes).map_err(|_| ())?;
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

#[derive(Debug, Clone, Copy)]
pub enum Fault { Helper, Grant, Busy, Workspace, Device }

impl Fault {
    pub fn message(self) -> &'static str {
        match self {
            Self::Helper => "生图助手路径或版本不匹配。请完全退出 Codex，使用最新的 AI Whale 启动器重新启动。",
            Self::Grant => "启动时没有有效的本机生图授权。请完全退出 Codex，在 AI Whale 启动器确认生图已启用后重新启动。",
            Self::Busy => "启动时的生图授权文件被占用或已变化。请完全退出 Codex，从 AI Whale 启动器重新启动。",
            Self::Workspace => "无法安全访问当前项目目录。请用本机普通文件夹打开项目，避免网络盘或目录链接。",
            Self::Device => "无法核对启动时的设备授权。请在 AI Whale 启动器检查登录和生图设置后重新启动。",
        }
    }
}

// Capture authority at process start, before accepting any MCP messages.
// A failed first read may recover, but only from this exact file and cwd.
pub struct Startup {
    root: PathBuf,
    exe: PathBuf,
    workspace: PathBuf,
    grant: files::GrantFile,
    seal: std::cell::OnceCell<String>,
}

impl Startup {
    pub fn installed() -> Result<Self, Fault> {
        let exe = std::env::current_exe().map_err(|_| Fault::Helper)?;
        Self::capture(app_root().map_err(|_| Fault::Helper)?, exe)
    }

    pub(super) fn capture(root: PathBuf, exe: PathBuf) -> Result<Self, Fault> {
        let exe = files::process_path(&exe, false).map_err(|_| Fault::Helper)?;
        let folder = exe.ancestors().nth(2).ok_or(Fault::Helper)?;
        if !folder.as_os_str().eq_ignore_ascii_case(root.join("ImageMcp").as_os_str()) {
            return Err(Fault::Helper);
        }
        let workspace = std::env::current_dir().map_err(|_| Fault::Workspace)?;
        let grant = files::GrantFile::capture(&root).map_err(|_| Fault::Grant)?;
        Ok(Self { root, exe, workspace, grant, seal: std::cell::OnceCell::new() })
    }

    pub fn connect(&self) -> Result<Binding, Fault> {
        let encrypted = local_read(|| self.grant.read()).map_err(|_| Fault::Busy)?;
        let seal = hash(&encrypted);
        if self.seal.get_or_init(|| seal.clone()) != &seal { return Err(Fault::Grant); }
        let clear = dpapi(&encrypted, false).map_err(|_| Fault::Grant)?;
        let grant = decode_grant(&clear).map_err(|_| Fault::Grant)?;
        let expected = self.root.join("ImageMcp")
            .join(format!("v{}-{}", super::VERSION, grant.helper_sha256))
            .join("WhaleImageMcp.exe");
        let bytes = local_read(|| files::helper_bytes(&self.exe, &expected)).map_err(|_| Fault::Helper)?;
        if hash(&bytes) != grant.helper_sha256 { return Err(Fault::Helper); }
        if std::env::current_dir().map_err(|_| Fault::Workspace)? != self.workspace {
            return Err(Fault::Workspace);
        }
        let workspace = files::process_path(&self.workspace, true).map_err(|_| Fault::Workspace)?;
        Binding::scoped(self.root.clone(), grant, workspace)
    }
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
        let start = Startup::installed().map_err(|_| ())?;
        // A host has no later tools/call at which to recover. Give it one
        // more local check against the captured grant before the READY line.
        match start.connect() {
            Err(Fault::Busy | Fault::Device | Fault::Helper) => {
                std::thread::sleep(std::time::Duration::from_millis(200));
                start.connect().map_err(|_| ())
            }
            result => result.map_err(|_| ()),
        }
    }

    #[cfg(test)]
    pub(super) fn verify(root: PathBuf, exe: PathBuf) -> Result<Self, Fault> {
        Startup::capture(root, exe)?.connect()
    }

    #[cfg(test)]
    pub(super) fn bind(root: PathBuf, grant: Grant) -> Result<Self, Fault> {
        let workspace = std::env::current_dir().map_err(|_| Fault::Workspace)?;
        Self::scoped(root, grant, workspace)
    }

    // The host does not chdir across concurrent jobs. Each worker independently
    // derives the same local scope as the stdio process owning this workspace.
    pub fn for_workspace(&self, workspace: PathBuf) -> Result<Self, ()> {
        Self::scoped(self.root.clone(), self.grant.clone(), workspace).map_err(|_| ())
    }

    fn scoped(root: PathBuf, grant: Grant, workspace: PathBuf) -> Result<Self, Fault> {
        let origin = std::env::current_dir().map_err(|_| Fault::Workspace)?;
        files::directory(&workspace, false).map_err(|_| Fault::Workspace)?;
        let scope = hash(&serde_json::to_vec(&(
            &grant.provider, grant.device_id, grant.group_id, &grant.session_sha256, &workspace
        )).map_err(|_| Fault::Workspace)?);
        let folder = root.join("ImageTasks").join(&scope[..24]);
        let binding = Self { root, origin, workspace, grant, folder, scope };
        binding.session().map_err(|_| Fault::Device)?;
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
            // The idle host can wait a little longer. Missing files and
            // changed stamps still revoke immediately, before accepting work.
            let bytes = read_with_delays(&[60, 180, 360, 700],
                || files::read(&self.root.join(name), 16 * 1024))?.ok_or(())?;
            Ok(hash(&bytes))
        };
        Ok((stamp("image-access.dpapi")?, stamp("device.dpapi")?))
    }
}
