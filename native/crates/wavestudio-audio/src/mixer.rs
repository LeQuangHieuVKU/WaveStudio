use std::collections::HashMap;

use wavestudio_core::{
    compute_source_time_us, EndBehavior, EngineProjectState, TimeUs, TrackType,
    US_PER_SECOND,
};

use crate::{
    stereo_f32_to_i16, AudioError, LongFormAudioEngine, CANONICAL_SAMPLE_RATE, CHUNK_FRAMES,
};

/// Dual Audio Bus selector (Spec Section 9.5).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum AudioBusKind {
    /// Heard in Preview and exported to MP4 audio track.
    Output,
    /// Drives Visualizers and Effects (`ProjectAudio` analysis source).
    Analysis,
}

/// Flattened audio-producing timeline clip (Audio track clip or Video clip with optional audio).
#[derive(Debug, Clone, PartialEq)]
pub struct AudioMixClip {
    pub clip_id: String,
    pub asset_id: String,
    pub is_video_audio: bool,
    pub start_us: TimeUs,
    pub duration_us: TimeUs,
    pub source_in_us: TimeUs,
    pub source_out_us: TimeUs,
    pub playback_speed: f64,
    pub end_behavior: EndBehavior,
    pub enabled: bool,
    pub track_muted: bool,
    pub volume: f32,
    pub video_audio_enabled: bool,
    pub include_in_analysis_mix: bool,
}

impl AudioMixClip {
    /// Enforces Spec Section 9.5 Dual Audio Bus isolation rules:
    /// - Audio track clips contribute to both `Output` and `Analysis` when enabled and unmuted.
    /// - Video clips default to muted (`video_audio_enabled = false`) and excluded from analysis
    ///   (`include_in_analysis_mix = false`).
    /// - Video audio contributes to `Analysis` ONLY when BOTH `video_audio_enabled` AND
    ///   `include_in_analysis_mix` are true (and clip enabled, track unmuted).
    pub fn is_active_on_bus(&self, bus: AudioBusKind) -> bool {
        if !self.enabled || self.track_muted || self.duration_us <= 0 || self.volume <= 0.0 {
            return false;
        }
        if self.is_video_audio {
            match bus {
                AudioBusKind::Output => self.video_audio_enabled,
                AudioBusKind::Analysis => self.video_audio_enabled && self.include_in_analysis_mix,
            }
        } else {
            true
        }
    }

    /// Extracts all audio-producing clips from an `EngineProjectState` in deterministic track order.
    pub fn from_project_state(state: &EngineProjectState) -> Vec<Self> {
        let mut clips = Vec::new();
        for track in &state.tracks {
            if !matches!(track.track_type, TrackType::Audio | TrackType::Video) {
                continue;
            }
            for clip in &track.clips {
                let Some(asset_id) = clip.asset_id.as_ref() else {
                    continue;
                };
                if matches!(clip.clip_type, TrackType::Video) {
                    let va = clip.video_audio.unwrap_or_default();
                    clips.push(AudioMixClip {
                        clip_id: clip.id.clone(),
                        asset_id: asset_id.clone(),
                        is_video_audio: true,
                        start_us: clip.start_us,
                        duration_us: clip.duration_us,
                        source_in_us: clip.source_in_us,
                        source_out_us: clip.source_out_us,
                        playback_speed: clip.playback_speed,
                        end_behavior: clip.end_behavior,
                        enabled: clip.enabled,
                        track_muted: track.is_muted,
                        volume: va.volume.max(0.0) as f32,
                        video_audio_enabled: va.enabled,
                        include_in_analysis_mix: va.include_in_analysis_mix,
                    });
                } else if matches!(clip.clip_type, TrackType::Audio) {
                    clips.push(AudioMixClip {
                        clip_id: clip.id.clone(),
                        asset_id: asset_id.clone(),
                        is_video_audio: false,
                        start_us: clip.start_us,
                        duration_us: clip.duration_us,
                        source_in_us: clip.source_in_us,
                        source_out_us: clip.source_out_us,
                        playback_speed: clip.playback_speed,
                        end_behavior: clip.end_behavior,
                        enabled: clip.enabled,
                        track_muted: track.is_muted,
                        volume: clip.volume.max(0.0) as f32,
                        video_audio_enabled: false,
                        include_in_analysis_mix: false,
                    });
                }
            }
        }
        clips
    }
}

