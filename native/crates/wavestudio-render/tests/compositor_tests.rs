use std::borrow::Cow;
use std::collections::{BTreeMap, HashMap};

use wavestudio_core::{
    AnimationTrack, AnimationValue, AspectPreset, CanvasConfig, Clip, ClipAnimation,
    EasingDefinition, EasingPreset, EffectBlendMode, EffectConfig, EffectTargeting,
    EffectTargetingMode, EndBehavior, EngineProjectState, ExtrapolationMode, FadeOutCurve, FitMode,
    FrequencyBand, ImageFilterConfig, InterpolationMode, Keyframe, ModulatedFloat,
    PropertyValueType, TextAlignment, TextConfig, TextWeight, TimeUs, TimingBehavior, Track,
    TrackType, Transform, VisualizerConfig, VisualizerStyle, WorkArea, CURRENT_SCHEMA_VERSION,
};
use wavestudio_render::{
    list_dx12_adapters, AdapterMode, EmptyMediaProvider, FrameAudioState, FrameMediaProvider,
    MediaFrameRef, UnifiedCompositor,
};

fn fnv1a_hash(bytes: &[u8]) -> u64 {
    let mut h: u64 = 0xcbf29ce484222325;
    for &b in bytes {
        h ^= u64::from(b);
        h = h.wrapping_mul(0x100000001b3);
    }
    h
}

fn empty_project(width: u32, height: u32, tracks: Vec<Track>) -> EngineProjectState {
    EngineProjectState {
        schema_version: CURRENT_SCHEMA_VERSION,
        project_id: "render-test".to_owned(),
        name: "Render Test".to_owned(),
        created_at_utc: String::new(),
        updated_at_utc: String::new(),
        canvas: CanvasConfig {
            aspect_preset: if width > height {
                AspectPreset::Landscape16x9
            } else if height > width {
                AspectPreset::Portrait9x16
            } else {
                AspectPreset::Square1x1
            },
            width,
            height,
            fps: 60,
        },
        work_area: WorkArea {
            start_us: 0,
            end_us: 10_000_000,
        },
        primary_audio_asset_id: None,
        assets: Vec::new(),
        tracks,
    }
}

fn make_visualizer_clip(id: &str, style: VisualizerStyle) -> Clip {
    Clip {
        id: id.to_owned(),
        name: id.to_owned(),
        clip_type: TrackType::Visualizer,
        asset_id: None,
        enabled: true,
        start_us: 0,
        duration_us: 10_000_000,
        source_in_us: 0,
        source_out_us: 10_000_000,
        timing_behavior: TimingBehavior::FullTrack,
        end_behavior: EndBehavior::HoldLastFrame,
        fit_mode: None,
        crop: None,
        playback_speed: 1.0,
        volume: 1.0,
        video_audio: None,
        transform: Some(Transform {
            x: ModulatedFloat::constant(0.5),
            y: ModulatedFloat::constant(0.58),
            scale: ModulatedFloat::constant(1.0),
            opacity: ModulatedFloat::constant(1.0),
            ..Transform::default()
        }),
        visualizer: Some(VisualizerConfig {
            style,
            primary_color: "#3B82F6".to_owned(),
            secondary_color: "#EC4899".to_owned(),
            size: 0.45,
            bar_count: 64,
            bar_thickness: 4.0,
            bar_gap: 2.0,
            corner_radius: 2.0,
            mirrored: false,
            flip_input: false,
            linear_frequency: false,
            hollow: false,
            filled: false,
            radius: None,
            baseline: None,
            line_thickness: Some(4.0),
            amplitude: Some(0.9),
            audio_source: "ProjectAudio".to_owned(),
            frequency_band: FrequencyBand::FullSpectrum,
            frequency_min_hz: 30.0,
            frequency_max_hz: 12000.0,
            sensitivity: ModulatedFloat::constant(1.2),
            smoothing: 0.35,
            intensity: ModulatedFloat::constant(1.0),
        }),
        effect: None,
        text: None,
        image_filter: None,
        animation: None,
    }
}

fn make_text_clip(id: &str, content: &str, y_norm: f64, font_size: f64) -> Clip {
    Clip {
        id: id.to_owned(),
        name: id.to_owned(),
        clip_type: TrackType::Text,
        asset_id: None,
        enabled: true,
        start_us: 0,
        duration_us: 10_000_000,
        source_in_us: 0,
        source_out_us: 10_000_000,
        timing_behavior: TimingBehavior::FullTrack,
        end_behavior: EndBehavior::HoldLastFrame,
        fit_mode: None,
        crop: None,
        playback_speed: 1.0,
        volume: 1.0,
        video_audio: None,
        transform: Some(Transform {
            x: ModulatedFloat::constant(0.5),
            y: ModulatedFloat::constant(y_norm),
            scale: ModulatedFloat::constant(1.0),
            opacity: ModulatedFloat::constant(1.0),
            ..Transform::default()
        }),
        visualizer: None,
        effect: None,
        text: Some(TextConfig {
            content: content.to_owned(),
            font_family: "Segoe UI".to_owned(),
            font_size,
            font_weight: TextWeight::Bold,
            is_italic: false,
            uppercase: false,
            alignment: TextAlignment::Center,
            color: "#FFFFFF".to_owned(),
            stroke_width_px: 0.0,
            stroke_color: "#000000".to_owned(),
            shadow_enabled: false,
            shadow_color: "#000000".to_owned(),
        }),
        image_filter: None,
        animation: None,
    }
}

fn make_image_clip(id: &str, fit_mode: FitMode) -> Clip {
    Clip {
        id: id.to_owned(),
        name: id.to_owned(),
        clip_type: TrackType::Image,
        asset_id: Some(id.to_owned()),
        enabled: true,
        start_us: 0,
        duration_us: 10_000_000,
        source_in_us: 0,
        source_out_us: 10_000_000,
        timing_behavior: TimingBehavior::FullTrack,
        end_behavior: EndBehavior::HoldLastFrame,
        fit_mode: Some(fit_mode),
        crop: None,
        playback_speed: 1.0,
        volume: 1.0,
        video_audio: None,
        transform: Some(Transform::default()),
        visualizer: None,
        effect: None,
        text: None,
        image_filter: None,
        animation: None,
    }
}

struct InMemoryMediaProvider {
    frames: HashMap<String, (u32, u32, Vec<u8>)>,
}

impl FrameMediaProvider for InMemoryMediaProvider {
    fn resolve_clip_frame<'a>(
        &'a self,
        clip: &Clip,
        _time_us: TimeUs,
    ) -> Option<MediaFrameRef<'a>> {
        let (w, h, rgba) = self.frames.get(&clip.id)?;
        Some(MediaFrameRef {
            width: *w,
            height: *h,
            rgba: Cow::Borrowed(rgba.as_slice()),
            content_key: 1,
        })
    }
}

fn make_solid_rgba(w: u32, h: u32, rgba: [u8; 4]) -> Vec<u8> {
    let mut out = vec![0u8; (w * h * 4) as usize];
    for px in out.chunks_exact_mut(4) {
        px.copy_from_slice(&rgba);
    }
    out
}

