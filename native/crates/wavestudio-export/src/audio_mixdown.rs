use std::io::Write;
use std::sync::atomic::{AtomicBool, Ordering};

use wavestudio_audio::{
    AudioBusKind, AudioMixClip, AudioSourceReader, DualBusMixer, CANONICAL_SAMPLE_RATE,
    CHUNK_FRAMES,
};
use wavestudio_core::{TimeUs, US_PER_SECOND};

use crate::ExportError;

/// Exact canonical 48 kHz frame count for `[range_start_us, range_end_us)`.
pub fn range_to_canonical_audio_frames(range_start_us: TimeUs, range_end_us: TimeUs) -> (u64, u64) {
    let start_us = range_start_us.max(0);
    let end_us = range_end_us.max(start_us);
    let start_frame =
        ((start_us as u128 * u128::from(CANONICAL_SAMPLE_RATE)) / (US_PER_SECOND as u128)) as u64;
    let end_frame =
        ((end_us as u128 * u128::from(CANONICAL_SAMPLE_RATE)) / (US_PER_SECOND as u128)) as u64;
    (start_frame, end_frame.saturating_sub(start_frame))
}

/// Streams the Output Audio Bus for `[range_start_us, range_end_us)` strictly in
/// 4-second (`192,000`-frame) chunks as interleaved `s16le` bytes into `writer`.
///
/// Peak working memory stays `<= 4 MB` regardless of project duration (eliminates
/// the 4 GB RIFF WAV limit for 1–3+ hour mixes).
pub fn stream_chunked_audio_mixdown<R: AudioSourceReader, W: Write>(
    clips: &[AudioMixClip],
    sources: &mut R,
    range_start_us: TimeUs,
    range_end_us: TimeUs,
    cancel: &AtomicBool,
    writer: &mut W,
) -> Result<u64, ExportError> {
    let (start_frame, total_frames) = range_to_canonical_audio_frames(range_start_us, range_end_us);
    if total_frames == 0 {
        return Ok(0);
    }

    let mut pcm_bytes = Vec::with_capacity(CHUNK_FRAMES * 4);
    let mut written_frames: u64 = 0;

    while written_frames < total_frames {
        if cancel.load(Ordering::Relaxed) {
            return Err(ExportError::Cancelled);
        }

        let take = (total_frames - written_frames).min(CHUNK_FRAMES as u64) as usize;
        let samples = DualBusMixer::mix_range_i16(
            AudioBusKind::Output,
            clips,
            sources,
            start_frame + written_frames,
            take,
        )?;

        pcm_bytes.clear();
        for &s in &samples {
            pcm_bytes.extend_from_slice(&s.to_le_bytes());
        }
        writer.write_all(&pcm_bytes)?;
        written_frames += take as u64;
    }

    writer.flush()?;
    Ok(written_frames)
}
