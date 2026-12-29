use std::f32::consts::TAU;
use std::fs::File;
use std::io::{BufWriter, Write};
use std::path::Path;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::JoinHandle;
use std::time::Duration;

use cpal::traits::{DeviceTrait, HostTrait, StreamTrait};
use cpal::{SampleFormat, Stream, StreamConfig};
use ringbuf::traits::{Consumer, Observer, Producer, Split};
use ringbuf::HeapRb;
use serde::{Deserialize, Serialize};

use crate::{
    AudioBands, AudioBusKind, AudioError, AudioMixClip, AudioSourceReader, DualBusMixer,
    LongFormAudioEngine, CANONICAL_SAMPLE_RATE,
};

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct AudioClockDeviceInfo {
    pub device_name: String,
    pub sample_rate: u32,
    pub channels: u16,
    pub sample_format: String,
}

#[derive(Debug, Clone, Copy, Default, Serialize, Deserialize)]
pub struct AudioTelemetry {
    pub clock_us: i64,
    pub frames_played: u64,
    pub underruns: u64,
    pub rms_level: f32,
}

#[derive(Debug, Clone, Copy, Default, Serialize, Deserialize)]
pub struct AudioBandTelemetry {
    pub clock_us: i64,
    pub eval_time_us: i64,
    pub frames_played: u64,
    pub underruns: u64,
    pub rms_level: f32,
    pub bass: f32,
    pub mid: f32,
    pub treble: f32,
    pub beat_active: bool,
}

/// Real-time CPAL audio output master clock backed by a lock-free SPSC `ringbuf`.
/// Spawns its feeder thread strictly AFTER `stream.play()?` succeeds so CPAL init
/// errors never leak background threads.
pub struct CpalMasterClock {
    _stream: Stream,
    info: AudioClockDeviceInfo,
    frames_played: Arc<AtomicU64>,
    underruns: Arc<AtomicU64>,
    rms_bits: Arc<AtomicU64>,
    stop_flag: Arc<AtomicBool>,
    feeder: Option<JoinHandle<()>>,
    engine: Option<Arc<Mutex<LongFormAudioEngine>>>,
    loop_audio: bool,
    engine_duration_us: i64,
}

impl CpalMasterClock {
    pub fn start_with_generator<F>(
        audible_gain: f32,
        mut generator: F,
    ) -> Result<Self, AudioError>
    where
        F: FnMut(u64, u32) -> (f32, f32) + Send + 'static,
    {
        let mut produced_frames: u64 = 0;
        let fill_fn = move |chunk: &mut [f32], channels: usize, sample_rate: u32| -> f32 {
            fill_interleaved_chunk(
                chunk,
                channels,
                sample_rate,
                audible_gain,
                &mut produced_frames,
                &mut generator,
            )
        };
        Self::start_internal(fill_fn, None, false, 0)
    }

    pub fn start_with_engine(
        engine: Arc<Mutex<LongFormAudioEngine>>,
        audible_gain: f32,
        loop_audio: bool,
    ) -> Result<Self, AudioError> {
        Self::start_with_engine_at(engine, 0, audible_gain, loop_audio)
    }

