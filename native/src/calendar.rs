//! C interface over `cal-core` (D-124): the operation name and a JSON request in, `{"ok": …}` or
//! `{"error": {…}}` out, the same envelope the web gets. Replies are released with `remio_free`.

use cal_core::api;
use serde::Deserialize;

#[derive(Deserialize)]
struct DescribeIn {
    rule: String,
    start: String,
    #[serde(default)]
    start_tz: Option<String>,
    lang: String,
}

#[derive(Deserialize)]
struct RegionsIn {
    lang: String,
}

fn run(op: &str, input: &str) -> String {
    match op {
        "expand" => api::envelope(api::parse_json(input).and_then(|i| api::expand(&i))),
        "bounds" => api::envelope(api::parse_json(input).and_then(|i| api::bounds(&i))),
        "validate" => api::envelope(api::parse_json(input).and_then(|i| api::validate(&i))),
        "describe" => api::envelope(
            api::parse_json::<DescribeIn>(input).and_then(|i| api::describe(&i.rule, &i.start, i.start_tz.as_deref(), &i.lang)),
        ),
        "holidays" => api::envelope(api::parse_json(input).and_then(|i| api::holidays(&i))),
        "holidayRegions" => api::envelope(
            api::parse_json::<RegionsIn>(input)
                .map(|i| cal_core::holidays::regions(cal_core::describe::Lang::from_tag(&i.lang))),
        ),
        _ => r#"{"error":{"code":"invalid_input","message":"unknown operation"}}"#.to_string(),
    }
}

/// # Safety
/// The pointers cover the given lengths; the reply is released with `remio_free`.
#[no_mangle]
pub unsafe extern "C" fn remio_cal_call(
    op: *const u8,
    op_length: usize,
    input: *const u8,
    input_length: usize,
    reply_length: *mut usize,
) -> *mut u8 {
    let op = std::slice::from_raw_parts(op, op_length);
    let input = std::slice::from_raw_parts(input, input_length);
    let reply = std::panic::catch_unwind(|| run(&String::from_utf8_lossy(op), &String::from_utf8_lossy(input)))
        .unwrap_or_else(|_| r#"{"error":{"code":"panic","message":"calendar core failed"}}"#.to_string());
    let boxed = reply.into_bytes().into_boxed_slice();
    *reply_length = boxed.len();
    Box::into_raw(boxed) as *mut u8
}
