// SPDX-License-Identifier: AGPL-3.0-only
use super::*;
use serde_json::Map;

#[derive(Default)]
struct Recorder {
    received: Vec<Value>,
}

impl tools::ImageBackend for Recorder {
    fn invoke(&mut self, name: &str, arguments: &Map<String, Value>) -> Value {
        self.received.push(json!([name, arguments]));
        json!({"content":[]})
    }
}

fn sample() -> Value {
    json!({"jsonrpc":"2.0","id":2,"method":"tools/call","params":{
        "name":"generate_image","_meta":{"progressToken":27},
        "arguments":{"prompt":"  海风🐋  ","model":"gpt-image-2.5-flare"}
    }})
}

#[test]
fn only_valid_initialized_requests_reach_the_backend() {
    let mut server = Server::new(Recorder::default());
    let call = sample();
    let init = json!({"jsonrpc":"2.0","id":1,"method":"initialize","params":{
        "protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"dev","version":"1"}
    }});
    let ready = json!({"jsonrpc":"2.0","method":"notifications/initialized"});
    assert!(server.dispatch(ready.clone()).is_none());
    assert_eq!(server.dispatch(init).unwrap()["result"]["protocolVersion"], "2025-06-18");
    assert_eq!(server.dispatch(call.clone()).unwrap()["error"]["code"], -32002);
    assert!(server.dispatch(ready).is_none());
    let mut silent = call.clone();
    silent.as_object_mut().unwrap().remove("id");
    assert!(server.dispatch(silent).is_none());
    for invalid in [Value::Null, json!(true), json!(2.5), json!([]), json!("a".repeat(257))] {
        let mut msg = call.clone();
        msg["id"] = invalid;
        assert_eq!(server.dispatch(msg).unwrap()["error"]["code"], -32600);
    }
    for field in ["path", "api_key", "reference_id", "url", "request_id"] {
        let mut msg = call.clone();
        msg["params"]["arguments"][field] = json!("invalid");
        assert_eq!(server.dispatch(msg).unwrap()["error"]["code"], -32602);
    }
    assert!(server.backend.received.is_empty());
    assert_eq!(server.dispatch(call.clone()).unwrap()["result"], json!({"content":[]}));
    assert_eq!(server.backend.received, [json!(["generate_image", call["params"]["arguments"]])]);
}

#[test]
fn duplicate_keys_truncated_frames_and_oversize_never_reach_dispatch() {
    let input = format!(
        "{}\n{}\n{}",
        r#"{"method":"ping","params":{"a":1,"\u0061":2}}"#,
        " ".repeat(130_000),
        sample()
    );
    let mut output = Vec::new();
    wire::serve(input.as_bytes(), &mut output, |_| panic!("unexpected dispatch")).unwrap();
    let replies: Vec<Value> = serde_json::Deserializer::from_slice(&output)
        .into_iter().collect::<Result<_, _>>().unwrap();
    assert_eq!(replies.len(), 3);
    assert!(replies.iter().all(|m| m["error"]["code"].is_i64()));
}

#[test]
fn response_limit_preserves_id_and_keeps_pipe_alive() {
    let mut output = Vec::new();
    wire::serve(&b"1\n2\n"[..], &mut output, |id| {
        let result = if id == 1 { "x".repeat(56 * 1024) } else { "ok".to_owned() };
        Some(json!({"jsonrpc":"2.0","id":id,"result":result}))
    }).unwrap();
    let replies: Vec<Value> = serde_json::Deserializer::from_slice(&output)
        .into_iter().collect::<Result<_, _>>().unwrap();
    assert_eq!(replies.len(), 2);
    assert_eq!(replies[0]["id"], 1);
    assert_eq!(replies[0]["error"]["code"], -32603);
    assert_eq!(replies[1]["result"], "ok");
}
