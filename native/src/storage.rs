// SPDX-License-Identifier: AGPL-3.0-only
// Adapted from CodexPlusPlus 65938ce by AI Whale. See ../README.md.
use rusqlite::{Connection, OptionalExtension, ToSql, types::{Value as SqlValue, ValueRef}};
use serde_json::{Map, Value, json};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum DeleteIntent {
    Manual,
    Retention,
}

pub(crate) fn has_table(db: &Connection, table: &str) -> anyhow::Result<bool> {
    Ok(db
        .query_row(
            "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?1",
            [table],
            |_| Ok(()),
        )
        .optional()?
        .is_some())
}

pub(crate) fn select_dicts(
    db: &Connection,
    sql: &str,
    params: &[&dyn ToSql],
) -> anyhow::Result<Vec<Value>> {
    select_dicts_with_intent(db, sql, params, DeleteIntent::Manual)
}

pub(crate) fn select_retention_dicts(
    db: &Connection,
    sql: &str,
    params: &[&dyn ToSql],
) -> anyhow::Result<Vec<Value>> {
    select_dicts_with_intent(db, sql, params, DeleteIntent::Retention)
}

fn select_dicts_with_intent(
    db: &Connection,
    sql: &str,
    params: &[&dyn ToSql],
    intent: DeleteIntent,
) -> anyhow::Result<Vec<Value>> {
    let mut stmt = db.prepare(sql)?;
    let columns: Vec<String> = stmt
        .column_names()
        .iter()
        .map(|name| name.to_string())
        .collect();
    let rows = stmt.query_map(params, |row| {
        let mut data = Map::new();
        for (index, column) in columns.iter().enumerate() {
            let value = row.get_ref(index)?;
            if intent == DeleteIntent::Retention
                && (matches!(value, ValueRef::Blob(_))
                    || matches!(value, ValueRef::Text(bytes) if std::str::from_utf8(bytes).is_err())
                    || matches!(value, ValueRef::Real(value) if !value.is_finite()))
            {
                return Err(rusqlite::Error::InvalidColumnType(index, column.clone(), value.data_type()));
            }
            data.insert(column.clone(), sql_value_to_json(value));
        }
        Ok(Value::Object(data))
    })?;
    Ok(rows.collect::<rusqlite::Result<Vec<_>>>()?)
}

/// `/mnt/<盘符>/...` 与 `<盘符>:/...` 两种路径视角互转（issue #162）。
///
/// WSL 把 Windows 盘符挂载在 `/mnt/<盘符>` 下：同一文件在 WSL 侧写作
/// `/mnt/c/Users/a.jsonl`，在 Windows 侧写作 `C:/Users/a.jsonl`（或反斜杠）。
/// 只做字符串形式转换，不保证目标存在；路径不属于这两种形式时返回 None。
///
/// `pub(crate)`：会话修复（provider_sync）也要按同一套视角回退，见 issue #1424。
pub(crate) fn wsl_path_alternative(path: &str) -> Option<String> {
    let normalized = path.replace('\\', "/");
    if let Some(rest) = normalized.strip_prefix("/mnt/") {
        let rest_bytes = rest.as_bytes();
        if rest_bytes.len() > 1
            && rest_bytes[0].is_ascii_alphabetic()
            && rest_bytes[1] == b'/'
            && rest.len() > 2
        {
            // 前两个字节是 ASCII，切片安全
            let tail = &rest[2..];
            let drive = rest_bytes[0].to_ascii_uppercase() as char;
            return Some(format!("{drive}:/{tail}"));
        }
        return None;
    }
    let bytes = normalized.as_bytes();
    if bytes.len() > 3 && bytes[1] == b':' && bytes[2] == b'/' && bytes[0].is_ascii_alphabetic() {
        let drive = bytes[0].to_ascii_lowercase() as char;
        let tail = &normalized[3..];
        return Some(format!("/mnt/{drive}/{tail}"));
    }
    None
}

fn sql_value_to_json(value: ValueRef<'_>) -> Value {
    match value {
        ValueRef::Null => Value::Null,
        ValueRef::Integer(value) => json!(value),
        ValueRef::Real(value) => json!(value),
        ValueRef::Text(value) => json!(String::from_utf8_lossy(value).to_string()),
        ValueRef::Blob(value) => json!(base64::Engine::encode(
            &base64::engine::general_purpose::STANDARD,
            value
        )),
    }
}

pub(crate) fn json_to_sql_value(value: &Value) -> SqlValue {
    match value {
        Value::Null => SqlValue::Null,
        Value::Bool(value) => SqlValue::Integer(i64::from(*value)),
        Value::Number(number) => {
            if let Some(value) = number.as_i64() {
                SqlValue::Integer(value)
            } else if let Some(value) = number.as_f64() {
                SqlValue::Real(value)
            } else {
                SqlValue::Text(number.to_string())
            }
        }
        Value::String(value) => SqlValue::Text(value.clone()),
        other => SqlValue::Text(other.to_string()),
    }
}
