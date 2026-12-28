// SPDX-License-Identifier: AGPL-3.0-only
//! M7.1 fixtures, real MCP calls, Windows DPAPI, WIC and temporary local files.
// The test adapter is never selectable in a production executable.
use super::*;
use super::super::{access, files, Server, Phase as RpcPhase};
use std::collections::VecDeque;
use std::path::{Path, PathBuf};
use tempfile::TempDir;

const PNG: &[u8] = include_bytes!("../../../docs/M7.0/sun.png");
const EDITED: &[u8] = include_bytes!("../../../docs/M7.0/moon.png");
const REMOTE: &str = "imgtask_0123456789abcdef0123456789abcdef";
const URL: &str = "https://sub.aigcwhale.top/store/img.png?Signature=private-parameter";
const PROMPT: &str = "不应泄漏到结果或任务日志";
const TOKEN_VALUE: &str = "awi1_test-only";

fn session() -> String { format!("awdev_{}", "a".repeat(64)) }

fn reply_json(status: u16, value: Value) -> Response {
    Response { status, body: value.to_string().into_bytes(), content_type:"application/json".into() }
}

struct Gateway {
    models: Vec<&'static str>,
    device: i64,
    group: Option<i64>,
    can_submit: bool,
    enabled: bool,
    posts: Vec<(String,String,String,Vec<u8>)>,
    packets: VecDeque<Vec<u8>>,
    responses: VecDeque<Response>,
    tokens: usize,
    checks: usize,
    mode: &'static str,
    fail_spawn: bool,
    revoke_on_post: Option<PathBuf>,
}

impl Gateway {
    fn new() -> Self {
        Self { device:7, group:Some(14), can_submit:true, enabled:true, posts:vec![],
            models:vec![MODELS[0],MODELS[2]],
            packets:VecDeque::new(), responses:VecDeque::new(), tokens:0, checks:0,
            mode:"local", fail_spawn:false, revoke_on_post:None }
    }

    fn finish(&mut self, bytes: &[u8]) {
        self.responses.push_back(reply_json(200,json!({"data":[{"b64_json":STANDARD.encode(bytes)}]})));
    }
}

impl Dispatch for Gateway {
    fn dispatch(&mut self, _: &Binding, _: &Job, packet:&[u8]) -> Result<(),()> {
        if self.fail_spawn { return Err(()); }
        self.packets.push_back(packet.to_vec());
        Ok(())
    }
}

impl Transport for Gateway {
    fn request(&mut self, path:&str, bearer:&str, post:Option<(&str,&[u8])>, request_id:Option<&str>) -> Result<Response,()> {
        if path == STATUS || path == TOKEN {
            assert_eq!(bearer, session());
            assert!(request_id.is_none());
            if path == STATUS {
                self.checks += 1;
                assert!(post.is_none());
                let mut image = json!({"enabled":self.enabled,"available":true,"can_submit":self.can_submit,
                    "can_poll":false,"billing":"balance","mode":self.mode,"models":self.models,
                    "operations":["generate_image","edit_image","get_image_task"]});
                if let Some(group) = self.group { image["group_id"] = json!(group); }
                return Ok(reply_json(200,json!({"code":0,"data":{"device_id":self.device,"image":image}})));
            }
            assert_eq!(post.unwrap().1, b"{}");
            self.tokens += 1;
            return Ok(reply_json(200,json!({"code":0,"data":{"token":TOKEN_VALUE}})));
        }
        assert_eq!(bearer,TOKEN_VALUE);
        if let Some((mime, bytes)) = post {
            let uuid = request_id.unwrap();
            assert_eq!(Uuid::parse_str(uuid).unwrap().to_string(), uuid);
            self.posts.push((path.to_owned(),uuid.to_owned(),mime.to_owned(),bytes.to_vec()));
            if let Some(root) = self.revoke_on_post.take() { grant(&root, 'c'); }
            return self.responses.pop_front().ok_or(());
        }
        panic!("remote polling is forbidden")
    }
}

type Client = Server<Backend<Gateway>>;

