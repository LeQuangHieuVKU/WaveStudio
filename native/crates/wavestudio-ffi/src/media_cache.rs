use std::borrow::Cow;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex};

use wavestudio_core::{
    AssetType, Clip, EngineProjectState, MediaAsset, PathMode, TimeUs, TrackType,
};
use wavestudio_media::image_gif::{
    decode_animated_gif, decode_still_image, DecodedGif, DecodedImage,
};
use wavestudio_media::video_pipe::{
    DecodedFrame, VideoClipTiming, VideoPipeDecoder, DEFAULT_RING_BUFFER_CAPACITY,
};
use wavestudio_render::{FrameMediaProvider, MediaFrameRef};

const MAX_CACHED_IMAGES: usize = 32;
const MAX_CACHED_GIFS: usize = 8;
// ponytail: 4-slot clear eviction; upgrade to LRU if >4 simultaneous video tracks become common
const MAX_CACHED_VIDEOS: usize = 4;

struct VideoSlot {
    key_id: u64,
    path: PathBuf,
    timing: VideoClipTiming,
    canvas_size: (u32, u32),
    decoder: VideoPipeDecoder,
    last_frame: Option<DecodedFrame>,
}

fn build_video_timing(clip: &Clip, asset_duration_us: TimeUs) -> VideoClipTiming {
    let source_in_us = clip.source_in_us.max(0);
    let source_out_us = if clip.source_out_us > source_in_us {
        clip.source_out_us
    } else {
        asset_duration_us.max(clip.duration_us).max(1)
    };
    let playback_speed = if clip.playback_speed.is_finite() && clip.playback_speed > 0.0 {
        clip.playback_speed
    } else {
        1.0
    };
    VideoClipTiming {
        start_us: clip.start_us,
        source_in_us,
        source_out_us,
        playback_speed,
        end_behavior: clip.end_behavior,
    }
}

/// Resolves an asset's path relative to `project_dir` when `PathMode::Relative`.
pub fn resolve_asset_path(asset: &MediaAsset, project_dir: &str) -> PathBuf {
    match asset.path_mode {
        PathMode::Absolute => PathBuf::from(&asset.path),
        PathMode::Relative => Path::new(project_dir).join(&asset.path),
    }
}

fn resolve_gif_frame_ref<'a>(
    ckey: u64,
    gif: &'a DecodedGif,
    clip: &Clip,
    time_us: TimeUs,
) -> Option<MediaFrameRef<'a>> {
    let frame_idx = gif.frame_index_at(
        time_us,
        clip.start_us,
        clip.duration_us,
        clip.source_in_us,
        clip.source_out_us,
        clip.playback_speed,
        clip.end_behavior,
    )?;
    let frame = gif.frames.get(frame_idx)?;
    Some(MediaFrameRef {
        width: gif.width,
        height: gif.height,
        rgba: Cow::Borrowed(frame.rgba.as_slice()),
        content_key: (ckey << 16) ^ (frame_idx as u64),
    })
}

/// Caches decoded still images, animated GIFs, and active FFmpeg video decoders for live
/// `UnifiedCompositor` preview rendering and handoff to offline export jobs.
#[derive(Default)]
pub struct EngineMediaCache {
    images: HashMap<String, (u64, Arc<DecodedImage>)>,
    gifs: HashMap<String, (u64, Arc<DecodedGif>)>,
    videos: HashMap<String, VideoSlot>,
    next_key: u64,
}

