struct PostFxUniforms {
    // (mode [0=Glow, 1=Vignette], intensity, param1 [radius_px or softness], param2 [threshold or 0])
    params: vec4<f32>,
    // (width, height, mask_by_alpha [0=AllBelow, 1=SpecificTrack], _pad)
    info: vec4<f32>,
};

@group(0) @binding(0)
var src_tex: texture_2d<f32>;

@group(0) @binding(1)
var src_sampler: sampler;

@group(0) @binding(2)
var<uniform> u: PostFxUniforms;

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
    let src = textureSample(src_tex, src_sampler, in.uv);
    let mode = u.params.x;
    let intensity = clamp(u.params.y, 0.0, 3.0);
    let mask_by_alpha = u.info.z > 0.5;

    if (mode < 0.5) {
        // Mode 0: Soft 9-tap Glow / Bloom
        let texel = vec2<f32>(1.0 / max(u.info.x, 1.0), 1.0 / max(u.info.y, 1.0));
        let radius = max(u.params.z, 1.0);
        let threshold = clamp(u.params.w, 0.0, 0.99);

        var bloom = vec3<f32>(0.0);
        var bloom_a = 0.0;
        let offsets = array<vec2<f32>, 9>(
            vec2<f32>(-1.0, -1.0), vec2<f32>(0.0, -1.0), vec2<f32>(1.0, -1.0),
            vec2<f32>(-1.0,  0.0), vec2<f32>(0.0,  0.0), vec2<f32>(1.0,  0.0),
            vec2<f32>(-1.0,  1.0), vec2<f32>(0.0,  1.0), vec2<f32>(1.0,  1.0)
        );
        let weights = array<f32, 9>(
            0.075, 0.125, 0.075,
            0.125, 0.200, 0.125,
            0.075, 0.125, 0.075
        );
        for (var i: u32 = 0u; i < 9u; i = i + 1u) {
            let s = textureSample(src_tex, src_sampler, clamp(in.uv + offsets[i] * texel * radius, vec2<f32>(0.0), vec2<f32>(1.0)));
            let luma = dot(s.rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
            let bright = max(luma - threshold, 0.0) / max(1.0 - threshold, 0.01);
            bloom = bloom + s.rgb * bright * weights[i];
            bloom_a = bloom_a + s.a * bright * weights[i];
        }

        let out_rgb = min(src.rgb + bloom * intensity, vec3<f32>(1.0));
        let out_a = select(src.a, clamp(max(src.a, bloom_a * intensity), 0.0, 1.0), mask_by_alpha);
        return vec4<f32>(out_rgb, out_a);
    }

    // Mode 1: Radial Vignette
    let softness = clamp(u.params.z, 0.05, 1.0);
    let dist = length((in.uv - vec2<f32>(0.5, 0.5)) * vec2<f32>(1.4142, 1.4142));
    let vig = smoothstep(1.0 - softness, 1.05, dist) * clamp(intensity, 0.0, 1.0);
    let factor = 1.0 - vig;
    if (mask_by_alpha) {
        return vec4<f32>(src.rgb * factor, src.a);
    }
    return vec4<f32>(src.rgb * factor, src.a);
}
