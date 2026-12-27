/// Parses CSS/XAML hex colors (`#RGB`, `#RRGGBB`, `#RRGGBBAA`) into `[u8; 4]` RGBA.
/// Falls back to opaque white `[255, 255, 255, 255]` on invalid input.
pub fn parse_hex_rgba_u8(hex: &str) -> [u8; 4] {
    let trimmed = hex.trim().trim_start_matches('#');
    match trimmed.len() {
        3 => {
            let r = u8::from_str_radix(&trimmed[0..1], 16).ok();
            let g = u8::from_str_radix(&trimmed[1..2], 16).ok();
            let b = u8::from_str_radix(&trimmed[2..3], 16).ok();
            if let (Some(r), Some(g), Some(b)) = (r, g, b) {
                return [r * 17, g * 17, b * 17, 255];
            }
            [255, 255, 255, 255]
        }
        6 => {
            let r = u8::from_str_radix(&trimmed[0..2], 16).ok();
            let g = u8::from_str_radix(&trimmed[2..4], 16).ok();
            let b = u8::from_str_radix(&trimmed[4..6], 16).ok();
            if let (Some(r), Some(g), Some(b)) = (r, g, b) {
                return [r, g, b, 255];
            }
            [255, 255, 255, 255]
        }
        8 => {
            let r = u8::from_str_radix(&trimmed[0..2], 16).ok();
            let g = u8::from_str_radix(&trimmed[2..4], 16).ok();
            let b = u8::from_str_radix(&trimmed[4..6], 16).ok();
            let a = u8::from_str_radix(&trimmed[6..8], 16).ok();
            if let (Some(r), Some(g), Some(b), Some(a)) = (r, g, b, a) {
                return [r, g, b, a];
            }
            [255, 255, 255, 255]
        }
        _ => [255, 255, 255, 255],
    }
}

pub fn parse_hex_rgba_f32(hex: &str) -> [f32; 4] {
    let [r, g, b, a] = parse_hex_rgba_u8(hex);
    [
        f32::from(r) / 255.0,
        f32::from(g) / 255.0,
        f32::from(b) / 255.0,
        f32::from(a) / 255.0,
    ]
}
