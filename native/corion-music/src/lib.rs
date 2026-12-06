mod fingerprinting;
use fingerprinting::algorithm::SignatureGenerator;

/// Trusted in-process PCM input: mono 16 kHz, 3–12 seconds. No network or files.
/// Returns UTF-8 signature length, or zero on invalid input/fingerprint failure.
#[no_mangle]
pub unsafe extern "C" fn corion_music_signature(
    samples: *const i16, count: i32, output: *mut u8, capacity: i32,
) -> i32 {
    if samples.is_null() || output.is_null() || !(48000..=192000).contains(&count) || capacity <= 0 || capacity > 262144 { return 0; }
    std::panic::catch_unwind(|| {
        let pcm = std::slice::from_raw_parts(samples, count as usize).to_vec();
        let signature = SignatureGenerator::make_signature_from_buffer(pcm);
        let Ok(uri) = signature.encode_to_uri() else { return 0; };
        if uri.len() > capacity as usize { return 0; }
        std::ptr::copy_nonoverlapping(uri.as_ptr(), output, uri.len());
        uri.len() as i32
    }).unwrap_or(0)
}
