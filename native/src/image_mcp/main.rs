// SPDX-License-Identifier: AGPL-3.0-only
//! Local stdio server and launcher-owned image worker. No TCP listener or shell.
#![allow(non_snake_case)]
mod tools;
mod wire;
mod files;
mod transport;
mod media;
mod access;
mod jobs;
mod sub2api;
mod local_host;

#[cfg(test)]
mod tests;

use serde_json::{Value, json};
use std::io::{self, IsTerminal};
use std::process::ExitCode;

const SERVER: &str = "ai_whale_image";
const VERSION: &str = "0.3.0";
const PROTOCOLS: &[&str] = &["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

#[derive(PartialEq, Eq)]
enum Phase {
    New,
    Negotiating,
    Ready,
}

struct Server<B> {
    phase: Phase,
    catalog: Value,
    backend: B,
}

fn failure(id: Value, code: i32, message: &str) -> Value {
    json!({"jsonrpc":"2.0", "id":id, "error":{"code":code, "message":message}})
}

fn valid_id(id: &Value) -> bool {
    id.is_i64() || id.is_u64() || id.as_str().is_some_and(|s| s.len() <= 256)
}

impl<B: tools::ImageBackend> Server<B> {
    fn new(backend: B) -> Self {
        Self { phase: Phase::New, catalog: tools::catalog(), backend }
    }

    fn dispatch(&mut self, message: Value) -> Option<Value> {
        let invalid = || failure(Value::Null, -32600, "Invalid request");
        let Some(method) = message.get("method").and_then(Value::as_str) else {
            return Some(invalid());
        };
        if message["jsonrpc"] != "2.0" || message.get("error").is_some() || message.get("result").is_some() {
            return Some(invalid());
        }
        let params_ok = message.get("params").is_none_or(Value::is_object)
            && message["params"].get("_meta").is_none_or(Value::is_object);
        let Some(id) = message.get("id") else {
            // Notifications never execute tools or produce a response.
            if method == "notifications/initialized" && self.phase == Phase::Negotiating && params_ok {
                self.phase = Phase::Ready;
            }
            return None;
        };
        if !valid_id(id) {
            return Some(invalid());
        }
        let error = |code, why| Some(failure(id.clone(), code, why));
        let params = &message["params"];
        if !params_ok {
            return error(-32602, "Invalid params");
        }
        let result = match method {
            "ping" => json!({}),
            "initialize" => {
                if self.phase != Phase::New {
                    return error(-32600, "Already initialized");
                }
                let Some(requested) = params["protocolVersion"].as_str() else {
                    return error(-32602, "Invalid params");
                };
                if !params["capabilities"].is_object()
                    || !params["clientInfo"]["name"].is_string()
                    || !params["clientInfo"]["version"].is_string()
                {
                    return error(-32602, "Invalid params");
                }
                let version = if PROTOCOLS.contains(&requested) { requested } else { PROTOCOLS[0] };
                self.phase = Phase::Negotiating;
                json!({
                    "protocolVersion":version,
                    "capabilities":{"tools":{"listChanged":false}},
                    "serverInfo":{"name":SERVER, "version":VERSION}
                })
            }
            _ if self.phase != Phase::Ready => return error(-32002, "Server not initialized"),
            "tools/list" if params.get("cursor").is_none() => self.catalog.clone(),
            "tools/list" => return error(-32602, "Invalid cursor"),
            "tools/call" => match tools::call(&self.catalog, params, &mut self.backend) {
                Some(value) => value,
                None => return error(-32602, "Invalid tool or arguments"),
            },
            _ => return error(-32601, "Method not found"),
        };
        Some(json!({"jsonrpc":"2.0", "id":id, "result":result}))
    }
}

fn main() -> ExitCode {
    std::panic::set_hook(Box::new(|_| {}));
    if std::env::args_os().skip(1).eq([std::ffi::OsString::from("local-host")])
        && !io::stdout().is_terminal()
    {
        return match local_host::serve() {
            Ok(()) => ExitCode::SUCCESS,
            Err(()) => ExitCode::FAILURE,
        };
    }
    if !std::env::args_os().skip(1).eq([std::ffi::OsString::from("stdio")])
        || io::stdin().is_terminal() || io::stdout().is_terminal()
    {
        return ExitCode::from(2);
    }
    let mut server = Server::new(sub2api::Backend::installed());
    match wire::serve(io::stdin().lock(), io::stdout().lock(), |msg| server.dispatch(msg)) {
        Ok(()) => ExitCode::SUCCESS,
        Err(_) => ExitCode::FAILURE,
    }
}