fn grant(root:&Path, generation:char) -> access::Grant {
    let grant = access::Grant {
        version:2, provider:"sub2api".into(), device_id:7, group_id:14,
        session_sha256:hash(session().as_bytes()), helper_sha256:"f".repeat(64),
        activation:generation.to_string().repeat(32), model:Some(MODELS[2].into()),
    };
    for (name,raw) in [("device.dpapi",session().into_bytes()),("image-access.dpapi",serde_json::to_vec(&grant).unwrap())] {
        files::write(&root.join(name), &access::dpapi(&raw,true).unwrap(), true).unwrap();
    }
    grant
}

impl Connection {
    fn active(&self) -> &Binding {
        let Self::Ready(binding) = self else { panic!("expected a verified binding") };
        binding
    }
}

fn open(root:&Path, grant:access::Grant, network:Gateway) -> Client {
    let binding = Binding::bind(root.to_path_buf(),grant).unwrap();
    let mut client = Server::new(Backend {binding:Connection::Ready(binding),network});
    client.phase = RpcPhase::Ready;
    client
}

fn fixture() -> (TempDir,Client) {
    let d = tempfile::tempdir().unwrap();
    let root = d.path().join("生图 测试");
    let client = open(&root,grant(&root,'a'),Gateway::new());
    (d,client)
}

fn call(client:&mut Client, name:&str, arguments:Value) -> Value {
    let message = json!({"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":name,"arguments":arguments}});
    let mut bytes = Vec::new();
    wire::serve(format!("{message}\n").as_bytes(), &mut bytes, |msg| client.dispatch(msg)).unwrap();
    assert!(bytes.len() <= 56 * 1024);
    let raw = String::from_utf8(bytes).unwrap();
    for secret in [TOKEN_VALUE, PROMPT, REMOTE, "private-parameter", &session()] {
        assert!(!raw.contains(secret));
    }
    let value:Value = serde_json::from_str(&raw).unwrap();
    let out = &value["result"];
    let detail = out["structuredContent"].clone();
    assert_eq!(serde_json::from_str::<Value>(out["content"][0]["text"].as_str().unwrap()).unwrap(),detail);
    if detail["status"] == "completed" {
        let image = &out["content"][1];
        assert_eq!(image["mimeType"], "image/png");
        assert!(STANDARD.decode(image["data"].as_str().unwrap()).unwrap().len() <= 36 * 1024);
    }
    detail
}

fn generate(client:&mut Client) -> Value {
    call(client,"generate_image",json!({"prompt":PROMPT}))
}

fn poll_job(client:&mut Client, id:&str) -> Value {
    call(client, "get_image_task", json!({"task_id":id}))
}

fn execute(client:&mut Client) -> Vec<u8> {
    let packet = client.backend.network.packets.pop_front().unwrap();
    worker(client.backend.binding.active(), &mut client.backend.network, &packet).unwrap();
    packet
}

#[test]
fn auto_ranks_only_offered_models_and_never_substitutes_an_explicit_choice() {
    let (_d,mut client) = fixture();
    let binding = client.backend.binding.active();
    let net = &mut client.backend.network;
    for op in ["generate_image","edit_image"] {
        for (i, &top) in MODELS.iter().enumerate() {
            net.models = MODELS[i..].iter().copied().rev().collect();
            net.models.insert(0, "gpt-image-99");
            assert_eq!(check_caps(binding,net,op,None).unwrap(),top);
            assert_eq!(check_caps(binding,net,op,Some("gpt-image-2")).unwrap(),"gpt-image-2");
            if i > 0 {
                assert_eq!(check_caps(binding,net,op,Some(MODELS[i-1])),Err(MODEL));
            }
        }
        net.models.clear();
        assert_eq!(check_caps(binding,net,op,None),Err(MODEL));
    }
    assert_eq!(net.tokens,0);
    assert!(net.posts.is_empty());
}