/// Abstract canonical 48 kHz stereo `f32` audio source reader used by `DualBusMixer`.
pub trait AudioSourceReader {
    fn read_stereo_f32(
        &mut self,
        asset_id: &str,
        source_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, AudioError>;
}

impl AudioSourceReader for HashMap<String, LongFormAudioEngine> {
    fn read_stereo_f32(
        &mut self,
        asset_id: &str,
        source_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, AudioError> {
        let Some(engine) = self.get_mut(asset_id) else {
            out_interleaved.fill(0.0);
            return Ok(0);
        };
        engine.read_stereo_f32(source_frame, out_interleaved)
    }
}

#[inline]
pub fn frame_to_time_us(frame: u64) -> TimeUs {
    ((u128::from(frame) * (US_PER_SECOND as u128)) / u128::from(CANONICAL_SAMPLE_RATE)) as TimeUs
}

#[inline]
pub fn time_us_to_frame(time_us: TimeUs) -> u64 {
    if time_us <= 0 {
        return 0;
    }
    ((time_us as u128 * u128::from(CANONICAL_SAMPLE_RATE)) / (US_PER_SECOND as u128)) as u64
}

/// Strictly chunk-bounded Dual Audio Bus mixer (`<= 4s` / `192,000` frames per chunk)
/// so multi-track mixing across 1–3+ hour projects never blows up RAM.
pub struct DualBusMixer;

impl DualBusMixer {
    /// Mixes `[start_frame, start_frame + out_interleaved.len()/2)` for the requested `bus`
    /// into `out_interleaved`, clamping summed stereo samples deterministically to `[-1.0, 1.0]`.
    pub fn mix_range_f32<R: AudioSourceReader>(
        bus: AudioBusKind,
        clips: &[AudioMixClip],
        sources: &mut R,
        start_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<(), AudioError> {
        out_interleaved.fill(0.0);
        let total_req_frames = out_interleaved.len() / 2;
        if total_req_frames == 0 {
            return Ok(());
        }

        // Process in slices capped at CHUNK_FRAMES (4s) to bound scratch memory strictly.
        let max_slice_frames = total_req_frames.min(CHUNK_FRAMES);
        let mut scratch = vec![0.0f32; max_slice_frames * 2];

        let mut slice_offset = 0usize;
        while slice_offset < total_req_frames {
            let slice_frames = (total_req_frames - slice_offset).min(CHUNK_FRAMES);
            let slice_start_frame = start_frame + slice_offset as u64;
            let slice_end_frame = slice_start_frame + slice_frames as u64;
            let out_slice = &mut out_interleaved[slice_offset * 2..(slice_offset + slice_frames) * 2];

            for clip in clips {
                if !clip.is_active_on_bus(bus) {
                    continue;
                }
                let clip_start_frame = time_us_to_frame(clip.start_us);
                let clip_end_frame = time_us_to_frame(clip.start_us.saturating_add(clip.duration_us));
                let ov_start = slice_start_frame.max(clip_start_frame);
                let ov_end = slice_end_frame.min(clip_end_frame);
                if ov_start >= ov_end {
                    continue;
                }

                let src_in_frame = time_us_to_frame(clip.source_in_us);
                let src_out_frame = time_us_to_frame(clip.source_out_us).max(src_in_frame + 1);
                let src_range_frames = (src_out_frame - src_in_frame).max(1);
                let unity_speed = (clip.playback_speed - 1.0).abs() < 1e-6;

                let mut cursor = ov_start;
                while cursor < ov_end {
                    let dst_idx = (cursor - slice_start_frame) as usize;
                    let rem = (ov_end - cursor) as usize;

                    if unity_speed {
                        let local_frame = cursor - clip_start_frame;
                        match clip.end_behavior {
                            EndBehavior::Loop => {
                                let in_range = local_frame % src_range_frames;
                                let avail_before_wrap = (src_range_frames - in_range) as usize;
                                let take = rem.min(avail_before_wrap);
                                let src_frame = src_in_frame + in_range;
                                let buf = &mut scratch[..take * 2];
                                buf.fill(0.0);
                                let read = sources.read_stereo_f32(&clip.asset_id, src_frame, buf)?;
                                accumulate(out_slice, dst_idx, &buf[..read * 2], clip.volume);
                                cursor += take as u64;
                            }
                            EndBehavior::StopHide => {
                                if local_frame >= src_range_frames {
                                    break;
                                }
                                let avail = (src_range_frames - local_frame) as usize;
                                let take = rem.min(avail);
                                let src_frame = src_in_frame + local_frame;
                                let buf = &mut scratch[..take * 2];
                                buf.fill(0.0);
                                let read = sources.read_stereo_f32(&clip.asset_id, src_frame, buf)?;
                                accumulate(out_slice, dst_idx, &buf[..read * 2], clip.volume);
                                cursor += take as u64;
                            }
                            EndBehavior::HoldLastFrame => {
                                if local_frame < src_range_frames {
                                    let avail = (src_range_frames - local_frame) as usize;
                                    let take = rem.min(avail);
                                    let src_frame = src_in_frame + local_frame;
                                    let buf = &mut scratch[..take * 2];
                                    buf.fill(0.0);
                                    let read =
                                        sources.read_stereo_f32(&clip.asset_id, src_frame, buf)?;
                                    accumulate(out_slice, dst_idx, &buf[..read * 2], clip.volume);
                                    cursor += take as u64;
                                } else {
                                    // Audio does not hold a DC sample past source end; silence cleanly.
                                    break;
                                }
                            }
                        }
                    } else {
                        // Non-unity playback speed: deterministic timestamp lookup per frame
                        let t_us = frame_to_time_us(cursor);
                        if let Some(src_t_us) = compute_source_time_us(
                            t_us,
                            clip.start_us,
                            clip.duration_us,
                            clip.source_in_us,
                            clip.source_out_us,
                            clip.playback_speed,
                            clip.end_behavior,
                        ) {
                            let src_frame = time_us_to_frame(src_t_us);
                            let mut one = [0.0f32; 2];
                            if sources.read_stereo_f32(&clip.asset_id, src_frame, &mut one)? > 0 {
                                out_slice[dst_idx * 2] += one[0] * clip.volume;
                                out_slice[dst_idx * 2 + 1] += one[1] * clip.volume;
                            }
                        }
                        cursor += 1;
                    }
                }
            }

            for sample in out_slice.iter_mut() {
                *sample = sample.clamp(-1.0, 1.0);
            }
            slice_offset += slice_frames;
        }

        Ok(())
    }

    /// Mixes `[start_frame, start_frame + frame_count)` into canonical interleaved stereo `i16`
    /// (`s16le`), processing in bounded `<= CHUNK_FRAMES` slices.
    pub fn mix_range_i16<R: AudioSourceReader>(
        bus: AudioBusKind,
        clips: &[AudioMixClip],
        sources: &mut R,
        start_frame: u64,
        frame_count: usize,
    ) -> Result<Vec<i16>, AudioError> {
        let mut out = Vec::with_capacity(frame_count * 2);
        let mut f32_buf = vec![0.0f32; frame_count.min(CHUNK_FRAMES) * 2];
        let mut offset = 0usize;
        while offset < frame_count {
            let take = (frame_count - offset).min(CHUNK_FRAMES);
            let slice = &mut f32_buf[..take * 2];
            Self::mix_range_f32(bus, clips, sources, start_frame + offset as u64, slice)?;
            for &s in slice.iter() {
                out.push(stereo_f32_to_i16(s));
            }
            offset += take;
        }
        Ok(out)
    }
}

#[inline]
fn accumulate(out_slice: &mut [f32], dst_frame_idx: usize, src: &[f32], volume: f32) {
    let dst_base = dst_frame_idx * 2;
    for (i, &s) in src.iter().enumerate() {
        out_slice[dst_base + i] += s * volume;
    }
}
