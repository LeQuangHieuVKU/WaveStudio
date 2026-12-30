struct SpectrumUniforms {
    // (width, height, center_x_norm, center_y_norm)
    canvas_and_pos: vec4<f32>,
    // (region_w_px, region_h_px, bar_count, bar_gap_px)
    geom: vec4<f32>,
    // (corner_radius_px, opacity, mirrored_flag, intensity)
    style_params: vec4<f32>,
    primary_color: vec4<f32>,
    secondary_color: vec4<f32>,
    // Up to 128 normalized bar magnitudes packed into 32 vec4s
    bars: array<vec4<f32>, 32>,
};

@group(0) @binding(0)
var<uniform> u: SpectrumUniforms;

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

fn bar_magnitude(index: u32) -> f32 {
    let clamped = min(index, 127u);
    let v = u.bars[clamped / 4u];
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

fn rounded_box_sdf(p: vec2<f32>, half_size: vec2<f32>, radius: f32) -> f32 {
    let r = min(radius, min(half_size.x, half_size.y));
    let q = abs(p) - (half_size - vec2<f32>(r, r));
    return length(max(q, vec2<f32>(0.0))) + min(max(q.x, q.y), 0.0) - r;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let width = max(u.canvas_and_pos.x, 1.0);
    let height = max(u.canvas_and_pos.y, 1.0);
    let center_px = vec2<f32>(u.canvas_and_pos.z * width, u.canvas_and_pos.w * height);
    let region_w = max(u.geom.x, 4.0);
    let region_h = max(u.geom.y, 4.0);
    let bar_count = clamp(u.geom.z, 1.0, 128.0);
    let bar_gap = max(u.geom.w, 0.0);
    let corner_r = max(u.style_params.x, 0.0);
    let opacity = clamp(u.style_params.y, 0.0, 1.0);
    let mode_flags = u32(round(max(u.style_params.z, 0.0)));
    let mirrored = (mode_flags & 1u) != 0u;
    let hollow = (mode_flags & 2u) != 0u;
    let intensity = max(u.style_params.w, 0.0);

    let px = vec2<f32>(in.uv.x * width, in.uv.y * height);
    let local = px - center_px;

    let half_w = region_w * 0.5;
    let half_h = region_h * 0.5;
    if (abs(local.x) > half_w || abs(local.y) > half_h) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let x_norm = (local.x + half_w) / region_w;
    let bar_f = x_norm * bar_count;
    let bar_idx = min(u32(bar_f), u32(bar_count) - 1u);
    let cell_u = fract(bar_f);
    let cell_w = region_w / bar_count;
    let bar_w = max(cell_w - bar_gap, 1.5);

    let mag = clamp(bar_magnitude(bar_idx) * intensity, 0.02, 1.0);
    let bar_h = max(mag * region_h, 3.0);

    let cell_x = (cell_u - 0.5) * cell_w;
    var bar_y: f32;
    var t_vert: f32;
    if (mirrored) {
        bar_y = local.y;
        t_vert = clamp(abs(local.y) / max(half_h, 1.0), 0.0, 1.0);
    } else {
        // Grow upward from bottom baseline (local.y == +half_h)
        let y_from_base = half_h - local.y;
        bar_y = y_from_base - bar_h * 0.5;
        t_vert = clamp(y_from_base / max(region_h, 1.0), 0.0, 1.0);
    }

    let sdf = rounded_box_sdf(vec2<f32>(cell_x, bar_y), vec2<f32>(bar_w * 0.5, bar_h * 0.5), corner_r);
    var cov: f32;
    if (hollow) {
        let stroke_w = clamp(bar_w * 0.22, 1.25, 2.0);
        cov = 1.0 - smoothstep(-0.65, 0.65, abs(sdf + stroke_w * 0.5) - stroke_w * 0.5);
    } else {
        cov = 1.0 - smoothstep(-0.75, 0.75, sdf);
    }
    if (cov <= 0.001) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let rgb = mix(u.primary_color.rgb, u.secondary_color.rgb, t_vert);
    return vec4<f32>(rgb, cov * opacity);
}