#[test]
fn all_models_reach_the_correct_generate_and_edit_request() {
    let catalog = super::super::tools::catalog();
    for i in 0..2 {
        assert_eq!(catalog["tools"][i]["inputSchema"]["properties"]["model"]["enum"],json!(MODELS));
    }
    for &m in MODELS {
        let (_d,mut client) = fixture();
        client.backend.network.models=MODELS.to_vec();
        let first=call(&mut client,"generate_image",json!({"prompt":"first","model":m}));
        client.backend.network.finish(PNG);
        execute(&mut client);
        assert_eq!(wire::parse(&client.backend.network.posts[0].3).unwrap()["model"],m);
        let done=poll_job(&mut client,first["task_id"].as_str().unwrap());
        let edit=call(&mut client,"edit_image",json!({"prompt":"next","model":m,"reference_id":done["reference_id"]}));
        assert_eq!(edit["status"],"pending");
        client.backend.network.finish(EDITED);
        execute(&mut client);
        let posts=&client.backend.network.posts;
        assert_eq!(posts.len(),2);
        assert_eq!(posts[1].0,EDIT);
        assert!(String::from_utf8_lossy(&posts[1].3).contains(&format!("\r\n\r\n{m}\r\n")));
    }
}

#[test]
fn single_use_worker_saves_locally_edits_exact_bytes_and_polls_offline() {
    let (_d,mut client) = fixture();
    let first = generate(&mut client);
    let id = first["task_id"].as_str().unwrap();
    assert_eq!(first["status"], "pending");
    assert_eq!(generate(&mut client), first);
    assert_eq!(poll_job(&mut client,id), first);
    assert_eq!(client.backend.network.packets.len(), 1);
    assert_eq!(client.backend.network.tokens, 0);
    client.backend.network.finish(PNG);
    let packet = execute(&mut client);
    assert!(worker(client.backend.binding.active(), &mut client.backend.network, &packet).is_err());
    assert_eq!(client.backend.network.posts.len(), 1);
    let (path,_,_,body) = &client.backend.network.posts[0];
    assert_eq!(path,GENERATE);
    assert_eq!(wire::parse(body).unwrap(),json!({"model":MODELS[2],"prompt":PROMPT,"size":"auto"}));
    let checks = client.backend.network.checks;
    client.backend.network.enabled = false;
    let done = poll_job(&mut client,id);
    assert_eq!(done["status"],"completed");
    let file = PathBuf::from(done["path"].as_str().unwrap());
    assert_eq!(std::fs::read(&file).unwrap(),PNG);
    assert_eq!(done,poll_job(&mut client,id));
    assert_eq!(client.backend.network.checks,checks);
    assert_eq!(client.backend.network.tokens,1);
    client.backend.network.enabled = true;
    let edit = call(&mut client,"edit_image",json!({"prompt":"edit","reference_id":done["reference_id"],"model":MODELS[0]}));
    assert_eq!(edit["status"],"pending");
    client.backend.network.finish(EDITED);
    execute(&mut client);
    let (path,uuid2,mime,form) = &client.backend.network.posts[1];
    assert_eq!(path, EDIT);
    assert_ne!(uuid2,&client.backend.network.posts[0].1);
    assert!(mime.starts_with("multipart/form-data; boundary="));
    assert!(form.windows(PNG.len()).any(|w| w==PNG));
    assert!(!String::from_utf8_lossy(form).contains("生图 测试"));
    let after = poll_job(&mut client,edit["task_id"].as_str().unwrap());
    assert_ne!(after["reference_id"],done["reference_id"]);
    assert_eq!(std::fs::read(after["path"].as_str().unwrap()).unwrap(),EDITED);
    assert_eq!(std::fs::read(&file).unwrap(),PNG);
    let log = std::fs::read(file.parent().unwrap().join("jobs.dpapi")).unwrap();
    let clear = String::from_utf8(access::dpapi(&log,false).unwrap()).unwrap();
    for private in [PROMPT,URL,TOKEN_VALUE,&session()] { assert!(!clear.contains(private)) }
    std::fs::write(file,b"changed by user").unwrap();
    assert_eq!(poll_job(&mut client,id)["code"],FILE.0);
    let reject = call(&mut client,"edit_image",json!({"prompt":"test","reference_id":done["reference_id"]}));
    assert_eq!(reject["code"],REFERENCE.0);
    assert_eq!(client.backend.network.posts.len(),2);
}

