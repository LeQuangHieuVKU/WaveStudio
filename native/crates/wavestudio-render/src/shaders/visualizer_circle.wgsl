struct CircleUniforms {
    // (width, height, center_x_norm, center_y_norm)
    canvas_and_pos: vec4<f32>,
    // (inner_radius_px, max_bar_len_px, bar_count, bar_thickness_px)
    geom: vec4<f32>,
    // (opacity, mirrored_flag, intensity, ring_thickness_px)
    style_params: vec4<f32>,
    primary_color: vec4<f32>,
    secondary_color: vec4<f32>,
    bars: array<vec4<f32>, 32>,
};

@group(0) @binding(0)
var<uniform> u: CircleUniforms;

struct VsOut {
    @builtin(position) clip_pos: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

const TAU: f32 = 6.28318530718;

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

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let width = max(u.canvas_and_pos.x, 1.0);
    let height = max(u.canvas_and_pos.y, 1.0);
    let center_px = vec2<f32>(u.canvas_and_pos.z * width, u.canvas_and_pos.w * height);

    let inner_r = max(u.geom.x, 8.0);
    let max_bar_len = max(u.geom.y, 4.0);
    let bar_count = clamp(u.geom.z, 4.0, 128.0);
    let bar_thickness = max(u.geom.w, 1.5);
    let opacity = clamp(u.style_params.x, 0.0, 1.0);
    let mirrored = u.style_params.y > 0.5;
    let intensity = max(u.style_params.z, 0.0);
    let ring_thick = max(u.style_params.w, 1.5);

    let px = vec2<f32>(in.uv.x * width, in.uv.y * height);
    let d = px - center_px;
    let dist = length(d);

    if (dist > inner_r + max_bar_len + 4.0) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    // Crisp inner base ring SDF
    let ring_sdf = abs(dist - inner_r) - ring_thick * 0.5;
    let ring_cov = 1.0 - smoothstep(-0.75, 0.75, ring_sdf);

    // Polar sector for radial bar
    var angle = atan2(d.y, d.x);
    if (angle < 0.0) {
        angle += TAU;
    }
    let sector_angle = TAU / bar_count;
    let bar_f = angle / sector_angle;
    let bar_idx = min(u32(bar_f), u32(bar_count) - 1u);
    let bar_center_angle = (f32(bar_idx) + 0.5) * sector_angle;
    let delta_angle = angle - bar_center_angle;

    // Perpendicular distance to bar axis in pixels
    let perp_px = abs(sin(delta_angle)) * dist;
    let mag = clamp(bar_magnitude(bar_idx) * intensity, 0.04, 1.0);
    let bar_len = max(mag * max_bar_len, 2.0);

    var r_min = inner_r;
    var r_max = inner_r + bar_len;
    if (mirrored) {
        r_min = max(inner_r - bar_len * 0.45, 2.0);
        r_max = inner_r + bar_len * 0.75;
    }

    let radial_center = 0.5 * (r_min + r_max);
    let radial_half = 0.5 * (r_max - r_min);
    let radial_sdf = abs(dist - radial_center) - radial_half;
    let tang_sdf = perp_px - bar_thickness * 0.5;
    let bar_sdf = max(radial_sdf, tang_sdf);
    let bar_cov = 1.0 - smoothstep(-0.75, 0.75, bar_sdf);

    let cov = max(ring_cov, bar_cov);
    if (cov <= 0.001) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }

    let t_rad = clamp((dist - inner_r) / max(max_bar_len, 1.0), 0.0, 1.0);
    let rgb = mix(u.primary_color.rgb, u.secondary_color.rgb, t_rad);
    return vec4<f32>(rgb, cov * opacity);
}