impl EngineMediaCache {
    fn ensure_asset_cached(&mut self, asset: &MediaAsset, resolved: &Path) -> bool {
        if !resolved.is_file() {
            return false;
        }

        let key_str = resolved.to_string_lossy().into_owned();
        match asset.asset_type {
            AssetType::Image => {
                if !self.images.contains_key(&key_str) {
                    if self.images.len() >= MAX_CACHED_IMAGES {
                        self.images.clear();
                    }
                    if let Ok(decoded) = decode_still_image(resolved) {
                        self.next_key += 1;
                        self.images.insert(key_str, (self.next_key, Arc::new(decoded)));
                    }
                }
                true
            }
            AssetType::Gif => {
                if !self.gifs.contains_key(&key_str) {
                    if self.gifs.len() >= MAX_CACHED_GIFS {
                        self.gifs.clear();
                    }
                    if let Ok(decoded) = decode_animated_gif(resolved) {
                        self.next_key += 1;
                        self.gifs.insert(key_str, (self.next_key, Arc::new(decoded)));
                    }
                }
                true
            }
            AssetType::Video | AssetType::Audio => true,
        }
    }

    pub fn prepare_for_frame(
        &mut self,
        state: &EngineProjectState,
        project_dir: &str,
        time_us: TimeUs,
        ffmpeg_exe: Option<&Path>,
    ) -> bool {
        let mut any_missing = false;
        let canvas_size = (state.canvas.width, state.canvas.height);
        let assets_by_id: HashMap<&str, &MediaAsset> = state
            .assets
            .iter()
            .map(|a| (a.id.as_str(), a))
            .collect();

        for track in &state.tracks {
            if !track.is_visible {
                continue;
            }
            let Some(clip) = track.clips.iter().find(|c| c.is_active_at(time_us)) else {
                continue;
            };
            if !matches!(
                clip.clip_type,
                TrackType::Image | TrackType::Gif | TrackType::Video
            ) {
                continue;
            }
            let Some(asset_id) = clip.asset_id.as_deref() else {
                continue;
            };
            let Some(asset) = assets_by_id.get(asset_id) else {
                any_missing = true;
                continue;
            };

            let resolved = resolve_asset_path(asset, project_dir);
            if !self.ensure_asset_cached(asset, &resolved) {
                any_missing = true;
                continue;
            }

            if asset.asset_type == AssetType::Video {
                let Some(ffmpeg) = ffmpeg_exe else {
                    continue;
                };
                let timing = build_video_timing(clip, asset.duration_us.unwrap_or(0));
                let needs_open = match self.videos.get(&clip.id) {
                    Some(slot) => {
                        slot.path != resolved
                            || slot.timing != timing
                            || slot.canvas_size != canvas_size
                    }
                    None => true,
                };
                if needs_open {
                    if self.videos.len() >= MAX_CACHED_VIDEOS && !self.videos.contains_key(&clip.id)
                    {
                        self.videos.clear();
                    }
                    let src_w = asset.width.unwrap_or(canvas_size.0).max(2);
                    let src_h = asset.height.unwrap_or(canvas_size.1).max(2);
                    let fps = (state.canvas.fps as f64).clamp(1.0, 120.0);
                    if let Ok(decoder) = VideoPipeDecoder::open_ffmpeg(
                        ffmpeg,
                        &resolved,
                        timing,
                        src_w,
                        src_h,
                        canvas_size.0,
                        canvas_size.1,
                        fps,
                        DEFAULT_RING_BUFFER_CAPACITY,
                    ) {
                        self.next_key += 1;
                        self.videos.insert(
                            clip.id.clone(),
                            VideoSlot {
                                key_id: self.next_key,
                                path: resolved,
                                timing,
                                canvas_size,
                                decoder,
                                last_frame: None,
                            },
                        );
                    }
                }
                if let Some(slot) = self.videos.get_mut(&clip.id) {
                    if let Ok(frame) = slot.decoder.get_frame_at(time_us) {
                        slot.last_frame = frame;
                    }
                }
            }
        }

        any_missing
    }

