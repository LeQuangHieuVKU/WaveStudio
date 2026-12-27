struct BeatFlashUniforms {
    // RGB flash color in [0..1]
    color: vec4<f32>,
    // (flash_alpha [0..1], blend_mode [0=Add, 1=Screen, 2=Normal], mask_by_alpha [0=AllBelow, 1=SpecificTrack], _pad)
    params: vec4<f32>,
};

@group(0) @binding(0)
var src_tex: texture_2d<f32>;

@group(0) @binding(1)
var<uniform> u: BeatFlashUniforms;

struct VsOut {
    @builtin(position) clip_pos: vec4<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    var pos = array<vec2<f32>, 3>(
        vec2<f32>(-1.0, -3.0),
        vec2<f32>(-1.0,  1.0),
        vec2<f32>( 3.0,  1.0),
    );
    var out: VsOut;
    out.clip_pos = vec4<f32>(pos[vid], 0.0, 1.0);
    return out;
}

fn apply_blend(base_rgb: vec3<f32>, flash_rgb: vec3<f32>, alpha: f32, mode: f32) -> vec3<f32> {
    if (mode < 0.5) {
        // Add
        return min(base_rgb + flash_rgb * alpha, vec3<f32>(1.0));
    } else if (mode < 1.5) {
        // Screen
        let overlay = flash_rgb * alpha;
        return vec3<f32>(1.0) - (vec3<f32>(1.0) - base_rgb) * (vec3<f32>(1.0) - overlay);
    }
    // Normal
    return mix(base_rgb, flash_rgb, alpha);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let coord = vec2<i32>(in.clip_pos.xy);
    let src = textureLoad(src_tex, coord, 0);
    let flash_alpha = clamp(u.params.x, 0.0, 1.0);
    let mode = u.params.y;
    let mask_by_alpha = u.params.z > 0.5;

    if (mask_by_alpha) {
        // SpecificTrack target lives in premultiplied RGBA scratch space.
        // Mask flash strictly by the layer's own alpha (Spec Section 10.2) so transparent
        // regions remain 100% transparent (zero rectangular flash box artifact).
        let a = src.a;
        if (a <= 0.0001) {
            return vec4<f32>(0.0, 0.0, 0.0, 0.0);
        }
        let straight = clamp(src.rgb / a, vec3<f32>(0.0), vec3<f32>(1.0));
        let eff_alpha = flash_alpha * a;
        let blended = apply_blend(straight, u.color.rgb, eff_alpha, mode);
        return vec4<f32>(blended * a, a);
    }

    // AllBelow full-frame flash over opaque canvas
    let out_rgb = apply_blend(src.rgb, u.color.rgb, flash_alpha, mode);
    return vec4<f32>(out_rgb, 1.0);
}
