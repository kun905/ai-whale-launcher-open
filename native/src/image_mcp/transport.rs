// SPDX-License-Identifier: AGPL-3.0-only
//! Synchronous WinHTTP. Request paths and credentials never originate in tool arguments.
//! Errors intentionally contain no URL, query, body, bearer or native diagnostic text.
use std::ffi::c_void;
use std::ptr::{null, null_mut};
use std::time::{Duration, Instant};
use uuid::Uuid;
use windows::Win32::Networking::WinHttp::*;
use windows::core::{HRESULT, PCWSTR, w};

const HOST: &str = "sub.aigcwhale.top";
const JSON_LIMIT: usize = 256 * 1024;
const IMAGE_LIMIT: usize = 12 * 1024 * 1024;

pub struct Response {
    pub status: u16,
    pub body: Vec<u8>,
    pub content_type: String,
}

pub trait Transport {
    fn request(
        &mut self,
        path: &str,
        bearer: &str,
        post: Option<(&str, &[u8])>,
        request_id: Option<&str>,
    ) -> Result<Response, ()>;
}

pub struct WinHttp;

fn lower_hex(s: &str, n: usize) -> bool {
    s.len() == n && s.bytes().all(|c| c.is_ascii_hexdigit() && !c.is_ascii_uppercase())
}

fn valid_uuid(s: &str) -> bool {
    Uuid::parse_str(s).is_ok_and(|id| !id.is_nil() && id.to_string() == s)
}

fn multipart(mime: &str) -> bool {
    mime.strip_prefix("multipart/form-data; boundary=").is_some_and(|b| {
        (1..=70).contains(&b.len())
            && b.bytes().all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'_'))
    })
}

struct Request<'a> {
    target: &'a str,
    headers: String,
    post: Option<&'a [u8]>,
    limit: usize,
}

enum Origin {
    Gateway,
    #[cfg(test)]
    Loopback(u16),
}

