// SPDX-License-Identifier: AGPL-3.0-only
//! UTF-8 JSON-RPC frames. Never reflect untrusted input in error messages.
use serde::de::{self, Deserialize, Deserializer, MapAccess, SeqAccess, Visitor};
use serde_json::{Map, Value};
use std::fmt;
use std::io::{self, BufRead, Read, Write};

const MAX_INPUT: usize = 64 * 1024;
const MAX_OUTPUT: usize = 56 * 1024;

// Value normally keeps the last duplicate key. Reject ambiguous operations,
// including escaped spellings, before any tool is selected.
struct Unique(Value);

pub fn parse(bytes: &[u8]) -> Option<Value> {
    serde_json::from_slice::<Unique>(bytes).ok().map(|v| v.0)
}

impl<'de> Deserialize<'de> for Unique {
    fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
        deserializer.deserialize_any(JsonVisitor)
    }
}

struct JsonVisitor;
impl<'de> Visitor<'de> for JsonVisitor {
    type Value = Unique;

    fn expecting(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("a JSON value with unique keys")
    }

    fn visit_unit<E>(self) -> Result<Unique, E> { Ok(Unique(Value::Null)) }
    fn visit_bool<E>(self, v: bool) -> Result<Unique, E> { Ok(Unique(v.into())) }
    fn visit_str<E>(self, v: &str) -> Result<Unique, E> { Ok(Unique(v.into())) }
    fn visit_i64<E>(self, v: i64) -> Result<Unique, E> { Ok(Unique(v.into())) }
    fn visit_u64<E>(self, v: u64) -> Result<Unique, E> { Ok(Unique(v.into())) }
    fn visit_f64<E>(self, v: f64) -> Result<Unique, E> { Ok(Unique(v.into())) }

    fn visit_seq<S: SeqAccess<'de>>(self, mut seq: S) -> Result<Unique, S::Error> {
        let mut values = Vec::new();
        while let Some(Unique(item)) = seq.next_element()? {
            values.push(item);
        }
        Ok(Unique(Value::Array(values)))
    }

    fn visit_map<M: MapAccess<'de>>(self, mut map: M) -> Result<Unique, M::Error> {
        let mut fields = Map::new();
        while let Some(key) = map.next_key::<String>()? {
            if fields.contains_key(&key) {
                return Err(de::Error::custom("duplicate key"));
            }
            let Unique(value) = map.next_value()?;
            fields.insert(key, value);
        }
        Ok(Unique(Value::Object(fields)))
    }
}

pub fn serve(
    mut input: impl BufRead,
    mut output: impl Write,
    mut dispatch: impl FnMut(Value) -> Option<Value>,
) -> io::Result<()> {
    let mut line = Vec::new();
    loop {
        line.clear();
        let count = input.by_ref().take((MAX_INPUT + 2) as u64).read_until(b'\n', &mut line)?;
        if count == 0 {
            return Ok(());
        }
        let complete = line.last() == Some(&b'\n');
        if complete {
            line.pop();
            if line.last() == Some(&b'\r') {
                line.pop();
            }
        } else if line.len() > MAX_INPUT {
            input.skip_until(b'\n')?;
        }
        // An unterminated write could be a pipe interrupted during submission.
        let reply = if !complete || line.len() > MAX_INPUT {
            super::failure(Value::Null, -32600, "Invalid request")
        } else {
            match parse(&line) {
                Some(message) => match dispatch(message) {
                    Some(response) => response,
                    None => continue,
                },
                None => super::failure(Value::Null, -32700, "Parse error"),
            }
        };
        let mut bytes = serde_json::to_vec(&reply)?;
        if bytes.len() + 1 > MAX_OUTPUT {
            bytes = serde_json::to_vec(&super::failure(reply["id"].clone(), -32603, "Result too large"))?;
        }
        bytes.push(b'\n');
        output.write_all(&bytes)?;
        output.flush()?;
    }
}
