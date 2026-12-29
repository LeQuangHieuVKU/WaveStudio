use std::path::Path;

use crate::config::{EncoderChoice, ExportConfig, ExportQuality};

fn heuristic_bitrate_kbps(width: u32, height: u32, fps: u32, bpp: f64) -> u32 {
    let bps = f64::from(width) * f64::from(height) * f64::from(fps.max(1)) * bpp;
    ((bps / 1000.0).round() as u32).clamp(1_000, 60_000)
}

/// Builds Pass 1 FFmpeg arguments for chunked streaming 48 kHz stereo `s16le` mixdown
/// into temporary AAC/M4A (`Cache/export_<job_id>.m4a`, Spec Section 11.2).
pub fn build_audio_mixdown_args(cfg: &ExportConfig, temp_m4a_path: &Path) -> Vec<String> {
    vec![
        "-y".to_owned(),
        "-hide_banner".to_owned(),
        "-loglevel".to_owned(),
        "error".to_owned(),
        "-f".to_owned(),
        "s16le".to_owned(),
        "-ar".to_owned(),
        "48000".to_owned(),
        "-ac".to_owned(),
        "2".to_owned(),
        "-i".to_owned(),
        "pipe:0".to_owned(),
        "-c:a".to_owned(),
        "aac".to_owned(),
        "-b:a".to_owned(),
        cfg.audio_bitrate.as_ffmpeg_arg().to_owned(),
        "-ar".to_owned(),
        "48000".to_owned(),
        temp_m4a_path.to_string_lossy().into_owned(),
    ]
}

/// Builds Pass 2 FFmpeg arguments for piped raw RGBA video encode + `-c:a copy` muxing
/// into MP4 (`-pix_fmt yuv420p -movflags +faststart -progress pipe:1`, Spec Sections 11.2, 11.3, 12.2).
/// Never lowers resolution, FPS, or requested quality tier.
pub fn build_video_encode_args(
    cfg: &ExportConfig,
    resolved_encoder: EncoderChoice,
    temp_m4a_path: &Path,
) -> Vec<String> {
    let encoder = if resolved_encoder == EncoderChoice::Auto {
        EncoderChoice::Libx264
    } else {
        resolved_encoder
    };

    let is_webm = cfg
        .output_mp4_path
        .extension()
        .and_then(|s| s.to_str())
        .is_some_and(|s| s.eq_ignore_ascii_case("webm"));

    let mut args = vec![
        "-y".to_owned(),
        "-hide_banner".to_owned(),
        "-loglevel".to_owned(),
        "error".to_owned(),
        "-f".to_owned(),
        "rawvideo".to_owned(),
        "-pix_fmt".to_owned(),
        "rgba".to_owned(),
        "-s".to_owned(),
        format!("{}x{}", cfg.width, cfg.height),
        "-r".to_owned(),
        cfg.fps.to_string(),
        "-i".to_owned(),
        "pipe:0".to_owned(),
        "-i".to_owned(),
        temp_m4a_path.to_string_lossy().into_owned(),
        "-map".to_owned(),
        "0:v:0".to_owned(),
        "-map".to_owned(),
        "1:a:0".to_owned(),
    ];

    if is_webm {
        let crf = match cfg.quality {
            ExportQuality::Standard => 30,
            ExportQuality::High => 22,
            ExportQuality::CustomCrf(q) => q.clamp(10, 45),
            ExportQuality::CustomBitrateKbps(_) => 28,
        };
        args.extend([
            "-c:v".to_owned(),
            "libvpx-vp9".to_owned(),
            "-crf".to_owned(),
            crf.to_string(),
            "-b:v".to_owned(),
            "0".to_owned(),
            "-pix_fmt".to_owned(),
            "yuv420p".to_owned(),
            "-c:a".to_owned(),
            "libopus".to_owned(),
            "-b:a".to_owned(),
            cfg.audio_bitrate.as_ffmpeg_arg().to_owned(),
            "-progress".to_owned(),
            "pipe:1".to_owned(),
            cfg.output_mp4_path.to_string_lossy().into_owned(),
        ]);
        return args;
    }

    args.extend(["-c:v".to_owned(), encoder.codec_name().to_owned()]);

    append_encoder_quality_args(&mut args, encoder, cfg);

    if encoder.is_hevc() {
        args.extend(["-tag:v".to_owned(), "hvc1".to_owned()]);
    }

    args.extend([
        "-pix_fmt".to_owned(),
        "yuv420p".to_owned(),
        "-c:a".to_owned(),
        "copy".to_owned(),
        "-movflags".to_owned(),
        "+faststart".to_owned(),
        "-progress".to_owned(),
        "pipe:1".to_owned(),
        cfg.output_mp4_path.to_string_lossy().into_owned(),
    ]);

    args
}

