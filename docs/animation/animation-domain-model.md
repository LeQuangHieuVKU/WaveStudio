# WaveStudio Animation Domain Model & Schema v2 Specification

- **Schema Version:** `Project.CurrentSchemaVersion = 2`
- **Core Implementation:**
  - C#: `src/WaveStudio.Core/Animation/AnimationModels.cs`, `PropertyRegistry.cs`, `AnimationCommands.cs`
  - Migration: `src/WaveStudio.Core/Migrations/V1ToV2AnimationMigration.cs`, `ProjectMigrator.cs`
  - Rust: `native/crates/wavestudio-core/src/animation.rs`, `project_ir.rs`

---

## 1. Core Domain Types

### Canonical Timebase (`TimeUs`)
- Every keyframe timestamp is stored as a **64-bit signed integer (`Int64` / `i64`) in clip-local microseconds (`TimeUs >= 0`)**.
- Given global playhead time `GlobalTimeUs` and clip start `ClipStartUs`, clip-local evaluation time is:
  ```
  ClipLocalUs = max(0, GlobalTimeUs - ClipStartUs)
  ```
- Integer microseconds eliminate floating-point accumulation drift across long-form (3h+) timelines and remain independent of project FPS switches (`30 FPS <-> 60 FPS`).

### Entity Hierarchy
```
Clip
 └── Animation : ClipAnimation?
      ├── Tracks : List<AnimationTrack>
      │    ├── Id : string ("trk_<12hex>")
      │    ├── PropertyId : string (canonical key from PropertyRegistry)
      │    ├── ValueType : PropertyValueType (Float | Vector2 | Color | Bool | Enum)
      │    ├── ExtrapolationBefore : ExtrapolationMode (Hold | Loop | PingPong)
      │    ├── ExtrapolationAfter  : ExtrapolationMode (Hold | Loop | PingPong)
      │    ├── Keyframes : List<Keyframe> (unique per TimeUs, sorted ascending)
      │    │    ├── Id : string ("kf_<12hex>")
      │    │    ├── TimeUs : long (>= 0)
      │    │    ├── Value : AnimationValue
      │    │    ├── Interpolation : InterpolationMode (Linear | CubicBezier | Hold)
      │    │    ├── Easing : EasingDefinition (Preset, X1, Y1, X2, Y2)
      │    │    └── ExtensionData : Dictionary<string, JsonElement>?
      │    └── ExtensionData : Dictionary<string, JsonElement>?
      └── ExtensionData : Dictionary<string, JsonElement>?
```

### Invariants & Validation Rules
1. **Uniqueness per `(PropertyId, TimeUs)`:** `AnimationTrack.UpsertKeyframe` updates an existing keyframe at the exact integer `TimeUs` rather than creating duplicates.
2. **Ascending Ordering:** Tracks remain stably sorted ascending by `TimeUs` after every mutation; the evaluator also safely handles hand-edited unsorted JSON without crashing.
3. **Easing Handle Bounds:** `EasingDefinition` clamps `X1, X2` to `[0.0, 1.0]` and `Y1, Y2` to `[-2.0, 3.0]`, replacing `NaN`/`Infinity` with safe defaults.
4. **Discrete Type Enforcement:** `PropertyValueType.Bool` and `PropertyValueType.Enum` only allow `InterpolationMode.Hold`; any `Linear` or `CubicBezier` request is coerced to `Hold` during validation, upsert, and evaluation.
5. **Color Normalization:** Hex colors accept `#RGB`, `#RGBA`, `#RRGGBB`, and `#RRGGBBAA`, normalized to uppercase `#RRGGBB` (opaque) or `#RRGGBBAA` (when alpha `< 255` or explicitly supplied).

---

## 2. Complete Property Registry (37 Supported Properties)

All 37 properties registered in `PropertyRegistry.All` are typed, range-validated, and strictly filtered by clip type and effect kind so unsupported properties are never exposed in UI or commands.

### 2.1 Transform Properties (6 — All Visual Layers: Image, Gif, Video, Visualizer, Text)

| # | `PropertyId` | Display Name | Value Type | Default | Min | Max | Step | Unit | Interpolation |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `transform.position` | Position | `Vector2` | `(0.5, 0.5)` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 2 | `transform.scale` | Scale | `Vector2` | `(1.0, 1.0)` | `0.05` | `5.0` | `0.01` | `x` | Linear, CubicBezier, Hold |
| 3 | `transform.rotation` | Rotation | `Float` | `0.0` | `-3600.0` | `3600.0` | `1.0` | `deg` | Linear, CubicBezier, Hold |
| 4 | `transform.opacity` | Opacity | `Float` | `1.0` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 5 | `transform.anchor` | Anchor | `Vector2` | `(0.5, 0.5)` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 6 | `transform.skew` | Skew | `Vector2` | `(0.0, 0.0)` | `-60.0` | `60.0` | `0.5` | `deg` | Linear, CubicBezier, Hold |

### 2.2 Media Appearance Properties (7 — Image, Gif, Video)