impl<'a> Request<'a> {
    fn api(
        target: &'a str,
        bearer: &str,
        post: Option<(&str, &'a [u8])>,
        request_id: Option<&str>,
    ) -> Result<Self, ()> {
        let device = bearer.strip_prefix("awdev_").is_some_and(|hex| lower_hex(hex, 64));
        let image = bearer.strip_prefix("awi1_").is_some_and(|v| {
            (1..=128).contains(&v.len())
                && v.bytes().all(|c| c.is_ascii_alphanumeric() || b":.-_".contains(&c))
        });
        let valid = match (target, post, request_id) {
            ("/api/v1/launcher/status", None, None) => device,
            ("/api/v1/launcher/image-token", Some(("application/json", b"{}")), None) => device,
            ("/v1/images/generations/local", Some(("application/json", data)), Some(id)) => {
                image && valid_uuid(id) && (1..=65536).contains(&data.len())
            }
            ("/v1/images/edits/local", Some((mime, data)), Some(id)) => {
                image && valid_uuid(id) && multipart(mime)
                    && (1..=IMAGE_LIMIT + 65536).contains(&data.len())
            }
            _ => false,
        };
        if !valid {
            return Err(());
        }
        let mut headers = format!("Accept: application/json\r\nAuthorization: Bearer {bearer}\r\n");
        if let Some((mime, _)) = post {
            headers.push_str(&format!("Content-Type: {mime}\r\n"));
        }
        if let Some(id) = request_id {
            headers.push_str(&format!("Idempotency-Key: {id}\r\n"));
        }
        // A single 12 MiB image takes up to 16 MiB in base64, plus the envelope.
        let limit = if request_id.is_some() { IMAGE_LIMIT / 3 * 4 + JSON_LIMIT } else { JSON_LIMIT };
        Ok(Self { target, headers, post: post.map(|(_, data)| data), limit })
    }

    fn send(&self) -> Result<Response, ()> {
        self.exchange(Origin::Gateway)
    }

    fn exchange(&self, origin: Origin) -> Result<Response, ()> {
        let end = Instant::now() + Duration::from_secs(if self.limit > JSON_LIMIT { 1_080 } else { 10 });
        let (hostname, port, flags) = match origin {
            Origin::Gateway => (HOST, 443, WINHTTP_FLAG_SECURE),
            #[cfg(test)]
            Origin::Loopback(port) => ("127.0.0.1", port, WINHTTP_OPEN_REQUEST_FLAGS(0)),
        };
        let host: Vec<u16> = hostname.encode_utf16().chain([0]).collect();
        let session = session(self.limit > JSON_LIMIT)?;
        let connection = Handle::new(unsafe { WinHttpConnect(session.0, PCWSTR(host.as_ptr()), port, 0) })?;
        let request = self.open(&connection, flags)?;
        let body = self.post.unwrap_or_default();
        let n = u32::try_from(body.len()).map_err(|_| ())?;
        let headers: Vec<u16> = self.headers.encode_utf16().collect();
        // WinHTTP borrows both buffers through ReceiveResponse. There is exactly
        // one send, including when the peer closes before sending a receipt.
        unsafe {
            WinHttpSendRequest(
                request.0,
                Some(&headers),
                (!body.is_empty()).then_some(body.as_ptr().cast()),
                n, n, 0,
            ).map_err(|_| ())?;
            WinHttpReceiveResponse(request.0, null_mut()).map_err(|_| ())?;
        }
        request.response(self.limit, end)
    }

    fn open(&self, connection: &Handle, flags: WINHTTP_OPEN_REQUEST_FLAGS) -> Result<Handle, ()> {
        let path: Vec<u16> = self.target.encode_utf16().chain([0]).collect();
        let verb = if self.post.is_some() { w!("POST") } else { w!("GET") };
        let flags = flags | WINHTTP_FLAG_ESCAPE_DISABLE | WINHTTP_FLAG_ESCAPE_DISABLE_QUERY;
        let req = Handle::new(unsafe {
            WinHttpOpenRequest(connection.0, verb, PCWSTR(path.as_ptr()), PCWSTR::null(),
                PCWSTR::null(), null(), flags)
        })?;
        let disabled = WINHTTP_DISABLE_AUTHENTICATION | WINHTTP_DISABLE_COOKIES
            | WINHTTP_DISABLE_KEEP_ALIVE | WINHTTP_DISABLE_REDIRECTS;
        req.option(WINHTTP_OPTION_DISABLE_FEATURE, &disabled.to_ne_bytes())?;
        req.option(WINHTTP_OPTION_REDIRECT_POLICY, &WINHTTP_OPTION_REDIRECT_POLICY_NEVER.to_ne_bytes())?;
        Ok(req)
    }
}

impl Transport for WinHttp {
    fn request(
        &mut self, path: &str, bearer: &str, post: Option<(&str, &[u8])>, request_id: Option<&str>,
    ) -> Result<Response, ()> {
        Request::api(path, bearer, post, request_id)?.send()
    }
}

// No ambient cookies, proxy credentials, client identity or redirect state is
// shared between any two transactions. Schannel performs normal TLS checks.
fn session(render: bool) -> Result<Handle, ()> {
    let handle = Handle::new(unsafe {
        WinHttpOpen(w!("AIWhale-ImageMCP/1"), WINHTTP_ACCESS_TYPE_NO_PROXY,
            PCWSTR::null(), PCWSTR::null(), 0)
    })?;
    // Allow the gateway's default 900 s image processing budget and transfer.
    let (send, receive) = if render { (60_000, 960_000) } else { (6_000, 6_000) };
    unsafe { WinHttpSetTimeouts(handle.0, 2000, 3000, send, receive) }.map_err(|_| ())?;
    handle.option(WINHTTP_OPTION_CONNECT_RETRIES, &1u32.to_ne_bytes())?;
    // Both DWORDs of WINHTTP_FAILED_CONNECTION_RETRIES are zero.
    handle.option(WINHTTP_OPTION_FAILED_CONNECTION_RETRIES, &[0; 8])?;
    Ok(handle)
}

struct Handle(*mut c_void);

impl Drop for Handle {
    fn drop(&mut self) {
        unsafe { let _ = WinHttpCloseHandle(self.0); }
    }
}

impl Handle {
    fn new(handle: *mut c_void) -> Result<Self, ()> {
        if handle.is_null() { Err(()) } else { Ok(Self(handle)) }
    }

