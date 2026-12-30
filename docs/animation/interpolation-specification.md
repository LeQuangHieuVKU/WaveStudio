# WaveStudio Animation Interpolation & Evaluation Specification

- **Goal:** Deterministic, frame-rate-independent, scrub-invariant evaluation shared identically between:
  - **C# Domain Evaluator:** `src/WaveStudio.Core/Animation/AnimationEvaluator.cs`
  - **Rust Native Compositor & Export Evaluator:** `native/crates/wavestudio-core/src/animation.rs` & `native/crates/wavestudio-render/src/lib.rs`

---

## 1. Track Evaluation Pipeline

Given a sorted `AnimationTrack` with keyframes $K_0, K_1, \dots, K_{n-1}$ at integer microsecond timestamps $t_0 \le t_1 \le \dots \le t_{n-1}$ and query timestamp $t \in \mathbb{Z}_{\ge 0}$:

1. **Empty / Singleton Fast Paths:**
   - If $n = 0$, return static `fallback`.
   - If $n = 1$, return $K_0.\text{Value}$.
2. **Extrapolation Mapping** (for $t < t_0$ using `ExtrapolationBefore`, or $t > t_{n-1}$ using `ExtrapolationAfter`):
   Let $S = t_{n-1} - t_0$. If $S \le 0$, return $K_0$ if $t < t_0$ else $K_{n-1}$.
   - **`Hold`:** Clamp directly to $K_0.\text{Value}$ (before) or $K_{n-1}.\text{Value}$ (after).
   - **`Loop`:** Euclidean modulo wrap into $[t_0, t_{n-1})$:
     $$t' = t_0 + ((t - t_0) \bmod S)$$
     where negative remainders are shifted by $+S$ (`rem_euclid` in Rust, `rem < 0 ? rem + span : rem` in C#).
   - **`PingPong`:** Mirror wrap with period $P = 2S$:
     $$c = ((t - t_0) \bmod 2S)$$
     $$t' = \begin{cases} t_0 + c & \text{if } c \le S \\ t_{n-1} - (c - S) & \text{if } c > S \end{cases}$$
3. **Segment Lookup ($O(\log n)$ Binary Search):**
   Find the first index $r$ such that $K_r.\text{TimeUs} > t'$, and let $a = K_{r-1}$, $b = K_r$.
   - If $t' = a.\text{TimeUs}$, return $a.\text{Value}$ directly (zero allocation).
   - If $t' = b.\text{TimeUs}$, return $b.\text{Value}$ directly (zero allocation).
4. **Discrete & Hold Short-Circuit:**
   - If `ValueType` is `Bool` or `Enum`, **always return $a.\text{Value}$** (step semantics regardless of `InterpolationMode`).
   - If `a.Interpolation == Hold` or `a.Easing.Preset == Hold`, return $a.\text{Value}$.
5. **Normalized Segment Progress:**
   $$u = \frac{t' - a.\text{TimeUs}}{b.\text{TimeUs} - a.\text{TimeUs}} \in [0, 1]$$
   Compute eased progress $e = \text{EvaluateEasing}(u, a.\text{Interpolation}, a.\text{Easing})$ and interpolate $a.\text{Value} \to b.\text{Value}$ by $e$.

---

## 2. Easing & Cubic Bezier Solver

### Standard Control Points
| Preset | `InterpolationMode` | `(x1, y1, x2, y2)` | Behavior at `u = 0.5` |
|---|---|---|---|
| `Linear` | `Linear` | `(0.00, 0.00, 1.00, 1.00)` | `0.5000` |
| `EaseIn` | `CubicBezier` | `(0.42, 0.00, 1.00, 1.00)` | `~0.3154` (slow start) |
| `EaseOut` | `CubicBezier` | `(0.00, 0.00, 0.58, 1.00)` | `~0.6846` (fast start) |
| `EaseInOut` | `CubicBezier` | `(0.42, 0.00, 0.58, 1.00)` | `0.5000` (symmetric S-curve) |
| `CustomBezier` | `CubicBezier` | `x1,x2 ∈ [0,1]`, `y1,y2 ∈ [-2,3]` | Supports overshoot `> 1` & undershoot `< 0` |
| `Hold` | `Hold` | Step function | `0.0` for `u < 1`, `1.0` at `u = 1` |

### Parametric Curve Equations (`f64` / IEEE-754 double)
With fixed endpoints $P_0 = (0, 0)$ and $P_3 = (1, 1)$:
$$x(s) = ((a_x s + b_x) s + c_x) s, \quad y(s) = ((a_y s + b_y) s + c_y) s$$
where:
- $c_x = 3 x_1$, $b_x = 3(x_2 - x_1) - c_x$, $a_x = 1 - c_x - b_x$
- $c_y = 3 y_1$, $b_y = 3(y_2 - y_1) - c_y$, $a_y = 1 - c_y - b_y$
- Derivative: $x'(s) = (3 a_x s + 2 b_x) s + c_x$

### Root-Finding Algorithm (`x(s) = u`)
1. **Boundary & Identity Short-Circuits:**
   - $u \le 0 \Rightarrow 0.0$; $u \ge 1 \Rightarrow 1.0$.
   - If $|x_1 - y_1| < 10^{-12}$ and $|x_2 - y_2| < 10^{-12} \Rightarrow u$.
2. **Newton-Raphson Fast Path (up to 8 iterations):**
   Starting at $s = u$, iterate $s_{k+1} = s_k - \frac{x(s_k) - u}{x'(s_k)}$ until $|x(s) - u| < 10^{-7}$. Abort to bisection if slope $|x'(s)|$ approaches zero or leaves $[0, 1]$.
3. **Monotonic Bisection Fallback:**
   Because $x_1, x_2 \in [0, 1]$, $x(s)$ is guaranteed monotonically non-decreasing on $[0, 1]$. Bisect $[0, 1]$ until $|x(s) - u| < 10^{-7}$ or interval width $< 10^{-7}$ (C#: max 64 iterations; Rust: max 48 iterations, interval $< 10^{-9}$).
4. Return $y(s)$ (intentionally **unclamped** so `y1 < 0` or `y2 > 1` produces smooth elastic overshoot).

---

## 3. Type-Specific Interpolation

### 3.1 Float
$$v = a + (b - a) \cdot e$$

### 3.2 Vector2 (`transform.position`, `transform.scale`, `transform.anchor`, `transform.skew`)
Component-wise interpolation sharing the segment's eased progress $e$:
$$(v_x, v_y) = \bigl(a_x + (b_x - a_x) \cdot e,\; a_y + (b_y - a_y) \cdot e\bigr)$$

### 3.3 Color (IEC 61966-2-1 Linear-Light RGB + Linear Alpha)
Naive sRGB channel lerping darkens midpoints (e.g., red `#FF0000` to green `#00FF00` produces muddy `#808000`). WaveStudio interpolates RGB channels in **linear-light space** in both C# and Rust:

1. Convert normalized sRGB channels $c \in [0, 1]$ to linear light:
   $$\text{srgb\_to\_linear}(c) = \begin{cases} c / 12.92 & c \le 0.04045 \\ \left(\frac{c + 0.055}{1.055}\right)^{2.4} & c > 0.04045 \end{cases}$$
2. Lerp each RGB component in linear light and clamp to $[0, 1]$:
   $$c_{\text{lin}} = \text{clamp}\bigl(a_{\text{lin}} + (b_{\text{lin}} - a_{\text{lin}}) \cdot e,\; 0,\; 1\bigr)$$
3. Convert back to sRGB:
   $$\text{linear\_to\_srgb}(c) = \begin{cases} 12.92 \cdot c & c \le 0.0031308 \\ 1.055 \cdot c^{1/2.4} - 0.055 & c > 0.0031308 \end{cases}$$
4. Lerp alpha directly in linear $[0, 1]$ space: $\alpha = \text{clamp}(\alpha_a + (\alpha_b - \alpha_a) \cdot e, 0, 1)$.
5. Quantize to 8-bit channels with round-half-away-from-zero (`MidpointRounding.AwayFromZero` in C#, `f64::round` in Rust). Format as `#RRGGBBAA` whenever $\alpha < 255$ or either endpoint carried an explicit alpha channel; otherwise `#RRGGBB`.

**Worked Example:** `#FF0000` $\to$ `#00FF00` at $e = 0.5$:
- Linear midpoint: $(0.5, 0.5, 0.0)$.
- sRGB conversion: $1.055 \times 0.5^{1/2.4} - 0.055 = 0.735357 \implies \text{round}(187.516) = 188 = \texttt{0xBC}$.
- Result in both C# and Rust: **`#BCBC00`** (luminous yellow, matching physical light blending).
- Alpha example: `#FFFFFF00` $\to$ `#FF0000FF` at $e = 0.5 \implies$ **`#FFBCBC80`**.

### 3.4 Bool & Enum
Always step/hold: value remains $a$ for all $t \in [a.\text{TimeUs}, b.\text{TimeUs})$ and switches cleanly to $b$ at $t = b.\text{TimeUs}$.

---

## 4. Canonical Composition Order (Static -> Keyframe -> Audio Modulation)

Every property evaluation obeys the exact 3-stage precedence pipeline in both C# and Rust:

```
1. Static Base Value      (from clip.Transform / clip.ImageFilter / clip.Text / clip.Visualizer / clip.Effect)
        │
        ▼  (overridden when clip.Animation track exists with >= 1 keyframe;
            or falls back to legacy ModulatedFloat.Keyframes if present)
2. Keyframe Value         (AnimationEvaluator.EvaluateTrack at ClipLocalUs)
        │
        ▼  (for ModulatedFloat-backed numeric properties)
3. Audio Modulation       (additive signal * Amount across AudioBass, AudioMid, AudioTreble,
                           FullSpectrum, Beat; clamped to [Min, Max] when bounds are configured)
```

This ensures:
- Adding keyframes overrides the static base value without losing audio reactivity.
- Audio modulation (`Bass`, `Mid`, `Treble`, `FullSpectrum`, `Beat`) layers cleanly on top of animated keyframe curves.
- Clearing a property track immediately falls back to its preserved static base value + audio modulation.

---

## 5. Preview == Export Determinism Guarantee

- Offline export (`wavestudio-export`) and real-time preview (`ws_preview_render_frame`) invoke the **exact same `UnifiedCompositor`** (`render_preview_frame` and `render_export_frame`) and the **exact same `wavestudio_core::animation::AnimationEvaluator`**.
- Evaluation depends strictly on integer `TimeUs` and deterministic `FrameAudioState`—never on wall-clock delta-time or previous frame state—guaranteeing bit-exact pixel parity across forward playback, arbitrary timeline scrubbing, and offline MP4 rendering.