    pub fn start_with_engine_at(
        engine: Arc<Mutex<LongFormAudioEngine>>,
        start_time_us: i64,
        audible_gain: f32,
        loop_audio: bool,
    ) -> Result<Self, AudioError> {
        let (total_frames, duration_us) = {
            let guard = engine.lock().unwrap_or_else(|e| e.into_inner());
            (guard.total_frames(), guard.duration_us().max(1))
        };

        let feeder_engine = Arc::clone(&engine);
        let mut stereo_scratch = Vec::<f32>::new();
        let mut out_frame_cursor: Option<u64> = None;
        let start_sec = (start_time_us.max(0) as f64) * 1e-6;

        let fill_fn = move |chunk: &mut [f32], channels: usize, device_sr: u32| -> f32 {
            let cursor = out_frame_cursor.get_or_insert_with(|| {
                let raw = (start_sec * device_sr as f64).round() as u64;
                if total_frames == 0 {
                    0
                } else if loop_audio {
                    let dev_total = ((total_frames as f64) * (device_sr as f64)
                        / (CANONICAL_SAMPLE_RATE as f64))
                        .round()
                        .max(1.0) as u64;
                    raw % dev_total
                } else {
                    raw
                }
            });

            let out_frames = chunk.len() / channels;
            if out_frames == 0 || total_frames == 0 {
                chunk.fill(0.0);
                return 0.0;
            }

            if device_sr == CANONICAL_SAMPLE_RATE {
                stereo_scratch.resize(out_frames * 2, 0.0);
                read_engine_stereo_frames(
                    &feeder_engine,
                    total_frames,
                    cursor,
                    loop_audio,
                    &mut stereo_scratch,
                );
                let mut sum_sq = 0.0f32;
                for (i, dst_frame) in chunk.chunks_exact_mut(channels).enumerate() {
                    let l = stereo_scratch[i * 2];
                    let r = stereo_scratch[i * 2 + 1];
                    let mono = 0.5 * (l + r);
                    sum_sq += mono * mono;
                    for (ch_idx, dst) in dst_frame.iter_mut().enumerate() {
                        let s = match ch_idx {
                            0 => l,
                            1 => r,
                            _ => mono,
                        };
                        *dst = (s * audible_gain).clamp(-1.0, 1.0);
                    }
                }
                sum_sq
            } else {
                let ratio = CANONICAL_SAMPLE_RATE as f64 / device_sr as f64;
                let src_start = (*cursor as f64 * ratio).floor() as u64;
                let src_end =
                    (((*cursor + out_frames as u64) as f64) * ratio).ceil() as u64 + 2;
                let src_len = (src_end.saturating_sub(src_start)).max(2) as usize;
                stereo_scratch.resize(src_len * 2, 0.0);
                let mut tmp_cursor = if loop_audio {
                    src_start % total_frames
                } else {
                    src_start
                };
                read_engine_stereo_frames(
                    &feeder_engine,
                    total_frames,
                    &mut tmp_cursor,
                    loop_audio,
                    &mut stereo_scratch,
                );

                let mut sum_sq = 0.0f32;
                for (i, dst_frame) in chunk.chunks_exact_mut(channels).enumerate() {
                    let exact = ((*cursor + i as u64) as f64 * ratio) - src_start as f64;
                    let idx0 = (exact.floor().max(0.0) as usize).min(src_len - 1);
                    let idx1 = (idx0 + 1).min(src_len - 1);
                    let frac = (exact - idx0 as f64).clamp(0.0, 1.0) as f32;
                    let l = stereo_scratch[idx0 * 2]
                        + (stereo_scratch[idx1 * 2] - stereo_scratch[idx0 * 2]) * frac;
                    let r = stereo_scratch[idx0 * 2 + 1]
                        + (stereo_scratch[idx1 * 2 + 1] - stereo_scratch[idx0 * 2 + 1]) * frac;
                    let mono = 0.5 * (l + r);
                    sum_sq += mono * mono;
                    for (ch_idx, dst) in dst_frame.iter_mut().enumerate() {
                        let s = match ch_idx {
                            0 => l,
                            1 => r,
                            _ => mono,
                        };
                        *dst = (s * audible_gain).clamp(-1.0, 1.0);
                    }
                }
                *cursor += out_frames as u64;
                sum_sq
            }
        };

        Self::start_internal(fill_fn, Some(engine), loop_audio, duration_us)
    }