#[test]
fn revoked_or_replaced_pairing_and_mismatched_devices_never_submit() {
    let (d,mut client) = fixture();
    client.backend.network.device = 77;
    assert_eq!(generate(&mut client)["code"],AUTH.0);
    client.backend.network.device = 7;
    client.backend.network.enabled = false;
    assert_eq!(generate(&mut client)["code"],AUTH.0);
    client.backend.network.enabled = true;
    client.backend.network.can_submit = false;
    assert_eq!(generate(&mut client)["code"],QUOTA.0);
    client.backend.network.can_submit = true;
    let wrong = call(&mut client,"generate_image",json!({"prompt":"test","model":MODELS[1]}));
    assert_eq!(wrong["code"],MODEL.0);
    let root = d.path().join("生图 测试");
    files::write(&root.join("device.dpapi"),&access::dpapi(b"changed",true).unwrap(),true).unwrap();
    assert_eq!(generate(&mut client)["code"],AUTH.0);
    grant(&root,'b');
    assert_eq!(generate(&mut client)["code"],AUTH.0);
    assert_eq!(client.backend.network.tokens,0);
    assert!(client.backend.network.posts.is_empty());
}

#[test]
fn changed_group_prevents_submission_even_after_worker_is_queued() {
    let (_d,mut client) = fixture();
    for group in [None, Some(-1), Some(0), Some(3), Some(6), Some(25), Some(15)] {
        client.backend.network.group = group;
        assert_eq!(generate(&mut client)["code"], AUTH.0);
        let explicit = call(&mut client,"generate_image",json!({"prompt":PROMPT,"model":MODELS[0]}));
        assert_eq!(explicit["code"], AUTH.0);
    }
    assert_eq!(client.backend.network.tokens, 0);
    assert!(client.backend.network.posts.is_empty());
    client.backend.network.group = Some(14);
    let accepted = generate(&mut client);
    let id = accepted["task_id"].as_str().unwrap();
    client.backend.network.group = Some(15);
    execute(&mut client);
    assert_eq!(poll_job(&mut client,id)["code"], NOT_SENT.0);
    assert_eq!(client.backend.network.tokens, 0);
    assert!(client.backend.network.posts.is_empty());
}

#[test]
fn renewed_grant_for_another_group_cannot_reuse_the_old_task_journal() {
    let (d,mut first) = fixture();
    let pending = generate(&mut first);
    let root = d.path().join("生图 测试");
    let mut next = grant(&root,'b');
    next.group_id = 15;
    let protected = access::dpapi(&serde_json::to_vec(&next).unwrap(),true).unwrap();
    files::write(&root.join("image-access.dpapi"),&protected,true).unwrap();
    let mut network = Gateway::new();
    network.group = Some(15);
    let mut second = open(&root,next,network);
    let lookup = call(&mut second,"get_image_task",json!({"task_id":pending["task_id"]}));
    assert_eq!(lookup["code"], "IMAGE_TASK_NOT_FOUND");
    assert_eq!(second.backend.network.tokens, 0);
    assert!(second.backend.network.posts.is_empty());
    assert_eq!(generate(&mut first)["code"], AUTH.0);
    assert!(first.backend.network.posts.is_empty());
}

#[test]
fn legacy_or_invalid_group_grants_cannot_authorize_a_call() {
    let (d,mut client) = fixture();
    let file = d.path().join("生图 测试").join("image-access.dpapi");
    let grant = serde_json::to_value(&client.backend.binding.active().grant).unwrap();
    for (version,group) in [(1,None), (1,Some(14)), (2,None), (2,Some(-1)), (2,Some(0)),
                            (2,Some(3)), (2,Some(6)), (2,Some(25))] {
        let mut edited = grant.clone();
        edited["version"] = json!(version);
        if let Some(id) = group { edited["group_id"] = json!(id); }
        else { edited.as_object_mut().unwrap().remove("group_id"); }
        files::write(&file,&access::dpapi(&serde_json::to_vec(&edited).unwrap(),true).unwrap(),true).unwrap();
        assert!(serde_json::from_value::<access::Grant>(edited).map_or(true, |g|
            Binding::bind(file.parent().unwrap().to_path_buf(),g).is_err()));
        assert_eq!(generate(&mut client)["code"], AUTH.0);
    }
    assert_eq!(client.backend.network.tokens, 0);
    assert!(client.backend.network.posts.is_empty());
}

