// SPDX-License-Identifier: AGPL-3.0-only
// Copyright 2026 AI Whale contributors.
use std::ops::Range;
use serde::Deserialize;
use serde_json::value::RawValue;

#[derive(Deserialize)]
struct Envelope<'a> {
    #[serde(rename = "type")]
    kind: String,
    #[serde(borrow)]
    payload: Meta<'a>,
}

#[derive(Deserialize)]
struct Meta<'a> {
    #[serde(borrow)]
    model_provider: &'a RawValue,
}

// serde_json borrows RawValue directly from this exact input. Deserializing
// named fields rejects duplicate targets and avoids matching text inside the
// prompt, arbitrary tools or nested metadata. Quoted/escaped values of any
// other size are deliberately left alone.
pub fn provider_range(line: &str) -> Option<Range<usize>> {
    let envelope: Envelope = serde_json::from_str(line).ok()?;
    let raw = envelope.payload.model_provider.get();
    if envelope.kind != "session_meta" || !matches!(raw, "\"openai\"" | "\"whale1\"") {
        return None;
    }
    let start = (raw.as_ptr() as usize).checked_sub(line.as_ptr() as usize)?;
    let end = start.checked_add(raw.len())?;
    (line.get(start..end)? == raw).then_some(start + 1..end - 1)
}

#[test]
fn replaces_only_the_exact_literal_in_the_header() {
    let line = r#"{ "type":"session_meta","payload":{"cwd":"中","model_provider" : "openai","x":{"model_provider":"openai"}} }"#;
    let mut updated = line.to_string();
    updated.replace_range(provider_range(line).unwrap(), "whale1");
    assert_eq!(updated, line.replacen("openai", "whale1", 1));
    assert_eq!(updated.len(), line.len());
    for other in [r#"openai","model_provider":"whale1"#, "ai-whale", "open\\u0061i"] {
        assert!(provider_range(&line.replacen("openai", other, 1)).is_none());
    }
    assert!(provider_range(&line.replace("session_meta","event_msg")).is_none());
}
