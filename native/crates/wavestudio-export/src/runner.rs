use std::fs;
use std::io::{self, BufRead, BufReader, Read, Write};
use std::path::{Path, PathBuf};
use std::process::{ChildStdin, Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

use serde::{Deserialize, Serialize};
use wavestudio_audio::{AudioMixClip, AudioSourceReader};
use wavestudio_core::{
    duration_to_total_frames, range_frame_time_us, EngineProjectState, TimeUs,
};
use wavestudio_media::job_object::ManagedChild;
use wavestudio_render::{
    AdapterMode, FrameAudioState, FrameMediaProvider, UnifiedCompositor,
};

use crate::audio_mixdown::stream_chunked_audio_mixdown;
use crate::command_builder::{build_audio_mixdown_args, build_video_encode_args};
use crate::config::{EncoderChoice, ExportConfig};
use crate::progress::{
    compute_eta_ms, parse_ffmpeg_progress_line, ExportProgressSnapshot, ExportState,
    FfmpegProgressState,
};
use crate::ExportError;

const CANCEL_GRACE_MS: u64 = 1000;

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ExportErrorInfo {
    pub status_code: i32,
    pub message: String,
    pub stderr_excerpt: String,
    pub encoder_failed: String,
    pub was_hardware_encoder: bool,
    pub preserved_temp_m4a_path: Option<String>,
}

#[derive(Debug, Clone)]
pub struct ProcessExit {
    pub success: bool,
    pub exit_code: Option<i32>,
    pub stderr: String,
}

/// Abstract managed child process session enabling deterministic unit testing of
/// Pass 1 / Pass 2 pipes, hardware encoder failures, and cancel cleanup without
/// fabricating live FFmpeg outputs.
pub trait ExportProcessSession: Send {
    fn write_stdin(&mut self, data: &[u8]) -> io::Result<()>;
    fn close_stdin(&mut self);
    fn take_progress_reader(&mut self) -> Option<Box<dyn BufRead + Send>>;
    fn wait_with_cancel(&mut self, cancel: &AtomicBool) -> Result<ProcessExit, ExportError>;
    fn terminate(&mut self);
}

pub trait ExportProcessFactory: Send + Sync {
    fn spawn_ffmpeg(
        &self,
        args: &[String],
        capture_stdout: bool,
    ) -> Result<Box<dyn ExportProcessSession>, ExportError>;
}

/// Production FFmpeg process factory backed by Win32 `ManagedChild` (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`).
pub struct FfmpegProcessFactory {
    ffmpeg_exe: PathBuf,
}

impl FfmpegProcessFactory {
    pub fn new(ffmpeg_exe: PathBuf) -> Self {
        Self { ffmpeg_exe }
    }
}

pub struct FfmpegProcessSession {
    child: Option<ManagedChild>,
    stdin: Option<ChildStdin>,
    stdout_reader: Option<Box<dyn BufRead + Send>>,
    stderr_thread: Option<JoinHandle<String>>,
}

impl ExportProcessFactory for FfmpegProcessFactory {
    fn spawn_ffmpeg(
        &self,
        args: &[String],
        capture_stdout: bool,
    ) -> Result<Box<dyn ExportProcessSession>, ExportError> {
        let mut cmd = Command::new(&self.ffmpeg_exe);
        cmd.args(args)
            .stdin(Stdio::piped())
            .stdout(if capture_stdout {
                Stdio::piped()
            } else {
                Stdio::null()
            })
            .stderr(Stdio::piped());

        let mut managed = ManagedChild::spawn(&mut cmd)?;
        let stdin = managed.take_stdin();
        let stdout_reader = managed
            .take_stdout()
            .map(|out| Box::new(BufReader::new(out)) as Box<dyn BufRead + Send>);
        let stderr_pipe = managed.take_stderr();
        let stderr_thread = std::thread::spawn(move || {
            let mut buf = Vec::new();
            if let Some(mut pipe) = stderr_pipe {
                let _ = pipe.read_to_end(&mut buf);
            }
            String::from_utf8_lossy(&buf).into_owned()
        });

        Ok(Box::new(FfmpegProcessSession {
            child: Some(managed),
            stdin,
            stdout_reader,
            stderr_thread: Some(stderr_thread),
        }))
    }
}

impl ExportProcessSession for FfmpegProcessSession {
    fn write_stdin(&mut self, data: &[u8]) -> io::Result<()> {
        match self.stdin.as_mut() {
            Some(stdin) => stdin.write_all(data),
            None => Err(io::Error::new(
                io::ErrorKind::BrokenPipe,
                "ffmpeg stdin already closed",
            )),
        }
    }

    fn close_stdin(&mut self) {
        if let Some(mut s) = self.stdin.take() {
            let _ = s.flush();
            drop(s);
        }
    }

    fn take_progress_reader(&mut self) -> Option<Box<dyn BufRead + Send>> {
        self.stdout_reader.take()
    }

    fn wait_with_cancel(&mut self, cancel: &AtomicBool) -> Result<ProcessExit, ExportError> {
        self.close_stdin();
        let mut cancel_started: Option<Instant> = None;

        let exit_status = loop {
            let Some(child) = self.child.as_mut() else {
                return Err(ExportError::Cancelled);
            };
            if let Some(status) = child.try_wait()? {
                break status;
            }
            if cancel.load(Ordering::Relaxed) {
                let start = *cancel_started.get_or_insert_with(Instant::now);
                if start.elapsed() >= Duration::from_millis(CANCEL_GRACE_MS) {
                    self.terminate();
                    return Err(ExportError::Cancelled);
                }
            }
            std::thread::sleep(Duration::from_millis(10));
        };

        drop(self.child.take());
        let stderr = self
            .stderr_thread
            .take()
            .and_then(|h| h.join().ok())
            .unwrap_or_default();

        if cancel.load(Ordering::Relaxed) {
            return Err(ExportError::Cancelled);
        }

        Ok(ProcessExit {
            success: exit_status.success(),
            exit_code: exit_status.code(),
            stderr,
        })
    }

    fn terminate(&mut self) {
        self.stdin.take();
        self.stdout_reader.take();
        // Dropping ManagedChild closes the Win32 JobObject -> JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE.
        drop(self.child.take());
        if let Some(h) = self.stderr_thread.take() {
            let _ = h.join();
        }
    }
}

impl Drop for FfmpegProcessSession {
    fn drop(&mut self) {
        self.terminate();
    }
}

/// Provides deterministic `FrameAudioState` for each exported video frame timestamp.
pub trait ExportAudioFrameEvaluator: Send {
    fn evaluate_at(&mut self, time_us: TimeUs) -> FrameAudioState;
}

pub struct SyntheticAudioFrameEvaluator;

impl ExportAudioFrameEvaluator for SyntheticAudioFrameEvaluator {
    fn evaluate_at(&mut self, time_us: TimeUs) -> FrameAudioState {
        FrameAudioState::deterministic_synthetic(time_us)
    }
}

/// Async handle to an active offline export job running on a dedicated Rust thread.
pub struct ExportJobHandle {
    cancel_flag: Arc<AtomicBool>,
    progress: Arc<Mutex<ExportProgressSnapshot>>,
    error_info: Arc<Mutex<Option<ExportErrorInfo>>>,
    worker: Option<JoinHandle<()>>,
}

impl ExportJobHandle {
    /// Starts an asynchronous offline export job on a dedicated Rust thread.
    #[allow(clippy::too_many_arguments)]
    pub fn start<R, M, A>(
        config: ExportConfig,
        project: EngineProjectState,
        adapter_mode: AdapterMode,
        process_factory: Arc<dyn ExportProcessFactory>,
        mut audio_sources: R,
        media_provider: M,
        mut audio_eval: A,
    ) -> Result<Self, ExportError>
    where
        R: AudioSourceReader + Send + 'static,
        M: FrameMediaProvider + Send + 'static,
        A: ExportAudioFrameEvaluator + 'static,
    {
        let (range_start_us, range_end_us) = config.resolve_effective_range(&project);
        config.validate(range_start_us, range_end_us)?;

        let total_duration_us = range_end_us - range_start_us;
        let total_frames = duration_to_total_frames(total_duration_us, config.fps);
        let resolved_encoder = if config.encoder == EncoderChoice::Auto {
            EncoderChoice::Libx264
        } else {
            config.encoder
        };

        let cancel_flag = Arc::new(AtomicBool::new(false));
        let progress = Arc::new(Mutex::new(ExportProgressSnapshot {
            state: ExportState::Prep,
            frames_rendered: 0,
            total_frames,
            encoded_time_us: 0,
            total_duration_us,
            render_progress: 0.0,
            encode_progress: 0.0,
            eta_ms: -1,
            encoder_used: resolved_encoder,
            render_backend: 0,
            error_code: 0,
        }));
        let error_info: Arc<Mutex<Option<ExportErrorInfo>>> = Arc::new(Mutex::new(None));

        let w_cancel = Arc::clone(&cancel_flag);
        let w_progress = Arc::clone(&progress);
        let w_error = Arc::clone(&error_info);

        let worker = std::thread::spawn(move || {
            let outcome = run_export_pipeline(
                &config,
                &project,
                range_start_us,
                range_end_us,
                resolved_encoder,
                adapter_mode,
                process_factory.as_ref(),
                &mut audio_sources,
                &media_provider,
                &mut audio_eval,
                &w_cancel,
                &w_progress,
            );

            match outcome {
                Ok(()) => {
                    let mut p = w_progress.lock().unwrap_or_else(|e| e.into_inner());
                    p.state = ExportState::Done;
                    p.frames_rendered = p.total_frames;
                    p.encoded_time_us = p.total_duration_us;
                    p.eta_ms = 0;
                    p.recompute_ratios();
                }
                Err(JobFailure::Cancelled) => {
                    let mut p = w_progress.lock().unwrap_or_else(|e| e.into_inner());
                    p.state = ExportState::Cancelled;
                    p.error_code = 15;
                }
                Err(JobFailure::Failed(info)) => {
                    let code = info.status_code;
                    {
                        let mut err_slot = w_error.lock().unwrap_or_else(|e| e.into_inner());
                        *err_slot = Some(info);
                    }
                    let mut p = w_progress.lock().unwrap_or_else(|e| e.into_inner());
                    p.state = ExportState::Failed;
                    p.error_code = code;
                }
            }
        });

        Ok(Self {
            cancel_flag,
            progress,
            error_info,
            worker: Some(worker),
        })
    }

    pub fn poll_progress(&self) -> ExportProgressSnapshot {
        *self.progress.lock().unwrap_or_else(|e| e.into_inner())
    }

    pub fn cancel(&self) {
        self.cancel_flag.store(true, Ordering::Relaxed);
    }

    pub fn error_info(&self) -> Option<ExportErrorInfo> {
        self.error_info
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .clone()
    }

    pub fn error_json(&self) -> Option<String> {
        let info = self.error_info()?;
        serde_json::to_string(&info).ok()
    }

    pub fn wait_finished(&mut self) -> ExportProgressSnapshot {
        if let Some(handle) = self.worker.take() {
            let _ = handle.join();
        }
        self.poll_progress()
    }
}

impl Drop for ExportJobHandle {
    fn drop(&mut self) {
        self.cancel();
        if let Some(handle) = self.worker.take() {
            let _ = handle.join();
        }
    }
}

enum JobFailure {
    Cancelled,
    Failed(ExportErrorInfo),
}

fn summarize_stderr(stderr: &str) -> String {
    stderr
        .lines()
        .map(str::trim)
        .filter(|l| !l.is_empty())
        .take(5)
        .collect::<Vec<_>>()
        .join(" | ")
}

#[allow(clippy::too_many_arguments)]
fn run_export_pipeline<R, M, A>(
    config: &ExportConfig,
    project: &EngineProjectState,
    range_start_us: TimeUs,
    range_end_us: TimeUs,
    encoder: EncoderChoice,
    adapter_mode: AdapterMode,
    process_factory: &dyn ExportProcessFactory,
    audio_sources: &mut R,
    media_provider: &M,
    audio_eval: &mut A,
    cancel: &AtomicBool,
    progress: &Arc<Mutex<ExportProgressSnapshot>>,
) -> Result<(), JobFailure>
where
    R: AudioSourceReader,
    M: FrameMediaProvider,
    A: ExportAudioFrameEvaluator,
{
    let total_duration_us = range_end_us - range_start_us;
    let total_frames = duration_to_total_frames(total_duration_us, config.fps);
    let temp_m4a = config.temp_m4a_path();

    if let Some(parent) = temp_m4a.parent() {
        let _ = fs::create_dir_all(parent);
    }
    if let Some(parent) = config.output_mp4_path.parent() {
        let _ = fs::create_dir_all(parent);
    }

    if cancel.load(Ordering::Relaxed) {
        cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
        return Err(JobFailure::Cancelled);
    }

    // ------------------------------------------------------------------------
    // Pass 1: Chunked 4s Audio Mixdown -> temp .m4a (skipped if reusing existing .m4a!)
    // ------------------------------------------------------------------------
    let reusing_m4a = config.reuse_temp_m4a_path.is_some() && temp_m4a.is_file();
    if !reusing_m4a {
        {
            let mut p = progress.lock().unwrap_or_else(|e| e.into_inner());
            p.state = ExportState::AudioMix;
        }

        let audio_args = build_audio_mixdown_args(config, &temp_m4a);
        let mut audio_proc = process_factory
            .spawn_ffmpeg(&audio_args, false)
            .map_err(|e| {
                cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
                JobFailure::Failed(ExportErrorInfo {
                    status_code: e.ws_status_code(),
                    message: format!("failed to launch FFmpeg audio mixdown: {e}"),
                    stderr_excerpt: String::new(),
                    encoder_failed: "aac".to_owned(),
                    was_hardware_encoder: false,
                    preserved_temp_m4a_path: None,
                })
            })?;

        let clips = AudioMixClip::from_project_state(project);
        struct SessionWriter<'a>(&'a mut dyn ExportProcessSession);
        impl<'a> Write for SessionWriter<'a> {
            fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
                self.0.write_stdin(buf)?;
                Ok(buf.len())
            }
            fn flush(&mut self) -> io::Result<()> {
                Ok(())
            }
        }

        let mix_res = {
            let mut writer = SessionWriter(audio_proc.as_mut());
            stream_chunked_audio_mixdown(
                &clips,
                audio_sources,
                range_start_us,
                range_end_us,
                cancel,
                &mut writer,
            )
        };

        if let Err(err) = mix_res {
            audio_proc.terminate();
            cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
            return match err {
                ExportError::Cancelled => Err(JobFailure::Cancelled),
                other => Err(JobFailure::Failed(ExportErrorInfo {
                    status_code: other.ws_status_code(),
                    message: format!("audio mixdown failed: {other}"),
                    stderr_excerpt: String::new(),
                    encoder_failed: "aac".to_owned(),
                    was_hardware_encoder: false,
                    preserved_temp_m4a_path: None,
                })),
            };
        }

        let exit = audio_proc.wait_with_cancel(cancel).map_err(|err| {
            cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
            match err {
                ExportError::Cancelled => JobFailure::Cancelled,
                other => JobFailure::Failed(ExportErrorInfo {
                    status_code: other.ws_status_code(),
                    message: format!("audio mixdown process wait failed: {other}"),
                    stderr_excerpt: String::new(),
                    encoder_failed: "aac".to_owned(),
                    was_hardware_encoder: false,
                    preserved_temp_m4a_path: None,
                }),
            }
        })?;

        if !exit.success {
            cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
            return Err(JobFailure::Failed(ExportErrorInfo {
                status_code: 13,
                message: format!(
                    "FFmpeg AAC audio mixdown exited with {:?}",
                    exit.exit_code
                ),
                stderr_excerpt: summarize_stderr(&exit.stderr),
                encoder_failed: "aac".to_owned(),
                was_hardware_encoder: false,
                preserved_temp_m4a_path: None,
            }));
        }
    }

    if cancel.load(Ordering::Relaxed) {
        cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
        return Err(JobFailure::Cancelled);
    }

    // ------------------------------------------------------------------------
    // Pass 2: Isolated UnifiedCompositor Offline Frame Loop -> FFmpeg MP4 Video Encode
    // ------------------------------------------------------------------------
    let mut compositor = UnifiedCompositor::new(adapter_mode).map_err(|e| {
        cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
        JobFailure::Failed(ExportErrorInfo {
            status_code: 9,
            message: format!("failed to initialize offline compositor: {e}"),
            stderr_excerpt: String::new(),
            encoder_failed: encoder.codec_name().to_owned(),
            was_hardware_encoder: encoder.is_hardware(),
            preserved_temp_m4a_path: None,
        })
    })?;

    let backend_code = if compositor.capabilities().is_software_fallback {
        2u32 // DX12 WARP
    } else {
        1u32 // DX12 Hardware
    };

    {
        let mut p = progress.lock().unwrap_or_else(|e| e.into_inner());
        p.state = ExportState::Rendering;
        p.render_backend = backend_code;
    }

    let video_args = build_video_encode_args(config, encoder, &temp_m4a);
    let mut video_proc = process_factory
        .spawn_ffmpeg(&video_args, true)
        .map_err(|e| {
            // Preserve .m4a if this was a hardware encoder launch failure!
            let preserve_m4a = encoder.is_hardware() && temp_m4a.is_file();
            cleanup_files(
                &config.output_mp4_path,
                if preserve_m4a { None } else { Some(&temp_m4a) },
            );
            JobFailure::Failed(ExportErrorInfo {
                status_code: e.ws_status_code(),
                message: format!("failed to launch FFmpeg video encode: {e}"),
                stderr_excerpt: String::new(),
                encoder_failed: encoder.codec_name().to_owned(),
                was_hardware_encoder: encoder.is_hardware(),
                preserved_temp_m4a_path: preserve_m4a
                    .then(|| temp_m4a.to_string_lossy().into_owned()),
            })
        })?;

    let render_start = Instant::now();
    let progress_reader = video_proc.take_progress_reader();
    let progress_for_reader = Arc::clone(progress);
    let progress_thread = std::thread::spawn(move || {
        let mut accum = FfmpegProgressState::default();
        if let Some(mut reader) = progress_reader {
            let mut line = String::new();
            loop {
                line.clear();
                match reader.read_line(&mut line) {
                    Ok(0) | Err(_) => break,
                    Ok(_) => {
                        parse_ffmpeg_progress_line(&line, &mut accum);
                        let mut p = progress_for_reader
                            .lock()
                            .unwrap_or_else(|e| e.into_inner());
                        p.encoded_time_us = accum.out_time_us.min(p.total_duration_us);
                        p.eta_ms = compute_eta_ms(
                            p.total_duration_us,
                            p.encoded_time_us,
                            accum.speed,
                            render_start.elapsed().as_millis() as u64,
                            p.frames_rendered,
                            p.total_frames,
                        );
                        p.recompute_ratios();
                    }
                }
            }
        }
    });

    let frame_bytes = (config.width as usize) * (config.height as usize) * 4;
    let mut rgba_buf = vec![0u8; frame_bytes];
    let mut pipe_write_error: Option<io::Error> = None;

    for frame_idx in 0..total_frames {
        if cancel.load(Ordering::Relaxed) {
            video_proc.terminate();
            let _ = progress_thread.join();
            cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
            return Err(JobFailure::Cancelled);
        }

        let t_us = range_frame_time_us(range_start_us, frame_idx, config.fps);
        let audio_state = audio_eval.evaluate_at(t_us);

        if let Err(err) = compositor.render_export_frame(
            project,
            t_us,
            &audio_state,
            media_provider,
            config.width,
            config.height,
            &mut rgba_buf,
        ) {
            video_proc.terminate();
            let _ = progress_thread.join();
            cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
            return Err(JobFailure::Failed(ExportErrorInfo {
                status_code: 9,
                message: format!("offline frame {frame_idx} render failed: {err}"),
                stderr_excerpt: String::new(),
                encoder_failed: encoder.codec_name().to_owned(),
                was_hardware_encoder: encoder.is_hardware(),
                preserved_temp_m4a_path: None,
            }));
        }

        if let Err(io_err) = video_proc.write_stdin(&rgba_buf) {
            pipe_write_error = Some(io_err);
            break;
        }

        let mut p = progress.lock().unwrap_or_else(|e| e.into_inner());
        p.frames_rendered = frame_idx + 1;
        p.recompute_ratios();
        if p.eta_ms < 0 {
            p.eta_ms = compute_eta_ms(
                p.total_duration_us,
                p.encoded_time_us,
                None,
                render_start.elapsed().as_millis() as u64,
                p.frames_rendered,
                p.total_frames,
            );
        }
    }

    {
        let mut p = progress.lock().unwrap_or_else(|e| e.into_inner());
        if p.state == ExportState::Rendering {
            p.state = ExportState::Finalizing;
        }
    }

    let exit_res = video_proc.wait_with_cancel(cancel);
    let _ = progress_thread.join();

    let exit = match exit_res {
        Ok(e) => e,
        Err(ExportError::Cancelled) => {
            cleanup_files(&config.output_mp4_path, Some(&temp_m4a));
            return Err(JobFailure::Cancelled);
        }
        Err(other) => {
            let preserve_m4a = encoder.is_hardware() && temp_m4a.is_file();
            cleanup_files(
                &config.output_mp4_path,
                if preserve_m4a { None } else { Some(&temp_m4a) },
            );
            return Err(JobFailure::Failed(ExportErrorInfo {
                status_code: other.ws_status_code(),
                message: format!("video encode wait failed: {other}"),
                stderr_excerpt: String::new(),
                encoder_failed: encoder.codec_name().to_owned(),
                was_hardware_encoder: encoder.is_hardware(),
                preserved_temp_m4a_path: preserve_m4a
                    .then(|| temp_m4a.to_string_lossy().into_owned()),
            }));
        }
    };

    if !exit.success || pipe_write_error.is_some() {
        // Spec Section 12.3: On hardware encoder failure, delete partial .mp4 and PRESERVE .m4a
        // so explicit CPU fallback retry skips audio mixdown and keeps identical quality settings!
        let preserve_m4a = encoder.is_hardware() && temp_m4a.is_file();
        cleanup_files(
            &config.output_mp4_path,
            if preserve_m4a { None } else { Some(&temp_m4a) },
        );

        let write_note = pipe_write_error
            .map(|e| format!(" (pipe write: {e})"))
            .unwrap_or_default();
        return Err(JobFailure::Failed(ExportErrorInfo {
            status_code: 13,
            message: format!(
                "Encoder '{}' failed with exit code {:?}{write_note}",
                encoder.codec_name(),
                exit.exit_code
            ),
            stderr_excerpt: summarize_stderr(&exit.stderr),
            encoder_failed: encoder.codec_name().to_owned(),
            was_hardware_encoder: encoder.is_hardware(),
            preserved_temp_m4a_path: preserve_m4a
                .then(|| temp_m4a.to_string_lossy().into_owned()),
        }));
    }

    // Success: remove temporary .m4a, preserve final .mp4!
    let _ = fs::remove_file(&temp_m4a);
    Ok(())
}