#[test]
fn lock_and_damaged_journal_fail_closed_before_billing() {
    let (_d,mut client) = fixture();
    let guard = Store::open(client.backend.binding.active()).unwrap();
    assert_eq!(generate(&mut client)["code"],STORAGE.0);
    drop(guard);
    let log = client.backend.binding.active().folder.join("jobs.dpapi");
    files::write(&log,b"incomplete",false).unwrap();
    assert_eq!(generate(&mut client)["code"],STORAGE.0);
    assert_eq!(std::fs::read(log).unwrap(),b"incomplete");
    assert!(client.backend.network.posts.is_empty());
}

#[test]
fn executable_and_dpapi_binding_must_both_match() {
    let dir = tempfile::tempdir().unwrap();
    let root = dir.path().to_path_buf();
    let mut record = grant(&root,'c');
    let sample = b"test helper bytes";
    record.helper_sha256 = hash(sample);
    let path = root.join("ImageMcp")
        .join(format!("v{}-{}", super::super::VERSION, record.helper_sha256))
        .join("WhaleImageMcp.exe");
    files::write(&path,sample,false).unwrap();
    assert!(Binding::verify(root.clone(),path.clone()).is_err());
    files::write(&root.join("image-access.dpapi"),
        &access::dpapi(&serde_json::to_vec(&record).unwrap(),true).unwrap(),true).unwrap();
    let binding = Binding::verify(root.clone(),path.clone()).unwrap();
    assert_eq!(binding.session().unwrap(),session());
    files::write(&path,b"other helper bytes",true).unwrap();
    assert!(Binding::verify(root.clone(),path).is_err());
    files::write(&root.join("image-access.dpapi"),&access::dpapi(b"{}",true).unwrap(),true).unwrap();
    assert!(binding.session().is_err());
}

fn install_fixture(root: &Path, generation: char) -> PathBuf {
    let mut record = grant(root, generation);
    let sample = b"test helper bytes";
    record.helper_sha256 = hash(sample);
    let exe = root.join("ImageMcp").join(format!("v{}-{}", super::super::VERSION, record.helper_sha256))
        .join("WhaleImageMcp.exe");
    if !exe.exists() { files::write(&exe, sample, false).unwrap(); }
    files::write(&root.join("image-access.dpapi"),
        &access::dpapi(&serde_json::to_vec(&record).unwrap(),true).unwrap(),true).unwrap();
    exe
}

fn start_fixture(root: &Path, exe: &Path) -> Client {
    let binding = Connection::start(Startup::capture(root.to_owned(), exe.to_owned()));
    let mut client = Server::new(Backend { binding, network: Gateway::new() });
    client.phase = RpcPhase::Ready;
    client
}

fn exclusive(file: &Path) -> std::fs::File {
    use std::os::windows::fs::OpenOptionsExt;
    std::fs::OpenOptions::new().read(true).share_mode(0).open(file).unwrap()
}

fn assert_no_request(client: &Client) {
    let network = &client.backend.network;
    assert_eq!((network.checks, network.tokens, network.packets.len(), network.posts.len()), (0,0,0,0));
}

#[test]
fn windows_executable_spelling_still_requires_the_approved_file_and_hash() {
    let dir = tempfile::tempdir().unwrap();
    let root = dir.path();
    let exe = install_fixture(root, 'a');
    let extended = PathBuf::from(format!(r"\\?\{}", exe.display()));
    let lower = PathBuf::from(exe.to_str().unwrap().to_ascii_lowercase());
    for path in [&extended, &lower] {
        let mut client = start_fixture(root, path);
        assert_eq!(poll_job(&mut client, "job_zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")["code"], "IMAGE_TASK_NOT_FOUND");
        assert_no_request(&client);
    }
    files::write(&exe, b"unapproved", true).unwrap();
    assert!(Binding::verify(root.to_owned(), lower).is_err());
}

