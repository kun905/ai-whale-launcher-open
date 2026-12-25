// SPDX-License-Identifier: AGPL-3.0-only
//! Codex owns its stdio process tree and closes it when the session ends.
//! The launcher starts this host independently, once per device activation.
//! A local Windows message pipe transports one DPAPI packet per connection.
//! No network listener, URL, executable name or arbitrary write target in IPC.
use super::access::{Binding, dpapi};
use super::jobs::{Job, Phase, Store};
use super::sub2api::{self, Dispatch, MAX_PACKET};
use super::transport::WinHttp;
use std::fs::{File, OpenOptions};
use std::io::{Read, Write};
use std::os::windows::{fs::OpenOptionsExt, io::{AsRawHandle, FromRawHandle, OwnedHandle}};
use std::sync::Arc;
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};
use windows::Win32::Foundation::{ERROR_PIPE_CONNECTED, ERROR_PIPE_BUSY, ERROR_PIPE_LISTENING, HANDLE, WAIT_FAILED, WAIT_TIMEOUT};
use windows::Win32::Storage::FileSystem::{
    FILE_FLAG_FIRST_PIPE_INSTANCE, PIPE_ACCESS_INBOUND, SECURITY_IDENTIFICATION, SECURITY_SQOS_PRESENT,
};
use windows::Win32::System::Pipes::*;
use windows::Win32::System::Threading::{
    CreateEventW, EVENT_MODIFY_STATE, OpenEventW, SetEvent, WaitForSingleObject,
};
use windows::core::{HRESULT, PCWSTR};

const CAPACITY: usize = MAX_PACKET + 16 * 1024;

fn pipe_name(binding: &Binding) -> String {
    format!(r"\\.\pipe\AIWhale.Image.{}", binding.grant.activation)
}

fn event_name(binding: &Binding) -> Vec<u16> {
    format!(r"Local\AIWhale.Image.{}", binding.grant.activation).encode_utf16().chain([0]).collect()
}

fn raw(handle: &impl AsRawHandle) -> HANDLE { HANDLE(handle.as_raw_handle()) }

impl Dispatch for WinHttp {
    fn dispatch(&mut self, binding: &Binding, job: &Job, packet: &[u8]) -> Result<(), ()> {
        let bytes = dpapi(packet, true)?;
        if bytes.len() > CAPACITY { return Err(()); }
        let event = event_name(binding);
        let signal = unsafe {
            let h = OpenEventW(EVENT_MODIFY_STATE, false, PCWSTR(event.as_ptr())).map_err(|_| ())?;
            OwnedHandle::from_raw_handle(h.0)
        };
        let until = Instant::now() + Duration::from_secs(3);
        let mut pipe = loop {
            match OpenOptions::new().write(true)
                .security_qos_flags(SECURITY_SQOS_PRESENT.0 | SECURITY_IDENTIFICATION.0)
                .open(pipe_name(binding)) {
                Ok(file) => break file,
                Err(e) if e.raw_os_error() == Some(ERROR_PIPE_BUSY.0 as i32) && Instant::now() < until =>
                    thread::sleep(Duration::from_millis(25)),
                Err(_) => return Err(()),
            }
        };
        unsafe { SetNamedPipeHandleState(raw(&pipe), Some(&PIPE_NOWAIT), None, None) }.map_err(|_| ())?;
        // One write, one message. The durable claim, not a transport ACK,
        // determines whether a timed-out dispatch may still be cancelled.
        if pipe.write(&bytes).map_err(|_| ())? != bytes.len() { return Err(()); }
        unsafe { SetEvent(raw(&signal)) }.map_err(|_| ())?;
        while Instant::now() < until {
            thread::sleep(Duration::from_millis(30));
            if Store::open(binding)?.find(&job.id).ok_or(())?.phase != Phase::Queued {
                return Ok(());
            }
        }
        Err(())
    }
}

pub(super) struct Inbox {
    pipe: File,
    event: OwnedHandle,
}

impl Inbox {
    pub(super) fn new(binding: &Binding) -> Result<Self, ()> {
        let path: Vec<u16> = pipe_name(binding).encode_utf16().chain([0]).collect();
        let event = event_name(binding);
        unsafe {
            let h = CreateNamedPipeW(PCWSTR(path.as_ptr()), PIPE_ACCESS_INBOUND | FILE_FLAG_FIRST_PIPE_INSTANCE,
                PIPE_TYPE_MESSAGE | PIPE_READMODE_MESSAGE | PIPE_NOWAIT | PIPE_REJECT_REMOTE_CLIENTS,
                1, 0, CAPACITY as u32, 0, None);
            if h.is_invalid() { return Err(()); }
            let pipe = File::from_raw_handle(h.0);
            let ev = CreateEventW(None, false, false, PCWSTR(event.as_ptr())).map_err(|_| ())?;
            Ok(Self { pipe, event: OwnedHandle::from_raw_handle(ev.0) })
        }
    }

    pub(super) fn receive(&mut self) -> Result<Option<Vec<u8>>, ()> {
        // Bound the lifetime of an incomplete client. Check the grant even
        // when no clients connect, without continually scanning project files.
        let wake = unsafe { WaitForSingleObject(raw(&self.event), 2000) };
        if wake == WAIT_FAILED { return Err(()); }
        let handle = raw(&self.pipe);
        let connected = match unsafe { ConnectNamedPipe(handle, None) } {
            Ok(()) => true,
            Err(e) if e.code() == HRESULT::from_win32(ERROR_PIPE_LISTENING.0) => return Ok(None),
            Err(e) => e.code() == HRESULT::from_win32(ERROR_PIPE_CONNECTED.0),
        };
        // A grant check may race a client between opening the pipe and its
        // one message write. Give that client a chance to finish signalling.
        if connected && wake == WAIT_TIMEOUT {
            unsafe { let _ = WaitForSingleObject(raw(&self.event), 250); }
        }
        let mut bytes = vec![0; CAPACITY];
        let read = if connected { self.pipe.read(&mut bytes).ok() } else { None };
        unsafe {
            let _ = DisconnectNamedPipe(handle);
            // Return a nonblocking pipe to listening state for the next client.
            let _ = ConnectNamedPipe(handle, None);
        }
        let Some(n) = read.filter(|n| *n > 0) else { return Ok(None) };
        Ok(dpapi(&bytes[..n], false).ok().filter(|data| data.len() <= MAX_PACKET))
    }
}

pub fn serve() -> Result<(), ()> {
    let binding = Arc::new(Binding::installed()?);
    let mut stamp = binding.grant_stamp()?;
    binding.session()?;
    let mut inbox = Inbox::new(&binding)?;
    let mut jobs: Vec<JoinHandle<()>> = Vec::new();
    writeln!(std::io::stdout(), "READY").map_err(|_| ())?;
    while let Ok(current) = binding.grant_stamp() {
        if current != stamp {
            if binding.session().is_err() { break; }
            stamp = current;
        }
        jobs.retain(|job| !job.is_finished());
        match inbox.receive() {
            Err(()) => break,
            Ok(None) => continue,
            Ok(Some(packet)) => {
                let owner = Arc::clone(&binding);
                if let Ok(job) = thread::Builder::new().spawn(move || {
                    let _ = sub2api::worker(&owner, &mut WinHttp, &packet);
                }) {
                    jobs.push(job);
                }
            }
        }
    }
    // Revocation stops new work. A response already paid for can still be
    // published to its captured local scope before the process exits.
    drop(inbox);
    for job in jobs { let _ = job.join(); }
    Ok(())
}