    fn option(&self, key: u32, value: &[u8]) -> Result<(), ()> {
        unsafe { WinHttpSetOption(Some(self.0), key, Some(value)) }.map_err(|_| ())
    }

    fn header(&self, name: u32) -> Result<Option<String>, ()> {
        let mut buffer = [0u16; 1024];
        let mut bytes = size_of_val(&buffer) as u32;
        let result = unsafe {
            WinHttpQueryHeaders(self.0, name, PCWSTR::null(), Some(buffer.as_mut_ptr().cast()),
                &mut bytes, null_mut())
        };
        match result {
            Ok(()) if bytes % 2 == 0 => {
                let data = buffer.get(..bytes as usize / 2).ok_or(())?;
                Ok(Some(String::from_utf16(data).map_err(|_| ())?.trim().to_owned()))
            }
            Err(e) if e.code() == HRESULT::from_win32(ERROR_WINHTTP_HEADER_NOT_FOUND) => Ok(None),
            _ => Err(()),
        }
    }

    fn response(&self, limit: usize, end: Instant) -> Result<Response, ()> {
        let status: u16 = self.header(WINHTTP_QUERY_STATUS_CODE)?.ok_or(())?.parse().map_err(|_| ())?;
        if !(200..=599).contains(&status) || (300..400).contains(&status) {
            return Err(());
        }
        let mime = self.header(WINHTTP_QUERY_CONTENT_TYPE)?.unwrap_or_default();
        let content_type = mime.split(';').next().unwrap_or_default().trim().to_ascii_lowercase();
        let mut response = Response { status, body: Vec::new(), content_type };
        // Only a short JSON 502 from the paid endpoint can contain the
        // gateway's explicit rejection receipt. The adapter never forwards
        // an error body to MCP or disk.
        let receipt = limit > JSON_LIMIT && status == 502 && response.content_type == "application/json";
        if status >= 400 && !receipt {
            return Ok(response);
        }
        let limit = if receipt { 512 } else { limit };
        let expected = self.header(WINHTTP_QUERY_CONTENT_LENGTH)?
            .map(|s| s.parse::<usize>()).transpose().map_err(|_| ())?;
        if expected.is_some_and(|n| n > limit) {
            return Err(());
        }
        let mut chunk = [0u8; 32768];
        loop {
            let remaining = end.saturating_duration_since(Instant::now()).as_millis().min(if limit > JSON_LIMIT { 60_000 } else { 6_000 }) as u32;
            if remaining == 0 {
                return Err(());
            }
            self.option(WINHTTP_OPTION_RECEIVE_TIMEOUT, &remaining.to_ne_bytes())?;
            let mut read = 0;
            unsafe {
                WinHttpReadData(self.0, chunk.as_mut_ptr().cast(), chunk.len() as u32, &mut read)
                    .map_err(|_| ())?;
            }
            if read == 0 {
                break;
            }
            if response.body.len() + read as usize > limit {
                return Err(());
            }
            response.body.extend_from_slice(&chunk[..read as usize]);
        }
        if expected.is_some_and(|n| n != response.body.len()) {
            return Err(());
        }
        Ok(response)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn generation() -> Request<'static> {
        Request::api("/v1/images/generations/local", "awi1_demo",
            Some(("application/json", b"{}")), Some(&Uuid::new_v4().to_string())).unwrap()
    }

