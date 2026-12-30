pub mod animation;
pub mod error;
pub mod project_ir;
pub mod time;

pub use animation::*;
pub use error::EngineError;
pub use project_ir::{
    AspectPreset, AssetType, AudioSignalSnapshot, CanvasConfig, Clip, Crop, EffectBlendMode,
    EffectConfig,
    EffectTargeting, EffectTargetingMode, EngineProjectState, FadeOutCurve, FrequencyBand,
    ImageFilterConfig, KeyframeEntry, MediaAsset, ModulatedFloat, ModulationEntry, PathMode,
    TextAlignment, TextConfig, TextWeight, TimingBehavior, Track, TrackType, Transform,
    VideoAudioConfig, VisualizerConfig, VisualizerStyle, WorkArea, CURRENT_SCHEMA_VERSION,
};
pub use time::{
    compute_aspect_fitted_rect, compute_source_time_local_us, compute_source_time_us,
    duration_to_total_frames, fit_dimensions, frame_duration_us, frame_index_to_time_us,
    normalized_to_pixel, pixel_to_normalized, range_frame_time_us, scale_by_short_edge,
    short_edge_scale, time_us_to_frame_index, EndBehavior, FitMode, TimeUs, REFERENCE_SHORT_EDGE,
    US_PER_MILLI, US_PER_SECOND,
};