#[test]
fn locked_startup_recovers_in_same_stdio_without_submitting_or_replaying() {
    let dir = tempfile::tempdir().unwrap();
    let root = dir.path();
    let exe = install_fixture(root, 'a');
    for path in [root.join("image-access.dpapi"), root.join("device.dpapi"), exe.clone()] {
        let lock = exclusive(&path);
        let mut client = start_fixture(root, &exe);
        let denied = generate(&mut client);
        assert_eq!(denied["code"], "IMAGE_NOT_CONNECTED");
        assert!(!denied.to_string().contains("dpapi"));
        assert_no_request(&client);
        drop(lock);
        let local = poll_job(&mut client, "job_zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz");
        assert_eq!(local["code"], "IMAGE_TASK_NOT_FOUND");
        assert_no_request(&client);
    }
}

#[test]
fn waiting_or_unpaired_process_never_adopts_a_later_opt_in() {
    let dir = tempfile::tempdir().unwrap();
    let root = dir.path();
    let exe = install_fixture(root, 'a');
    let gate = root.join("image-access.dpapi");
    let lock = exclusive(&gate);
    let mut waiting = start_fixture(root, &exe);
    drop(lock);
    files::write(&gate,&access::dpapi(b"{}",true).unwrap(),true).unwrap();
    let mut disarmed = start_fixture(root, &exe);
    std::fs::remove_file(&gate).unwrap();
    let mut missing = start_fixture(root, &exe);
    install_fixture(root, 'b');
    for client in [&mut waiting, &mut disarmed, &mut missing] {
        assert_eq!(generate(client)["code"], "IMAGE_NOT_CONNECTED");
        assert_no_request(client);
    }
    let mut fresh = start_fixture(root, &exe);
    assert_eq!(poll_job(&mut fresh, "job_zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")["code"], "IMAGE_TASK_NOT_FOUND");
    assert_no_request(&fresh);
}

#[test]
fn short_lock_during_idle_host_check_does_not_stop_host_or_skip_revocation() {
    let dir = tempfile::tempdir().unwrap();
    let root = dir.path();
    let exe = install_fixture(root, 'a');
    let binding = Binding::verify(root.to_owned(), exe).unwrap();
    let first = binding.grant_stamp().unwrap();
    let lock = exclusive(&root.join("device.dpapi"));
    let release = std::thread::spawn(move || {
        std::thread::sleep(std::time::Duration::from_millis(65));
        drop(lock);
    });
    assert_eq!(binding.grant_stamp().unwrap(), first);
    release.join().unwrap();
    install_fixture(root, 'b');
    assert_ne!(binding.grant_stamp().unwrap(), first);
    assert!(binding.session().is_err());
}


#[test]
fn lost_reply_restarts_locally_without_a_second_post() {
    let (d,mut first) = fixture();
    let pending = generate(&mut first);
    execute(&mut first);
    assert_eq!(first.backend.network.posts.len(), 1);
    let root = d.path().join("生图 测试");
    let mut second = open(&root, grant(&root,'b'), Gateway::new());
    let unknown = poll_job(&mut second, pending["task_id"].as_str().unwrap());
    assert_eq!(unknown["status"],"unknown");
    assert_eq!(unknown["code"],UNKNOWN.0);
    assert!(unknown.get("retry_after_seconds").is_none());
    assert_eq!(generate(&mut second),unknown);
    assert_eq!(second.backend.network.checks,0);
    assert!(second.backend.network.packets.is_empty());
}

#[test]
fn only_explicit_no_usage_receipt_survives_restart_as_undelivered() {
    let receipt = json!({"error":{"code":"image_delivery_rejected","type":"image_delivery_rejected",
        "message":"image not delivered; usage not submitted"}});
    let (d,mut first)=fixture();
    let pending=generate(&mut first);
    let id=pending["task_id"].as_str().unwrap();
    first.backend.network.responses.push_back(reply_json(502,receipt.clone()));
    execute(&mut first);
    let rejected=poll_job(&mut first,id);
    assert_eq!(rejected["status"],"failed");
    assert_eq!(rejected["code"],UNDELIVERED.0);
    assert!(rejected.get("retry_after_seconds").is_none());
    assert_eq!(first.backend.network.posts.len(),1);
    let root=d.path().join("生图 测试");
    let mut second=open(&root,grant(&root,'b'),Gateway::new());
    assert_eq!(poll_job(&mut second,id),rejected);
    assert!(second.backend.network.posts.is_empty());
    let mut fake=reply_json(502,receipt.clone());
    fake.content_type="text/html".into();
    assert!(!delivery_rejected(&fake));
    assert!(!delivery_rejected(&reply_json(503,receipt.clone())));
    let mut fake=reply_json(502,receipt.clone());
    fake.body.resize(513,b' ');
    assert!(!delivery_rejected(&fake));
    let mut extra=receipt;
    extra["error"]["detail"]=json!(PROMPT);
    assert!(!delivery_rejected(&reply_json(502,extra)));
}