#[test]
fn warp_adapter_and_parallel_init_safety() {
    let adapters = list_dx12_adapters();
    assert!(!adapters.is_empty(), "expected at least one DX12/WARP adapter");

    // 4 threads concurrently initializing WARP compositors under DX12_INIT_LOCK
    let handles: Vec<_> = (0..4)
        .map(|i| {
            std::thread::spawn(move || {
                let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
                assert!(comp.capabilities().is_software_fallback);
                let project = empty_project(
                    160,
                    90,
                    vec![Track {
                        id: "t_viz".to_owned(),
                        name: "Viz".to_owned(),
                        track_type: TrackType::Visualizer,
                        z_order: 10,
                        is_visible: true,
                        is_muted: false,
                        is_locked: false,
                        clips: vec![make_visualizer_clip("c_viz", VisualizerStyle::Spectrum)],
                    }],
                );
                let audio = FrameAudioState::deterministic_synthetic(i * 250_000);
                let mut buf = vec![0u8; 160 * 90 * 4];
                comp.render_frame(
                    &project,
                    i * 250_000,
                    &audio,
                    &EmptyMediaProvider,
                    160,
                    90,
                    false,
                    &mut buf,
                )
                .unwrap();
                assert!(buf.chunks_exact(4).any(|p| p[0] > 0 || p[1] > 0 || p[2] > 0));
            })
        })
        .collect();

    for h in handles {
        h.join().expect("parallel WARP init thread panicked");
    }
}

#[test]
fn all_below_bass_pulse_leaves_text_above_unaffected() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 320u32;
    let h = 180u32;
    let audio = FrameAudioState {
        bass: 0.95,
        ..FrameAudioState::deterministic_synthetic(500_000)
    };

    let build_project = |pulse_enabled: bool| {
        empty_project(
            w,
            h,
            vec![
                Track {
                    id: "t_viz".to_owned(),
                    name: "Spectrum".to_owned(),
                    track_type: TrackType::Visualizer,
                    z_order: 10,
                    is_visible: true,
                    is_muted: false,
                    is_locked: false,
                    clips: vec![make_visualizer_clip("c_viz", VisualizerStyle::Spectrum)],
                },
                Track {
                    id: "t_fx".to_owned(),
                    name: "Bass Pulse".to_owned(),
                    track_type: TrackType::Effect,
                    z_order: 20,
                    is_visible: true,
                    is_muted: false,
                    is_locked: false,
                    clips: vec![Clip {
                        id: "c_pulse".to_owned(),
                        name: "Bass Pulse".to_owned(),
                        clip_type: TrackType::Effect,
                        asset_id: None,
                        enabled: pulse_enabled,
                        start_us: 0,
                        duration_us: 10_000_000,
                        source_in_us: 0,
                        source_out_us: 10_000_000,
                        timing_behavior: TimingBehavior::FullTrack,
                        end_behavior: EndBehavior::HoldLastFrame,
                        fit_mode: None,
                        crop: None,
                        playback_speed: 1.0,
                        volume: 1.0,
                        video_audio: None,
                        transform: None,
                        visualizer: None,
                        effect: Some(EffectConfig::BassPulse {
                            targeting: EffectTargeting {
                                mode: EffectTargetingMode::AllBelow,
                                target_track_ids: vec![],
                            },
                            audio_source: "ProjectAudio".to_owned(),
                            frequency_band: FrequencyBand::Bass,
                            sensitivity: ModulatedFloat::constant(1.5),
                            intensity: ModulatedFloat::constant(1.0),
                            min_scale: ModulatedFloat::constant(1.0),
                            max_scale: ModulatedFloat::constant(1.20),
                            attack_ms: 15.0,
                            release_ms: 120.0,
                            smoothing: 0.2,
                        }),
                        text: None,
                        image_filter: None,
                        animation: None,
                    }],
                },
                Track {
                    id: "t_text".to_owned(),
                    name: "Top Title".to_owned(),
                    track_type: TrackType::Text,
                    z_order: 30,
                    is_visible: true,
                    is_muted: false,
                    is_locked: false,
                    clips: vec![make_text_clip("c_text", "WAVESTUDIO", 0.14, 60.0)],
                },
            ],
        )
    };

    let mut no_pulse = vec![0u8; (w * h * 4) as usize];
    let mut with_pulse = vec![0u8; (w * h * 4) as usize];
    comp.render_frame(
        &build_project(false),
        500_000,
        &audio,
        &EmptyMediaProvider,
        w,
        h,
        false,
        &mut no_pulse,
    )
    .unwrap();
    comp.render_frame(
        &build_project(true),
        500_000,
        &audio,
        &EmptyMediaProvider,
        w,
        h,
        false,
        &mut with_pulse,
    )
    .unwrap();

    // Top 25% band contains the Text clip above BassPulse -> MUST be 100% bit-identical!
    let top_band_bytes = ((h / 4) * w * 4) as usize;
    assert!(
        no_pulse[..top_band_bytes].chunks_exact(4).any(|p| p[0] > 180),
        "expected bright text pixels in top band"
    );
    assert_eq!(
        &no_pulse[..top_band_bytes],
        &with_pulse[..top_band_bytes],
        "Text layer stacked ABOVE AllBelow BassPulse must remain bit-identical"
    );

    // Lower 50% band contains the Spectrum below BassPulse -> MUST differ due to zoom!
    let lower_start = ((h / 2) * w * 4) as usize;
    assert_ne!(
        &no_pulse[lower_start..],
        &with_pulse[lower_start..],
        "Spectrum layer below AllBelow BassPulse must visibly pulse"
    );
}

#[test]
fn specific_track_beat_flash_is_alpha_masked_and_isolates_target() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 240u32;
    let h = 160u32;

    // Dark-blue opaque background + small centered green square with transparent surround
    let bg_rgba = make_solid_rgba(16, 16, [10, 20, 90, 255]);
    let mut badge_rgba = vec![0u8; (w * h * 4) as usize];
    for y in 60..100 {
        for x in 100..140 {
            let off = ((y * w + x) * 4) as usize;
            badge_rgba[off..off + 4].copy_from_slice(&[20, 140, 40, 255]);
        }
    }
    let media = InMemoryMediaProvider {
        frames: HashMap::from([
            ("c_bg".to_owned(), (16, 16, bg_rgba)),
            ("c_badge".to_owned(), (w, h, badge_rgba)),
        ]),
    };

    // Exact beat timestamp at 1_000_000 us so flash_alpha = 0.8
    let audio = FrameAudioState {
        beat_timestamps_us: vec![1_000_000],
        ..FrameAudioState::default()
    };

    let build = |flash_enabled: bool| {
        empty_project(
            w,
            h,
            vec![
                Track {
                    id: "t_bg".to_owned(),
                    name: "Bg".to_owned(),
                    track_type: TrackType::Image,
                    z_order: 10,
                    is_visible: true,
                    is_muted: false,
                    is_locked: false,
                    clips: vec![make_image_clip("c_bg", FitMode::Stretch)],
                },
                Track {
                    id: "t_badge".to_owned(),
                    name: "Badge".to_owned(),
                    track_type: TrackType::Image,
                    z_order: 20,
                    is_visible: true,
                    is_muted: false,
                    is_locked: false,
                    clips: vec![make_image_clip("c_badge", FitMode::Stretch)],
                },
                Track {
                    id: "t_fx".to_owned(),
                    name: "Targeted Flash".to_owned(),
                    track_type: TrackType::Effect,
                    z_order: 30,
                    is_visible: true,
                    is_muted: false,
                    is_locked: false,
                    clips: vec![Clip {
                        id: "c_flash".to_owned(),
                        name: "Beat Flash".to_owned(),
                        clip_type: TrackType::Effect,
                        asset_id: None,
                        enabled: flash_enabled,
                        start_us: 0,
                        duration_us: 10_000_000,
                        source_in_us: 0,
                        source_out_us: 10_000_000,
                        timing_behavior: TimingBehavior::FullTrack,
                        end_behavior: EndBehavior::HoldLastFrame,
                        fit_mode: None,
                        crop: None,
                        playback_speed: 1.0,
                        volume: 1.0,
                        video_audio: None,
                        transform: None,
                        visualizer: None,
                        effect: Some(EffectConfig::BeatFlash {
                            targeting: EffectTargeting {
                                mode: EffectTargetingMode::SpecificTrack,
                                target_track_ids: vec!["t_badge".to_owned()],
                            },
                            audio_source: "ProjectAudio".to_owned(),
                            beat_sensitivity: 0.65,
                            flash_duration_ms: 140.0,
                            flash_intensity: ModulatedFloat::constant(0.8),
                            fade_out_ms: 120.0,
                            fade_out_curve: FadeOutCurve::EaseOut,
                            color: "#FFFFFF".to_owned(),
                            blend_mode: EffectBlendMode::Add,
                        }),
                        text: None,
                        image_filter: None,
                        animation: None,
                    }],
                },
            ],
        )
    };

    let mut base = vec![0u8; (w * h * 4) as usize];
    let mut flashed = vec![0u8; (w * h * 4) as usize];
    comp.render_frame(&build(false), 1_000_000, &audio, &media, w, h, false, &mut base)
        .unwrap();
    comp.render_frame(&build(true), 1_000_000, &audio, &media, w, h, false, &mut flashed)
        .unwrap();

    // Outside badge (pixel 10,10): must remain untouched dark-blue [10, 20, 90, 255]
    // proving BOTH target isolation AND alpha masking (`flash_alpha * src.a == 0`).
    let bg_off = ((10 * w + 10) * 4) as usize;
    assert_eq!(&base[bg_off..bg_off + 4], &[10, 20, 90, 255]);
    assert_eq!(
        &flashed[bg_off..bg_off + 4],
        &[10, 20, 90, 255],
        "untargeted background / transparent alpha region must not flash"
    );

    // Inside badge (pixel 120,80): Add blend with white 0.8 must visibly brighten!
    let fg_off = ((80 * w + 120) * 4) as usize;
    assert_eq!(&base[fg_off..fg_off + 4], &[20, 140, 40, 255]);
    assert!(
        flashed[fg_off] > 200 && flashed[fg_off + 1] > 240 && flashed[fg_off + 2] > 200,
        "targeted opaque pixels must brighten on beat flash, got {:?}",
        &flashed[fg_off..fg_off + 4]
    );
}

