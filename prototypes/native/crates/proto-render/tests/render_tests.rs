use proto_render::{list_dx12_adapters, AdapterMode, ProtoRenderer};

fn count_non_dark_pixels(pixels: &[u8], width: u32, y_start: u32, y_end: u32) -> usize {
    let stride = (width as usize) * 4;
    let mut count = 0usize;
    for y in y_start..y_end {
        let row = &pixels[(y as usize) * stride..(y as usize + 1) * stride];
        for px in row.chunks_exact(4) {
            if px[0] > 24 || px[1] > 24 || px[2] > 24 {
                count += 1;
            }
        }
    }
    count
}

fn measure_lit_row_span(pixels: &[u8], width: u32, y_start: u32, y_end: u32) -> Option<(u32, u32)> {
    let stride = (width as usize) * 4;
    let mut min_y: Option<u32> = None;
    let mut max_y: Option<u32> = None;

    for y in y_start..y_end {
        let row = &pixels[(y as usize) * stride..(y as usize + 1) * stride];
        let row_has_lit = row
            .chunks_exact(4)
            .any(|px| px[0] > 40 || px[1] > 40 || px[2] > 40);
        if row_has_lit {
            if min_y.is_none() {
                min_y = Some(y);
            }
            max_y = Some(y);
        }
    }

    min_y.zip(max_y)
}

#[test]
fn warp_adapter_initializes_and_reports_software_fallback() {
    let adapters = list_dx12_adapters();
    assert!(
        !adapters.is_empty(),
        "list_dx12_adapters must return at least the WARP fallback adapter"
    );
    assert!(
        adapters.iter().any(|a| a.is_software_fallback && a.backend == "DX12"),
        "expected a DX12 software fallback adapter in {:?}",
        adapters
    );

    let renderer = ProtoRenderer::new(AdapterMode::WarpSoftware)
        .expect("WARP software fallback adapter must initialize on Windows DX12");
    let caps = renderer.capabilities();
    assert!(
        caps.is_software_fallback,
        "expected is_software_fallback == true, got {:?}",
        caps
    );
    assert_eq!(caps.backend, "DX12");
    assert!(
        caps.max_texture_dimension_2d >= 4096,
        "unexpected max_texture_dimension_2d: {}",
        caps.max_texture_dimension_2d
    );
    assert!(!caps.adapter_name.is_empty());
}

#[test]
fn render_is_deterministic_for_same_timestamp() {
    let mut renderer = ProtoRenderer::new(AdapterMode::WarpSoftware)
        .expect("WARP renderer init");

    let width = 480u32;
    let height = 270u32;
    let len = (width * height * 4) as usize;
    let mut frame_a = vec![0u8; len];
    let mut frame_b = vec![0u8; len];
    let mut frame_other = vec![0u8; len];

    let t1 = 1_500_000i64;
    let t2 = 2_250_000i64;

    let timings_a = renderer
        .render_frame(t1, width, height, false, &mut frame_a)
        .expect("first render");
    let timings_b = renderer
        .render_frame(t1, width, height, false, &mut frame_b)
        .expect("second render at same timestamp");
    let _ = renderer
        .render_frame(t2, width, height, false, &mut frame_other)
        .expect("render at different timestamp");

    assert!(timings_a.render_ms >= 0.0 && timings_a.readback_ms >= 0.0);
    assert!(timings_b.render_ms >= 0.0 && timings_b.readback_ms >= 0.0);
    assert_eq!(
        frame_a, frame_b,
        "rendering the same timestamp twice must yield identical pixels"
    );
    assert_ne!(
        frame_a, frame_other,
        "rendering different timestamps must animate the spectrum"
    );
}