    /// Pre-decodes every Image and GIF asset referenced by visible tracks in `state`, records
    /// metadata for Video assets (decoded lazily via `VideoPipeDecoder`), and returns an owned,
    /// `Send + Sync + 'static` `FrameMediaProvider`.
    pub fn build_owned_export_provider(
        &mut self,
        state: &EngineProjectState,
        project_dir: &str,
        ffmpeg_exe: Option<PathBuf>,
    ) -> OwnedExportMediaProvider {
        let canvas_size = (state.canvas.width, state.canvas.height);
        let assets_by_id: HashMap<&str, &MediaAsset> = state
            .assets
            .iter()
            .map(|a| (a.id.as_str(), a))
            .collect();

        let mut images_by_asset = HashMap::new();
        let mut gifs_by_asset = HashMap::new();
        let mut video_assets_by_id = HashMap::new();

        for track in &state.tracks {
            if !track.is_visible {
                continue;
            }
            for clip in &track.clips {
                if !clip.enabled
                    || !matches!(
                        clip.clip_type,
                        TrackType::Image | TrackType::Gif | TrackType::Video
                    )
                {
                    continue;
                }
                let Some(asset_id) = clip.asset_id.as_deref() else {
                    continue;
                };
                let Some(asset) = assets_by_id.get(asset_id) else {
                    continue;
                };

                let resolved = resolve_asset_path(asset, project_dir);
                if !self.ensure_asset_cached(asset, &resolved) {
                    continue;
                }

                let key_str = resolved.to_string_lossy();
                match asset.asset_type {
                    AssetType::Image => {
                        if let Some((ckey, img)) = self.images.get(key_str.as_ref()) {
                            images_by_asset.insert(asset.id.clone(), (*ckey, Arc::clone(img)));
                        }
                    }
                    AssetType::Gif => {
                        if let Some((ckey, gif)) = self.gifs.get(key_str.as_ref()) {
                            gifs_by_asset.insert(asset.id.clone(), (*ckey, Arc::clone(gif)));
                        }
                    }
                    AssetType::Video => {
                        if !video_assets_by_id.contains_key(&asset.id) {
                            self.next_key += 1;
                            let src_w = asset.width.unwrap_or(canvas_size.0).max(2);
                            let src_h = asset.height.unwrap_or(canvas_size.1).max(2);
                            let fps = (state.canvas.fps as f64).clamp(1.0, 120.0);
                            video_assets_by_id.insert(
                                asset.id.clone(),
                                (
                                    self.next_key,
                                    resolved,
                                    src_w,
                                    src_h,
                                    fps,
                                    asset.duration_us.unwrap_or(0),
                                ),
                            );
                        }
                    }
                    AssetType::Audio => {}
                }
            }
        }

        OwnedExportMediaProvider {
            images_by_asset,
            gifs_by_asset,
            ffmpeg_exe,
            canvas_size,
            video_assets_by_id,
            video_slots: Mutex::new(HashMap::new()),
        }
    }

    pub fn view_for_project<'a>(
        &'a self,
        state: &'a EngineProjectState,
        project_dir: &'a str,
    ) -> CachedMediaProviderView<'a> {
        CachedMediaProviderView {
            cache: self,
            state,
            project_dir,
        }
    }
}

pub struct CachedMediaProviderView<'a> {
    cache: &'a EngineMediaCache,
    state: &'a EngineProjectState,
    project_dir: &'a str,
}

impl<'a> FrameMediaProvider for CachedMediaProviderView<'a> {
    fn resolve_clip_frame<'b>(
        &'b self,
        clip: &Clip,
        time_us: TimeUs,
    ) -> Option<MediaFrameRef<'b>> {
        let asset_id = clip.asset_id.as_deref()?;
        let asset = self.state.assets.iter().find(|a| a.id == asset_id)?;
        let resolved = resolve_asset_path(asset, self.project_dir);
        let key_str = resolved.to_string_lossy();

        match asset.asset_type {
            AssetType::Image => {
                let (ckey, img) = self.cache.images.get(key_str.as_ref())?;
                Some(MediaFrameRef {
                    width: img.width,
                    height: img.height,
                    rgba: Cow::Borrowed(img.rgba.as_slice()),
                    content_key: *ckey,
                })
            }
            AssetType::Gif => {
                let (ckey, gif) = self.cache.gifs.get(key_str.as_ref())?;
                resolve_gif_frame_ref(*ckey, gif, clip, time_us)
            }
            AssetType::Video => {
                let slot = self.cache.videos.get(&clip.id)?;
                let frame = slot.last_frame.as_ref()?;
                Some(MediaFrameRef {
                    width: frame.width,
                    height: frame.height,
                    rgba: Cow::Borrowed(frame.rgba.as_slice()),
                    content_key: (slot.key_id << 24) ^ frame.source_frame_index,
                })
            }
            AssetType::Audio => None,
        }
    }
}