    #[test]
    fn route_verb_bearer_and_request_id_are_bound_together() {
        let session = format!("awdev_{}", "a".repeat(64));
        let image = "awi1_1:2:3.1234567890.example-text";
        let id = Uuid::new_v4().to_string();
        let generate = "/v1/images/generations/local";
        let edit = "/v1/images/edits/local";
        let token = "/api/v1/launcher/image-token";
        let json = Some(("application/json", &b"{}"[..]));
        let form = Some(("multipart/form-data; boundary=ABC-123", &b"some form"[..]));
        let poll = format!("/v1/images/tasks/req_{id}");
        let saved = format!("/v1/images/tasks/imgtask_{}", "a".repeat(32));
        assert!(Request::api(token, &session, json, None).is_ok());
        assert!(Request::api("/api/v1/launcher/status", &session, None, None).is_ok());
        assert!(Request::api(generate, image, json, Some(&id)).is_ok());
        assert!(Request::api(edit, image, form, Some(&id)).is_ok());
        assert!(Request::api(&poll, image, None, None).is_err());
        assert!(Request::api(&saved, image, None, None).is_err());
        for path in ["/v1/images/generations/async", "/v1/images/edits/async",
                     "https://sub.aigcwhale.top/store/test.png", "/api/v1/launcher/status"] {
            assert!(Request::api(path, image, json, Some(&id)).is_err());
            assert!(Request::api(path, image, None, None).is_err());
        }
        assert!(Request::api(token, image, json, None).is_err());
        assert!(Request::api(generate, &session, json, Some(&id)).is_err());
        assert!(Request::api(generate, image, json, None).is_err());
        assert!(Request::api(generate, image, json, Some("invalid")).is_err());
        assert!(Request::api(&poll, image, json, Some(&id)).is_err());
        assert!(Request::api(&poll, &session, None, None).is_err());
        assert!(Request::api(&poll, "awi1_one\r\ntwo", None, None).is_err());
        assert!(Request::api("/v1/images/generations", image, json, Some(&id)).is_err());
        assert!(Request::api("/v1/images/tasks/req_bad", image, None, None).is_err());
        assert!(Request::api(edit, image, json, Some(&id)).is_err());
        assert!(Request::api(edit, image, Some(("multipart/form-data; boundary=X\r\nY", b"x")), Some(&id)).is_err());
    }

    #[test]
    fn system_http_options_are_accepted_before_any_send() {
        let session = session(true).unwrap();
        let connection = Handle::new(unsafe { WinHttpConnect(session.0, w!("127.0.0.1"), 443, 0) }).unwrap();
        let plan = generation();
        let req = plan.open(&connection, WINHTTP_FLAG_SECURE).unwrap();
        req.option(WINHTTP_OPTION_RECEIVE_TIMEOUT, &5000u32.to_ne_bytes()).unwrap();
    }

    fn local(plan: &Request, reply: &[u8]) -> (String, Result<Response, ()>) {
        use std::io::{BufRead, BufReader, Read, Write};
        use std::net::TcpListener;
        use std::thread;

        let server = TcpListener::bind("127.0.0.1:0").unwrap();
        let port = server.local_addr().unwrap().port();
        server.set_nonblocking(true).unwrap();
        thread::scope(|scope| {
            let client = scope.spawn(|| plan.exchange(Origin::Loopback(port)));
            let start = Instant::now();
            let socket = loop {
                if let Ok((socket, _)) = server.accept() {
                    break socket;
                }
                assert!(start.elapsed() < Duration::from_secs(5), "No loopback connection");
                thread::sleep(Duration::from_millis(5));
            };
            socket.set_nonblocking(false).unwrap();
            socket.set_read_timeout(Some(Duration::from_secs(3))).unwrap();
            let mut stream = BufReader::new(socket);
            let mut header = String::new();
            while !header.ends_with("\r\n\r\n") {
                assert!(stream.read_line(&mut header).unwrap() > 0);
            }
            if let Some(data) = plan.post {
                let mut body = vec![0; data.len()];
                stream.read_exact(&mut body).unwrap();
                assert_eq!(body, data);
            }
            stream.get_mut().write_all(reply).unwrap();
            drop(stream);
            let response = client.join().unwrap();
            assert!(server.accept().is_err(), "Unexpected replay or redirect");
            (header, response)
        })
    }