#[test]
fn malformed_results_or_ambiguous_replies_never_publish_or_replay() {
    let encoded = STANDARD.encode(PNG);
    for response in [
        reply_json(200,json!({"data":[{"url":URL}]})),
        reply_json(200,json!({"data":[{"b64_json":encoded,"url":URL}]})),
        reply_json(200,json!({"data":[{"b64_json":encoded},{"b64_json":encoded}]})),
        reply_json(200,json!({"data":[{"b64_json":"@invalid"}]})),
        reply_json(200,json!({"data":[{"b64_json":"YWJj"}]})),
        reply_json(200,json!({"data":[{"b64_json":STANDARD.encode(&PNG[..PNG.len()/2])}]})),
        reply_json(202,json!({"task_id":REMOTE})),
        reply_json(409,json!({"code":"duplicate"})),
        reply_json(502,json!({"error":PROMPT})),
        reply_json(502,json!({"error":{"code":"image_response_error","type":"image_response_error"}})),
        reply_json(502,json!({"error":{"code":"image_delivery_rejected"}})),
    ] {
        let (_d,mut client) = fixture();
        let pending = generate(&mut client);
        client.backend.network.responses.push_back(response);
        execute(&mut client);
        let id = pending["task_id"].as_str().unwrap();
        let unknown = poll_job(&mut client,id);
        assert_eq!(unknown["code"],UNKNOWN.0);
        assert_eq!(generate(&mut client),unknown);
        assert_eq!(client.backend.network.posts.len(),1);
        let folder = &client.backend.binding.active().folder;
        assert_eq!(std::fs::read_dir(folder).unwrap().count(),2);
    }
}

#[test]
fn invalid_packet_and_revoked_activation_cannot_claim_or_charge() {
    let (d,mut client) = fixture();
    generate(&mut client);
    let packet = client.backend.network.packets.pop_front().unwrap();
    let mut change:Work = serde_json::from_slice(&packet).unwrap();
    change.prompt = "replacement".into();
    let binding = client.backend.binding.active();
    assert!(worker(binding,&mut client.backend.network,&serde_json::to_vec(&change).unwrap()).is_err());
    let root = d.path().join("生图 测试");
    let next = Binding::bind(root.clone(),grant(&root,'b')).unwrap();
    assert!(worker(&next,&mut client.backend.network,&packet).is_err());
    assert!(worker(binding,&mut client.backend.network,&packet).is_err());
    assert_eq!(client.backend.network.tokens,0);
    assert!(client.backend.network.posts.is_empty());
}

#[test]
fn dead_worker_and_legacy_jobs_are_not_silently_resubmitted() {
    for phase in [Phase::Running, Phase::Pending] {
        let (_d,mut client) = fixture();
        let pending = generate(&mut client);
        let id = pending["task_id"].as_str().unwrap();
        let mut store = Store::open(client.backend.binding.active()).unwrap();
        let mut job = store.find(id).unwrap();
        let lease = store.lease(&job).unwrap();
        job.phase = phase;
        job.ticket = None;
        store.save(&job).unwrap();
        drop(store);
        if phase == Phase::Running { assert_eq!(poll_job(&mut client,id),pending); }
        drop(lease);
        assert_eq!(poll_job(&mut client,id)["code"],UNKNOWN.0);
        assert_eq!(generate(&mut client)["task_id"],id);
        assert_eq!(client.backend.network.checks,1);
    }
}

