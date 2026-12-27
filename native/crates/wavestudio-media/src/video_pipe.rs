use std::collections::VecDeque;
use std::io::{BufReader, ErrorKind, Read};
use std::path::{Path, PathBuf};
use std::process::{ChildStdout, Command, Stdio};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::JoinHandle;
use std::time::Duration;

use serde::{Deserialize, Serialize};
use wavestudio_core::{compute_source_time_local_us, EndBehavior, TimeUs};

use crate::job_object::{JobKillTrigger, ManagedChild};
use crate::MediaError;

pub const SEEK_HYSTERESIS_MAX_FRAMES: u64 = 15;
pub const MIN_RING_BUFFER_CAPACITY: usize = 16;
pub const DEFAULT_RING_BUFFER_CAPACITY: usize = 24;
pub const MAX_RING_BUFFER_CAPACITY: usize = 32;
pub const LOOP_PREROLL_FRAMES: usize = 8;

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
pub struct VideoClipTiming {
    pub start_us: TimeUs,
    pub source_in_us: TimeUs,
    pub source_out_us: TimeUs,
    pub playback_speed: f64,
    pub end_behavior: EndBehavior,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SeekAction {
    CacheHit,
    ReadAhead { frames_to_advance: usize },
    Respawn { seek_frame: u64 },
}

#[derive(Debug, Clone)]
pub struct DecodedFrame {
    pub source_frame_index: u64,
    pub source_time_us: TimeUs,
    pub width: u32,
    pub height: u32,
    pub rgba: Vec<u8>,
}

/// Deterministic source timestamp mapping from Spec Section 9.6 (delegates to `wavestudio-core`).
pub fn compute_source_time_us(t_us: TimeUs, clip: &VideoClipTiming) -> Option<TimeUs> {
    let clip_local_us = (t_us - clip.start_us).max(0);
    compute_source_time_local_us(
        clip_local_us,
        clip.source_in_us,
        clip.source_out_us,
        clip.playback_speed,
        clip.end_behavior,
    )
}

/// Caps video decode dimensions at the target canvas size while preserving aspect ratio
/// and rounding down to even dimensions (`>= 2`). Never upscales beyond source dimensions.
pub fn compute_decode_dimensions(src_w: u32, src_h: u32, canvas_w: u32, canvas_h: u32) -> (u32, u32) {
    let sw = src_w.max(2);
    let sh = src_h.max(2);
    let cw = canvas_w.max(2);
    let ch = canvas_h.max(2);

    let (w, h) = if sw <= cw && sh <= ch {
        (sw, sh)
    } else {
        let scale = (cw as f64 / sw as f64).min(ch as f64 / sh as f64);
        let scaled_w = ((sw as f64 * scale).round() as u32).clamp(2, cw);
        let scaled_h = ((sh as f64 * scale).round() as u32).clamp(2, ch);
        (scaled_w, scaled_h)
    };

    let even_w = (w & !1).max(2);
    let even_h = (h & !1).max(2);
    (even_w, even_h)
}

pub fn build_decode_pipe_args(
    video_path: &Path,
    seek_sec: f64,
    width: u32,
    height: u32,
    fps: f64,
) -> Vec<String> {
    let clamped_seek = seek_sec.max(0.0);
    vec![
        "-hide_banner".to_string(),
        "-loglevel".to_string(),
        "error".to_string(),
        "-ss".to_string(),
        format!("{clamped_seek:.6}"),
        "-i".to_string(),
        video_path.to_string_lossy().into_owned(),
        "-f".to_string(),
        "rawvideo".to_string(),
        "-pix_fmt".to_string(),
        "rgba".to_string(),
        "-s".to_string(),
        format!("{width}x{height}"),
        "-r".to_string(),
        format!("{fps:.6}"),
        "pipe:1".to_string(),
    ]
}

pub fn decide_seek_action(
    target_frame: u64,
    next_pipe_frame: Option<u64>,
    ring_range: Option<(u64, u64)>,
    preroll_range: Option<(u64, u64)>,
) -> SeekAction {
    if let Some((lo, hi)) = ring_range {
        if target_frame >= lo && target_frame <= hi {
            return SeekAction::CacheHit;
        }
    }
    if let Some((lo, hi)) = preroll_range {
        if target_frame >= lo && target_frame <= hi {
            return SeekAction::CacheHit;
        }
    }
    if let Some(next_pf) = next_pipe_frame {
        if target_frame >= next_pf {
            let frames_to_advance = target_frame - next_pf + 1;
            if frames_to_advance <= SEEK_HYSTERESIS_MAX_FRAMES {
                return SeekAction::ReadAhead {
                    frames_to_advance: frames_to_advance as usize,
                };
            }
        }
    }
    SeekAction::Respawn {
        seek_frame: target_frame,
    }
}

pub trait SessionKillHandle: Send {
    fn kill_now(&mut self);
}

struct JobKillHandle {
    trigger: JobKillTrigger,
}

impl SessionKillHandle for JobKillHandle {
    fn kill_now(&mut self) {
        self.trigger.kill_now();
    }
}

pub trait FramePipeSession: Send {
    fn next_frame(&mut self) -> Result<Option<Vec<u8>>, MediaError>;
    fn terminate(&mut self);