#[test]
fn all_three_visualizers_render_deterministically() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 320u32;
    let h = 180u32;
    let audio = FrameAudioState::deterministic_synthetic(750_000);

    let mut style_hashes = Vec::new();
    for style in [
        VisualizerStyle::Circle,
        VisualizerStyle::Spectrum,
        VisualizerStyle::Waveform,
    ] {
        let project = empty_project(
            w,
            h,
            vec![Track {
                id: "t_viz".to_owned(),
                name: "Viz".to_owned(),
                track_type: TrackType::Visualizer,
                z_order: 10,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![make_visualizer_clip("c_viz", style)],
            }],
        );
        let mut a = vec![0u8; (w * h * 4) as usize];
        let mut b = vec![0u8; (w * h * 4) as usize];
        comp.render_frame(&project, 750_000, &audio, &EmptyMediaProvider, w, h, false, &mut a)
            .unwrap();
        comp.render_frame(&project, 750_000, &audio, &EmptyMediaProvider, w, h, false, &mut b)
            .unwrap();

        let lit_pixels = a
            .chunks_exact(4)
            .filter(|p| p[0] > 10 || p[1] > 10 || p[2] > 10)
            .count();
        assert!(lit_pixels > 100, "style {style:?} produced too few lit pixels ({lit_pixels})");
        assert_eq!(a, b, "style {style:?} must be bit-for-bit deterministic");
        style_hashes.push(fnv1a_hash(&a));
    }

    assert_ne!(style_hashes[0], style_hashes[1]);
    assert_ne!(style_hashes[1], style_hashes[2]);
    assert_ne!(style_hashes[0], style_hashes[2]);
}

#[test]
fn preview_and_export_produce_identical_pixel_hash_at_same_resolution() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 480u32;
    let h = 270u32;
    let audio = FrameAudioState::deterministic_synthetic(1_000_000);

    let project = empty_project(
        w,
        h,
        vec![
            Track {
                id: "t_viz".to_owned(),
                name: "Circle".to_owned(),
                track_type: TrackType::Visualizer,
                z_order: 10,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![make_visualizer_clip("c_viz", VisualizerStyle::Circle)],
            },
            Track {
                id: "t_fx".to_owned(),
                name: "Flash".to_owned(),
                track_type: TrackType::Effect,
                z_order: 20,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_flash".to_owned(),
                    name: "Flash".to_owned(),
                    clip_type: TrackType::Effect,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 10_000_000,
                    source_in_us: 0,
                    source_out_us: 10_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: None,
                    visualizer: None,
                    effect: Some(EffectConfig::BeatFlash {
                        targeting: EffectTargeting::default(),
                        audio_source: "ProjectAudio".to_owned(),
                        beat_sensitivity: 0.65,
                        flash_duration_ms: 140.0,
                        flash_intensity: ModulatedFloat::constant(0.35),
                        fade_out_ms: 120.0,
                        fade_out_curve: FadeOutCurve::EaseOut,
                        color: "#FFFFFF".to_owned(),
                        blend_mode: EffectBlendMode::Screen,
                    }),
                    text: None,
                    image_filter: None,
                    animation: None,
                }],
            },
            Track {
                id: "t_text".to_owned(),
                name: "Title".to_owned(),
                track_type: TrackType::Text,
                z_order: 30,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![make_text_clip("c_text", "PARITY CHECK", 0.2, 48.0)],
            },
        ],
    );

    let mut preview = vec![0u8; (w * h * 4) as usize];
    let mut export = vec![0u8; (w * h * 4) as usize];
    comp.render_preview_frame(
        &project,
        1_000_000,
        &audio,
        &EmptyMediaProvider,
        w,
        h,
        false,
        &mut preview,
    )
    .unwrap();
    comp.render_export_frame(
        &project,
        1_000_000,
        &audio,
        &EmptyMediaProvider,
        w,
        h,
        &mut export,
    )
    .unwrap();

    assert_eq!(fnv1a_hash(&preview), fnv1a_hash(&export));
    assert_eq!(preview, export);
}

#[test]
fn short_edge_text_scaling_matches_across_aspect_ratios() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let audio = FrameAudioState::default();

    let measure_glyph_bbox_height = |comp: &mut UnifiedCompositor, w: u32, h: u32| -> u32 {
        let project = empty_project(
            w,
            h,
            vec![Track {
                id: "t_text".to_owned(),
                name: "Title".to_owned(),
                track_type: TrackType::Text,
                z_order: 10,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![make_text_clip("c_text", "WAVESTUDIO", 0.5, 64.0)],
            }],
        );
        let mut buf = vec![0u8; (w * h * 4) as usize];
        comp.render_frame(&project, 0, &audio, &EmptyMediaProvider, w, h, false, &mut buf)
            .unwrap();

        let mut min_y = h;
        let mut max_y = 0u32;
        for y in 0..h {
            for x in 0..w {
                let off = ((y * w + x) * 4) as usize;
                if buf[off] > 40 || buf[off + 1] > 40 || buf[off + 2] > 40 {
                    min_y = min_y.min(y);
                    max_y = max_y.max(y);
                }
            }
        }
        assert!(max_y > min_y, "no visible text pixels found for {w}x{h}");
        max_y - min_y + 1
    };

    // All three aspect ratios share short edge == 540px -> identical glyph height!
    let h_16_9 = measure_glyph_bbox_height(&mut comp, 960, 540);
    let h_9_16 = measure_glyph_bbox_height(&mut comp, 540, 960);
    let h_1_1 = measure_glyph_bbox_height(&mut comp, 540, 540);

    assert_eq!(h_16_9, h_9_16);
    assert_eq!(h_16_9, h_1_1);
}

