//! C interface over `yrs_bridge` (D-124). One entry point per object: the operation is JSON, binary input and
//! output (Yjs updates, state vectors) travel as raw bytes. A reply starts with a status byte: 0 ok, 1 error text.

mod calendar;

use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::{Arc, Mutex};

use serde::Deserialize;
use yrs_bridge::{AttrKv, Subscription, UpdateListener, YrsDoc};

#[derive(Default)]
struct Outbox(Mutex<Vec<Vec<u8>>>);

impl UpdateListener for Outbox {
    fn on_update(&self, update: Vec<u8>) {
        self.0.lock().unwrap().push(update);
    }
}

pub struct Handle {
    doc: Arc<YrsDoc>,
    outbox: Arc<Outbox>,
    _subscription: Arc<Subscription>,
}

#[derive(Deserialize)]
struct Mark {
    key: String,
    value: serde_json::Value,
}

fn marks(list: Vec<Mark>) -> Vec<AttrKv> {
    list.into_iter().map(|m| AttrKv { key: m.key, value: m.value.to_string() }).collect()
}

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "camelCase")]
enum Op {
    Apply,
    StateVector,
    Diff,
    TakeUpdates,
    Fragment { name: String },
    Map { name: String },
    MapSet { name: String, key: String, value: serde_json::Value },
    MapRemove { name: String, key: String },
    InsertElement { name: String, path: Vec<u32>, index: u32, tag: String, #[serde(default)] attrs: Vec<Mark> },
    InsertTextNode { name: String, path: Vec<u32>, index: u32 },
    TextInsert { name: String, path: Vec<u32>, offset: u32, text: String, #[serde(default)] marks: Vec<Mark> },
    TextFormat { name: String, path: Vec<u32>, offset: u32, len: u32, marks: Vec<Mark> },
    TextRemove { name: String, path: Vec<u32>, offset: u32, len: u32 },
    RemoveChildren { name: String, path: Vec<u32>, index: u32, len: u32 },
    SetAttribute { name: String, path: Vec<u32>, key: String, value: serde_json::Value },
    StickyIndex { name: String, path: Vec<u32>, index: u32, before: bool },
    StickyResolve { name: String, position: String },
}

fn run(handle: &Handle, op: &[u8], data: &[u8]) -> Result<Vec<u8>, String> {
    let op: Op = serde_json::from_slice(op).map_err(|e| e.to_string())?;
    let doc = &handle.doc;
    let text = |e: yrs_bridge::YrsError| e.to_string();
    let none = Vec::new();
    Ok(match op {
        Op::Apply => {
            doc.apply_update(data.to_vec()).map_err(text)?;
            // only local edits are sent on, not what has just arrived
            handle.outbox.0.lock().unwrap().clear();
            none
        }
        Op::StateVector => doc.encode_state_vector(),
        Op::Diff if data.is_empty() => doc.encode_state(),
        Op::Diff => doc.encode_diff(data.to_vec()).map_err(text)?,
        // each update prefixed by its length, little endian
        Op::TakeUpdates => std::mem::take(&mut *handle.outbox.0.lock().unwrap())
            .into_iter()
            .flat_map(|u| (u.len() as u32).to_le_bytes().into_iter().chain(u))
            .collect(),
        Op::Fragment { name } => doc.fragment_json(name).into_bytes(),
        Op::Map { name } => doc.map_json(name).into_bytes(),
        Op::MapSet { name, key, value } => doc.map_set(name, key, value.to_string()).map(|_| none).map_err(text)?,
        Op::MapRemove { name, key } => {
            doc.map_remove(name, key);
            none
        }
        Op::InsertElement { name, path, index, tag, attrs } => {
            doc.insert_element(name, path, index, tag, marks(attrs)).map(|_| none).map_err(text)?
        }
        Op::InsertTextNode { name, path, index } => doc.insert_text_node(name, path, index).map(|_| none).map_err(text)?,
        Op::TextInsert { name, path, offset, text: t, marks: m } => {
            doc.text_insert(name, path, offset, t, marks(m)).map(|_| none).map_err(text)?
        }
        Op::TextFormat { name, path, offset, len, marks: m } => {
            doc.text_format(name, path, offset, len, marks(m)).map(|_| none).map_err(text)?
        }
        Op::TextRemove { name, path, offset, len } => doc.text_remove(name, path, offset, len).map(|_| none).map_err(text)?,
        Op::RemoveChildren { name, path, index, len } => {
            doc.remove_children(name, path, index, len).map(|_| none).map_err(text)?
        }
        Op::SetAttribute { name, path, key, value } => {
            doc.set_attribute(name, path, key, value.to_string()).map(|_| none).map_err(text)?
        }
        Op::StickyIndex { name, path, index, before } => {
            doc.sticky_index(name, path, index, before).map_err(text)?.into_bytes()
        }
        Op::StickyResolve { name, position } => match doc.sticky_resolve(name, position) {
            Some(p) => serde_json::json!({ "path": p.path, "index": p.index }).to_string().into_bytes(),
            None => none,
        },
    })
}

#[no_mangle]
pub extern "C" fn remio_doc_new() -> *mut Handle {
    let doc = YrsDoc::new();
    let outbox = Arc::new(Outbox::default());
    let subscription = doc.observe_updates(outbox.clone());
    Box::into_raw(Box::new(Handle { doc, outbox, _subscription: subscription }))
}

/// # Safety
/// `handle` comes from `remio_doc_new` and is not used again.
#[no_mangle]
pub unsafe extern "C" fn remio_doc_free(handle: *mut Handle) {
    if !handle.is_null() {
        let handle = Box::from_raw(handle);
        handle._subscription.cancel();
    }
}

/// # Safety
/// The pointers cover the given lengths; the reply is released with `remio_free`.
#[no_mangle]
pub unsafe extern "C" fn remio_doc_call(
    handle: *mut Handle,
    op: *const u8,
    op_len: usize,
    data: *const u8,
    data_len: usize,
    out_len: *mut usize,
) -> *mut u8 {
    let slice = |p: *const u8, n: usize| if n == 0 { &[][..] } else { std::slice::from_raw_parts(p, n) };
    let (op, data) = (slice(op, op_len), slice(data, data_len));
    // a panic must not cross into .NET
    let result = catch_unwind(AssertUnwindSafe(|| run(&*handle, op, data))).unwrap_or_else(|_| Err("panic".into()));
    let (status, body) = match result {
        Ok(body) => (0u8, body),
        Err(message) => (1u8, message.into_bytes()),
    };
    let mut reply = Vec::with_capacity(body.len() + 1);
    reply.push(status);
    reply.extend(body);
    let reply = reply.into_boxed_slice();
    *out_len = reply.len();
    Box::into_raw(reply) as *mut u8
}

/// # Safety
/// `reply` and `len` are what `remio_doc_call` returned.
#[no_mangle]
pub unsafe extern "C" fn remio_free(reply: *mut u8, len: usize) {
    drop(Box::from_raw(std::ptr::slice_from_raw_parts_mut(reply, len)));
}
