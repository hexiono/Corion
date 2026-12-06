//! UTF-8 JSON C ABI for the published Brave adblock-rust engine.
//!
//! Each handle owns one immutable filter generation. Queries are serialized by
//! its mutex; replacing rules means creating and swapping an entire handle.
//! Callers must keep handles alive until their in-flight calls have completed.

#![deny(unsafe_op_in_unsafe_fn)]

use adblock::Engine;
use adblock::lists::{FilterSet, ParseOptions};
use adblock::request::Request;
use adblock::resources::{InMemoryResourceStorage, PermissionMask, Resource};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::collections::HashSet;
use std::ffi::{CStr, CString, c_char, c_void};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::ptr;
use std::sync::{Mutex, MutexGuard};

struct NativeEngine {
    engine: Mutex<Engine>,
}

#[derive(Deserialize)]
struct Configuration {
    lists: Vec<FilterList>,
    #[serde(default)]
    resources: Vec<Resource>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct FilterList {
    text: String,
    #[serde(default)]
    permission_mask: u8,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct NetworkInput {
    url: String,
    source_url: String,
    request_type: String,
    // An omitted method means upstream Request::method is None, preserving the
    // three-field ABI while allowing the browser to supply its actual method.
    #[serde(default)]
    method: String,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct NetworkOutput {
    matched: bool,
    redirect: Option<String>,
    rewritten_url: Option<String>,
    exception: bool,
    error: Option<String>,
}

impl NetworkOutput {
    fn fail_open(error: String) -> Self {
        Self {
            matched: false,
            redirect: None,
            rewritten_url: None,
            exception: false,
            error: Some(error),
        }
    }
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct CosmeticOutput {
    hide_selectors: Vec<String>,
    exceptions: Vec<String>,
    generichide: bool,
    injected_script: String,
    procedural_actions: Vec<Value>,
}

#[derive(Deserialize)]
struct SelectorInput {
    classes: Vec<String>,
    ids: Vec<String>,
    exceptions: Vec<String>,
}

// Calling this with Mutex<Engine> makes a disabled single-thread feature a
// compiler-enforced condition. No unsafe Send/Sync implementation is needed.
fn require_thread_safe<T: Send + Sync>() {}

unsafe fn read_utf8<'a>(input: *const c_char) -> Result<&'a str, String> {
    if input.is_null() {
        return Err("null UTF-8 input".to_owned());
    }
    // SAFETY: the ABI requires a live, NUL-terminated string for this call.
    unsafe { CStr::from_ptr(input) }
        .to_str()
        .map_err(|error| format!("invalid UTF-8: {error}"))
}

unsafe fn lock_engine<'a>(handle: *mut c_void) -> Result<MutexGuard<'a, Engine>, String> {
    if handle.is_null() {
        return Err("null engine handle".to_owned());
    }
    // SAFETY: only create returns handles, and the caller serializes destruction
    // with all outstanding calls. The handle is borrowed only for this call.
    let native = unsafe { &*handle.cast::<NativeEngine>() };
    native
        .engine
        .lock()
        .map_err(|_| "engine mutex is poisoned".to_owned())
}

fn allocate_json(value: &impl Serialize) -> Result<*mut c_char, String> {
    let json = serde_json::to_vec(value).map_err(|error| error.to_string())?;
    CString::new(json)
        .map(CString::into_raw)
        .map_err(|error| error.to_string())
}

fn json_boundary<T: Serialize>(operation: impl FnOnce() -> Result<T, String>) -> *mut c_char {
    catch_unwind(AssertUnwindSafe(|| {
        operation().and_then(|value| allocate_json(&value))
    }))
    .ok()
    .and_then(Result::ok)
    .unwrap_or(ptr::null_mut())
}

fn sorted_strings(values: HashSet<String>) -> Vec<String> {
    let mut values: Vec<_> = values.into_iter().collect();
    values.sort_unstable();
    values
}

/// Create one complete filter generation, returning null for an invalid config
/// or an upstream panic. Input resources use adblock::resources::Resource JSON.
///
/// # Safety
/// `json` must be a valid, NUL-terminated UTF-8 string for the duration of the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn corion_adblock_create(json: *const c_char) -> *mut c_void {
    catch_unwind(AssertUnwindSafe(|| -> Result<*mut c_void, String> {
        require_thread_safe::<Mutex<Engine>>();
        let config: Configuration = serde_json::from_str(unsafe { read_utf8(json)? })
            .map_err(|error| format!("invalid configuration: {error}"))?;

        // Upstream use_resources intentionally discards resource errors. Validate
        // first so corrupt base64, duplicate names and invalid kinds cannot make
        // a seemingly successful generation silently lose scriptlets/redirects.
        let mut validation_storage = InMemoryResourceStorage::default();
        for resource in &config.resources {
            validation_storage
                .add_resource(resource.clone())
                .map_err(|error| format!("invalid resource {}: {error:?}", resource.name))?;
        }
        drop(validation_storage);

        let mut filters = FilterSet::new(false);
        for list in config.lists {
            filters.add_filter_list(
                list.text,
                ParseOptions {
                    permissions: PermissionMask::from_bits(list.permission_mask),
                    ..ParseOptions::default()
                },
            );
        }
        let mut engine = Engine::new_with_filter_set(filters);
        engine.use_resources(config.resources);
        Ok(Box::into_raw(Box::new(NativeEngine {
            engine: Mutex::new(engine),
        }))
        .cast())
    }))
    .ok()
    .and_then(Result::ok)
    .unwrap_or(ptr::null_mut())
}

unsafe fn check(handle: *mut c_void, json: *const c_char) -> Result<NetworkOutput, String> {
    let input: NetworkInput = serde_json::from_str(unsafe { read_utf8(json)? })
        .map_err(|error| format!("invalid request JSON: {error}"))?;
    let request = Request::new(
        &input.url,
        &input.source_url,
        &input.request_type,
        &input.method,
    )
    .map_err(|error| format!("invalid network request: {error}"))?;
    let engine = unsafe { lock_engine(handle)? };
    let result = engine.check_network_request(&request);
    Ok(NetworkOutput {
        // should_block includes important rules and exceptions. A redirect-rule
        // alone must not cause cancellation merely because redirect is present.
        matched: result.should_block(),
        exception: result.exception.is_some(),
        redirect: result.redirect,
        rewritten_url: result.rewritten_url,
        error: None,
    })
}

/// Evaluate a request and return allocated UTF-8 JSON. Errors report matched=false
/// with an error string; a panic returns null, which the browser also treats as
/// fail open. Free the returned string with corion_adblock_free_string.
///
/// # Safety
/// The handle must be live. `json` must satisfy the same requirements as create.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn corion_adblock_check(
    handle: *mut c_void,
    json: *const c_char,
) -> *mut c_char {
    json_boundary(|| {
        Ok(unsafe { check(handle, json) }.unwrap_or_else(NetworkOutput::fail_open))
    })
}

/// Return URL-specific hiding, generic exceptions, native scriptlet code, and
/// decoded procedural filter objects. Free the allocated UTF-8 JSON result.
///
/// # Safety
/// The handle must be live and `url` must be a live NUL-terminated UTF-8 string.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn corion_adblock_cosmetics(
    handle: *mut c_void,
    url: *const c_char,
) -> *mut c_char {
    json_boundary(|| {
        let url = unsafe { read_utf8(url)? };
        let engine = unsafe { lock_engine(handle)? };
        let resources = engine.url_cosmetic_resources(url);
        let procedural_actions = sorted_strings(resources.procedural_actions)
            .into_iter()
            .map(|json| serde_json::from_str(&json).map_err(|error| error.to_string()))
            .collect::<Result<Vec<Value>, String>>()?;
        Ok(CosmeticOutput {
            hide_selectors: sorted_strings(resources.hide_selectors),
            exceptions: sorted_strings(resources.exceptions),
            generichide: resources.generichide,
            injected_script: resources.injected_script,
            procedural_actions,
        })
    })
}

/// Return generic selectors matching observed class and id names, honoring the
/// exceptions returned by cosmetics. Free the allocated UTF-8 JSON string.
///
/// # Safety
/// The handle must be live. `json` must satisfy the same requirements as create.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn corion_adblock_selectors(
    handle: *mut c_void,
    json: *const c_char,
) -> *mut c_char {
    json_boundary(|| {
        let input: SelectorInput = serde_json::from_str(unsafe { read_utf8(json)? })
            .map_err(|error| format!("invalid selectors JSON: {error}"))?;
        let exceptions = input.exceptions.into_iter().collect();
        let engine = unsafe { lock_engine(handle)? };
        let mut selectors =
            engine.hidden_class_id_selectors(input.classes, input.ids, &exceptions);
        selectors.sort_unstable();
        selectors.dedup();
        Ok(selectors)
    })
}

/// Destroy an engine after all requests using it have completed. Null is allowed.
///
/// # Safety
/// A non-null handle must come from create and may be destroyed exactly once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn corion_adblock_destroy(handle: *mut c_void) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if !handle.is_null() {
            // SAFETY: ownership is returned exactly once by the caller.
            drop(unsafe { Box::from_raw(handle.cast::<NativeEngine>()) });
        }
    }));
}

/// Release a string returned by this DLL. Null is allowed.
///
/// # Safety
/// A non-null string must be unmodified, owned by this DLL and freed exactly once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn corion_adblock_free_string(string: *mut c_char) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if !string.is_null() {
            // SAFETY: this reverses CString::into_raw for the original pointer.
            drop(unsafe { CString::from_raw(string) });
        }
    }));
}