fn cleanup_files(mp4_path: &Path, m4a_path: Option<&Path>) {
    let _ = fs::remove_file(mp4_path);
    if let Some(m4a) = m4a_path {
        let _ = fs::remove_file(m4a);
    }
}

/// Deterministic `Preview(T) == Export(T)` pixel parity verifier using BLAKE3 hashes
/// over the shared `UnifiedCompositor`.
pub fn verify_preview_export_frame_parity_blake3(
    compositor: &mut UnifiedCompositor,
    state: &EngineProjectState,
    time_us: TimeUs,
    audio: &FrameAudioState,
    media: &dyn FrameMediaProvider,
    width: u32,
    height: u32,
) -> Result<([u8; 32], [u8; 32]), ExportError> {
    let len = (width as usize) * (height as usize) * 4;
    let mut preview_rgba = vec![0u8; len];
    let mut export_rgba = vec![0u8; len];

    compositor.render_preview_frame(
        state,
        time_us,
        audio,
        media,
        width,
        height,
        false,
        &mut preview_rgba,
    )?;
    compositor.render_export_frame(
        state,
        time_us,
        audio,
        media,
        width,
        height,
        &mut export_rgba,
    )?;

    let preview_hash = *blake3::hash(&preview_rgba).as_bytes();
    let export_hash = *blake3::hash(&export_rgba).as_bytes();
    Ok((preview_hash, export_hash))
}
