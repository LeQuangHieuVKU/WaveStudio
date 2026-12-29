struct ParticleUniforms {
    // (width, height, center_x_norm, center_y_norm)
    canvas_and_pos: vec4<f32>,
    // (time_sec, bass_level, particle_count, radius_px)
    sim: vec4<f32>,
    // (opacity, intensity, spread_scale, _pad)
    style: vec4<f32>,
    primary_color: vec4<f32>,
    secondary_color: vec4<f32>,
};

@group(0) @binding(0)
var<uniform> u: ParticleUniforms;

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

fn hash11(n: f32) -> f32 {
    return fract(sin(n * 127.1 + 311.7) * 43758.5453123);
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let w = max(u.canvas_and_pos.x, 1.0);
    let h = max(u.canvas_and_pos.y, 1.0);
    let px = in.uv * vec2<f32>(w, h);
    let center = vec2<f32>(u.canvas_and_pos.z * w, u.canvas_and_pos.w * h);

    let time_s = u.sim.x;
    let bass = clamp(u.sim.y, 0.0, 1.0);
    let count = clamp(u32(u.sim.z), 8u, 96u);
    let base_r = max(u.sim.w, 2.0);
    let opacity = clamp(u.style.x, 0.0, 1.0);
    let intensity = max(u.style.y, 0.1);
    let spread = max(u.style.z, 0.15) * min(w, h) * 0.55;

    var accum_rgb = vec3<f32>(0.0);
    var accum_a = 0.0;

    for (var i: u32 = 0u; i < count; i = i + 1u) {
        let fi = f32(i);
        let h1 = hash11(fi + 1.0);
        let h2 = hash11(fi * 1.7 + 19.3);
        let h3 = hash11(fi * 2.3 + 47.1);

        let speed = 0.18 + h2 * 0.45;
        let life = fract(h1 + time_s * speed);
        let angle = h3 * 6.2831853 + time_s * (0.25 - 0.5 * h2);
        let radial = life * spread * (1.0 + bass * 0.45 * intensity);
        let p_pos = center + vec2<f32>(cos(angle), sin(angle)) * radial;

        let p_r = base_r * (0.55 + 0.9 * h2) * (1.0 + bass * 0.65 * intensity) * sin(life * 3.1415926);
        let d = length(px - p_pos);
        if (d < p_r * 2.4 && p_r > 0.25) {
            let glow = exp(-(d * d) / max(p_r * p_r * 0.9, 0.5));
            let col = mix(u.primary_color.rgb, u.secondary_color.rgb, h3);
            let a = glow * sin(life * 3.1415926) * 0.85;
            accum_rgb = accum_rgb + col * a;
            accum_a = min(accum_a + a, 1.0);
        }
    }

    let final_a = clamp(accum_a * opacity, 0.0, 1.0);
    if (final_a <= 0.001) {
        discard;
    }
    return vec4<f32>(min(accum_rgb / max(accum_a, 0.001), vec3<f32>(1.0)), final_a);
}
