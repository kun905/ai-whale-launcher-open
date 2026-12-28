// SPDX-License-Identifier: AGPL-3.0-only
use serde_json::{Map, Value, json};

const TOOLS: &str = include_str!("../../../resources/image-tools.json");

pub fn catalog() -> Value {
    serde_json::from_str(TOOLS).expect("invalid embedded image tool catalog")
}

fn handle(value: &str, prefix: &str) -> bool {
    value.strip_prefix(prefix).is_some_and(|id| {
        id.len() == 32 && id.bytes().all(|b| b.is_ascii_lowercase() || b.is_ascii_digit())
    })
}

// This is the complete interface between MCP and a future image provider.
// The adapter never receives client metadata or an unvalidated path/endpoint.
pub trait ImageBackend {
    fn invoke(&mut self, name: &str, arguments: &Map<String, Value>) -> Value;
}

pub struct Disconnected(pub &'static str);

impl ImageBackend for Disconnected {
    fn invoke(&mut self, _: &str, _: &Map<String, Value>) -> Value {
        let detail = json!({
            "status": "failed",
            "code": "IMAGE_NOT_CONNECTED",
            "message": format!("{}本次未提交请求。请勿自动重试。", self.0)
        });
        json!({
            "isError": true,
            "content": [{"type":"text", "text":detail.to_string()}],
            "structuredContent": detail
        })
    }
}

// Only the small, closed set of string fields in the compiled catalog is
// accepted. Optional does not mean nullable. Never normalize a selected model.
pub fn call(catalog: &Value, params: &Value, backend: &mut impl ImageBackend) -> Option<Value> {
    let fields = params.as_object()?;
    if fields.keys().any(|k| !matches!(k.as_str(), "name" | "arguments" | "_meta")) {
        return None;
    }
    let name = params.get("name")?.as_str()?;
    let args = params.get("arguments")?.as_object()?;
    let tool = catalog["tools"].as_array()?.iter().find(|t| t["name"] == name)?;
    let schema = &tool["inputSchema"];
    for required in schema.get("required")?.as_array()? {
        args.get(required.as_str()?)?;
    }
    for (field, value) in args {
        let spec = schema.get("properties")?.get(field)?;
        let text = value.as_str()?;
        let valid = match field.as_str() {
            "model" | "size" => spec.get("enum")?.as_array()?.contains(value),
            "reference_id" => handle(text, "img_"),
            "task_id" => handle(text, "job_"),
            "prompt" => !text.trim().is_empty()
                && text.chars().count() as u64 <= spec.get("maxLength")?.as_u64()?,
            _ => false,
        };
        if !valid {
            return None;
        }
    }
    Some(backend.invoke(name, args))
}
