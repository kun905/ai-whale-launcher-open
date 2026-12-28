// SPDX-License-Identifier: AGPL-3.0-only
//! MCP queues a single-use local worker. Only the worker sends image bytes.
//! Task lookups read the local journal without contacting the gateway.
use super::access::{Binding, Fault, Startup, hash};
use super::jobs::{Image, Job, Phase, Store};
use super::tools::{Disconnected, ImageBackend};
use super::transport::{Response, Transport, WinHttp};
use super::wire;
use base64::{Engine, engine::general_purpose::STANDARD};
use serde::Deserialize;
use serde_json::{Map, Value, json};
use std::time::{SystemTime, UNIX_EPOCH};
use uuid::Uuid;

#[cfg(test)]
#[path = "adapter_tests.rs"]
mod adapter_tests;

const STATUS: &str = "/api/v1/launcher/status";
const TOKEN: &str = "/api/v1/launcher/image-token";
const GENERATE: &str = "/v1/images/generations/local";
const EDIT: &str = "/v1/images/edits/local";
// Auto follows launcher priority even when the gateway advertises legacy IDs first.
const MODELS: &[&str] = &[
    "gpt-image-2.6-sunburst", "gpt-image-2.6-flare",
    "gpt-image-2.5-sunburst", "gpt-image-2.5-flare", "gpt-image-2",
];

#[derive(Deserialize)]
struct Capabilities {
    group_id: i64,
    enabled: bool,
    available: bool,
    can_submit: bool,
    mode: String,
    billing: String,
    models: Vec<String>,
    operations: Vec<String>,
}

enum Connection {
    Pending(Startup),
    Ready(Binding),
    Blocked(Fault),
}

impl Connection {
    fn start(startup: Result<Startup, Fault>) -> Self {
        match startup {
            Err(reason) => Self::Blocked(reason),
            Ok(start) => match start.connect() {
                Ok(binding) => Self::Ready(binding),
                Err(_) => Self::Pending(start),
            },
        }
    }

    fn resolve(&mut self) -> Result<&Binding, Fault> {
        if let Self::Pending(start) = self {
            *self = Self::Ready(start.connect()?);
        }
        match self {
            Self::Ready(binding) => Ok(binding),
            Self::Blocked(reason) => Err(*reason),
            Self::Pending(_) => unreachable!(),
        }
    }
}

pub struct Backend<T> {
    binding: Connection,
    network: T,
}

impl Backend<WinHttp> {
    pub fn installed() -> Self {
        Self { binding: Connection::start(Startup::installed()), network: WinHttp }
    }
}

type Problem = (&'static str, &'static str);
type Outcome = Result<Value, Problem>;

const AUTH: Problem = ("IMAGE_ACCESS_DENIED", "生图授权已失效或当前设备已切换，请在启动器中检查授权。");
const OFFLINE: Problem = ("IMAGE_UNAVAILABLE", "暂时无法连接生图服务，请稍后查看原任务。");
const STORAGE: Problem = ("IMAGE_STORAGE_BUSY", "本机任务记录被占用或无法安全读写，请稍后查询，勿重复提交。");
const REFERENCE: Problem = ("IMAGE_REFERENCE_INVALID", "参考图不存在、内容已更改或未获当前设备授权。");
const QUOTA: Problem = ("IMAGE_SUBMIT_DISABLED", "当前不能提交新图片，请检查余额、限额及服务状态。");
const MODEL: Problem = ("IMAGE_MODEL_UNAVAILABLE", "当前账号无法使用所选图片模型，未改用其他模型。");
const UNKNOWN: Problem = ("IMAGE_RESULT_UNKNOWN", "本机没有收到完整图片，可能已扣费。没有可供补下载的云端副本，请核对用量，勿自动重试。");
const REJECTED: Problem = ("IMAGE_REQUEST_REJECTED", "提交被拒绝，请检查图片权限、参数或限额，不要自动重试。");
const UNDELIVERED: Problem = ("IMAGE_DELIVERY_REJECTED", "网关未能交付完整图片，已确认这次没有提交图片用量结算。未自动重试。");
const FAILED: Problem = ("IMAGE_TASK_FAILED", "生图任务失败，已开始的请求仍可能结算，请核对用量。");
const EXPIRED: Problem = ("IMAGE_TASK_EXPIRED", "原任务结果已过期或不可用，请核对用量，未重新生成。");
const NOT_SENT: Problem = ("IMAGE_NOT_SENT", "生图助手未就绪或授权发生变化，未提交生图请求。请通过 AI Whale 启动器重新启动 Codex。");
const FILE: Problem = ("IMAGE_FILE_CHANGED", "原图缺失或内容已更改，已保留现有文件，未重新生成。");

