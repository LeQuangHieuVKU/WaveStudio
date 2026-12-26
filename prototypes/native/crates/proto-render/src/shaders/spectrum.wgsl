struct SpectrumUniforms {
    // (width, height, time_sec, bass_energy)
    params: vec4<f32>,
    // 64 deterministic bar magnitudes in [0.06, 1.0], packed into 16 vec4s
    bars: array<vec4<f32>, 16>,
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
    let vec_idx = index / 4u;
    let comp = index % 4u;
    let v = u.bars[vec_idx];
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
    let width = max(u.params.x, 1.0);
    let height = max(u.params.y, 1.0);
    let bass = u.params.w;

    var rgb = vec3<f32>(0.0, 0.0, 0.0);

    // Spectrum region occupies x in [0.06, 0.94], y in [0.30, 0.86],
    // leaving upper [0.0, 0.24] clear for the short-edge-scaled text label.
    let x_min = 0.06;
    let x_max = 0.94;
    let y_top = 0.30;
    let y_base = 0.86;
    let region_w = x_max - x_min;
    let region_h = y_base - y_top;

    // Subtle crisp baseline across spectrum width.
    let base_dist_px = abs(in.uv.y - (y_base + 0.008)) * height;
    if (in.uv.x >= x_min && in.uv.x <= x_max && base_dist_px <= 1.25) {
        let line_alpha = 1.0 - smoothstep(0.4, 1.25, base_dist_px);
        rgb = mix(rgb, vec3<f32>(0.22, 0.28, 0.38), line_alpha);
    }

    if (in.uv.x >= x_min && in.uv.x < x_max && in.uv.y >= y_top && in.uv.y <= y_base) {
        let local_x = (in.uv.x - x_min) / region_w;
        let bar_f = local_x * 64.0;
        let bar_idx = min(u32(bar_f), 63u);
        let cell_u = fract(bar_f);

        let mag = clamp(bar_magnitude(bar_idx), 0.04, 1.0);
        let cell_w_px = (region_w * width) / 64.0;
        let bar_w_px = max(cell_w_px * 0.72, 1.5);
        let bar_h_px = max(mag * region_h * height, 2.0);

        let px_x = (cell_u - 0.5) * cell_w_px;
        let y_from_base_px = (y_base - in.uv.y) * height;
        let px_y = y_from_base_px - bar_h_px * 0.5;

        let half_size = vec2<f32>(bar_w_px * 0.5, bar_h_px * 0.5);
        let corner_r = min(bar_w_px * 0.28, 4.0);
        let sdf = rounded_box_sdf(vec2<f32>(px_x, px_y), half_size, corner_r);
        let alpha = 1.0 - smoothstep(-0.75, 0.75, sdf);

        if (alpha > 0.001) {
            let t_vert = clamp(y_from_base_px / max(region_h * height, 1.0), 0.0, 1.0);
            let t_freq = f32(bar_idx) / 63.0;

            // Studio accent palette with strong R/B channel separation (#3B82F6 -> #8B5CF6 -> #EC4899)
            let col_low = vec3<f32>(0.231, 0.510, 0.965);
            let col_mid = vec3<f32>(0.545, 0.361, 0.965);
            let col_hi = vec3<f32>(0.925, 0.282, 0.600);

            var bar_col: vec3<f32>;
            if (t_vert < 0.5) {
                bar_col = mix(col_low, col_mid, t_vert * 2.0);
            } else {
                bar_col = mix(col_mid, col_hi, (t_vert - 0.5) * 2.0);
            }

            // Slight horizontal spectral tint + bass energy lift
            bar_col = mix(bar_col, vec3<f32>(0.18, 0.78, 0.85), (1.0 - t_vert) * t_freq * 0.25);
            bar_col = clamp(bar_col * (0.88 + 0.22 * bass), vec3<f32>(0.0), vec3<f32>(1.0));

            rgb = mix(rgb, bar_col, alpha);
        }
    }

    return vec4<f32>(rgb, 1.0);
}