    fn take_kill_handle(&mut self) -> Option<Box<dyn SessionKillHandle>> {
        None
    }

    fn pid(&self) -> Option<u32> {
        None
    }
}

pub trait FramePipeFactory: Send + Sync {
    fn open_session(
        &self,
        seek_frame: u64,
        seek_time_us: TimeUs,
        width: u32,
        height: u32,
        fps: f64,
    ) -> Result<Box<dyn FramePipeSession>, MediaError>;
}

pub struct FfmpegPipeSession {
    child: Option<ManagedChild>,
    reader: Option<BufReader<ChildStdout>>,
    frame_bytes: usize,
    pid: u32,
}

impl FfmpegPipeSession {
    pub fn spawn(
        ffmpeg_exe: &Path,
        video_path: &Path,
        seek_time_us: TimeUs,
        width: u32,
        height: u32,
        fps: f64,
    ) -> Result<Self, MediaError> {
        let seek_sec = seek_time_us.max(0) as f64 / 1_000_000.0;
        let args = build_decode_pipe_args(video_path, seek_sec, width, height, fps);
        let mut cmd = Command::new(ffmpeg_exe);
        cmd.args(&args)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::null());

        let mut managed = ManagedChild::spawn(&mut cmd)?;
        let pid = managed.pid();
        let stdout = managed.take_stdout().ok_or_else(|| {
            MediaError::MediaDecode("failed to capture ffmpeg stdout pipe".to_string())
        })?;
        let frame_bytes = (width as usize)
            .checked_mul(height as usize)
            .and_then(|px| px.checked_mul(4))
            .ok_or_else(|| MediaError::MediaDecode("video frame size overflow".to_string()))?;

        let buf_cap = frame_bytes.clamp(64 * 1024, 4 * 1024 * 1024);
        Ok(Self {
            child: Some(managed),
            reader: Some(BufReader::with_capacity(buf_cap, stdout)),
            frame_bytes,
            pid,
        })
    }
}

impl FramePipeSession for FfmpegPipeSession {
    fn next_frame(&mut self) -> Result<Option<Vec<u8>>, MediaError> {
        let Some(reader) = self.reader.as_mut() else {
            return Ok(None);
        };
        let mut buf = vec![0u8; self.frame_bytes];
        match reader.read_exact(&mut buf) {
            Ok(()) => Ok(Some(buf)),
            Err(e) if e.kind() == ErrorKind::UnexpectedEof || e.kind() == ErrorKind::BrokenPipe => {
                Ok(None)
            }
            Err(e) => Err(MediaError::Io(e)),
        }
    }

    fn terminate(&mut self) {
        self.reader.take();
        drop(self.child.take());
    }

    fn take_kill_handle(&mut self) -> Option<Box<dyn SessionKillHandle>> {
        self.child.as_ref().map(|c| {
            Box::new(JobKillHandle {
                trigger: c.kill_trigger(),
            }) as Box<dyn SessionKillHandle>
        })
    }