#[test]
fn effect_respects_timeline_start_end_boundaries() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 160u32;
    let h = 90u32;

    let audio = FrameAudioState {
        beat_timestamps_us: vec![999_999, 1_500_000, 2_000_000],
        ..FrameAudioState::default()
    };

    let fx_clip = Clip {
        id: "c_flash".to_owned(),
        name: "Windowed Flash".to_owned(),
        clip_type: TrackType::Effect,
        asset_id: None,
        enabled: true,
        start_us: 1_000_000,
        duration_us: 1_000_000, // active strictly on [1_000_000, 2_000_000)
        source_in_us: 0,
        source_out_us: 1_000_000,
        timing_behavior: TimingBehavior::FixedDuration,
        end_behavior: EndBehavior::HoldLastFrame,
        fit_mode: None,
        crop: None,
        playback_speed: 1.0,
        volume: 1.0,
        video_audio: None,
        transform: None,
        visualizer: None,
        effect: Some(EffectConfig::BeatFlash {
            targeting: EffectTargeting::default(),
            audio_source: "ProjectAudio".to_owned(),
            beat_sensitivity: 0.65,
            flash_duration_ms: 140.0,
            flash_intensity: ModulatedFloat::constant(0.9),
            fade_out_ms: 120.0,
            fade_out_curve: FadeOutCurve::Linear,
            color: "#FFFFFF".to_owned(),
            blend_mode: EffectBlendMode::Add,
        }),
        text: None,
        image_filter: None,
        animation: None,
    };

    let project = empty_project(
        w,
        h,
        vec![Track {
            id: "t_fx".to_owned(),
            name: "FX".to_owned(),
            track_type: TrackType::Effect,
            z_order: 20,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![fx_clip],
        }],
    );

    let mut before = vec![0u8; (w * h * 4) as usize];
    let mut inside = vec![0u8; (w * h * 4) as usize];
    let mut at_end = vec![0u8; (w * h * 4) as usize];

    comp.render_frame(&project, 999_999, &audio, &EmptyMediaProvider, w, h, false, &mut before)
        .unwrap();
    comp.render_frame(&project, 1_500_000, &audio, &EmptyMediaProvider, w, h, false, &mut inside)
        .unwrap();
    comp.render_frame(&project, 2_000_000, &audio, &EmptyMediaProvider, w, h, false, &mut at_end)
        .unwrap();

    // Before start and at exact end (half-open): opaque black [0, 0, 0, 255]
    assert_eq!(&before[0..4], &[0, 0, 0, 255]);
    assert_eq!(&at_end[0..4], &[0, 0, 0, 255]);
    // Inside [1_000_000, 2_000_000): bright white flash!
    assert!(
        inside[0] > 200 && inside[1] > 200 && inside[2] > 200,
        "expected bright flash inside clip window, got {:?}",
        &inside[0..4]
    );
}

#[test]
fn keyframed_opacity_animates_deterministically_across_preview_and_export() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 128u32;
    let h = 72u32;
    let mut clip = make_image_clip("img_kf", FitMode::Cover);
    let tr = clip.transform.as_mut().unwrap();
    tr.opacity.keyframes = vec![
        wavestudio_core::KeyframeEntry {
            time_us: 0,
            value: 0.0,
            easing: Some("Linear".to_owned()),
        },
        wavestudio_core::KeyframeEntry {
            time_us: 1_000_000,
            value: 1.0,
            easing: Some("Linear".to_owned()),
        },
    ];
    let project = empty_project(
        w,
        h,
        vec![Track {
            id: "t_img".to_owned(),
            name: "BG".to_owned(),
            track_type: TrackType::Image,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![clip],
        }],
    );
    let mut frames = HashMap::new();
    frames.insert("img_kf".to_owned(), (8, 8, make_solid_rgba(8, 8, [200, 100, 50, 255])));
    let media = InMemoryMediaProvider { frames };
    let audio = FrameAudioState::default();

    let mut at0 = vec![0u8; (w * h * 4) as usize];
    let mut at_half_preview = vec![0u8; (w * h * 4) as usize];
    let mut at_half_export = vec![0u8; (w * h * 4) as usize];
    let mut at1 = vec![0u8; (w * h * 4) as usize];

    comp.render_frame(&project, 0, &audio, &media, w, h, false, &mut at0).unwrap();
    comp.render_frame(&project, 500_000, &audio, &media, w, h, false, &mut at_half_preview).unwrap();
    comp.render_export_frame(&project, 500_000, &audio, &media, w, h, &mut at_half_export).unwrap();
    comp.render_frame(&project, 1_000_000, &audio, &media, w, h, false, &mut at1).unwrap();

    assert_eq!(at0[0], 0);
    assert!(at_half_preview[0] > 80 && at_half_preview[0] < 120, "expected ~100 at 50% opacity, got {}", at_half_preview[0]);
    assert!(at1[0] > 190, "expected ~200 at 100% opacity, got {}", at1[0]);
    assert_eq!(fnv1a_hash(&at_half_preview), fnv1a_hash(&at_half_export));
}

#[test]
fn particles_glow_and_vignette_render_deterministically_preview_equals_export() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 160u32;
    let h = 90u32;
    let audio = FrameAudioState::deterministic_synthetic(750_000);

    let project = empty_project(
        w,
        h,
        vec![
            Track {
                id: "t_part".to_owned(),
                name: "Particles".to_owned(),
                track_type: TrackType::Visualizer,
                z_order: 10,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![make_visualizer_clip("c_part", VisualizerStyle::Particles)],
            },
            Track {
                id: "t_glow".to_owned(),
                name: "Glow".to_owned(),
                track_type: TrackType::Effect,
                z_order: 20,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_glow".to_owned(),
                    name: "Glow".to_owned(),
                    clip_type: TrackType::Effect,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 10_000_000,
                    source_in_us: 0,
                    source_out_us: 10_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: None,
                    visualizer: None,
                    effect: Some(EffectConfig::Glow {
                        targeting: EffectTargeting::default(),
                        intensity: ModulatedFloat::constant(1.2),
                        radius_px: 5.0,
                        threshold: 0.2,
                    }),
                    text: None,
                    image_filter: None,
                    animation: None,
                }],
            },
            Track {
                id: "t_vig".to_owned(),
                name: "Vignette".to_owned(),
                track_type: TrackType::Effect,
                z_order: 30,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_vig".to_owned(),
                    name: "Vignette".to_owned(),
                    clip_type: TrackType::Effect,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 10_000_000,
                    source_in_us: 0,
                    source_out_us: 10_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: None,
                    visualizer: None,
                    effect: Some(EffectConfig::Vignette {
                        targeting: EffectTargeting::default(),
                        intensity: ModulatedFloat::constant(0.6),
                        softness: 0.5,
                    }),
                    text: None,
                    image_filter: None,
                    animation: None,
                }],
            },
        ],
    );

    let mut preview = vec![0u8; (w * h * 4) as usize];
    let mut export = vec![0u8; (w * h * 4) as usize];
    comp.render_frame(&project, 750_000, &audio, &EmptyMediaProvider, w, h, false, &mut preview)
        .unwrap();
    comp.render_export_frame(&project, 750_000, &audio, &EmptyMediaProvider, w, h, &mut export)
        .unwrap();

    assert!(preview.chunks_exact(4).any(|p| p[0] > 15 || p[1] > 15 || p[2] > 15));
    assert_eq!(fnv1a_hash(&preview), fnv1a_hash(&export));
}

