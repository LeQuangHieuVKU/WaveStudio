@group(0) @binding(0)
var src_tex: texture_2d<f32>;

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

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let coord = vec2<i32>(in.clip_pos.xy);
    let c = textureLoad(src_tex, coord, 0);
    // Swizzle RGBA -> BGRA into Rgba8Unorm target so staging readback yields exact BGRA8 bytes.
    return vec4<f32>(c.b, c.g, c.r, c.a);
}
