//! 助手进程内的站位模型接口。所有长度均为字节数，不含终止符。
mod lpfeat;
mod model;
#[cfg(test)]
mod tests;

use model::Model;
use serde_json::Value;
use std::panic::catch_unwind;
use std::sync::RwLock;

// 先完整解析，再替换模型。请求只持读锁，解码状态和缓冲区均由各次调用独享。
static MODEL: RwLock<Option<Model>> = RwLock::new(None);

// 按 AlphaArk v0.3.1 engine/src/jsv.rs 的 truthy 语义改写（GPL-3.0-or-later）。
fn truthy(v: Option<&Value>) -> bool {
    match v {
        None | Some(Value::Null) => false,
        Some(Value::Bool(b)) => *b,
        Some(Value::Number(n)) => n.as_f64() != Some(0.0),
        Some(Value::String(s)) => !s.is_empty(),
        Some(_) => true,
    }
}

#[no_mangle]
pub extern "C" fn sa_placement_version() -> i32 {
    1
}

/// # Safety
/// 宿主提供有效、只读的 UTF-8 路径，至少 len 字节，调用前须校验权重摘要。
#[no_mangle]
pub unsafe extern "C" fn sa_placement_init(path: *const u8, len: i32) -> i32 {
    if path.is_null() || !(1..=131072).contains(&len) {
        return -1;
    }
    catch_unwind(|| {
        let bytes = unsafe { std::slice::from_raw_parts(path, len as usize) };
        let model = Model::load(std::str::from_utf8(bytes).ok()?)?;
        *MODEL.write().ok()? = Some(model);
        Some(0)
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}

/// # Safety
/// 宿主保证输入可读 len 字节，输出独占可写 capacity 字节，两个区域在调用期间有效。
#[no_mangle]
pub unsafe extern "C" fn sa_placement_run(
    json: *const u8,
    len: i32,
    out: *mut u8,
    capacity: i32,
) -> i32 {
    if json.is_null() || !(1..=1_048_576).contains(&len) || out.is_null() || capacity <= 0 {
        return -1;
    }
    catch_unwind(|| {
        let bytes = unsafe { std::slice::from_raw_parts(json, len as usize) };
        let req = serde_json::from_slice(bytes).ok()?;
        let reply = MODEL.read().ok()?.as_ref()?.respond(&req)?;
        let result = serde_json::to_vec(&reply).ok()?;
        if result.len() > capacity as usize {
            return None;
        }
        unsafe {
            std::ptr::copy_nonoverlapping(result.as_ptr(), out, result.len());
        }
        Some(result.len() as i32)
    })
    .ok()
    .flatten()
    .unwrap_or(-1)
}