    /// Live Dual-Bus Output preview clock (Wave 2A): mixes all active Audio + audio-enabled Video
    /// clips via `DualBusMixer::mix_range_f32(AudioBusKind::Output, ...)` starting at `start_time_us`,
    /// guaranteeing Preview output audio matches Export's `DualBusMixer` behavior.
    pub fn start_with_mixer_at<R: AudioSourceReader + Send + 'static>(
        clips: Vec<AudioMixClip>,
        mut sources: R,
        primary_engine: Option<Arc<Mutex<LongFormAudioEngine>>>,
        start_time_us: i64,
        audible_gain: f32,
    ) -> Result<Self, AudioError> {
        let duration_us = primary_engine
            .as_ref()
            .map(|e| e.lock().unwrap_or_else(|p| p.into_inner()).duration_us().max(1))
            .unwrap_or(1);

        let mut stereo_scratch = Vec::<f32>::new();
        let mut out_frame_cursor: Option<u64> = None;
        let start_sec = (start_time_us.max(0) as f64) * 1e-6;

        let fill_fn = move |chunk: &mut [f32], channels: usize, device_sr: u32| -> f32 {
            let cursor = out_frame_cursor
                .get_or_insert_with(|| (start_sec * device_sr as f64).round() as u64);
            let out_frames = chunk.len() / channels;
            if out_frames == 0 || clips.is_empty() {
                chunk.fill(0.0);
                return 0.0;
            }

            if device_sr == CANONICAL_SAMPLE_RATE {
                stereo_scratch.resize(out_frames * 2, 0.0);
                let _ = DualBusMixer::mix_range_f32(
                    AudioBusKind::Output,
                    &clips,
                    &mut sources,
                    *cursor,
                    &mut stereo_scratch,
                );
                let mut sum_sq = 0.0f32;
                for (i, dst_frame) in chunk.chunks_exact_mut(channels).enumerate() {
                    let l = stereo_scratch[i * 2];
                    let r = stereo_scratch[i * 2 + 1];
                    let mono = 0.5 * (l + r);
                    sum_sq += mono * mono;
                    for (ch_idx, dst) in dst_frame.iter_mut().enumerate() {
                        let s = match ch_idx {
                            0 => l,
                            1 => r,
                            _ => mono,
                        };
                        *dst = (s * audible_gain).clamp(-1.0, 1.0);
                    }
                }
                *cursor += out_frames as u64;
                sum_sq
            } else {
                let ratio = CANONICAL_SAMPLE_RATE as f64 / device_sr as f64;
                let src_start = (*cursor as f64 * ratio).floor() as u64;
                let src_end = (((*cursor + out_frames as u64) as f64) * ratio).ceil() as u64 + 2;
                let src_len = (src_end.saturating_sub(src_start)).max(2) as usize;
                stereo_scratch.resize(src_len * 2, 0.0);
                let _ = DualBusMixer::mix_range_f32(
                    AudioBusKind::Output,
                    &clips,
                    &mut sources,
                    src_start,
                    &mut stereo_scratch,
                );
                let mut sum_sq = 0.0f32;
                for (i, dst_frame) in chunk.chunks_exact_mut(channels).enumerate() {
                    let exact = ((*cursor + i as u64) as f64 * ratio) - src_start as f64;
                    let idx0 = (exact.floor().max(0.0) as usize).min(src_len - 1);
                    let idx1 = (idx0 + 1).min(src_len - 1);
                    let frac = (exact - idx0 as f64).clamp(0.0, 1.0) as f32;
                    let l = stereo_scratch[idx0 * 2]
                        + (stereo_scratch[idx1 * 2] - stereo_scratch[idx0 * 2]) * frac;
                    let r = stereo_scratch[idx0 * 2 + 1]
                        + (stereo_scratch[idx1 * 2 + 1] - stereo_scratch[idx0 * 2 + 1]) * frac;
                    let mono = 0.5 * (l + r);
                    sum_sq += mono * mono;
                    for (ch_idx, dst) in dst_frame.iter_mut().enumerate() {
                        let s = match ch_idx {
                            0 => l,
                            1 => r,
                            _ => mono,
                        };
                        *dst = (s * audible_gain).clamp(-1.0, 1.0);
                    }
                }
                *cursor += out_frames as u64;
                sum_sq
            }
        };

        Self::start_internal(fill_fn, primary_engine, false, duration_us)
    }

    fn start_internal<F>(
        mut fill_chunk: F,
        engine: Option<Arc<Mutex<LongFormAudioEngine>>>,
        loop_audio: bool,
        engine_duration_us: i64,
    ) -> Result<Self, AudioError>
    where
        F: FnMut(&mut [f32], usize, u32) -> f32 + Send + 'static,
    {
        let host = cpal::default_host();
        let device = host.default_output_device().ok_or_else(|| {
            AudioError::AudioDevice("no default CPAL output audio device found".to_string())
        })?;
        let device_name = device
            .name()
            .unwrap_or_else(|_| "Unknown Audio Device".to_string());
        let supported = device.default_output_config().map_err(|e| {
            AudioError::AudioDevice(format!("failed to query default output config: {e}"))
        })?;

        let sample_format = supported.sample_format();
        let sample_rate = supported.sample_rate().0;
        let channels = supported.channels();
        let config: StreamConfig = supported.into();

        let rb_frames = (sample_rate as usize / 4).max(4096);
        let rb = HeapRb::<f32>::new(rb_frames * channels as usize);
        let (mut producer, mut consumer) = rb.split();

        let frames_played = Arc::new(AtomicU64::new(0));
        let underruns = Arc::new(AtomicU64::new(0));
        let rms_bits = Arc::new(AtomicU64::new(0));
        let stop_flag = Arc::new(AtomicBool::new(false));

        let ch_usize = channels as usize;
        let mut scratch = vec![0.0f32; 512 * ch_usize];
        let prefill_chunks = (rb_frames / 512).max(2);
        for _ in 0..prefill_chunks {
            let energy = fill_chunk(&mut scratch, ch_usize, sample_rate);
            let rms = (energy / 512.0).sqrt();
            rms_bits.store(rms.to_bits() as u64, Ordering::Relaxed);
            let pushed = producer.push_slice(&scratch);
            if pushed < scratch.len() {
                break;
            }
        }

        let cb_frames = Arc::clone(&frames_played);
        let cb_underruns = Arc::clone(&underruns);
        let ch_count = channels as usize;
        let err_fn = |err| {
            eprintln!("[wavestudio-audio][cpal] stream error: {err}");
        };

        let stream = match sample_format {
            SampleFormat::F32 => device
                .build_output_stream(
                    &config,
                    move |out: &mut [f32], _| {
                        let popped = consumer.pop_slice(out);
                        if popped < out.len() {
                            out[popped..].fill(0.0);
                            cb_underruns.fetch_add(1, Ordering::Relaxed);
                        }
                        cb_frames.fetch_add((out.len() / ch_count) as u64, Ordering::Release);
                    },
                    err_fn,
                    None,
                )
                .map_err(|e| AudioError::AudioDevice(format!("build f32 stream failed: {e}")))?,
            SampleFormat::I16 => device
                .build_output_stream(
                    &config,
                    move |out: &mut [i16], _| {
                        let mut underrun = false;
                        for sample in out.iter_mut() {
                            let v = match consumer.try_pop() {
                                Some(s) => s,
                                None => {
                                    underrun = true;
                                    0.0
                                }
                            };
                            *sample = (v.clamp(-1.0, 1.0) * i16::MAX as f32) as i16;
                        }
                        if underrun {
                            cb_underruns.fetch_add(1, Ordering::Relaxed);
                        }
                        cb_frames.fetch_add((out.len() / ch_count) as u64, Ordering::Release);
                    },
                    err_fn,
                    None,
                )
                .map_err(|e| AudioError::AudioDevice(format!("build i16 stream failed: {e}")))?,
            SampleFormat::U16 => device
                .build_output_stream(
                    &config,
                    move |out: &mut [u16], _| {
                        let mut underrun = false;
                        for sample in out.iter_mut() {
                            let v = match consumer.try_pop() {
                                Some(s) => s,
                                None => {
                                    underrun = true;
                                    0.0
                                }
                            };
                            *sample = ((v.clamp(-1.0, 1.0) * 0.5 + 0.5) * u16::MAX as f32) as u16;
                        }
                        if underrun {
                            cb_underruns.fetch_add(1, Ordering::Relaxed);
                        }
                        cb_frames.fetch_add((out.len() / ch_count) as u64, Ordering::Release);
                    },
                    err_fn,
                    None,
                )
                .map_err(|e| AudioError::AudioDevice(format!("build u16 stream failed: {e}")))?,
            other => {
                return Err(AudioError::AudioDevice(format!(
                    "unsupported CPAL sample format: {other:?}"
                )));
            }
        };

        stream
            .play()
            .map_err(|e| AudioError::AudioDevice(format!("cpal stream.play failed: {e}")))?;

        // Spawn feeder strictly AFTER stream.play()? succeeds.
        let feeder_stop = Arc::clone(&stop_flag);
        let feeder_rms = Arc::clone(&rms_bits);
        let feeder = std::thread::spawn(move || {
            let mut chunk = vec![0.0f32; 512 * ch_usize];
            while !feeder_stop.load(Ordering::Relaxed) {
                if producer.vacant_len() >= chunk.len() {
                    let energy = fill_chunk(&mut chunk, ch_usize, sample_rate);
                    let rms = (energy / 512.0).sqrt();
                    feeder_rms.store(rms.to_bits() as u64, Ordering::Relaxed);
                    let _ = producer.push_slice(&chunk);
                } else {
                    std::thread::sleep(Duration::from_millis(4));
                }
            }
        });

        Ok(Self {
            _stream: stream,
            info: AudioClockDeviceInfo {
                device_name,
                sample_rate,
                channels,
                sample_format: format!("{sample_format:?}"),
            },
            frames_played,
            underruns,
            rms_bits,
            stop_flag,
            feeder: Some(feeder),
            engine,
            loop_audio,
            engine_duration_us,
        })
    }

    pub fn device_info(&self) -> &AudioClockDeviceInfo {
        &self.info
    }

    pub fn clock_us(&self) -> i64 {
        let frames = self.frames_played.load(Ordering::Acquire);
        ((frames as u128 * 1_000_000u128) / self.info.sample_rate as u128) as i64
    }

    pub fn telemetry(&self) -> AudioTelemetry {
        let frames = self.frames_played.load(Ordering::Acquire);
        let clock_us = ((frames as u128 * 1_000_000u128) / self.info.sample_rate as u128) as i64;
        AudioTelemetry {
            clock_us,
            frames_played: frames,
            underruns: self.underruns.load(Ordering::Relaxed),
            rms_level: f32::from_bits(self.rms_bits.load(Ordering::Relaxed) as u32),
        }
    }

    pub fn sample_bands(&self) -> Option<AudioBandTelemetry> {
        let engine = self.engine.as_ref()?;
        let tel = self.telemetry();
        let eval_time_us = if self.loop_audio && self.engine_duration_us > 0 {
            tel.clock_us.rem_euclid(self.engine_duration_us)
        } else {
            tel.clock_us.min(self.engine_duration_us.saturating_sub(1).max(0))
        };
        let bands = {
            let mut guard = engine.lock().unwrap_or_else(|e| e.into_inner());
            guard.evaluate_bands_at(eval_time_us)
        };
        Some(AudioBandTelemetry {
            clock_us: tel.clock_us,
            eval_time_us,
            frames_played: tel.frames_played,
            underruns: tel.underruns,
            rms_level: tel.rms_level,
            bass: bands.bass,
            mid: bands.mid,
            treble: bands.treble,
            beat_active: bands.beat_active,
        })
    }

    pub fn evaluate_bands_at(&self, time_us: i64) -> Option<AudioBands> {
        let engine = self.engine.as_ref()?;
        let mut guard = engine.lock().unwrap_or_else(|e| e.into_inner());
        Some(guard.evaluate_bands_at(time_us))
    }
}