#[test]
fn activation_change_during_paid_call_keeps_result_in_original_scope() {
    let (d,mut client) = fixture();
    let pending = generate(&mut client);
    let id = pending["task_id"].as_str().unwrap();
    let root = d.path().join("生图 测试");
    let before = client.backend.binding.active().grant_stamp().unwrap();
    client.backend.network.revoke_on_post = Some(root.clone());
    client.backend.network.finish(PNG);
    execute(&mut client);
    assert_ne!(before,client.backend.binding.active().grant_stamp().unwrap());
    assert_eq!(poll_job(&mut client,id)["code"],AUTH.0);
    let mut renewed = open(&root, grant(&root,'d'), Gateway::new());
    let saved = poll_job(&mut renewed,id);
    assert_eq!(std::fs::read(saved["path"].as_str().unwrap()).unwrap(), PNG);
    assert_eq!(renewed.backend.network.checks,0);
}

#[test]
fn crash_after_atomic_publish_recovers_without_reposting_and_expired_queue_cannot_run() {
    let (_d,mut client) = fixture();
    let pending = generate(&mut client);
    let id = pending["task_id"].as_str().unwrap();
    let binding = client.backend.binding.active();
    let mut store = Store::open(binding).unwrap();
    let mut job = store.find(id).unwrap();
    job.phase = Phase::Running;
    job.ticket = None;
    store.store_image(&mut job, PNG.to_vec()).unwrap();
    drop(store);
    assert_eq!(poll_job(&mut client,id)["status"],"completed");
    client.backend.network.packets.clear();
    let next = generate(&mut client);
    let next_id = next["task_id"].as_str().unwrap();
    let binding = client.backend.binding.active();
    let mut store = Store::open(binding).unwrap();
    let mut expired = store.find(next_id).unwrap();
    expired.deadline = now().saturating_sub(1);
    store.save(&expired).unwrap();
    drop(store);
    let packet = client.backend.network.packets.pop_front().unwrap();
    assert!(worker(binding,&mut client.backend.network,&packet).is_err());
    assert_eq!(poll_job(&mut client,next_id)["code"],NOT_SENT.0);
    assert!(client.backend.network.posts.is_empty());
}

#[test]
fn windows_pipe_claims_each_packet_once_without_a_task_file() {
    let (_d,mut client) = fixture();
    let binding = client.backend.binding.active();
    let mut inbox = super::super::local_host::Inbox::new(binding).unwrap();
    assert!(super::super::local_host::Inbox::new(binding).is_err());
    assert!(inbox.receive().unwrap().is_none(), "idle host should accept the next job");
    for i in 0..3 {
        let first = call(&mut client,"generate_image",json!({"prompt":format!("{}{}",PROMPT,i)}));
        let binding = client.backend.binding.active();
        let job = Store::open(binding).unwrap().find(first["task_id"].as_str().unwrap()).unwrap();
        let packet = client.backend.network.packets.pop_front().unwrap();
        client.backend.network.finish(PNG);
        std::thread::scope(|scope| {
            let send = scope.spawn(|| WinHttp.dispatch(binding, &job, &packet));
            let received = inbox.receive().unwrap().expect("missing pipe message");
            assert_eq!(received,packet);
            worker(binding,&mut client.backend.network,&received).unwrap();
            send.join().unwrap().unwrap();
        });
        assert_eq!(poll_job(&mut client,&job.id)["status"],"completed");
    }
    assert_eq!(client.backend.network.posts.len(),3);
}

#[test]
fn old_gateway_spawn_failure_and_rejection_are_distinct() {
    let (_d,mut client) = fixture();
    client.backend.network.mode = "async";
    assert_eq!(generate(&mut client)["code"],AUTH.0);
    client.backend.network.mode = "local";
    client.backend.network.fail_spawn = true;
    assert_eq!(generate(&mut client)["code"],NOT_SENT.0);
    client.backend.network.fail_spawn = false;
    let pending = generate(&mut client);
    client.backend.network.responses.push_back(reply_json(403,json!({"error":PROMPT})));
    execute(&mut client);
    assert_eq!(poll_job(&mut client,pending["task_id"].as_str().unwrap())["code"],REJECTED.0);
    assert_eq!(client.backend.network.posts.len(),1);
}
