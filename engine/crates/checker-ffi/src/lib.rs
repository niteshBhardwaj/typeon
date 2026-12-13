use std::{panic::catch_unwind, ptr, slice, str};

use checker::Request;

const OK: i32 = 0;
const INVALID_ARGUMENT: i32 = 1;
const INVALID_REQUEST: i32 = 2;
const UNSUPPORTED_SCHEMA: i32 = 3;
const INTERNAL_ERROR: i32 = 4;

// The browser owns its linear-memory buffers. Native callers keep using the existing ABI.
#[cfg(target_arch = "wasm32")]
#[unsafe(no_mangle)]
pub extern "C" fn checker_wasm_allocate(len: usize) -> *mut u8 {
    Box::into_raw(vec![0u8; len].into_boxed_slice()).cast::<u8>()
}

#[cfg(target_arch = "wasm32")]
/// # Safety
/// `data` and `len` must identify a live allocation from the checker.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn checker_wasm_release(data: *mut u8, len: usize) {
    unsafe { checker_bytes_free(CheckerBytes { data, len }) }
}

pub struct Checker {
    _reserved: u8,
}

#[repr(C)]
pub struct CheckerBytes {
    data: *mut u8,
    len: usize,
}

impl CheckerBytes {
    const EMPTY: Self = Self {
        data: ptr::null_mut(),
        len: 0,
    };
}

#[unsafe(no_mangle)]
pub extern "C" fn checker_abi_version() -> u32 {
    1
}

/// # Safety
/// `out` must be null or point to writable, aligned pointer storage.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn checker_create(out: *mut *mut Checker) -> i32 {
    if out.is_null() || !out.is_aligned() {
        return INVALID_ARGUMENT;
    }
    unsafe { out.write(ptr::null_mut()) };
    match catch_unwind(|| Box::new(Checker { _reserved: 0 })) {
        Ok(handle) => {
            unsafe { out.write(Box::into_raw(handle)) };
            OK
        }
        Err(_) => INTERNAL_ERROR,
    }
}

/// # Safety
/// The handle must be live for the call. `request` must be readable for `len`
/// bytes. `out` must point to writable, aligned storage separate from the input.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn checker_analyze(
    handle: *mut Checker,
    request: *const u8,
    len: usize,
    out: *mut CheckerBytes,
) -> i32 {
    if out.is_null() || !out.is_aligned() {
        return INVALID_ARGUMENT;
    }
    unsafe { out.write(CheckerBytes::EMPTY) };
    if handle.is_null() || request.is_null() || len == 0 || len > isize::MAX as usize {
        return INVALID_ARGUMENT;
    }

    let result = catch_unwind(|| {
        let input = unsafe { slice::from_raw_parts(request, len) };
        let json = str::from_utf8(input).map_err(|_| INVALID_REQUEST)?;
        let request: Request = serde_json::from_str(json).map_err(|_| INVALID_REQUEST)?;
        let response = checker::analyze(request).map_err(|_| UNSUPPORTED_SCHEMA)?;
        let bytes = serde_json::to_vec(&response).map_err(|_| INTERNAL_ERROR)?;
        Ok(bytes.into_boxed_slice())
    });

    match result {
        Ok(Ok(bytes)) => {
            let len = bytes.len();
            let data = Box::into_raw(bytes).cast::<u8>();
            unsafe { out.write(CheckerBytes { data, len }) };
            OK
        }
        Ok(Err(status)) => status,
        Err(_) => INTERNAL_ERROR,
    }
}

/// # Safety
/// Use a buffer returned by `checker_analyze` exactly once, or an empty buffer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn checker_bytes_free(bytes: CheckerBytes) {
    if !bytes.data.is_null() {
        let slice = ptr::slice_from_raw_parts_mut(bytes.data, bytes.len);
        unsafe { drop(Box::from_raw(slice)) };
    }
}