fn append_encoder_quality_args(args: &mut Vec<String>, encoder: EncoderChoice, cfg: &ExportConfig) {
    match encoder {
        EncoderChoice::Auto | EncoderChoice::Libx264 | EncoderChoice::Libx265 => match cfg.quality {
            ExportQuality::Standard => {
                args.extend(["-preset".into(), "medium".into(), "-crf".into(), "23".into()]);
            }
            ExportQuality::High => {
                args.extend(["-preset".into(), "slow".into(), "-crf".into(), "18".into()]);
            }
            ExportQuality::CustomCrf(q) => {
                let crf = q.clamp(10, 35);
                args.extend([
                    "-preset".into(),
                    "medium".into(),
                    "-crf".into(),
                    crf.to_string(),
                ]);
            }
            ExportQuality::CustomBitrateKbps(kbps) => {
                let k = kbps.clamp(500, 100_000);
                let maxrate = ((u64::from(k) * 3) / 2) as u32;
                let bufsize = k.saturating_mul(2);
                args.extend([
                    "-preset".into(),
                    "medium".into(),
                    "-b:v".into(),
                    format!("{k}k"),
                    "-maxrate".into(),
                    format!("{maxrate}k"),
                    "-bufsize".into(),
                    format!("{bufsize}k"),
                ]);
            }
        },
        EncoderChoice::H264Nvenc | EncoderChoice::HevcNvenc => match cfg.quality {
            ExportQuality::Standard => {
                args.extend([
                    "-preset".into(),
                    "p4".into(),
                    "-rc".into(),
                    "vbr".into(),
                    "-cq".into(),
                    "24".into(),
                    "-b:v".into(),
                    "0".into(),
                ]);
            }
            ExportQuality::High => {
                args.extend([
                    "-preset".into(),
                    "p6".into(),
                    "-rc".into(),
                    "vbr".into(),
                    "-cq".into(),
                    "19".into(),
                    "-b:v".into(),
                    "0".into(),
                ]);
            }
            ExportQuality::CustomCrf(q) => {
                let cq = q.clamp(10, 35);
                args.extend([
                    "-preset".into(),
                    "p4".into(),
                    "-rc".into(),
                    "vbr".into(),
                    "-cq".into(),
                    cq.to_string(),
                    "-b:v".into(),
                    "0".into(),
                ]);
            }
            ExportQuality::CustomBitrateKbps(kbps) => {
                let k = kbps.clamp(500, 100_000);
                let maxrate = ((u64::from(k) * 3) / 2) as u32;
                let bufsize = k.saturating_mul(2);
                args.extend([
                    "-preset".into(),
                    "p4".into(),
                    "-b:v".into(),
                    format!("{k}k"),
                    "-maxrate".into(),
                    format!("{maxrate}k"),
                    "-bufsize".into(),
                    format!("{bufsize}k"),
                ]);
            }
        },
        EncoderChoice::H264Qsv | EncoderChoice::HevcQsv => match cfg.quality {
            ExportQuality::Standard => {
                args.extend([
                    "-preset".into(),
                    "medium".into(),
                    "-global_quality".into(),
                    "24".into(),
                ]);
            }
            ExportQuality::High => {
                args.extend([
                    "-preset".into(),
                    "veryslow".into(),
                    "-global_quality".into(),
                    "19".into(),
                ]);
            }
            ExportQuality::CustomCrf(q) => {
                let gq = q.clamp(10, 35);
                args.extend([
                    "-preset".into(),
                    "medium".into(),
                    "-global_quality".into(),
                    gq.to_string(),
                ]);
            }
            ExportQuality::CustomBitrateKbps(kbps) => {
                let k = kbps.clamp(500, 100_000);
                let maxrate = ((u64::from(k) * 3) / 2) as u32;
                args.extend([
                    "-preset".into(),
                    "medium".into(),
                    "-b:v".into(),
                    format!("{k}k"),
                    "-maxrate".into(),
                    format!("{maxrate}k"),
                ]);
            }
        },
        EncoderChoice::H264Amf | EncoderChoice::HevcAmf => match cfg.quality {
            ExportQuality::Standard => {
                args.extend([
                    "-quality".into(),
                    "balanced".into(),
                    "-rc".into(),
                    "cqp".into(),
                    "-qp_i".into(),
                    "24".into(),
                    "-qp_p".into(),
                    "26".into(),
                ]);
            }
            ExportQuality::High => {
                args.extend([
                    "-quality".into(),
                    "quality".into(),
                    "-rc".into(),
                    "cqp".into(),
                    "-qp_i".into(),
                    "19".into(),
                    "-qp_p".into(),
                    "21".into(),
                ]);
            }
            ExportQuality::CustomCrf(q) => {
                let qi = q.clamp(10, 35);
                let qp = (qi + 2).min(51);
                args.extend([
                    "-quality".into(),
                    "balanced".into(),
                    "-rc".into(),
                    "cqp".into(),
                    "-qp_i".into(),
                    qi.to_string(),
                    "-qp_p".into(),
                    qp.to_string(),
                ]);
            }
            ExportQuality::CustomBitrateKbps(kbps) => {
                let k = kbps.clamp(500, 100_000);
                let maxrate = ((u64::from(k) * 3) / 2) as u32;
                args.extend([
                    "-quality".into(),
                    "balanced".into(),
                    "-rc".into(),
                    "vbr_peak".into(),
                    "-b:v".into(),
                    format!("{k}k"),
                    "-maxrate".into(),
                    format!("{maxrate}k"),
                ]);
            }
        },
        EncoderChoice::Libopenh264 => match cfg.quality {
            ExportQuality::Standard => {
                let k = heuristic_bitrate_kbps(cfg.width, cfg.height, cfg.fps, 0.08);
                args.extend(["-b:v".into(), format!("{k}k")]);
            }
            ExportQuality::High => {
                let k = heuristic_bitrate_kbps(cfg.width, cfg.height, cfg.fps, 0.15);
                args.extend(["-b:v".into(), format!("{k}k")]);
            }
            ExportQuality::CustomCrf(q) => {
                let qmin = q.clamp(10, 35);
                let qmax = (qmin + 4).min(51);
                args.extend(["-qmin".into(), qmin.to_string(), "-qmax".into(), qmax.to_string()]);
            }
            ExportQuality::CustomBitrateKbps(kbps) => {
                let k = kbps.clamp(500, 100_000);
                let maxrate = ((u64::from(k) * 3) / 2) as u32;
                args.extend(["-b:v".into(), format!("{k}k"), "-maxrate".into(), format!("{maxrate}k")]);
            }
        },
        EncoderChoice::H264MfHw | EncoderChoice::H264MfSw => {
            let hw_flag = if encoder == EncoderChoice::H264MfHw {
                "1"
            } else {
                "0"
            };
            args.extend(["-hw_encoding".into(), hw_flag.into()]);
            match cfg.quality {
                ExportQuality::Standard => {
                    args.extend([
                        "-rate_control".into(),
                        "quality".into(),
                        "-quality".into(),
                        "70".into(),
                    ]);
                }
                ExportQuality::High => {
                    args.extend([
                        "-rate_control".into(),
                        "quality".into(),
                        "-quality".into(),
                        "90".into(),
                    ]);
                }
                ExportQuality::CustomCrf(q) => {
                    let crf = q.clamp(10, 35);
                    // Map CRF 10..35 inversely to MFT quality 95..45
                    let mft_q = 95u8.saturating_sub((crf - 10) * 2).clamp(45, 95);
                    args.extend([
                        "-rate_control".into(),
                        "quality".into(),
                        "-quality".into(),
                        mft_q.to_string(),
                    ]);
                }
                ExportQuality::CustomBitrateKbps(kbps) => {
                    let k = kbps.clamp(500, 100_000);
                    args.extend(["-b:v".into(), format!("{k}k")]);
                }
            }
        }
    }
}