impl Drop for CpalMasterClock {
    fn drop(&mut self) {
        self.stop_flag.store(true, Ordering::Relaxed);
        if let Some(handle) = self.feeder.take() {
            let _ = handle.join();
        }
    }
}

fn read_engine_stereo_frames(
    engine: &Arc<Mutex<LongFormAudioEngine>>,
    total_frames: u64,
    cursor: &mut u64,
    loop_audio: bool,
    out_stereo: &mut [f32],
) {
    let req_frames = out_stereo.len() / 2;
    let mut filled = 0usize;

    let mut guard = engine.lock().unwrap_or_else(|e| e.into_inner());
    while filled < req_frames {
        if *cursor >= total_frames {
            if loop_audio && total_frames > 0 {
                *cursor = 0;
            } else {
                out_stereo[filled * 2..].fill(0.0);
                break;
            }
        }
        let slice = &mut out_stereo[filled * 2..];
        match guard.read_stereo_f32(*cursor, slice) {
            Ok(0) => {
                if loop_audio && total_frames > 0 {
                    *cursor = 0;
                } else {
                    slice.fill(0.0);
                    break;
                }
            }
            Ok(n) => {
                *cursor += n as u64;
                filled += n;
            }
            Err(_) => {
                slice.fill(0.0);
                break;
            }
        }
    }
}

