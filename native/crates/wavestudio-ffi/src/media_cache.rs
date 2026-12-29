use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use wavestudio_core::{
    AssetType, Clip, EngineProjectState, MediaAsset, PathMode, TimeUs, TrackType,
};
use wavestudio_media::image_gif::{
    decode_animated_gif, decode_still_image, DecodedGif, DecodedImage,
};
use wavestudio_render::{FrameMediaProvider, MediaFrameRef};

const MAX_CACHED_IMAGES: usize = 32;
const MAX_CACHED_GIFS: usize = 8;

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
        rgba: frame.rgba.as_slice(),
        content_key: (ckey << 16) ^ (frame_idx as u64),
    })
}

/// Caches decoded still images and animated GIFs for live `UnifiedCompositor` preview rendering
/// and zero-copy handoff to offline export jobs.
#[derive(Default)]
pub struct EngineMediaCache {
    images: HashMap<String, (u64, Arc<DecodedImage>)>,
    gifs: HashMap<String, (u64, Arc<DecodedGif>)>,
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
    ) -> bool {
        let mut any_missing = false;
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
            }
        }

        any_missing
    }

    /// Pre-decodes every Image and GIF asset referenced by visible tracks in `state` and returns
    /// an owned, `Send + Sync + 'static` `FrameMediaProvider` sharing the exact decoded `Arc`s
    /// and `content_key`s used by Preview.
    pub fn build_owned_export_provider(
        &mut self,
        state: &EngineProjectState,
        project_dir: &str,
    ) -> OwnedExportMediaProvider {
        let assets_by_id: HashMap<&str, &MediaAsset> = state
            .assets
            .iter()
            .map(|a| (a.id.as_str(), a))
            .collect();

        let mut images_by_asset = HashMap::new();
        let mut gifs_by_asset = HashMap::new();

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
                    AssetType::Video | AssetType::Audio => {}
                }
            }
        }

        OwnedExportMediaProvider {
            images_by_asset,
            gifs_by_asset,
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
                    rgba: img.rgba.as_slice(),
                    content_key: *ckey,
                })
            }
            AssetType::Gif => {
                let (ckey, gif) = self.cache.gifs.get(key_str.as_ref())?;
                resolve_gif_frame_ref(*ckey, gif, clip, time_us)
            }
            AssetType::Video | AssetType::Audio => None,
        }
    }
}

/// Owned, `Send + Sync + 'static` media frame provider for background offline export threads,
/// backed by the same `EngineMediaCache` decoded `Arc`s and GIF timing math as Preview.
#[derive(Default)]
pub struct OwnedExportMediaProvider {
    images_by_asset: HashMap<String, (u64, Arc<DecodedImage>)>,
    gifs_by_asset: HashMap<String, (u64, Arc<DecodedGif>)>,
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
                rgba: img.rgba.as_slice(),
                content_key: *ckey,
            });
        }

        if let Some((ckey, gif)) = self.gifs_by_asset.get(asset_id) {
            return resolve_gif_frame_ref(*ckey, gif, clip, time_us);
        }

        None
    }
}