fn reply(detail: Value, error: bool, preview: Option<Vec<u8>>) -> Value {
    let mut out = json!({
        "content":[{"type":"text","text":detail.to_string()}],
        "structuredContent":detail,
        "isError":error
    });
    if let Some(png) = preview.filter(|v| !v.is_empty() && v.len() <= 36 * 1024) {
        let image = json!({"type":"image","mimeType":"image/png","data":STANDARD.encode(png)});
        // Leave room for the JSON-RPC envelope, even with an escaped string ID.
        if image.to_string().len() + out.to_string().len() < 54 * 1024 {
            out["content"].as_array_mut().unwrap().push(image);
        }
    }
    out
}

fn problem((code, message): Problem, id: Option<&str>) -> Value {
    let mut detail = json!({"status":if code == EXPIRED.0 {"expired"} else {"failed"}, "code":code, "message":message});
    if let Some(id) = id {
        detail["task_id"] = json!(id);
    }
    reply(detail, true, None)
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs()
}

fn waiting(job: &Job) -> Value {
    let detail = if matches!(job.phase, Phase::Queued | Phase::Running) {
        json!({"status":"pending","task_id":job.id,"retry_after_seconds":2})
    } else {
        json!({"status":"unknown","task_id":job.id,"code":UNKNOWN.0,"message":UNKNOWN.1})
    };
    reply(detail, false, None)
}

fn completed(job: &Job, image: Image) -> Value {
    let path = image.path.to_string_lossy().replace('\\', "/");
    reply(json!({"status":"completed","task_id":job.id,"reference_id":image.reference,"path":path}),
          false, image.media.preview)
}

fn site(response: Response) -> Result<Value, Problem> {
    match response.status {
        401 | 403 => return Err(AUTH),
        200 => (),
        _ => return Err(OFFLINE),
    }
    let mut value = wire::parse(&response.body).ok_or(OFFLINE)?;
    if value["code"] != 0 || !value["data"].is_object() {
        return Err(OFFLINE);
    }
    Ok(value["data"].take())
}

fn authorize(binding: &Binding, net: &mut impl Transport) -> Result<Capabilities, Problem> {
    let session = binding.session().map_err(|_| AUTH)?;
    let mut status = site(net.request(STATUS, &session, None, None).map_err(|_| OFFLINE)?)?;
    if status["device_id"].as_i64() != Some(binding.grant.device_id) {
        return Err(AUTH);
    }
    let caps: Capabilities = serde_json::from_value(status["image"].take()).map_err(|_| AUTH)?;
    if caps.group_id != binding.grant.group_id || !caps.enabled || caps.mode != "local" || caps.billing != "balance" {
        return Err(AUTH);
    }
    Ok(caps)
}

fn token(binding: &Binding, net: &mut impl Transport) -> Result<String, Problem> {
    let session = binding.session().map_err(|_| AUTH)?;
    let data = site(net.request(TOKEN, &session, Some(("application/json", b"{}")), None)
        .map_err(|_| OFFLINE)?)?;
    let value = data["token"].as_str().ok_or(AUTH)?;
    if !value.starts_with("awi1_") || !(6..=133).contains(&value.len())
        || !value.bytes().all(|b| b.is_ascii_alphanumeric() || b"_.:-".contains(&b))
    {
        return Err(AUTH);
    }
    Ok(value.to_owned())
}

fn form(model: &str, prompt: &str, size: &str, image: Image) -> (String, Vec<u8>) {
    let boundary = format!("whale{}", Uuid::new_v4().simple());
    let mut body = Vec::new();
    for (name, value) in [("model",model), ("prompt",prompt), ("size",size)] {
        body.extend_from_slice(format!(
            "--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n"
        ).as_bytes());
    }
    body.extend_from_slice(format!(
        "--{boundary}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"reference.{}\"\r\nContent-Type: {}\r\n\r\n",
        image.media.extension, image.media.mime
    ).as_bytes());
    body.extend_from_slice(&image.bytes);
    body.extend_from_slice(format!("\r\n--{boundary}--\r\n").as_bytes());
    (format!("multipart/form-data; boundary={boundary}"), body)
}


// Only the digest of this packet is durable. The worker must prove
// it received the original packet for this activation, scope and one-time job.
#[derive(serde::Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Work {
    job_id: String,
    workspace: std::path::PathBuf,
    scope: String,
    activation: String,
    model: String,
    prompt: String,
    size: String,
    reference: Option<String>,
}

pub(super) const MAX_PACKET: usize = 64 * 1024;
const MAX_IMAGE: usize = 12 * 1024 * 1024;

pub(super) trait Dispatch {
    fn dispatch(&mut self, binding: &Binding, job: &Job, packet: &[u8]) -> Result<(), ()>;
}