fn fill_interleaved_chunk<F>(
    chunk: &mut [f32],
    channels: usize,
    sample_rate: u32,
    audible_gain: f32,
    frame_cursor: &mut u64,
    generator: &mut F,
) -> f32
where
    F: FnMut(u64, u32) -> (f32, f32),
{
    let mut sum_sq = 0.0f32;
    for frame_slice in chunk.chunks_exact_mut(channels) {
        let (l, r) = generator(*frame_cursor, sample_rate);
        *frame_cursor += 1;
        let mono = 0.5 * (l + r);
        sum_sq += mono * mono;
        for (ch_idx, dst) in frame_slice.iter_mut().enumerate() {
            let sample = match ch_idx {
                0 => l,
                1 => r,
                _ => mono,
            };
            *dst = (sample * audible_gain).clamp(-1.0, 1.0);
        }
    }
    sum_sq
}

/// Writes a deterministic 48 kHz 16-bit PCM stereo WAV containing a 120 BPM bass kick
/// (55 Hz), mid tone (1000 Hz), and treble tone (6000 Hz).
pub fn write_synthetic_wav_pcm16(path: &Path, duration_sec: u32) -> Result<(), AudioError> {
    write_synthetic_wav_pcm16_rate(path, CANONICAL_SAMPLE_RATE, duration_sec)
}