    fn pid(&self) -> Option<u32> {
        Some(self.pid)
    }
}

impl Drop for FfmpegPipeSession {
    fn drop(&mut self) {
        self.terminate();
    }
}

pub struct FfmpegPipeFactory {
    ffmpeg_exe: PathBuf,
    video_path: PathBuf,
}

impl FfmpegPipeFactory {
    pub fn new(ffmpeg_exe: PathBuf, video_path: PathBuf) -> Self {
        Self {
            ffmpeg_exe,
            video_path,
        }
    }
}

impl FramePipeFactory for FfmpegPipeFactory {
    fn open_session(
        &self,
        _seek_frame: u64,
        seek_time_us: TimeUs,
        width: u32,
        height: u32,
        fps: f64,
    ) -> Result<Box<dyn FramePipeSession>, MediaError> {
        let session = FfmpegPipeSession::spawn(
            &self.ffmpeg_exe,
            &self.video_path,
            seek_time_us,
            width,
            height,
            fps,
        )?;
        Ok(Box::new(session))
    }
}

#[derive(Debug, Clone, Copy, Default)]
pub struct DecoderStats {
    pub respawn_count: u64,
    pub read_ahead_hits: u64,
    pub ring_cache_hits: u64,
    pub preroll_hits: u64,
}

struct DecoderShared {
    ring: VecDeque<DecodedFrame>,
    ring_capacity: usize,
    next_pipe_frame: Option<u64>,
    generation: u64,
    pending_seek: Option<u64>,
    shutdown: bool,
    eof: bool,
    last_error: Option<String>,
    stats: DecoderStats,
    active_pid: Option<u32>,
}

struct KillSwitchState {
    min_valid_gen: u64,
    active: Option<(u64, Box<dyn SessionKillHandle>)>,
}

/// Generation-tagged kill switch ensuring stale respawn kills never terminate a newer session.
pub struct GenerationKillSwitch {
    state: Mutex<KillSwitchState>,
}

impl GenerationKillSwitch {
    pub fn new() -> Self {
        Self {
            state: Mutex::new(KillSwitchState {
                min_valid_gen: 0,
                active: None,
            }),
        }
    }

    pub fn install(&self, session_gen: u64, handle: Option<Box<dyn SessionKillHandle>>) {
        let mut to_kill: Vec<Box<dyn SessionKillHandle>> = Vec::new();
        if let Ok(mut st) = self.state.lock() {
            if session_gen < st.min_valid_gen {
                if let Some(h) = handle {
                    to_kill.push(h);
                }
            } else if st
                .active
                .as_ref()
                .is_some_and(|(existing_gen, _)| *existing_gen > session_gen)
            {
                if let Some(h) = handle {
                    to_kill.push(h);
                }
            } else {
                if let Some((_, old)) = st.active.take() {
                    to_kill.push(old);
                }
                st.active = handle.map(|h| (session_gen, h));
            }
        }
        for mut h in to_kill {
            h.kill_now();
        }
    }

    pub fn fire_before(&self, min_valid_gen: u64) {
        let stale = if let Ok(mut st) = self.state.lock() {
            st.min_valid_gen = st.min_valid_gen.max(min_valid_gen);
            match st.active.as_ref() {
                Some((active_gen, _)) if *active_gen < st.min_valid_gen => {
                    st.active.take().map(|(_, h)| h)
                }
                _ => None,
            }
        } else {
            None
        };
        if let Some(mut h) = stale {
            h.kill_now();
        }
    }

    pub fn kill_all(&self) {
        self.fire_before(u64::MAX);
    }
}

impl Default for GenerationKillSwitch {
    fn default() -> Self {
        Self::new()
    }
}