fn check_caps(binding: &Binding, net: &mut impl Transport, name: &str, selected: Option<&str>) -> Result<String, Problem> {
    let caps = authorize(binding, net)?;
    if !caps.operations.iter().any(|op| op == name) {
        return Err(AUTH);
    }
    if !caps.available || !caps.can_submit {
        return Err(QUOTA);
    }
    let allowed = |model: &&str| MODELS.contains(model) && caps.models.iter().any(|m| m == model);
    match selected {
        Some(m) => Some(m).filter(allowed),
        None => MODELS.iter().copied().find(allowed),
    }.map(str::to_owned).ok_or(MODEL)
}

fn submit(binding: &Binding, net: &mut (impl Transport + Dispatch),
          name: &str, args: &Map<String, Value>) -> Outcome {
    let prompt = args.get("prompt").and_then(Value::as_str).ok_or(REJECTED)?;
    let size = args.get("size").and_then(Value::as_str).unwrap_or("auto");
    let reference = args.get("reference_id").and_then(Value::as_str);
    if !matches!((name, reference), ("generate_image", None) | ("edit_image", Some(_))) {
        return Err(REJECTED);
    }
    let selected = args.get("model").and_then(Value::as_str).or(binding.grant.model.as_deref());
    let intent = hash(json!([name, prompt.trim(), selected, size, reference]).to_string().as_bytes());
    {
        let mut store = Store::open(binding).map_err(|_| STORAGE)?;
        if let Some(job) = store.unfinished(&intent) {
            return poll(&mut store, job);
        }
        if let Some(id) = reference {
            store.reference(id).map_err(|_| REFERENCE)?;
        }
    }
    let model = check_caps(binding, net, name, selected)?;
    let mut store = Store::open(binding).map_err(|_| STORAGE)?;
    // Close the race with another process submitting during preflight.
    if let Some(job) = store.unfinished(&intent) {
        return poll(&mut store, job);
    }
    binding.session().map_err(|_| AUTH)?;
    let mut job = Job::queued(intent, now() + 60);
    let bytes = serde_json::to_vec(&Work {
        workspace: binding.workspace.clone(), job_id: job.id.clone(),
        scope: binding.scope.clone(), activation: binding.grant.activation.clone(),
        model, prompt: prompt.to_owned(), size: size.to_owned(), reference: reference.map(str::to_owned),
    }).map_err(|_| REJECTED)?;
    if bytes.len() > MAX_PACKET { return Err(REJECTED); }
    job.ticket = Some(hash(&bytes));
    store.enqueue(&job).map_err(|_| STORAGE)?;
    drop(store);
    if net.dispatch(binding, &job, &bytes).is_err() {
        // Only cancel an unclaimed packet. Once claimed, no caller may replay it.
        let mut store = Store::open(binding).map_err(|_| STORAGE)?;
        let mut current = store.find(&job.id).ok_or(STORAGE)?;
        if current.phase == Phase::Queued {
            current.phase = Phase::NotSent;
            current.ticket = None;
            store.save(&current).map_err(|_| STORAGE)?;
            return Ok(problem(NOT_SENT, Some(&current.id)));
        }
        return poll(&mut store, current);
    }
    Ok(waiting(&job))
}