/// Owned, `Send + Sync + 'static` media frame provider for background offline export threads,
/// backed by the same `EngineMediaCache` decoded `Arc`s, GIF timing math, and `VideoPipeDecoder`.
#[derive(Default)]
pub struct OwnedExportMediaProvider {
    images_by_asset: HashMap<String, (u64, Arc<DecodedImage>)>,
    gifs_by_asset: HashMap<String, (u64, Arc<DecodedGif>)>,
    ffmpeg_exe: Option<PathBuf>,
    canvas_size: (u32, u32),
    video_assets_by_id: HashMap<String, (u64, PathBuf, u32, u32, f64, TimeUs)>,
    video_slots: Mutex<HashMap<String, VideoSlot>>,
}

impl FrameMediaProvider for OwnedExportMediaProvider {
    fn resolve_clip_frame<'a>(
        &'a self,
        clip: &Clip,
        time_us: TimeUs,
    ) -> Option<MediaFrameRef<'a>> {
        let asset_id = clip.asset_id.as_deref()?;

        if let Some((ckey, img)) = self.images_by_asset.get(asset_id) {
            return Some(MediaFrameRef {
                width: img.width,
                height: img.height,
                rgba: Cow::Borrowed(img.rgba.as_slice()),
                content_key: *ckey,
            });
        }

        if let Some((ckey, gif)) = self.gifs_by_asset.get(asset_id) {
            return resolve_gif_frame_ref(*ckey, gif, clip, time_us);
        }

        if let Some((key_id, path, src_w, src_h, fps, asset_dur)) =
            self.video_assets_by_id.get(asset_id)
        {
            let ffmpeg = self.ffmpeg_exe.as_deref()?;
            let timing = build_video_timing(clip, *asset_dur);
            let mut slots = self.video_slots.lock().unwrap_or_else(|e| e.into_inner());
            let needs_open = match slots.get(&clip.id) {
                Some(slot) => {
                    slot.path != *path
                        || slot.timing != timing
                        || slot.canvas_size != self.canvas_size
                }
                None => true,
            };
            if needs_open {
                if slots.len() >= MAX_CACHED_VIDEOS && !slots.contains_key(&clip.id) {
                    slots.clear();
                }
                let decoder = VideoPipeDecoder::open_ffmpeg(
                    ffmpeg,
                    path,
                    timing,
                    *src_w,
                    *src_h,
                    self.canvas_size.0,
                    self.canvas_size.1,
                    *fps,
                    DEFAULT_RING_BUFFER_CAPACITY,
                )
                .ok()?;
                slots.insert(
                    clip.id.clone(),
                    VideoSlot {
                        key_id: *key_id,
                        path: path.clone(),
                        timing,
                        canvas_size: self.canvas_size,
                        decoder,
                        last_frame: None,
                    },
                );
            }
            let slot = slots.get_mut(&clip.id)?;
            let frame = slot.decoder.get_frame_at(time_us).ok()??;
            let content_key = (slot.key_id << 24) ^ frame.source_frame_index;
            return Some(MediaFrameRef {
                width: frame.width,
                height: frame.height,
                rgba: Cow::Owned(frame.rgba),
                content_key,
            });
        }

        None
    }
}