/// Video pipe decoder implementing Spec Section 9.6:
/// 24-frame forward ring buffer, 8-frame `loop_preroll` RAM cache, 15-frame seek hysteresis,
/// and `GenerationKillSwitch` guarding Win32 Job Object sessions.
pub struct VideoPipeDecoder {
    clip: VideoClipTiming,
    width: u32,
    height: u32,
    fps: f64,
    source_in_frame: u64,
    max_source_frame: u64,
    loop_preroll: Vec<DecodedFrame>,
    last_frame: Option<DecodedFrame>,
    shared: Arc<(Mutex<DecoderShared>, Condvar)>,
    kill_switch: Arc<GenerationKillSwitch>,
    worker: Option<JoinHandle<()>>,
}

fn frame_to_time_us(frame: u64, fps: f64) -> TimeUs {
    ((frame as f64 / fps) * 1_000_000.0).round() as TimeUs
}

fn time_to_frame_index(time_us: TimeUs, fps: f64) -> u64 {
    if time_us <= 0 {
        0
    } else {
        ((time_us as f64 / 1_000_000.0) * fps).floor() as u64
    }
}

impl VideoPipeDecoder {
    #[allow(clippy::too_many_arguments)]
    pub fn open_ffmpeg(
        ffmpeg_exe: &Path,
        video_path: &Path,
        clip: VideoClipTiming,
        src_width: u32,
        src_height: u32,
        canvas_width: u32,
        canvas_height: u32,
        fps: f64,
        ring_capacity: usize,
    ) -> Result<Self, MediaError> {
        if !video_path.is_file() {
            return Err(MediaError::MediaNotFound(video_path.to_path_buf()));
        }
        let (dec_w, dec_h) =
            compute_decode_dimensions(src_width, src_height, canvas_width, canvas_height);
        let factory = FfmpegPipeFactory::new(ffmpeg_exe.to_path_buf(), video_path.to_path_buf());
        Self::with_factory(Box::new(factory), clip, dec_w, dec_h, fps, ring_capacity)
    }

    pub fn with_factory(
        factory: Box<dyn FramePipeFactory>,
        clip: VideoClipTiming,
        width: u32,
        height: u32,
        fps: f64,
        ring_capacity: usize,
    ) -> Result<Self, MediaError> {
        if !fps.is_finite() || fps <= 0.0 {
            return Err(MediaError::MediaDecode(format!("invalid video fps: {fps}")));
        }

        let ring_capacity = ring_capacity.clamp(MIN_RING_BUFFER_CAPACITY, MAX_RING_BUFFER_CAPACITY);
        let source_in_frame = time_to_frame_index(clip.source_in_us, fps);
        let max_source_time = (clip.source_out_us - 1).max(clip.source_in_us);
        let max_source_frame = time_to_frame_index(max_source_time, fps).max(source_in_frame);
        let clip_frame_count = (max_source_frame - source_in_frame + 1) as usize;

        let mut initial_session = factory.open_session(
            source_in_frame,
            frame_to_time_us(source_in_frame, fps),
            width,
            height,
            fps,
        )?;
        let initial_pid = initial_session.pid();
        let initial_kill = initial_session.take_kill_handle();

        let mut loop_preroll = Vec::new();
        let mut next_frame_after_init = source_in_frame;
        let mut init_eof = false;

        if clip.end_behavior == EndBehavior::Loop {
            let preroll_target = LOOP_PREROLL_FRAMES.min(clip_frame_count);
            for offset in 0..preroll_target {
                match initial_session.next_frame()? {
                    Some(rgba) => {
                        let fidx = source_in_frame + offset as u64;
                        loop_preroll.push(DecodedFrame {
                            source_frame_index: fidx,
                            source_time_us: frame_to_time_us(fidx, fps),
                            width,
                            height,
                            rgba,
                        });
                        next_frame_after_init = fidx + 1;
                    }
                    None => {
                        init_eof = true;
                        break;
                    }
                }
            }
        }

        let shared = Arc::new((
            Mutex::new(DecoderShared {
                ring: VecDeque::with_capacity(ring_capacity),
                ring_capacity,
                next_pipe_frame: Some(next_frame_after_init),
                generation: 0,
                pending_seek: None,
                shutdown: false,
                eof: init_eof,
                last_error: None,
                stats: DecoderStats::default(),
                active_pid: initial_pid,
            }),
            Condvar::new(),
        ));

        let kill_switch = Arc::new(GenerationKillSwitch::new());
        kill_switch.install(0, initial_kill);

        let worker_shared = Arc::clone(&shared);
        let worker_kill = Arc::clone(&kill_switch);
        let worker = std::thread::spawn(move || {
            worker_loop(
                factory,
                Some(initial_session),
                worker_shared,
                worker_kill,
                width,
                height,
                fps,
            );
        });

        Ok(Self {
            clip,
            width,
            height,
            fps,
            source_in_frame,
            max_source_frame,
            loop_preroll,
            last_frame: None,
            shared,
            kill_switch,
            worker: Some(worker),
        })
    }

