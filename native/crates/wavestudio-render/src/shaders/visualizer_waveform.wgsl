struct WaveformUniforms {
    // (width, height, center_x_norm, center_y_norm)
    canvas_and_pos: vec4<f32>,
    // (region_w_px, region_h_px, line_thickness_px, amplitude)
    geom: vec4<f32>,
    // (opacity, mirrored_flag, sample_count, intensity)
    style_params: vec4<f32>,
    primary_color: vec4<f32>,
    secondary_color: vec4<f32>,
    // 128 signed time-domain PCM samples in [-1.0, 1.0] packed into 32 vec4s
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
    let amp = max(u.geom.w, 0.1) * max(u.style_params.w, 0.0);
    let opacity = clamp(u.style_params.x, 0.0, 1.0);
    let mirrored = u.style_params.y > 0.5;
    let count = clamp(u.style_params.z, 2.0, 128.0);

    let px = vec2<f32>(in.uv.x * width, in.uv.y * height);
    let local = px - center_px;

    let half_w = region_w * 0.5;
    let half_h = region_h * 0.5;
    if (abs(local.x) > half_w + line_thick || abs(local.y) > half_h + line_thick) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let x_norm = clamp((local.x + half_w) / region_w, 0.0, 1.0);
    let f_idx = x_norm * (count - 1.0);
    let i0 = min(u32(floor(f_idx)), u32(count) - 2u);
    let i1 = i0 + 1u;
    let frac = f_idx - f32(i0);

    let s0 = clamp(sample_at(i0) * amp, -1.0, 1.0);
    let s1 = clamp(sample_at(i1) * amp, -1.0, 1.0);
    let y0 = -s0 * half_h;
    let y1 = -s1 * half_h;

    let x0 = (f32(i0) / (count - 1.0) - 0.5) * region_w;
    let x1 = (f32(i1) / (count - 1.0) - 0.5) * region_w;

    var cov = 0.0;
    if (mirrored) {
        let env = abs(mix(s0, s1, frac)) * half_h;
        let ribbon_sdf = abs(local.y) - max(env, line_thick * 0.5);
        cov = 1.0 - smoothstep(-0.75, 0.75, ribbon_sdf);
    } else {
        let seg_d = dist_to_segment(local, vec2<f32>(x0, y0), vec2<f32>(x1, y1));
        cov = 1.0 - smoothstep(-0.75, 0.75, seg_d - line_thick * 0.5);
    }

    if (cov <= 0.001) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let t_color = clamp(abs(local.y) / max(half_h, 1.0), 0.0, 1.0);
    let rgb = mix(u.primary_color.rgb, u.secondary_color.rgb, t_color);
    return vec4<f32>(rgb, cov * opacity);
}
