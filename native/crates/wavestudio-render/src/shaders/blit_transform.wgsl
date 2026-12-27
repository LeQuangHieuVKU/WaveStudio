struct BlitTransformUniforms {
    // Normalized destination rect on target canvas: (x0, y0, x1, y1) in [0..1]
    dst_rect: vec4<f32>,
    // Source UV crop rect: (u0, v0, u1, v1) in [0..1]
    uv_rect: vec4<f32>,
    // (opacity, premultiplied_source, _pad0, _pad1)
    params: vec4<f32>,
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
};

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
    let sx = mix(u.dst_rect.x, u.dst_rect.z, c.x);
    let sy = mix(u.dst_rect.y, u.dst_rect.w, c.y);

    var out: VsOut;
    out.clip_pos = vec4<f32>(sx * 2.0 - 1.0, 1.0 - sy * 2.0, 0.0, 1.0);
    out.tex_uv = vec2<f32>(
        mix(u.uv_rect.x, u.uv_rect.z, c.x),
        mix(u.uv_rect.y, u.uv_rect.w, c.y),
    );
    return out;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let sampled = textureSample(src_tex, src_sampler, in.tex_uv);
    let opacity = clamp(u.params.x, 0.0, 1.0);
    if (u.params.y > 0.5) {
        // Premultiplied input: scale all 4 channels uniformly by opacity.
        return sampled * opacity;
    }
    return vec4<f32>(sampled.rgb, sampled.a * opacity);
}