#[test]
fn image_designer_filter_blur_grade_and_circular_mask_preview_equals_export() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 128u32;
    let h = 128u32;
    let mut clip = make_image_clip("img_album", FitMode::Stretch);
    clip.image_filter = Some(ImageFilterConfig {
        brightness: 0.15,
        contrast: 1.25,
        saturation: 0.0, // grayscale
        blur_radius_px: 4.0,
        circular_mask: true,
        black_key_alpha: false,
        ..ImageFilterConfig::default()
    });

    let project = empty_project(
        w,
        h,
        vec![Track {
            id: "t_img".to_owned(),
            name: "Album Art".to_owned(),
            track_type: TrackType::Image,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![clip],
        }],
    );

    let mut frames = HashMap::new();
    frames.insert(
        "img_album".to_owned(),
        (32, 32, make_solid_rgba(32, 32, [220, 40, 40, 255])),
    );
    let media = InMemoryMediaProvider { frames };
    let audio = FrameAudioState::default();

    let mut preview = vec![0u8; (w * h * 4) as usize];
    let mut export = vec![0u8; (w * h * 4) as usize];
    comp.render_frame(&project, 0, &audio, &media, w, h, false, &mut preview).unwrap();
    comp.render_export_frame(&project, 0, &audio, &media, w, h, &mut export).unwrap();

    // Corner pixel (2,2) must be masked out to black by circular_mask
    let corner_off = ((2 * w + 2) * 4) as usize;
    assert_eq!(&preview[corner_off..corner_off + 3], &[0, 0, 0]);

    // Center pixel (64,64) must be lit and grayscale (R == G == B because saturation == 0)
    let center_off = ((64 * w + 64) * 4) as usize;
    let c = &preview[center_off..center_off + 4];
    assert!(c[0] > 40, "expected lit center pixel, got {c:?}");
    assert!((c[0] as i32 - c[1] as i32).abs() <= 2 && (c[1] as i32 - c[2] as i32).abs() <= 2,
        "expected desaturated grayscale center pixel, got {c:?}");

    assert_eq!(fnv1a_hash(&preview), fnv1a_hash(&export));
}

#[test]
fn visualizer_honors_hz_range_and_spatial_smoothing_deterministically() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 256u32;
    let h = 128u32;

    // Impulse spike strictly in low bass (bin 18 ≈ 55 Hz) while upper bins are 0.0
    let mut audio = FrameAudioState::default();
    audio.spectrum_bins[18] = 1.0;

    let mut bass_range_clip = make_visualizer_clip("c_bass_hz", VisualizerStyle::Spectrum);
    let viz_a = bass_range_clip.visualizer.as_mut().unwrap();
    viz_a.frequency_min_hz = 30.0;
    viz_a.frequency_max_hz = 350.0;
    viz_a.smoothing = 0.8;

    let mut high_range_clip = make_visualizer_clip("c_high_hz", VisualizerStyle::Spectrum);
    let viz_b = high_range_clip.visualizer.as_mut().unwrap();
    viz_b.frequency_min_hz = 4000.0;
    viz_b.frequency_max_hz = 12000.0;
    viz_b.smoothing = 0.8;

    let proj_bass = empty_project(
        w,
        h,
        vec![Track {
            id: "t1".to_owned(),
            name: "BassHz".to_owned(),
            track_type: TrackType::Visualizer,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![bass_range_clip],
        }],
    );
    let proj_high = empty_project(
        w,
        h,
        vec![Track {
            id: "t2".to_owned(),
            name: "HighHz".to_owned(),
            track_type: TrackType::Visualizer,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![high_range_clip],
        }],
    );

    let mut bass_preview = vec![0u8; (w * h * 4) as usize];
    let mut bass_export = vec![0u8; (w * h * 4) as usize];
    let mut high_preview = vec![0u8; (w * h * 4) as usize];

    comp.render_frame(&proj_bass, 0, &audio, &EmptyMediaProvider, w, h, false, &mut bass_preview).unwrap();
    comp.render_export_frame(&proj_bass, 0, &audio, &EmptyMediaProvider, w, h, &mut bass_export).unwrap();
    comp.render_frame(&proj_high, 0, &audio, &EmptyMediaProvider, w, h, false, &mut high_preview).unwrap();

    let bass_lit = bass_preview.chunks_exact(4).filter(|p| p[2] > 40).count();
    let high_lit = high_preview.chunks_exact(4).filter(|p| p[2] > 40).count();
    assert!(bass_lit > high_lit + 50, "30-350Hz range must respond strongly to bass bin while 4k-12kHz stays quiet (bass={bass_lit}, high={high_lit})");
    assert_eq!(fnv1a_hash(&bass_preview), fnv1a_hash(&bass_export));
}

#[test]
fn text_italic_uppercase_stroke_and_shadow_render_deterministically() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 480u32;
    let h = 270u32;
    let audio = FrameAudioState::default();

    let mut plain_clip = make_text_clip("c_plain", "nhac tet 2027", 0.5, 56.0);
    plain_clip.text.as_mut().unwrap().font_family = "Impact".to_owned();

    let mut styled_clip = make_text_clip("c_styled", "nhac tet 2027", 0.5, 56.0);
    if let Some(t) = styled_clip.text.as_mut() {
        t.font_family = "Impact".to_owned();
        t.font_weight = TextWeight::Bold;
        t.is_italic = true;
        t.uppercase = true;
        t.color = "#FFFFFF".to_owned();
        t.stroke_width_px = 4.0;
        t.stroke_color = "#FF0000".to_owned();
        t.shadow_enabled = true;
        t.shadow_color = "#0000FF".to_owned();
    }

    let proj_plain = empty_project(
        w,
        h,
        vec![Track {
            id: "t_plain".to_owned(),
            name: "Plain".to_owned(),
            track_type: TrackType::Text,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![plain_clip],
        }],
    );
    let proj_styled = empty_project(
        w,
        h,
        vec![Track {
            id: "t_styled".to_owned(),
            name: "Styled".to_owned(),
            track_type: TrackType::Text,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![styled_clip],
        }],
    );

    let mut plain_buf = vec![0u8; (w * h * 4) as usize];
    let mut styled_preview = vec![0u8; (w * h * 4) as usize];
    let mut styled_export = vec![0u8; (w * h * 4) as usize];

    comp.render_frame(&proj_plain, 0, &audio, &EmptyMediaProvider, w, h, false, &mut plain_buf).unwrap();
    comp.render_frame(&proj_styled, 0, &audio, &EmptyMediaProvider, w, h, false, &mut styled_preview).unwrap();
    comp.render_export_frame(&proj_styled, 0, &audio, &EmptyMediaProvider, w, h, &mut styled_export).unwrap();

    // Styled output must differ from plain text, include white fill + red outline + blue shadow pixels, and match Export 100%.
    assert_ne!(fnv1a_hash(&plain_buf), fnv1a_hash(&styled_preview));
    let white_fill = styled_preview.chunks_exact(4).filter(|p| p[0] > 200 && p[1] > 200 && p[2] > 200).count();
    let red_stroke = styled_preview.chunks_exact(4).filter(|p| p[0] > 160 && p[1] < 40 && p[2] < 40).count();
    let blue_shadow = styled_preview.chunks_exact(4).filter(|p| p[2] > 80 && p[0] < 40 && p[1] < 40).count();
    assert!(white_fill > 30, "expected white fill pixels, got {white_fill}");
    assert!(red_stroke > 30, "expected red outline pixels, got {red_stroke}");
    assert!(blue_shadow > 10, "expected blue drop-shadow pixels, got {blue_shadow}");
    assert_eq!(fnv1a_hash(&styled_preview), fnv1a_hash(&styled_export));
}

