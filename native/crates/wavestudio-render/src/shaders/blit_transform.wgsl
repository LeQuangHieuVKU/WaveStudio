struct BlitTransformUniforms {
    // 2D affine quad in normalized target canvas coords [0..1]:
    // p(c) = affine_a.xy + c.x * affine_a.zw + c.y * affine_b.xy
    // affine_a: (origin_x, origin_y, ux, uy)
    // affine_b: (vx, vy, hue_radians, _pad)
    affine_a: vec4<f32>,
    affine_b: vec4<f32>,
    // Source UV crop rect: (u0, v0, u1, v1) in [0..1]
    uv_rect: vec4<f32>,
    // (opacity, premultiplied_source, _pad0, _pad1)
    params: vec4<f32>,
    // Image Designer: (brightness, contrast, saturation, circular_mask)
    filter_a: vec4<f32>,
    // Image Designer: (blur_px, inv_tex_w, inv_tex_h, black_key_alpha)
    filter_b: vec4<f32>,
    // Tint color RGBA in [0..1]: rgb = mix(rgb, tint_color.rgb, tint_color.a)
    tint_color: vec4<f32>,
};

@group(0) @binding(0)
var src_tex: texture_2d<f32>;

@group(0) @binding(1)
var src_sampler: sampler;

@group(0) @binding(2)
var<uniform> u: BlitTransformUniforms;

struct VsOut {
    @builtin(position) clip_pos: vec4<f32>,
    @location(0) tex_uv: vec2<f32>,
    @location(1) local_uv: vec2<f32>,
};

fn rotate_hue(rgb: vec3<f32>, angle_rad: f32) -> vec3<f32> {
    // Rodrigues rotation around neutral gray axis k = (1, 1, 1) / sqrt(3)
    let k = vec3<f32>(0.577350269, 0.577350269, 0.577350269);
    let cos_a = cos(angle_rad);
    let sin_a = sin(angle_rad);
    let rotated = rgb * cos_a + cross(k, rgb) * sin_a + k * dot(k, rgb) * (1.0 - cos_a);
    return clamp(rotated, vec3<f32>(0.0), vec3<f32>(1.0));
}

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0),
        vec2<f32>(1.0, 0.0),
        vec2<f32>(0.0, 1.0),
        vec2<f32>(1.0, 0.0),
        vec2<f32>(1.0, 1.0),
        vec2<f32>(0.0, 1.0),
    );
    let c = corners[vid];
    let p = u.affine_a.xy + c.x * u.affine_a.zw + c.y * u.affine_b.xy;

    var out: VsOut;
    out.clip_pos = vec4<f32>(p.x * 2.0 - 1.0, 1.0 - p.y * 2.0, 0.0, 1.0);
    out.tex_uv = vec2<f32>(
        mix(u.uv_rect.x, u.uv_rect.z, c.x),
        mix(u.uv_rect.y, u.uv_rect.w, c.y),
    );
    out.local_uv = c;
    return out;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    var sampled = textureSample(src_tex, src_sampler, in.tex_uv);

    let blur_px = u.filter_b.x;
    if (blur_px > 0.1) {
        let step_uv = vec2<f32>(u.filter_b.y, u.filter_b.z) * blur_px;
        let uv_min = vec2<f32>(u.uv_rect.x, u.uv_rect.y);
        let uv_max = vec2<f32>(u.uv_rect.z, u.uv_rect.w);
        var acc = sampled * 0.25;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv + vec2<f32>(step_uv.x, 0.0), uv_min, uv_max)) * 0.125;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv - vec2<f32>(step_uv.x, 0.0), uv_min, uv_max)) * 0.125;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv + vec2<f32>(0.0, step_uv.y), uv_min, uv_max)) * 0.125;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv - vec2<f32>(0.0, step_uv.y), uv_min, uv_max)) * 0.125;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv + step_uv, uv_min, uv_max)) * 0.0625;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv - step_uv, uv_min, uv_max)) * 0.0625;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv + vec2<f32>(step_uv.x, -step_uv.y), uv_min, uv_max)) * 0.0625;
        acc += textureSample(src_tex, src_sampler, clamp(in.tex_uv + vec2<f32>(-step_uv.x, step_uv.y), uv_min, uv_max)) * 0.0625;
        sampled = acc;
    }

    let opacity = clamp(u.params.x, 0.0, 1.0);
    if (u.params.y > 0.5) {
        // Premultiplied input (composited layer / text): scale all 4 channels uniformly by opacity.
        return sampled * opacity;
    }

    let brightness = u.filter_a.x;
    let contrast = u.filter_a.y;
    let saturation = u.filter_a.z;
    var rgb = sampled.rgb;
    if (abs(brightness) > 0.001 || abs(contrast - 1.0) > 0.001 || abs(saturation - 1.0) > 0.001) {
        rgb = (rgb - vec3<f32>(0.5)) * contrast + vec3<f32>(0.5) + vec3<f32>(brightness);
        let luma = dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
        rgb = mix(vec3<f32>(luma), rgb, saturation);
        rgb = clamp(rgb, vec3<f32>(0.0), vec3<f32>(1.0));
    }

    let hue_rad = u.affine_b.z;
    if (abs(hue_rad) > 0.0001) {
        rgb = rotate_hue(rgb, hue_rad);
    }

    let tint_a = clamp(u.tint_color.a, 0.0, 1.0);
    if (tint_a > 0.0001) {
        rgb = mix(rgb, u.tint_color.rgb, tint_a);
    }

    var alpha = sampled.a * opacity;
    if (u.filter_b.w > 0.5) {
        let max_c = max(rgb.r, max(rgb.g, rgb.b));
        alpha = alpha * smoothstep(0.04, 0.24, max_c);
    }
    if (u.filter_a.w > 0.5) {
        let dist = length(in.local_uv - vec2<f32>(0.5, 0.5));
        let mask = 1.0 - smoothstep(0.485, 0.5, dist);
        alpha = alpha * mask;
    } else if (u.affine_b.w > 0.001) {
        // Rounded-rectangle UV SDF mask (corner_radius in [0..0.5]) for Avee portrait frames & album covers
        let r = clamp(u.affine_b.w, 0.001, 0.5);
        let p = abs(in.local_uv - vec2<f32>(0.5, 0.5)) - (vec2<f32>(0.5, 0.5) - vec2<f32>(r, r));
        let sdf = length(max(p, vec2<f32>(0.0, 0.0))) + min(max(p.x, p.y), 0.0) - r;
        let mask = 1.0 - smoothstep(-0.006, 0.004, sdf);
        alpha = alpha * mask;
    }

    // Screen blend pipeline uses premultiplied-rgb factor (`src_rgb * alpha`), so premultiply when params.z > 0.5
    if (u.params.z > 0.5) {
        return vec4<f32>(rgb * alpha, alpha);
    }
    return vec4<f32>(rgb, alpha);
}