    pub fn get_frame_at(&mut self, timeline_us: TimeUs) -> Result<Option<DecodedFrame>, MediaError> {
        let Some(source_time_us) = compute_source_time_us(timeline_us, &self.clip) else {
            return Ok(None);
        };
        let target_frame = time_to_frame_index(source_time_us, self.fps)
            .clamp(self.source_in_frame, self.max_source_frame);

        if self.clip.end_behavior == EndBehavior::Loop && !self.loop_preroll.is_empty() {
            let preroll_lo = self.source_in_frame;
            let preroll_hi = self.source_in_frame + self.loop_preroll.len() as u64 - 1;
            if target_frame >= preroll_lo && target_frame <= preroll_hi {
                let frame = self.loop_preroll[(target_frame - preroll_lo) as usize].clone();
                let mut kill_before_gen: Option<u64> = None;
                {
                    let (lock, cv) = &*self.shared;
                    let mut st = lock.lock().unwrap_or_else(|e| e.into_inner());
                    st.stats.preroll_hits += 1;

                    let resume_frame = preroll_hi + 1;
                    if resume_frame <= self.max_source_frame {
                        let already_positioned = st.pending_seek == Some(resume_frame)
                            || st.ring.front().is_some_and(|f| {
                                f.source_frame_index >= resume_frame
                                    && f.source_frame_index
                                        <= resume_frame + st.ring_capacity as u64
                            })
                            || (!st.eof
                                && st.next_pipe_frame.is_some_and(|npf| {
                                    npf >= resume_frame
                                        && npf <= resume_frame + st.ring_capacity as u64
                                }));
                        if !already_positioned {
                            st.generation += 1;
                            let new_gen = st.generation;
                            st.pending_seek = Some(resume_frame);
                            st.ring.clear();
                            st.eof = false;
                            st.last_error = None;
                            st.stats.respawn_count += 1;
                            kill_before_gen = Some(new_gen);
                            cv.notify_all();
                        }
                    }
                }
                if let Some(new_gen) = kill_before_gen {
                    self.kill_switch.fire_before(new_gen);
                }
                self.last_frame = Some(frame.clone());
                return Ok(Some(frame));
            }
        }

        let (lock, cv) = &*self.shared;
        let mut st = lock.lock().unwrap_or_else(|e| e.into_inner());

        if let Some(frame) = pop_or_peek_ring(&mut st.ring, target_frame) {
            st.stats.ring_cache_hits += 1;
            cv.notify_all();
            drop(st);
            self.last_frame = Some(frame.clone());
            return Ok(Some(frame));
        }

        let pending_already_covers = st.pending_seek.is_some_and(|sf| {
            target_frame >= sf && (target_frame - sf + 1) <= SEEK_HYSTERESIS_MAX_FRAMES
        });

        if !pending_already_covers {
            let ring_range = st.ring.front().and_then(|f| {
                st.ring
                    .back()
                    .map(|b| (f.source_frame_index, b.source_frame_index))
            });
            let next_pf = if st.pending_seek.is_none() && !st.eof {
                st.next_pipe_frame
            } else {
                None
            };

            let action = decide_seek_action(target_frame, next_pf, ring_range, None);
            match action {
                SeekAction::CacheHit => {
                    if let Some(frame) = pop_or_peek_ring(&mut st.ring, target_frame) {
                        st.stats.ring_cache_hits += 1;
                        cv.notify_all();
                        drop(st);
                        self.last_frame = Some(frame.clone());
                        return Ok(Some(frame));
                    }
                }
                SeekAction::ReadAhead { .. } => {
                    while st
                        .ring
                        .front()
                        .is_some_and(|f| f.source_frame_index < target_frame)
                    {
                        st.ring.pop_front();
                    }
                    st.stats.read_ahead_hits += 1;
                    cv.notify_all();
                }
                SeekAction::Respawn { seek_frame } => {
                    st.generation += 1;
                    let new_gen = st.generation;
                    st.pending_seek = Some(seek_frame);
                    st.ring.clear();
                    st.eof = false;
                    st.last_error = None;
                    st.stats.respawn_count += 1;
                    drop(st);
                    self.kill_switch.fire_before(new_gen);
                    st = lock.lock().unwrap_or_else(|e| e.into_inner());
                    cv.notify_all();
                }
            }
        }

        let wait_deadline = std::time::Instant::now() + Duration::from_secs(10);
        loop {
            if let Some(frame) = pop_or_peek_ring(&mut st.ring, target_frame) {
                cv.notify_all();
                drop(st);
                self.last_frame = Some(frame.clone());
                return Ok(Some(frame));
            }
            let mut popped_any = false;
            while st
                .ring
                .front()
                .is_some_and(|f| f.source_frame_index < target_frame)
            {
                st.ring.pop_front();
                popped_any = true;
            }
            if popped_any {
                cv.notify_all();
            }

            if st.shutdown {
                return Err(MediaError::Cancelled);
            }
            if let Some(ref err_msg) = st.last_error {
                return Err(MediaError::MediaDecode(err_msg.clone()));
            }
            if st.eof && st.pending_seek.is_none() {
                drop(st);
                return match self.clip.end_behavior {
                    EndBehavior::HoldLastFrame => Ok(self.last_frame.clone()),
                    EndBehavior::Loop => Ok(self
                        .last_frame
                        .clone()
                        .or_else(|| self.loop_preroll.first().cloned())),
                    EndBehavior::StopHide => Ok(None),
                };
            }

            let now = std::time::Instant::now();
            if now >= wait_deadline {
                return Err(MediaError::Timeout {
                    command: "video_pipe_decode".to_string(),
                    timeout_ms: 10_000,
                });
            }
            let (guard, _) = cv
                .wait_timeout(st, wait_deadline.saturating_duration_since(now))
                .unwrap_or_else(|e| e.into_inner());
            st = guard;
        }
    }