/// # Safety
/// Use a live handle returned by `checker_create` exactly once, with no calls in flight.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn checker_destroy(handle: *mut Checker) {
    if !handle.is_null() {
        unsafe { drop(Box::from_raw(handle)) };
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn round_trip(request: &serde_json::Value) -> serde_json::Value {
        let input = request.to_string();
        let mut handle = ptr::null_mut();
        let mut output = CheckerBytes::EMPTY;
        unsafe {
            assert_eq!(checker_abi_version(), 1);
            assert_eq!(checker_create(&mut handle), OK);
            assert_eq!(
                checker_analyze(handle, input.as_ptr(), input.len(), &mut output),
                OK
            );
            assert!(!output.data.is_null());
            let response = slice::from_raw_parts(output.data, output.len).to_vec();
            checker_bytes_free(output);
            checker_destroy(handle);
            serde_json::from_slice(&response).unwrap()
        }
    }

    #[test]
    #[ignore = "requires Node.js and a local release Wasm build, see engine/evaluation/README.md"]
    fn matches_release_wasm() {
        let output = std::process::Command::new("node")
            .current_dir(env!("CARGO_MANIFEST_DIR"))
            .arg("../../evaluation/parity.mjs")
            .output()
            .expect("could not run Node.js");
        assert!(
            output.status.success(),
            "Wasm fixture run failed: {}",
            String::from_utf8_lossy(&output.stderr)
        );
        let cases: Vec<serde_json::Value> = serde_json::from_slice(&output.stdout).unwrap();
        assert!(!cases.is_empty());
        for case in &cases {
            let request = &case["request"];
            assert_eq!(
                round_trip(request),
                case["response"],
                "native and Wasm responses differ for {}",
                request["paragraphId"]
            );
        }
        println!("Checked {} complete native and Wasm responses", cases.len());
    }

    #[test]
    fn round_trips_the_shared_fixture_and_frees_the_output() {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../../fixtures/agreement.json")).unwrap();
        let reply = round_trip(&fixture["request"]);
        for key in [
            "schemaVersion",
            "editorId",
            "paragraphId",
            "revision",
            "preferencesVersion",
        ] {
            assert_eq!(reply[key], fixture["request"][key]);
        }
        let suggestions = reply["suggestions"].as_array().unwrap();
        assert_eq!(suggestions.len(), 1);
        for key in ["ruleId", "start", "end", "original"] {
            assert_eq!(suggestions[0][key], fixture["expected"][key]);
        }
        assert_eq!(
            suggestions[0]["replacements"][0],
            fixture["expected"]["replacement"]
        );
    }

    #[test]
    fn guide_resolves_overlaps_before_converting_utf16_offsets() {
        let fixture: serde_json::Value = serde_json::from_str(include_str!(
            "../../../../fixtures/style-guides/task-39.json"
        ))
        .unwrap();
        let mut request: serde_json::Value =
            serde_json::from_str(include_str!("../../../../fixtures/agreement.json")).unwrap();
        let request = &mut request["request"];
        request["locale"] = "en-US".into();
        request["organizationGuide"] = serde_json::json!({
            "organization": "example", "group": "writing", "version": 1,
            "pack": fixture["alpha"]
        });
        // Winners are chosen by priority, then emitted in document order.
        let text = "😀 The package has color. We was sent the onboarding package.";
        request["text"] = text.into();
        let response = round_trip(request);
        let items = response["suggestions"].as_array().unwrap();
        let expected = [
            ("package", "packet"),
            ("color", "colour"),
            ("was", "were"),
            ("onboarding package", "welcome kit"),
        ];
        assert_eq!(items.len(), expected.len());
        for (item, (original, replacement)) in items.iter().zip(expected) {
            let start = text[..text.find(original).unwrap()].encode_utf16().count();
            assert_eq!(item["start"], start);
            assert_eq!(item["end"], start + original.encode_utf16().count());
            assert_eq!(item["original"], original);
            assert_eq!(item["replacements"][0], replacement);
        }

        let line = "😀 We sent the onboarding package. ";
        request["text"] = format!("The package. {}", line.repeat(140)).into();
        let response = round_trip(request);
        let items: Vec<_> = response["suggestions"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|item| item["source"] == "organization")
            .collect();
        assert_eq!(items.len(), 128);
        for (i, item) in items.iter().enumerate() {
            let start = "The package. 😀 We sent the ".encode_utf16().count()
                + i * line.encode_utf16().count();
            assert_eq!(item["start"], start);
            assert_eq!(item["replacements"][0], "welcome kit");
        }
    }

    #[test]
    fn clears_output_on_bad_input_and_rejects_unknown_schema() {
        let mut handle = ptr::null_mut();
        unsafe {
            assert_eq!(checker_create(&mut handle), OK);
            let unsupported = br#"{"schemaVersion":2,"editorId":"e","paragraphId":"p","revision":1,"locale":"en","text":"","preferencesVersion":0}"#;
            for (input, expected) in [
                (&[0xff][..], INVALID_REQUEST),
                (unsupported.as_slice(), UNSUPPORTED_SCHEMA),
            ] {
                let mut output = CheckerBytes {
                    data: ptr::dangling_mut(),
                    len: 42,
                };
                assert_eq!(
                    checker_analyze(handle, input.as_ptr(), input.len(), &mut output),
                    expected
                );
                assert!(output.data.is_null());
                assert_eq!(output.len, 0);
                checker_bytes_free(output);
            }
            checker_destroy(handle);
        }
    }
}
