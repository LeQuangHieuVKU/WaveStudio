struct WaveformUniforms {
    // (width, height, center_x_norm, center_y_norm)
    canvas_and_pos: vec4<f32>,
    // (region_w_px, region_h_px, line_thickness_px, amplitude)
    geom: vec4<f32>,
    // (opacity, mirrored_flag, sample_count, intensity)
    style_params: vec4<f32>,
    primary_color: vec4<f32>,
    secondary_color: vec4<f32>,
    // 128 samples packed into 32 vec4s (either signed PCM [-1,1] or smoothed spectrum [0,1])
    samples: array<vec4<f32>, 32>,
};

@group(0) @binding(0)
var<uniform> u: WaveformUniforms;

struct VsOut {
    @builtin(position) clip_pos: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    var pos = array<vec2<f32>, 3>(
        vec2<f32>(-1.0, -3.0),
        vec2<f32>(-1.0,  1.0),
        vec2<f32>( 3.0,  1.0),
    );
    let p = pos[vid];
    var out: VsOut;
    out.clip_pos = vec4<f32>(p, 0.0, 1.0);
    out.uv = vec2<f32>(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    return out;
}

fn sample_at(index: u32) -> f32 {
    let clamped = min(index, 127u);
    let v = u.samples[clamped / 4u];
    let comp = clamped % 4u;
    if (comp == 0u) {
        return v.x;
    } else if (comp == 1u) {
        return v.y;
    } else if (comp == 2u) {
        return v.z;
    }
    return v.w;
}

fn dist_to_segment(p: vec2<f32>, a: vec2<f32>, b: vec2<f32>) -> f32 {
    let pa = p - a;
    let ba = b - a;
    let denom = max(dot(ba, ba), 1e-6);
    let h = clamp(dot(pa, ba) / denom, 0.0, 1.0);
    return length(pa - ba * h);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let width = max(u.canvas_and_pos.x, 1.0);
    let height = max(u.canvas_and_pos.y, 1.0);
    let center_px = vec2<f32>(u.canvas_and_pos.z * width, u.canvas_and_pos.w * height);

    let region_w = max(u.geom.x, 8.0);
    let region_h = max(u.geom.y, 8.0);
    let line_thick = max(u.geom.z, 1.5);
    let glow_r = line_thick * 3.4;
    let amp = max(u.geom.w, 0.1) * max(u.style_params.w, 0.0);
    let opacity = clamp(u.style_params.x, 0.0, 1.0);
    let mode_flags = u32(round(max(u.style_params.y, 0.0)));
    let mirrored = (mode_flags & 1u) != 0u;
    let filled = (mode_flags & 2u) != 0u;
    let count = clamp(u.style_params.z, 2.0, 128.0);

    let px = vec2<f32>(in.uv.x * width, in.uv.y * height);
    let local = px - center_px;

    let half_w = region_w * 0.5;
    let half_h = region_h * 0.5;
    if (abs(local.x) > half_w + glow_r || abs(local.y) > half_h + glow_r) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let x_norm = clamp((local.x + half_w) / region_w, 0.0, 1.0);
    let f_idx = x_norm * (count - 1.0);
    let base_i = u32(floor(f_idx));
    let max_seg = u32(count) - 2u;

    if (filled) {
        // Avee Segment1=Line (Segment2=None): filled glowing mountain wave anchored flush to bottom (+half_h)
        let frac = fract(f_idx);
        let i0 = min(base_i, u32(count) - 1u);
        let i1 = min(i0 + 1u, u32(count) - 1u);
        let s_val = mix(sample_at(i0), sample_at(i1), frac);
        let h_px = clamp(abs(s_val) * amp, 0.025, 1.0) * region_h;
        let curve_y = half_h - h_px;
        let dist_above = curve_y - local.y;
        let fill_cov = smoothstep(1.2, -1.2, dist_above) * step(local.y, half_h + 0.5);
        let glow_cov = select(
            0.0,
            exp(-(dist_above * dist_above) / max(glow_r * glow_r * 1.4, 8.0)) * 0.55,
            dist_above > 0.0 && local.y <= half_h + 0.5
        );
        let alpha = clamp(max(fill_cov, glow_cov), 0.0, 1.0) * opacity;
        if (alpha <= 0.002) {
            return vec4<f32>(0.0, 0.0, 0.0, 0.0);
        }
        let t_color = clamp((half_h - local.y) / max(region_h, 1.0), 0.0, 1.0);
        let rgb = mix(u.primary_color.rgb, u.secondary_color.rgb, t_color);
        return vec4<f32>(rgb, alpha);
    }

    // Evaluate 3 neighboring segments so steep slopes never clip or show corner gaps
    let seg_start = select(base_i - 1u, 0u, base_i == 0u);
    let seg_end = min(base_i + 1u, max_seg);

    var min_d = 1e6;
    for (var s: u32 = seg_start; s <= seg_end; s = s + 1u) {
        let s0 = clamp(sample_at(s) * amp, -1.0, 1.0);
        let s1 = clamp(sample_at(s + 1u) * amp, -1.0, 1.0);
        let x0 = (f32(s) / (count - 1.0) - 0.5) * region_w;
        let x1 = (f32(s + 1u) / (count - 1.0) - 0.5) * region_w;

        if (mirrored) {
            let h0 = abs(s0) * half_h;
            let h1 = abs(s1) * half_h;
            let d_top = dist_to_segment(local, vec2<f32>(x0, -h0), vec2<f32>(x1, -h1));
            let d_bot = dist_to_segment(local, vec2<f32>(x0,  h0), vec2<f32>(x1,  h1));
            min_d = min(min_d, min(d_top, d_bot));
        } else {
            let y0 = -s0 * half_h;
            let y1 = -s1 * half_h;
            min_d = min(min_d, dist_to_segment(local, vec2<f32>(x0, y0), vec2<f32>(x1, y1)));
        }
    }

    // Crisp luminous core + soft Avee/AE neon halo
    let core = 1.0 - smoothstep(-0.65, 0.85, min_d - line_thick * 0.5);
    let halo = exp(-(min_d * min_d) / max(glow_r * glow_r * 0.55, 2.0)) * 0.42;
    let alpha = clamp(max(core, halo), 0.0, 1.0) * opacity;

    if (alpha <= 0.002) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let t_color = clamp(abs(local.y) / max(half_h, 1.0), 0.0, 1.0);
    let rgb = mix(u.primary_color.rgb, u.secondary_color.rgb, t_color);
    return vec4<f32>(rgb, alpha);
}