    pub fn cancel(&mut self) {
        {
            let (lock, cv) = &*self.shared;
            let mut st = lock.lock().unwrap_or_else(|e| e.into_inner());
            st.shutdown = true;
            st.generation += 1;
            st.pending_seek = None;
            cv.notify_all();
        }
        self.kill_switch.kill_all();
        if let Some(handle) = self.worker.take() {
            let _ = handle.join();
        }
    }

    pub fn stats(&self) -> DecoderStats {
        let (lock, _) = &*self.shared;
        lock.lock().unwrap_or_else(|e| e.into_inner()).stats
    }

    pub fn preroll_len(&self) -> usize {
        self.loop_preroll.len()
    }

    pub fn buffered_range(&self) -> Option<(u64, u64)> {
        let (lock, _) = &*self.shared;
        let st = lock.lock().unwrap_or_else(|e| e.into_inner());
        st.ring.front().and_then(|f| {
            st.ring
                .back()
                .map(|b| (f.source_frame_index, b.source_frame_index))
        })
    }

    pub fn next_pipe_frame(&self) -> Option<u64> {
        let (lock, _) = &*self.shared;
        lock.lock()
            .unwrap_or_else(|e| e.into_inner())
            .next_pipe_frame
    }

    pub fn active_child_pid(&self) -> Option<u32> {
        let (lock, _) = &*self.shared;
        lock.lock().unwrap_or_else(|e| e.into_inner()).active_pid
    }

    pub fn dimensions(&self) -> (u32, u32) {
        (self.width, self.height)
    }
}