fn make_kf(
    time_us: TimeUs,
    value: AnimationValue,
    interpolation: InterpolationMode,
    preset: EasingPreset,
) -> Keyframe {
    Keyframe {
        id: format!("kf_{time_us}"),
        time_us,
        value,
        interpolation,
        easing: EasingDefinition::from_preset(preset),
        extra: BTreeMap::new(),
    }
}

#[test]
fn animated_image_affine_transform_hue_and_tint_preview_equals_export() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 240u32;
    let h = 160u32;

    let mut clip = make_image_clip("img_affine", FitMode::Contain);
    clip.animation = Some(ClipAnimation {
        tracks: vec![
            AnimationTrack {
                id: "t_rot".to_owned(),
                property_id: "transform.rotation".to_owned(),
                value_type: PropertyValueType::Float,
                extrapolation_before: ExtrapolationMode::Hold,
                extrapolation_after: ExtrapolationMode::Hold,
                keyframes: vec![
                    make_kf(0, AnimationValue::float(0.0), InterpolationMode::CubicBezier, EasingPreset::EaseInOut),
                    make_kf(1_000_000, AnimationValue::float(45.0), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                extra: BTreeMap::new(),
            },
            AnimationTrack {
                id: "t_skew".to_owned(),
                property_id: "transform.skew".to_owned(),
                value_type: PropertyValueType::Vector2,
                extrapolation_before: ExtrapolationMode::Hold,
                extrapolation_after: ExtrapolationMode::Hold,
                keyframes: vec![
                    make_kf(0, AnimationValue::vec2(0.0, 0.0), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::vec2(18.0, -8.0), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                extra: BTreeMap::new(),
            },
            AnimationTrack {
                id: "t_scale".to_owned(),
                property_id: "transform.scale".to_owned(),
                value_type: PropertyValueType::Vector2,
                extrapolation_before: ExtrapolationMode::Hold,
                extrapolation_after: ExtrapolationMode::Hold,
                keyframes: vec![
                    make_kf(0, AnimationValue::vec2(0.6, 0.6), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::vec2(0.9, 0.45), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                extra: BTreeMap::new(),
            },
            AnimationTrack {
                id: "t_anchor".to_owned(),
                property_id: "transform.anchor".to_owned(),
                value_type: PropertyValueType::Vector2,
                extrapolation_before: ExtrapolationMode::Hold,
                extrapolation_after: ExtrapolationMode::Hold,
                keyframes: vec![
                    make_kf(0, AnimationValue::vec2(0.5, 0.5), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::vec2(0.25, 0.75), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                extra: BTreeMap::new(),
            },
            AnimationTrack {
                id: "t_hue".to_owned(),
                property_id: "appearance.hue".to_owned(),
                value_type: PropertyValueType::Float,
                extrapolation_before: ExtrapolationMode::Hold,
                extrapolation_after: ExtrapolationMode::Hold,
                keyframes: vec![
                    make_kf(0, AnimationValue::float(0.0), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::float(120.0), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                extra: BTreeMap::new(),
            },
            AnimationTrack {
                id: "t_tint".to_owned(),
                property_id: "appearance.tintColor".to_owned(),
                value_type: PropertyValueType::Color,
                extrapolation_before: ExtrapolationMode::Hold,
                extrapolation_after: ExtrapolationMode::Hold,
                keyframes: vec![
                    make_kf(0, AnimationValue::color("#0000FF00"), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::color("#0000FF99"), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                extra: BTreeMap::new(),
            },
        ],
        extra: BTreeMap::new(),
    });

    let project = empty_project(
        w,
        h,
        vec![Track {
            id: "t_img".to_owned(),
            name: "Animated Image".to_owned(),
            track_type: TrackType::Image,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![clip],
        }],
    );

    // Pure red square so hue shift + tint + rotation/skew/anchor are clearly observable
    let mut frames = HashMap::new();
    frames.insert(
        "img_affine".to_owned(),
        (64, 64, make_solid_rgba(64, 64, [230, 20, 20, 255])),
    );
    let media = InMemoryMediaProvider { frames };
    let audio = FrameAudioState::default();

    let mut t0_preview = vec![0u8; (w * h * 4) as usize];
    let mut t500_preview = vec![0u8; (w * h * 4) as usize];
    let mut t500_export = vec![0u8; (w * h * 4) as usize];
    let mut t1000_preview = vec![0u8; (w * h * 4) as usize];
    let mut t1000_export = vec![0u8; (w * h * 4) as usize];

    comp.render_preview_frame(&project, 0, &audio, &media, w, h, false, &mut t0_preview).unwrap();
    comp.render_preview_frame(&project, 500_000, &audio, &media, w, h, false, &mut t500_preview).unwrap();
    comp.render_export_frame(&project, 500_000, &audio, &media, w, h, &mut t500_export).unwrap();
    comp.render_preview_frame(&project, 1_000_000, &audio, &media, w, h, false, &mut t1000_preview).unwrap();
    comp.render_export_frame(&project, 1_000_000, &audio, &media, w, h, &mut t1000_export).unwrap();

    // Bit-identical Preview == Export at every animated timestamp
    assert_eq!(fnv1a_hash(&t500_preview), fnv1a_hash(&t500_export));
    assert_eq!(fnv1a_hash(&t1000_preview), fnv1a_hash(&t1000_export));

    // Must visibly evolve across timestamps
    assert_ne!(fnv1a_hash(&t0_preview), fnv1a_hash(&t500_preview));
    assert_ne!(fnv1a_hash(&t500_preview), fnv1a_hash(&t1000_preview));

    // At t=0: dominant red pixels; at t=1.0s: hue +120deg turns red->green + blue tint -> strong G & B channels!
    let red_at_0 = t0_preview.chunks_exact(4).filter(|p| p[0] > 180 && p[1] < 50 && p[2] < 50).count();
    let cool_at_1 = t1000_preview.chunks_exact(4).filter(|p| p[2] > 100 && p[0] < 80).count();
    assert!(red_at_0 > 200, "expected red pixels at t=0, got {red_at_0}");
    assert!(cool_at_1 > 200, "expected hue-shifted + blue-tinted pixels at t=1s, got {cool_at_1}");
}

#[test]
fn animated_glow_beat_flash_and_text_color_stroke_preview_equals_export() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 320u32;
    let h = 180u32;
    let audio = FrameAudioState {
        beat_timestamps_us: vec![0, 500_000, 1_000_000],
        ..FrameAudioState::deterministic_synthetic(500_000)
    };

    let mut text_clip = make_text_clip("c_anim_text", "KEYFRAME", 0.5, 52.0);
    text_clip.animation = Some(ClipAnimation {
        tracks: vec![
            AnimationTrack {
                id: "tc".to_owned(),
                property_id: "text.color".to_owned(),
                value_type: PropertyValueType::Color,
                keyframes: vec![
                    make_kf(0, AnimationValue::color("#FF0000"), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::color("#00FF00"), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                ..AnimationTrack::default()
            },
            AnimationTrack {
                id: "ts".to_owned(),
                property_id: "text.strokeWidth".to_owned(),
                value_type: PropertyValueType::Float,
                keyframes: vec![
                    make_kf(0, AnimationValue::float(0.0), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::float(4.0), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                ..AnimationTrack::default()
            },
            AnimationTrack {
                id: "tsc".to_owned(),
                property_id: "text.strokeColor".to_owned(),
                value_type: PropertyValueType::Color,
                keyframes: vec![
                    make_kf(0, AnimationValue::color("#0000FF"), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::color("#0000FF"), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                ..AnimationTrack::default()
            },
        ],
        extra: BTreeMap::new(),
    });

    let glow_clip = Clip {
        id: "c_anim_glow".to_owned(),
        name: "Anim Glow".to_owned(),
        clip_type: TrackType::Effect,
        asset_id: None,
        enabled: true,
        start_us: 0,
        duration_us: 10_000_000,
        source_in_us: 0,
        source_out_us: 10_000_000,
        timing_behavior: TimingBehavior::FullTrack,
        end_behavior: EndBehavior::HoldLastFrame,
        fit_mode: None,
        crop: None,
        playback_speed: 1.0,
        volume: 1.0,
        video_audio: None,
        transform: None,
        visualizer: None,
        effect: Some(EffectConfig::Glow {
            targeting: EffectTargeting::default(),
            intensity: ModulatedFloat::constant(0.1),
            radius_px: 2.0,
            threshold: 0.2,
        }),
        text: None,
        image_filter: None,
        animation: Some(ClipAnimation {
            tracks: vec![
                AnimationTrack {
                    id: "gi".to_owned(),
                    property_id: "effect.glow.intensity".to_owned(),
                    value_type: PropertyValueType::Float,
                    keyframes: vec![
                        make_kf(0, AnimationValue::float(0.0), InterpolationMode::Linear, EasingPreset::Linear),
                        make_kf(1_000_000, AnimationValue::float(2.0), InterpolationMode::Linear, EasingPreset::Linear),
                    ],
                    ..AnimationTrack::default()
                },
                AnimationTrack {
                    id: "gr".to_owned(),
                    property_id: "effect.glow.radius".to_owned(),
                    value_type: PropertyValueType::Float,
                    keyframes: vec![
                        make_kf(0, AnimationValue::float(2.0), InterpolationMode::Linear, EasingPreset::Linear),
                        make_kf(1_000_000, AnimationValue::float(10.0), InterpolationMode::Linear, EasingPreset::Linear),
                    ],
                    ..AnimationTrack::default()
                },
            ],
            extra: BTreeMap::new(),
        }),
    };

    let flash_clip = Clip {
        id: "c_anim_flash".to_owned(),
        name: "Anim Flash".to_owned(),
        clip_type: TrackType::Effect,
        asset_id: None,
        enabled: true,
        start_us: 0,
        duration_us: 10_000_000,
        source_in_us: 0,
        source_out_us: 10_000_000,
        timing_behavior: TimingBehavior::FullTrack,
        end_behavior: EndBehavior::HoldLastFrame,
        fit_mode: None,
        crop: None,
        playback_speed: 1.0,
        volume: 1.0,
        video_audio: None,
        transform: None,
        visualizer: None,
        effect: Some(EffectConfig::BeatFlash {
            targeting: EffectTargeting::default(),
            audio_source: "ProjectAudio".to_owned(),
            beat_sensitivity: 0.65,
            flash_duration_ms: 140.0,
            flash_intensity: ModulatedFloat::constant(0.1),
            fade_out_ms: 120.0,
            fade_out_curve: FadeOutCurve::Linear,
            color: "#FFFFFF".to_owned(),
            blend_mode: EffectBlendMode::Add,
        }),
        text: None,
        image_filter: None,
        animation: Some(ClipAnimation {
            tracks: vec![
                AnimationTrack {
                    id: "fi".to_owned(),
                    property_id: "effect.beatFlash.intensity".to_owned(),
                    value_type: PropertyValueType::Float,
                    keyframes: vec![
                        make_kf(0, AnimationValue::float(0.05), InterpolationMode::Linear, EasingPreset::Linear),
                        make_kf(1_000_000, AnimationValue::float(0.6), InterpolationMode::Linear, EasingPreset::Linear),
                    ],
                    ..AnimationTrack::default()
                },
                AnimationTrack {
                    id: "fc".to_owned(),
                    property_id: "effect.beatFlash.color".to_owned(),
                    value_type: PropertyValueType::Color,
                    keyframes: vec![
                        make_kf(0, AnimationValue::color("#FF0000"), InterpolationMode::Linear, EasingPreset::Linear),
                        make_kf(1_000_000, AnimationValue::color("#00FFFF"), InterpolationMode::Linear, EasingPreset::Linear),
                    ],
                    ..AnimationTrack::default()
                },
                AnimationTrack {
                    id: "fb".to_owned(),
                    property_id: "effect.beatFlash.blendMode".to_owned(),
                    value_type: PropertyValueType::Enum,
                    keyframes: vec![
                        make_kf(0, AnimationValue::enum_val("Add"), InterpolationMode::Hold, EasingPreset::Hold),
                        make_kf(500_000, AnimationValue::enum_val("Screen"), InterpolationMode::Hold, EasingPreset::Hold),
                    ],
                    ..AnimationTrack::default()
                },
            ],
            extra: BTreeMap::new(),
        }),
    };

    let project = empty_project(
        w,
        h,
        vec![
            Track {
                id: "t_text".to_owned(),
                name: "Text".to_owned(),
                track_type: TrackType::Text,
                z_order: 10,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![text_clip],
            },
            Track {
                id: "t_glow".to_owned(),
                name: "Glow".to_owned(),
                track_type: TrackType::Effect,
                z_order: 20,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![glow_clip],
            },
            Track {
                id: "t_flash".to_owned(),
                name: "Flash".to_owned(),
                track_type: TrackType::Effect,
                z_order: 30,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![flash_clip],
            },
        ],
    );

    let mut t0_preview = vec![0u8; (w * h * 4) as usize];
    let mut t0_export = vec![0u8; (w * h * 4) as usize];
    let mut t500_preview = vec![0u8; (w * h * 4) as usize];
    let mut t500_export = vec![0u8; (w * h * 4) as usize];
    let mut t1000_preview = vec![0u8; (w * h * 4) as usize];
    let mut t1000_export = vec![0u8; (w * h * 4) as usize];

    comp.render_preview_frame(&project, 0, &audio, &EmptyMediaProvider, w, h, false, &mut t0_preview).unwrap();
    comp.render_export_frame(&project, 0, &audio, &EmptyMediaProvider, w, h, &mut t0_export).unwrap();
    comp.render_preview_frame(&project, 500_000, &audio, &EmptyMediaProvider, w, h, false, &mut t500_preview).unwrap();
    comp.render_export_frame(&project, 500_000, &audio, &EmptyMediaProvider, w, h, &mut t500_export).unwrap();
    comp.render_preview_frame(&project, 1_000_000, &audio, &EmptyMediaProvider, w, h, false, &mut t1000_preview).unwrap();
    comp.render_export_frame(&project, 1_000_000, &audio, &EmptyMediaProvider, w, h, &mut t1000_export).unwrap();

    assert_eq!(fnv1a_hash(&t0_preview), fnv1a_hash(&t0_export));
    assert_eq!(fnv1a_hash(&t500_preview), fnv1a_hash(&t500_export));
    assert_eq!(fnv1a_hash(&t1000_preview), fnv1a_hash(&t1000_export));
    assert_ne!(fnv1a_hash(&t0_preview), fnv1a_hash(&t500_preview));
    assert_ne!(fnv1a_hash(&t500_preview), fnv1a_hash(&t1000_preview));
}

#[test]
fn animated_visualizer_rotation_and_color_preview_equals_export() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 240u32;
    let h = 160u32;
    let audio = FrameAudioState::deterministic_synthetic(500_000);

    let mut viz_clip = make_visualizer_clip("c_viz_anim", VisualizerStyle::Spectrum);
    viz_clip.animation = Some(ClipAnimation {
        tracks: vec![
            AnimationTrack {
                id: "vr".to_owned(),
                property_id: "transform.rotation".to_owned(),
                value_type: PropertyValueType::Float,
                keyframes: vec![
                    make_kf(0, AnimationValue::float(0.0), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::float(30.0), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                ..AnimationTrack::default()
            },
            AnimationTrack {
                id: "vc".to_owned(),
                property_id: "visualizer.primaryColor".to_owned(),
                value_type: PropertyValueType::Color,
                keyframes: vec![
                    make_kf(0, AnimationValue::color("#FF0000"), InterpolationMode::Linear, EasingPreset::Linear),
                    make_kf(1_000_000, AnimationValue::color("#00FF00"), InterpolationMode::Linear, EasingPreset::Linear),
                ],
                ..AnimationTrack::default()
            },
        ],
        extra: BTreeMap::new(),
    });

    let project = empty_project(
        w,
        h,
        vec![Track {
            id: "t_viz".to_owned(),
            name: "Anim Viz".to_owned(),
            track_type: TrackType::Visualizer,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![viz_clip],
        }],
    );

    let mut t0_preview = vec![0u8; (w * h * 4) as usize];
    let mut t1000_preview = vec![0u8; (w * h * 4) as usize];
    let mut t1000_export = vec![0u8; (w * h * 4) as usize];

    comp.render_preview_frame(&project, 0, &audio, &EmptyMediaProvider, w, h, false, &mut t0_preview).unwrap();
    comp.render_preview_frame(&project, 1_000_000, &audio, &EmptyMediaProvider, w, h, false, &mut t1000_preview).unwrap();
    comp.render_export_frame(&project, 1_000_000, &audio, &EmptyMediaProvider, w, h, &mut t1000_export).unwrap();

    assert_eq!(fnv1a_hash(&t1000_preview), fnv1a_hash(&t1000_export));
    assert_ne!(fnv1a_hash(&t0_preview), fnv1a_hash(&t1000_preview));
}

#[test]
fn avee_linear_hz_and_flip_input_place_bass_hump_deterministically() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 256u32;
    let h = 128u32;
    // Spike around ~65 Hz (log bin ~22) while 150-350 Hz stays quiet
    let mut audio = FrameAudioState::default();
    audio.spectrum_bins[21] = 0.9;
    audio.spectrum_bins[22] = 1.0;
    audio.spectrum_bins[23] = 0.9;

    let mut left_clip = make_visualizer_clip("c_lin_left", VisualizerStyle::Waveform);
    let v_l = left_clip.visualizer.as_mut().unwrap();
    v_l.linear_frequency = true;
    v_l.frequency_min_hz = 0.0;
    v_l.frequency_max_hz = 300.0;
    v_l.mirrored = false;
    v_l.flip_input = false;
    v_l.smoothing = 0.80;

    let mut right_clip = left_clip.clone();
    right_clip.id = "c_lin_right".to_owned();
    right_clip.visualizer.as_mut().unwrap().flip_input = true;

    let proj_l = empty_project(
        w,
        h,
        vec![Track {
            id: "tl".to_owned(),
            name: "LinL".to_owned(),
            track_type: TrackType::Visualizer,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![left_clip],
        }],
    );
    let proj_r = empty_project(
        w,
        h,
        vec![Track {
            id: "tr".to_owned(),
            name: "LinR".to_owned(),
            track_type: TrackType::Visualizer,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![right_clip],
        }],
    );

    let mut buf_l = vec![0u8; (w * h * 4) as usize];
    let mut buf_l_exp = vec![0u8; (w * h * 4) as usize];
    let mut buf_r = vec![0u8; (w * h * 4) as usize];
    comp.render_preview_frame(&proj_l, 0, &audio, &EmptyMediaProvider, w, h, false, &mut buf_l).unwrap();
    comp.render_export_frame(&proj_l, 0, &audio, &EmptyMediaProvider, w, h, &mut buf_l_exp).unwrap();
    comp.render_preview_frame(&proj_r, 0, &audio, &EmptyMediaProvider, w, h, false, &mut buf_r).unwrap();

    assert_eq!(fnv1a_hash(&buf_l), fnv1a_hash(&buf_l_exp));
    assert_ne!(fnv1a_hash(&buf_l), fnv1a_hash(&buf_r));

    // With linear 0..300 Hz and 65 Hz spike, left half must have higher vertical displacement above baseline (0.58*h) than right half (and vice versa when flip_input=true)
    let baseline_y = ((h as f32) * 0.58) as u32;
    let count_upper = |buf: &[u8], x0: u32, x1: u32| -> usize {
        let mut n = 0;
        for y in 0..baseline_y.saturating_sub(6) {
            for x in x0..x1 {
                let off = ((y * w + x) * 4) as usize;
                if buf[off] > 80 || buf[off + 1] > 80 || buf[off + 2] > 80 {
                    n += 1;
                }
            }
        }
        n
    };
    let l_left = count_upper(&buf_l, 0, w / 2);
    let l_right = count_upper(&buf_l, w / 2, w);
    let r_left = count_upper(&buf_r, 0, w / 2);
    let r_right = count_upper(&buf_r, w / 2, w);
    assert!(l_left > l_right, "expected linear 65Hz hump on left half (left={l_left}, right={l_right})");
    assert!(r_right > r_left, "expected flip_input hump on right half (left={r_left}, right={r_right})");
}

#[test]
fn dynamic_time_current_and_time_remaining_text_tokens_tick_deterministically() {
    let mut comp = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let w = 320u32;
    let h = 120u32;
    let audio = FrameAudioState::default();

    let mut project = empty_project(
        w,
        h,
        vec![Track {
            id: "t_clock".to_owned(),
            name: "Clock".to_owned(),
            track_type: TrackType::Text,
            z_order: 10,
            is_visible: true,
            is_muted: false,
            is_locked: false,
            clips: vec![make_text_clip("c_clock", "{TimeCurrent} - {TimeRemaining}", 0.5, 42.0)],
        }],
    );
    project.tracks[0].clips[0].duration_us = 203_000_000; // 3:23 song
    project.work_area.end_us = 203_000_000;

    let mut t0 = vec![0u8; (w * h * 4) as usize];
    let mut t75_preview = vec![0u8; (w * h * 4) as usize];
    let mut t75_export = vec![0u8; (w * h * 4) as usize];
    comp.render_preview_frame(&project, 0, &audio, &EmptyMediaProvider, w, h, false, &mut t0).unwrap();
    comp.render_preview_frame(&project, 75_000_000, &audio, &EmptyMediaProvider, w, h, false, &mut t75_preview).unwrap();
    comp.render_export_frame(&project, 75_000_000, &audio, &EmptyMediaProvider, w, h, &mut t75_export).unwrap();

    // Must render visible pixels, change cleanly from 0:00-3:23 to 1:15-2:08, and match Preview == Export!
    assert!(t75_preview.chunks_exact(4).any(|p| p[0] > 200));
    assert_ne!(fnv1a_hash(&t0), fnv1a_hash(&t75_preview));
    assert_eq!(fnv1a_hash(&t75_preview), fnv1a_hash(&t75_export));
}