#[derive(Deserialize)]
struct Envelope {
    data: [Encoded; 1],
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Encoded {
    b64_json: String,
}

fn decode(response: Response) -> Result<Vec<u8>, ()> {
    if response.status != 200 || response.content_type != "application/json" { return Err(()); }
    let Envelope { data: [encoded] } = serde_json::from_slice(&response.body).map_err(|_| ())?;
    if encoded.b64_json.len() > MAX_IMAGE / 3 * 4 { return Err(()); }
    STANDARD.decode(encoded.b64_json).map_err(|_| ())
}

fn delivery_rejected(response: &Response) -> bool {
    response.status == 502 && response.content_type == "application/json" &&
        response.body.len() <= 512 && wire::parse(&response.body) == Some(json!({"error":{
            "code":"image_delivery_rejected", "type":"image_delivery_rejected",
            "message":"image not delivered; usage not submitted"
        }}))
}

fn render(binding: &Binding, net: &mut impl Transport, job: &mut Job, work: Work) -> Result<Vec<u8>, Phase> {
    let (op, path, mime, bytes) = if let Some(id) = &work.reference {
        let image = Store::open(binding).and_then(|s| s.reference(id)).map_err(|_| Phase::NotSent)?;
        let (mime, bytes) = form(&work.model, &work.prompt, &work.size, image);
        ("edit_image", EDIT, mime, bytes)
    } else {
        let bytes = json!({"model":work.model, "prompt":work.prompt, "size":work.size}).to_string().into_bytes();
        ("generate_image", GENERATE, "application/json".to_owned(), bytes)
    };
    check_caps(binding, net, op, Some(&work.model)).map_err(|_| Phase::NotSent)?;
    let bearer = token(binding, net).map_err(|_| Phase::NotSent)?;
    binding.session().map_err(|_| Phase::NotSent)?;
    // Exactly one billable call. A timeout, conflict, invalid image or lost
    // response cannot prove that the provider did not complete the work.
    let response = net.request(path, &bearer, Some((&mime, &bytes)), Some(&job.request))
        .map_err(|_| Phase::Unknown)?;
    match response.status {
        502 if delivery_rejected(&response) => {
            job.delivery_rejected = true;
            Err(Phase::Failed)
        }
        400 | 401 | 402 | 403 | 413 | 422 | 429 => Err(Phase::Rejected),
        _ => decode(response).map_err(|_| Phase::Unknown),
    }
}

pub(super) fn worker(binding: &Binding, net: &mut impl Transport, bytes: &[u8]) -> Result<(), ()> {
    let work: Work = serde_json::from_slice(bytes).map_err(|_| ())?;
    if work.activation != binding.grant.activation { return Err(()); }
    let scoped = binding.for_workspace(work.workspace.clone())?;
    let binding = &scoped;
    if work.scope != binding.scope { return Err(()); }
    let mut store = Store::open(binding)?;
    let mut job = store.find(&work.job_id).ok_or(())?;
    if job.phase != Phase::Queued || job.deadline <= now() || job.ticket != Some(hash(bytes)) {
        return Err(());
    }
    let _lease = store.lease(&job)?;
    job.ticket = None;
    job.phase = Phase::Running;
    job.deadline = now() + 1_200;
    store.save(&job)?;
    drop(store);

    let result = render(binding, net, &mut job, work);
    // An in-flight paid response belongs only in the original local scope.
    // Do not follow an account or workspace change into another directory.
    let mut store = Store::open(binding)?;
    let mut current = store.find(&job.id).ok_or(())?;
    if current.request != job.request || !matches!(current.phase, Phase::Running | Phase::Unknown) {
        return Err(());
    }
    current.delivery_rejected = job.delivery_rejected;
    current.phase = match result {
        Ok(bytes) => match store.store_image(&mut current, bytes) {
            Ok(()) => Phase::Completed,
            Err(()) => Phase::Unknown,
        },
        Err(phase) => phase,
    };
    store.save(&current)
}

fn poll(store: &mut Store, mut job: Job) -> Outcome {
    match job.phase {
        Phase::Expired => return Err(EXPIRED),
        Phase::Failed if job.delivery_rejected => return Err(UNDELIVERED),
        Phase::Failed => return Err(FAILED),
        Phase::Rejected => return Err(REJECTED),
        Phase::NotSent => return Err(NOT_SENT),
        _ => (),
    }
    if let Some(image) = store.cached(&job).map_err(|_| FILE)? {
        if job.phase != Phase::Completed {
            job.phase = Phase::Completed;
            store.save(&job).map_err(|_| STORAGE)?;
        }
        return Ok(completed(&job, image));
    }
    match job.phase {
        Phase::Completed => return Err(FILE),
        Phase::Queued if job.deadline <= now() => {
            job.phase = Phase::NotSent;
            job.ticket = None;
            store.save(&job).map_err(|_| STORAGE)?;
            return Ok(problem(NOT_SENT, Some(&job.id)));
        }
        // A dead worker releases its lease even on abrupt process termination.
        Phase::Running if job.deadline <= now() || store.lease(&job).is_ok() => {
            job.phase = Phase::Unknown;
            store.save(&job).map_err(|_| STORAGE)?;
        }
        _ => (),
    }
    Ok(waiting(&job))
}

fn run(binding: &Binding, net: &mut (impl Transport + Dispatch), name: &str, args: &Map<String, Value>) -> Outcome {
    binding.session().map_err(|_| AUTH)?;
    let result = if name == "get_image_task" {
        let mut store = Store::open(binding).map_err(|_| STORAGE)?;
        let job = args.get("task_id").and_then(Value::as_str).and_then(|id| store.find(id))
            .ok_or(("IMAGE_TASK_NOT_FOUND", "当前设备和工作目录中没有这项任务。"))?;
        poll(&mut store, job)?
    } else {
        submit(binding, net, name, args)?
    };
    binding.session().map_err(|_| AUTH)?;
    Ok(result)
}

impl<T: Transport + Dispatch> ImageBackend for Backend<T> {
    fn invoke(&mut self, name: &str, args: &Map<String, Value>) -> Value {
        let binding = match self.binding.resolve() {
            Ok(binding) => binding,
            Err(reason) => return Disconnected(reason.message()).invoke(name, args),
        };
        run(binding, &mut self.network, name, args).unwrap_or_else(|err|
            problem(err, args.get("task_id").and_then(Value::as_str)))
    }
}