| # | `PropertyId` | Display Name | Value Type | Default | Min | Max | Step | Unit | Interpolation |
|---|---|---|---|---|---|---|---|---|---|
| 7 | `appearance.blur` | Blur | `Float` | `0.0` | `0.0` | `24.0` | `0.5` | `px` | Linear, CubicBezier, Hold |
| 8 | `appearance.brightness` | Brightness | `Float` | `0.0` | `-1.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 9 | `appearance.contrast` | Contrast | `Float` | `1.0` | `0.0` | `3.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 10 | `appearance.saturation` | Saturation | `Float` | `1.0` | `0.0` | `3.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 11 | `appearance.hue` | Hue | `Float` | `0.0` | `-180.0` | `180.0` | `1.0` | `deg` | Linear, CubicBezier, Hold |
| 12 | `appearance.tintColor` | Tint Color | `Color` | `#FFFFFF00` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 13 | `appearance.circularMask` | Circular Mask | `Bool` | `false` | `0.0` | `1.0` | `1.0` | — | **Hold only** |

### 2.3 Text Appearance Properties (6 — Text Clips)

| # | `PropertyId` | Display Name | Value Type | Default | Min | Max | Step | Unit | Interpolation |
|---|---|---|---|---|---|---|---|---|---|
| 14 | `text.color` | Text Color | `Color` | `#FFFFFF` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 15 | `text.fontSize` | Font Size | `Float` | `42.0` | `8.0` | `240.0` | `1.0` | `pt` | Linear, CubicBezier, Hold |
| 16 | `text.strokeWidth` | Stroke Width | `Float` | `0.0` | `0.0` | `10.0` | `0.5` | `px` | Linear, CubicBezier, Hold |
| 17 | `text.strokeColor` | Stroke Color | `Color` | `#000000` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 18 | `text.shadowEnabled` | Shadow Enabled | `Bool` | `false` | `0.0` | `1.0` | `1.0` | — | **Hold only** |
| 19 | `text.shadowColor` | Shadow Color | `Color` | `#000000` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |

### 2.4 Visualizer Appearance Properties (6 — Visualizer Clips)

| # | `PropertyId` | Display Name | Value Type | Default | Min | Max | Step | Unit | Interpolation |
|---|---|---|---|---|---|---|---|---|---|
| 20 | `visualizer.primaryColor` | Primary Color | `Color` | `#FFFFFF` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 21 | `visualizer.secondaryColor` | Secondary Color | `Color` | `#3B82F6` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 22 | `visualizer.size` | Size | `Float` | `0.42` | `0.05` | `2.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 23 | `visualizer.sensitivity` | Sensitivity | `Float` | `1.0` | `0.1` | `5.0` | `0.05` | — | Linear, CubicBezier, Hold |
| 24 | `visualizer.intensity` | Intensity | `Float` | `1.0` | `0.0` | `3.0` | `0.05` | — | Linear, CubicBezier, Hold |
| 25 | `visualizer.mirrored` | Mirrored | `Bool` | `false` | `0.0` | `1.0` | `1.0` | — | **Hold only** |

### 2.5 Effect Properties (12 — Filtered Strictly by `EffectKind`)

| # | `PropertyId` | Display Name | Effect Kind | Value Type | Default | Min | Max | Step | Unit | Interpolation |
|---|---|---|---|---|---|---|---|---|---|---|
| 26 | `effect.bassPulse.sensitivity` | Bass Sensitivity | `BassPulse` | `Float` | `1.2` | `0.1` | `5.0` | `0.05` | — | Linear, CubicBezier, Hold |
| 27 | `effect.bassPulse.intensity` | Bass Intensity | `BassPulse` | `Float` | `0.85` | `0.0` | `3.0` | `0.05` | — | Linear, CubicBezier, Hold |
| 28 | `effect.bassPulse.minScale` | Min Scale | `BassPulse` | `Float` | `1.0` | `0.5` | `2.0` | `0.01` | `x` | Linear, CubicBezier, Hold |
| 29 | `effect.bassPulse.maxScale` | Max Scale | `BassPulse` | `Float` | `1.08` | `0.5` | `3.0` | `0.01` | `x` | Linear, CubicBezier, Hold |
| 30 | `effect.beatFlash.intensity` | Flash Intensity | `BeatFlash` | `Float` | `0.35` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 31 | `effect.beatFlash.color` | Flash Color | `BeatFlash` | `Color` | `#FFFFFF` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 32 | `effect.beatFlash.blendMode` | Blend Mode | `BeatFlash` | `Enum` (`Add`, `Screen`, `Normal`) | `Add` | `0.0` | `2.0` | `1.0` | — | **Hold only** |
| 33 | `effect.glow.intensity` | Glow Intensity | `Glow` | `Float` | `0.85` | `0.0` | `3.0` | `0.05` | — | Linear, CubicBezier, Hold |
| 34 | `effect.glow.radius` | Glow Radius | `Glow` | `Float` | `6.0` | `1.0` | `32.0` | `0.5` | `px` | Linear, CubicBezier, Hold |
| 35 | `effect.glow.threshold` | Glow Threshold | `Glow` | `Float` | `0.35` | `0.0` | `0.98` | `0.01` | — | Linear, CubicBezier, Hold |
| 36 | `effect.vignette.intensity` | Vignette Intensity | `Vignette` | `Float` | `0.55` | `0.0` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |
| 37 | `effect.vignette.softness` | Vignette Softness | `Vignette` | `Float` | `0.55` | `0.05` | `1.0` | `0.01` | — | Linear, CubicBezier, Hold |

