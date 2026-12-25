// SPDX-License-Identifier: AGPL-3.0-only
//! Only opaque IDs, fingerprints and task state are persisted. The original
//! prompt, display name, result URL and bearer credentials are never journaled.
use super::access::{self, Binding, dpapi, hash};
use super::{files, media};
use serde::{Deserialize, Serialize};
use std::fs::File;
use std::path::PathBuf;
use uuid::Uuid;

const MAX_JOURNAL: usize = 8 * 1024 * 1024;
const MAX_IMAGE: usize = 12 * 1024 * 1024;

#[derive(Clone, Copy, Serialize, Deserialize, PartialEq, Eq)]
pub enum Phase {
    Unknown,
    Pending, // Legacy remote task. Never convert to a fresh local submission.
    Queued,
    Running,
    Rejected,
    NotSent,
    Completed,
    Failed,
    Expired,
}

#[derive(Clone, Serialize, Deserialize)]
struct Asset {
    reference: String,
    extension: String,
    sha256: String,
}

#[derive(Clone, Serialize, Deserialize)]
pub struct Job {
    pub id: String,
    pub request: String,
    pub phase: Phase,
    // Older clients still understand Failed. They ignore this new field.
    #[serde(default)]
    pub delivery_rejected: bool,
    #[serde(default)]
    pub deadline: u64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub ticket: Option<String>,
    intent: String,
    asset: Option<Asset>,
}

impl Job {
    pub fn queued(intent: String, deadline: u64) -> Self {
        Self {
            id: format!("job_{}", Uuid::new_v4().simple()),
            request: Uuid::new_v4().to_string(),
            intent,
            phase: Phase::Queued,
            delivery_rejected: false,
            deadline,
            ticket: None,
            asset: None,
        }
    }
}

pub struct Image {
    pub path: PathBuf,
    pub reference: String,
    pub bytes: Vec<u8>,
    pub media: media::Media,
}

#[derive(Serialize, Deserialize)]
struct Journal {
    scope: String,
    jobs: Vec<Job>,
}

pub struct Store {
    folder: PathBuf,
    journal: Journal,
    _lock: File,
}

impl Store {
    pub fn open(binding: &Binding) -> Result<Self, ()> {
        let folder = binding.folder.clone();
        files::directory(&folder, true)?;
        // Network I/O never holds the journal lock. Let short concurrent
        // lookups and atomic DPAPI commits finish before reporting busy.
        let lock = folder.join("jobs.lock");
        let mut attempts = 0;
        let guard = loop {
            if let Ok(file) = files::lock(&lock) { break file; }
            if attempts >= 100 { return Err(()); }
            attempts += 1;
            std::thread::sleep(std::time::Duration::from_millis(20));
        };
        let journal = match files::read(&folder.join("jobs.dpapi"), MAX_JOURNAL)? {
            None => Journal { scope: binding.scope.clone(), jobs: Vec::new() },
            Some(bytes) => serde_json::from_slice::<Journal>(&dpapi(&bytes, false)?).map_err(|_| ())?,
        };
        if journal.scope != binding.scope || journal.jobs.iter().any(|job| {
            !job.id.strip_prefix("job_").is_some_and(|s| access::hex(s, 32))
                || !Uuid::parse_str(&job.request).is_ok_and(|u| !u.is_nil() && u.to_string() == job.request)
                || !access::hex(&job.intent, 64)
                || job.ticket.as_deref().is_some_and(|s| !access::hex(s, 64))
        }) {
            return Err(());
        }
        Ok(Self { folder, journal, _lock: guard })
    }

    pub fn find(&self, id: &str) -> Option<Job> {
        self.journal.jobs.iter().find(|job| job.id == id).cloned()
    }

    pub fn unfinished(&self, intent: &str) -> Option<Job> {
        self.journal.jobs.iter().rev().find(|job| {
            job.intent == intent && matches!(job.phase, Phase::Unknown | Phase::Pending | Phase::Queued | Phase::Running)
        }).cloned()
    }

    pub fn lease(&self, job: &Job) -> Result<File, ()> {
        files::lease(&self.folder.join(format!("{}.active", job.id)))
    }

    pub fn enqueue(&mut self, job: &Job) -> Result<(), ()> {
        if self.journal.jobs.len() >= 10_000 || job.ticket.is_none() {
            return Err(());
        }
        self.journal.jobs.push(job.clone());
        self.save(job)
    }

    pub fn save(&mut self, job: &Job) -> Result<(), ()> {
        *self.journal.jobs.iter_mut().find(|j| j.id == job.id).ok_or(())? = job.clone();
        let bytes = dpapi(&serde_json::to_vec(&self.journal).map_err(|_| ())?, true)?;
        if bytes.len() > MAX_JOURNAL {
            return Err(());
        }
        files::write(&self.folder.join("jobs.dpapi"), &bytes, true)
    }

    fn path(&self, asset: &Asset) -> Result<PathBuf, ()> {
        if !asset.reference.strip_prefix("img_").is_some_and(|s| access::hex(s, 32))
            || !matches!(asset.extension.as_str(), "png" | "jpg" | "jpeg" | "webp")
        {
            return Err(());
        }
        Ok(self.folder.join(format!("{}.{}", asset.reference, asset.extension)))
    }

    pub fn cached(&self, job: &Job) -> Result<Option<Image>, ()> {
        let Some(asset) = job.asset.as_ref() else { return Ok(None) };
        let path = self.path(asset)?;
        let Some(bytes) = files::read(&path, MAX_IMAGE)? else { return Ok(None) };
        if hash(&bytes) != asset.sha256 {
            return Err(());
        }
        let media = media::validate(&bytes, None).ok_or(())?;
        if media.extension != asset.extension {
            return Err(());
        }
        Ok(Some(Image { path, bytes, media, reference: asset.reference.clone() }))
    }

    pub fn reference(&self, reference: &str) -> Result<Image, ()> {
        let job = self.journal.jobs.iter().find(|job| {
            job.phase == Phase::Completed && job.asset.as_ref().is_some_and(|a| a.reference == reference)
        }).ok_or(())?;
        self.cached(job)?.ok_or(())
    }

    pub fn store_image(&mut self, job: &mut Job, bytes: Vec<u8>) -> Result<(), ()> {
        let media = media::validate(&bytes, None).ok_or(())?;
        let digest = hash(&bytes);
        // Persist the intended name before publishing. On a crash, recover
        // exactly these bytes or stop; never overwrite a user-edited image.
        if let Some(asset) = &job.asset {
            if asset.sha256 != digest || asset.extension != media.extension {
                return Err(());
            }
        } else {
            job.asset = Some(Asset {
                reference: format!("img_{}", Uuid::new_v4().simple()),
                extension: media.extension.to_string(),
                sha256: digest,
            });
            self.save(job)?;
        }
        let asset = job.asset.as_ref().ok_or(())?;
        let path = self.path(asset)?;
        files::write(&path, &bytes, false)
    }
}
