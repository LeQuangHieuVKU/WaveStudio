use std::cell::RefCell;
use std::ffi::{c_char, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::RwLock;

use crate::abi::{WsLogCallback, WsStatus};

pub const LOG_LEVEL_INFO: i32 = 2;
pub const LOG_LEVEL_ERROR: i32 = 4;

thread_local! {
    static LAST_ERROR: RefCell<CString> = RefCell::new(
        CString::new("").expect("empty CString is valid")
    );
}

static LOG_CALLBACK: RwLock<Option<WsLogCallback>> = RwLock::new(None);

pub(crate) fn sanitize_cstring(value: &str) -> CString {
    match CString::new(value) {
        Ok(s) => s,
        Err(_) => {
            let cleaned = value.replace('\0', "\\0");
            CString::new(cleaned).expect("sanitized string contains no NUL bytes")
        }
    }
}

pub fn set_log_callback(cb: Option<WsLogCallback>) {
    let mut guard = LOG_CALLBACK.write().unwrap_or_else(|e| e.into_inner());
    *guard = cb;
}

pub fn last_error_ptr() -> *const c_char {
    LAST_ERROR.with(|slot| slot.borrow().as_ptr())
}

pub fn set_last_error(msg: impl Into<String>) {
    let cstr = sanitize_cstring(&msg.into());
    LAST_ERROR.with(|slot| {
        *slot.borrow_mut() = cstr;
    });
}

pub fn clear_last_error() {
    LAST_ERROR.with(|slot| {
        *slot.borrow_mut() = CString::new("").expect("empty CString is valid");
    });
}

pub fn emit_log(level: i32, target: &str, message: &str) {
    let cb = {
        let guard = LOG_CALLBACK.read().unwrap_or_else(|e| e.into_inner());
        *guard
    };
    if let Some(callback) = cb {
        let c_target = sanitize_cstring(target);
        let c_message = sanitize_cstring(message);
        callback(level, c_target.as_ptr(), c_message.as_ptr());
    }
}

fn extract_panic_message(payload: Box<dyn std::any::Any + Send>) -> String {
    if let Some(s) = payload.downcast_ref::<&str>() {
        (*s).to_owned()
    } else if let Some(s) = payload.downcast_ref::<String>() {
        s.clone()
    } else {
        "unknown Rust panic payload".to_owned()
    }
}

pub fn catch_ffi_panic<F>(target: &str, f: F) -> WsStatus
where
    F: FnOnce() -> WsStatus + std::panic::UnwindSafe,
{
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(status) => status,
        Err(payload) => {
            let msg = format!("panic in {target}: {}", extract_panic_message(payload));
            set_last_error(&msg);
            emit_log(LOG_LEVEL_ERROR, target, &msg);
            WsStatus::InternalPanic
        }
    }
}