### 2.6 Explicitly Unsupported / Non-Animatable Cases
To prevent broken states or misleading UI, the following are explicitly excluded from keyframe animation in v2:
- **Audio Clips (`TrackType.Audio`):** `PropertyRegistry.GetSupportedProperties` returns `0` properties; the Inspector Animation bar is hidden. (Volume envelopes / audio automation remain post-MVP.)
- **Cross-Kind Effect Properties:** A `Glow` clip never exposes `BassPulse`, `BeatFlash`, or `Vignette` properties, nor Transform/Appearance properties.
- **Structural / Topology Fields:** `clip.assetId`, `clip.type`, `clip.timingBehavior`, `clip.endBehavior`, `clip.playbackSpeed`, `clip.fitMode`, `clip.crop`, `effect.kind`, `effect.targeting`, `visualizer.style`, `visualizer.barCount`, `visualizer.frequencyBand`, `text.content`, `text.fontFamily`, `text.fontWeight`, and `text.alignment`.

---

## 3. `project.json` v2 Schema & Forward Compatibility

### Example Clip Animation Block (`schemaVersion: 2`)
```json
{
  "schemaVersion": 2,
  "tracks": [
    {
      "id": "track_image_01",
      "type": "Image",
      "clips": [
        {
          "id": "clip_hero",
          "type": "Image",
          "startUs": 0,
          "durationUs": 10000000,
          "animation": {
            "tracks": [
              {
                "id": "trk_3a1f9c02b1e4",
                "propertyId": "transform.position",
                "valueType": "Vector2",
                "extrapolationBefore": "Hold",
                "extrapolationAfter": "Hold",
                "keyframes": [
                  {
                    "id": "kf_8e2d7a41c09b",
                    "timeUs": 0,
                    "value": { "type": "Vector2", "x": 0.25, "y": 0.5 },
                    "interpolation": "CubicBezier",
                    "easing": { "preset": "CustomBezier", "x1": 0.2, "y1": 0.0, "x2": 0.4, "y2": 1.35 }
                  },
                  {
                    "id": "kf_4f9b1c20d7e3",
                    "timeUs": 1500000,
                    "value": { "type": "Vector2", "x": 0.75, "y": 0.5 },
                    "interpolation": "Linear",
                    "easing": { "preset": "Linear", "x1": 0.0, "y1": 0.0, "x2": 1.0, "y2": 1.0 }
                  }
                ]
              }
            ]
          }
        }
      ]
    }
  ]
}
```

### Forward Compatibility
All five animation model classes carry extension bags:
- **C#:** `[JsonExtensionData] public Dictionary<string, JsonElement>? ExtensionData { get; set; }` on `ClipAnimation`, `AnimationTrack`, `Keyframe`, `AnimationValue`, and `EasingDefinition` (deep-cloned across undo snapshots via `Clone()`).
- **Rust:** `#[serde(default, flatten)] pub extra: BTreeMap<String, serde_json::Value>` on the matching structs in `wavestudio-core`.

Unknown future properties (e.g., spring parameters, custom tangent flags, metadata tags) round-trip through deserialize -> clone -> serialize without silent data loss. Future major schema versions (`schemaVersion > 2`) are still rejected safely by `ProjectMigrator` with `SCHEMA_VERSION_UNSUPPORTED` without touching the file on disk.

---

## 4. Schema v1 -> v2 Migration (`V1ToV2AnimationMigration`)

`ProjectMigrator` executes `V1ToV2AnimationMigration` automatically when opening any `schemaVersion: 1` project (after invoking the pre-migration backup callback):

1. **Vector2 Merging (`transform.position`, `transform.scale`):** Unions all timestamps from legacy `transform.x`/`y` (and `scale`/`scaleY`), evaluating each axis at merged timestamps so staggered X/Y keyframes migrate losslessly into a unified `Vector2` track.
2. **Scalar Tracks:** Translates legacy `ModulatedFloat.keyframes` on `transform.rotation`, `transform.opacity`, `visualizer.sensitivity`, `visualizer.intensity`, `effect.bassPulse.{sensitivity,intensity,minScale,maxScale}`, `effect.beatFlash.flashIntensity`, `effect.glow.intensity`, and `effect.vignette.intensity`.
3. **Easing Segment Remapping:** Legacy v1 stored easing on the destination keyframe `i+1`; v2 stores outgoing easing on the source keyframe `i`. `V1ToV2AnimationMigration` shifts easing references cleanly from `i+1` -> `i` and maps `EasingKind` (`Linear`, `EaseIn`, `EaseOut`, `EaseInOut`) to `InterpolationMode` + `EasingDefinition`.
4. **Non-Destructive Preservation:** Existing static values and `ModulatedFloat.modulations` arrays are preserved verbatim so audio-reactive bindings keep working identically after migration.