/// Writes a deterministic 16-bit PCM stereo WAV at a specified sample rate (e.g. 44100 or 48000 Hz).
pub fn write_synthetic_wav_pcm16_rate(
    path: &Path,
    sample_rate: u32,
    duration_sec: u32,
) -> Result<(), AudioError> {
    let channels: u16 = 2;
    let bits_per_sample: u16 = 16;
    let total_frames = (sample_rate as u64) * (duration_sec.max(1) as u64);
    let data_bytes = (total_frames * (channels as u64) * 2) as u32;
    let riff_size = 36u32.saturating_add(data_bytes);

    let file = File::create(path)?;
    let mut w = BufWriter::with_capacity(64 * 1024, file);

    w.write_all(b"RIFF")?;
    w.write_all(&riff_size.to_le_bytes())?;
    w.write_all(b"WAVE")?;
    w.write_all(b"fmt ")?;
    w.write_all(&16u32.to_le_bytes())?;
    w.write_all(&1u16.to_le_bytes())?;
    w.write_all(&channels.to_le_bytes())?;
    w.write_all(&sample_rate.to_le_bytes())?;
    let byte_rate = sample_rate * (channels as u32) * (bits_per_sample as u32 / 8);
    let block_align = channels * (bits_per_sample / 8);
    w.write_all(&byte_rate.to_le_bytes())?;
    w.write_all(&block_align.to_le_bytes())?;
    w.write_all(&bits_per_sample.to_le_bytes())?;
    w.write_all(b"data")?;
    w.write_all(&data_bytes.to_le_bytes())?;

    let mut buf = Vec::with_capacity(4096 * 4);
    for frame in 0..total_frames {
        let t = frame as f32 / sample_rate as f32;
        let beat_phase = (t * 2.0) % 1.0;
        let kick = (1.0 - beat_phase * 5.0).max(0.0) * (TAU * 55.0 * t).sin();
        let mid = 0.25 * (TAU * 1000.0 * t).sin();
        let treble = 0.15 * (TAU * 6000.0 * t).sin();
        let l = (0.55 * kick + mid + treble).clamp(-1.0, 1.0);
        let r = (0.55 * kick + mid * 0.9 + treble).clamp(-1.0, 1.0);
        let li = (l * i16::MAX as f32).round() as i16;
        let ri = (r * i16::MAX as f32).round() as i16;
        buf.extend_from_slice(&li.to_le_bytes());
        buf.extend_from_slice(&ri.to_le_bytes());
        if buf.len() >= 16_384 {
            w.write_all(&buf)?;
            buf.clear();
        }
    }
    if !buf.is_empty() {
        w.write_all(&buf)?;
    }
    w.flush()?;
    Ok(())
}