    #[test]
    fn winhttp_only_accepts_bounded_json_receipts_for_image_requests() {
        let id = Uuid::new_v4().to_string();
        let plan = Request::api(
            "/v1/images/generations/local","awi1_demo",Some(("application/json",b"{}")),Some(&id)
        ).unwrap();
        let (_,json) = local(&plan,b"HTTP/1.1 502 Bad Gateway\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: 2\r\n\r\n{}");
        assert_eq!(json.unwrap().body,b"{}");
        let (_,html) = local(&plan,b"HTTP/1.1 502 Bad Gateway\r\nContent-Type: text/html\r\nContent-Length: 4\r\n\r\nhtml");
        assert!(html.unwrap().body.is_empty());
        let (_,large) = local(&plan,b"HTTP/1.1 502 Bad Gateway\r\nContent-Type: application/json\r\nContent-Length: 513\r\n\r\n{}");
        assert!(large.is_err());
    }

    #[test]
    fn winhttp_loopback_binds_headers_only_to_gateway_requests() {
        let id = Uuid::new_v4().to_string();
        let plan = Request::api(
            "/v1/images/generations/local", "awi1_demo", Some(("application/json", b"{}")), Some(&id)
        ).unwrap();
        let (headers, result) = local(&plan, b"HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: 2\r\nSet-Cookie: example=test\r\n\r\n{}");
        assert!(headers.contains("Authorization: Bearer awi1_demo\r\n"));
        assert!(headers.contains(&format!("Idempotency-Key: {id}\r\n")));
        let response = result.unwrap();
        assert_eq!(response.status, 200);
        assert_eq!(response.content_type, "application/json");
        assert_eq!(response.body, b"{}");
        let (headers, result) = local(&plan, b"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nAB\r\n1\r\nC\r\n0\r\n\r\n");
        assert!(headers.starts_with("POST /v1/images/generations/local HTTP/"));
        assert!(!headers.to_ascii_lowercase().contains("cookie:"));
        assert_eq!(result.unwrap().body, b"ABC");
    }

    #[test]
    fn winhttp_loopback_rejects_redirects_partial_and_oversized_replies() {
        let mut plan = generation();
        plan.limit = 3;
        for reply in [
            "HTTP/1.1 302 Found\r\nLocation: /redirect-target\r\nContent-Length: 0\r\n\r\n",
            "HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\nab",
            "HTTP/1.1 200 OK\r\nContent-Length: 4\r\n\r\nabcd",
            "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n4\r\nABCD\r\n0\r\n\r\n",
        ] {
            assert!(local(&plan, reply.as_bytes()).1.is_err());
        }
        let response = local(&plan, b"HTTP/1.1 410 Gone\r\nContent-Length: 7\r\n\r\nprivate").1.unwrap();
        assert_eq!(response.status, 410);
        assert!(response.body.is_empty());
    }

    #[test]
    fn interrupted_and_timed_out_posts_are_never_resent() {
        let id = Uuid::new_v4().to_string();
        let plan = Request::api(
            "/v1/images/generations/local", "awi1_example", Some(("application/json", b"{}")), Some(&id)
        ).unwrap();
        // The loopback fixture checks for a second connection after every call.
        assert!(local(&plan, b"").1.is_err());
        let timeout = local(&plan, b"HTTP/1.1 408 Request Timeout\r\nContent-Length: 0\r\n\r\n");
        assert_eq!(timeout.1.unwrap().status, 408);
    }
}