#[test]
fn spectrum_bars_and_text_scale_by_short_edge() {
    let mut renderer = ProtoRenderer::new(AdapterMode::WarpSoftware)
        .expect("WARP renderer init");

    let t_us = 500_000i64;

    // Portrait 1080x1920 -> short edge = 1080 -> scale = 1.0
    let (pw, ph) = (1080u32, 1920u32);
    let mut portrait = vec![0u8; (pw * ph * 4) as usize];
    renderer
        .render_frame(t_us, pw, ph, false, &mut portrait)
        .expect("portrait 1080x1920 render");

    // Landscape 1920x1080 -> short edge = 1080 -> scale = 1.0
    let (lw, lh) = (1920u32, 1080u32);
    let mut landscape = vec![0u8; (lw * lh * 4) as usize];
    renderer
        .render_frame(t_us, lw, lh, false, &mut landscape)
        .expect("landscape 1920x1080 render");

    // Text label sits in the upper banner band (y < 24% of height), separated from spectrum bars.
    let p_text_end = ph * 24 / 100;
    let l_text_end = lh * 24 / 100;

    let (p_min_y, p_max_y) = measure_lit_row_span(&portrait, pw, 0, p_text_end)
        .expect("expected visible text glyphs in portrait upper banner");
    let (l_min_y, l_max_y) = measure_lit_row_span(&landscape, lw, 0, l_text_end)
        .expect("expected visible text glyphs in landscape upper banner");

    let portrait_glyph_height = p_max_y - p_min_y + 1;
    let landscape_glyph_height = l_max_y - l_min_y + 1;

    assert!(
        portrait_glyph_height >= 16,
        "portrait glyph height too small: {portrait_glyph_height}px"
    );
    assert_eq!(
        portrait_glyph_height, landscape_glyph_height,
        "1080x1920 and 1920x1080 share short edge 1080 and must render identical glyph pixel height (portrait={portrait_glyph_height}, landscape={landscape_glyph_height})"
    );

    // Confirm real shaped glyphs rendered (mix of dark & lit pixels inside text band, not a solid box).
    let l_text_lit = count_non_dark_pixels(&landscape, lw, l_min_y, l_max_y + 1);
    let l_band_total = (lw as usize) * ((l_max_y - l_min_y + 1) as usize);
    assert!(
        l_text_lit > 400 && l_text_lit < l_band_total / 2,
        "expected crisp shaped text glyphs in banner, got {l_text_lit} lit pixels out of {l_band_total}"
    );

    // Spectrum bars occupy the middle/lower band (28%..92% of height).
    let p_spectrum_lit = count_non_dark_pixels(&portrait, pw, ph * 28 / 100, ph * 92 / 100);
    let l_spectrum_lit = count_non_dark_pixels(&landscape, lw, lh * 28 / 100, lh * 92 / 100);
    assert!(
        p_spectrum_lit > 10_000,
        "expected non-empty spectrum bars in portrait frame, got {p_spectrum_lit} lit pixels"
    );
    assert!(
        l_spectrum_lit > 10_000,
        "expected non-empty spectrum bars in landscape frame, got {l_spectrum_lit} lit pixels"
    );
}

#[test]
fn bgra_swizzle_matches_rgba_channels() {
    let mut renderer = ProtoRenderer::new(AdapterMode::WarpSoftware)
        .expect("WARP renderer init");

    let width = 480u32;
    let height = 270u32;
    let len = (width * height * 4) as usize;
    let mut rgba = vec![0u8; len];
    let mut bgra = vec![0u8; len];

    let t_us = 750_000i64;
    renderer
        .render_frame(t_us, width, height, false, &mut rgba)
        .expect("RGBA render");
    renderer
        .render_frame(t_us, width, height, true, &mut bgra)
        .expect("BGRA render");

    let mut non_trivial_chroma_pixels = 0usize;
    for (idx, (r_px, b_px)) in rgba
        .chunks_exact(4)
        .zip(bgra.chunks_exact(4))
        .enumerate()
    {
        assert_eq!(
            b_px[0], r_px[2],
            "pixel {idx}: BGRA[0] must equal RGBA[2] (blue channel)"
        );
        assert_eq!(
            b_px[1], r_px[1],
            "pixel {idx}: BGRA[1] must equal RGBA[1] (green channel)"
        );
        assert_eq!(
            b_px[2], r_px[0],
            "pixel {idx}: BGRA[2] must equal RGBA[0] (red channel)"
        );
        assert_eq!(
            b_px[3], r_px[3],
            "pixel {idx}: BGRA[3] must equal RGBA[3] (alpha channel)"
        );
        if r_px[0].abs_diff(r_px[2]) > 32 {
            non_trivial_chroma_pixels += 1;
        }
    }

    assert!(
        non_trivial_chroma_pixels > 500,
        "expected colorful spectrum pixels where R != B to meaningfully validate BGRA swap, got {non_trivial_chroma_pixels}"
    );
}