impl Drop for VideoPipeDecoder {
    fn drop(&mut self) {
        self.cancel();
    }
}

fn pop_or_peek_ring(ring: &mut VecDeque<DecodedFrame>, target_frame: u64) -> Option<DecodedFrame> {
    let pos = ring.iter().position(|f| f.source_frame_index == target_frame)?;
    for _ in 0..pos {
        ring.pop_front();
    }
    ring.front().cloned()
}

fn worker_loop(
    factory: Box<dyn FramePipeFactory>,
    mut session: Option<Box<dyn FramePipeSession>>,
    shared: Arc<(Mutex<DecoderShared>, Condvar)>,
    kill_switch: Arc<GenerationKillSwitch>,
    width: u32,
    height: u32,
    fps: f64,
) {
    let (lock, cv) = &*shared;
    loop {
        enum WorkItem {
            Respawn { seek_frame: u64, gen: u64 },
            ReadFrame { frame_idx: u64, gen: u64 },
            Exit,
        }

        let work = {
            let mut st = lock.lock().unwrap_or_else(|e| e.into_inner());
            loop {
                if st.shutdown {
                    break WorkItem::Exit;
                }
                if let Some(seek_frame) = st.pending_seek.take() {
                    st.ring.clear();
                    st.eof = false;
                    st.last_error = None;
                    st.next_pipe_frame = Some(seek_frame);
                    break WorkItem::Respawn {
                        seek_frame,
                        gen: st.generation,
                    };
                }
                let can_read = session.is_some()
                    && !st.eof
                    && st.ring.len() < st.ring_capacity
                    && st.next_pipe_frame.is_some();
                if can_read {
                    let frame_idx = st.next_pipe_frame.unwrap();
                    break WorkItem::ReadFrame {
                        frame_idx,
                        gen: st.generation,
                    };
                }
                st = cv.wait(st).unwrap_or_else(|e| e.into_inner());
            }
        };

        match work {
            WorkItem::Exit => break,
            WorkItem::Respawn { seek_frame, gen } => {
                kill_switch.fire_before(gen);
                if let Some(mut old) = session.take() {
                    old.terminate();
                }

                let opened = factory.open_session(
                    seek_frame,
                    frame_to_time_us(seek_frame, fps),
                    width,
                    height,
                    fps,
                );

                let mut st = lock.lock().unwrap_or_else(|e| e.into_inner());
                if st.shutdown || st.generation != gen {
                    if let Ok(mut s) = opened {
                        s.terminate();
                    }
                    continue;
                }

                match opened {
                    Ok(mut new_session) => {
                        st.active_pid = new_session.pid();
                        let new_kill = new_session.take_kill_handle();
                        kill_switch.install(gen, new_kill);
                        session = Some(new_session);
                        cv.notify_all();
                    }
                    Err(err) => {
                        st.active_pid = None;
                        st.last_error = Some(err.to_string());
                        st.eof = true;
                        cv.notify_all();
                    }
                }
            }
            WorkItem::ReadFrame { frame_idx, gen } => {
                let res = match session.as_mut() {
                    Some(s) => s.next_frame(),
                    None => Ok(None),
                };

                let mut st = lock.lock().unwrap_or_else(|e| e.into_inner());
                if st.shutdown || st.generation != gen {
                    continue;
                }

                match res {
                    Ok(Some(rgba)) => {
                        st.ring.push_back(DecodedFrame {
                            source_frame_index: frame_idx,
                            source_time_us: frame_to_time_us(frame_idx, fps),
                            width,
                            height,
                            rgba,
                        });
                        st.next_pipe_frame = Some(frame_idx + 1);
                        cv.notify_all();
                    }
                    Ok(None) => {
                        st.eof = true;
                        cv.notify_all();
                    }
                    Err(err) => {
                        st.last_error = Some(err.to_string());
                        st.eof = true;
                        cv.notify_all();
                    }
                }
            }
        }
    }

    kill_switch.kill_all();
    if let Some(mut s) = session.take() {
        s.terminate();
    }
    if let Ok(mut st) = lock.lock() {
        st.active_pid = None;
    }
}
