struct BassPulseUniforms {
    pulse_scale: f32,
    bass_energy: f32,
    // 1.0 when running on SpecificTrack scratch (preserves transparency), 0.0 for AllBelow opaque canvas
    preserve_alpha: f32,
    _pad0: f32,
};

@group(0) @binding(0)
var src_tex: texture_2d<f32>;

@group(0) @binding(1)
var src_sampler: sampler;

@group(0) @binding(2)
var<uniform> u: BassPulseUniforms;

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

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let scale = max(u.pulse_scale, 0.001);
    let centered = in.uv - vec2<f32>(0.5, 0.5);
    let sampled_uv = clamp(centered / scale + vec2<f32>(0.5, 0.5), vec2<f32>(0.0), vec2<f32>(1.0));
    let color = textureSample(src_tex, src_sampler, sampled_uv);
    if (u.preserve_alpha > 0.5) {
        return color;
    }
    return vec4<f32>(color.rgb, 1.0);
}
