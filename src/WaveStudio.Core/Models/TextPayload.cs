namespace WaveStudio.Core.Models;

public enum TextFontWeight
{
    Regular,
    Medium,
    SemiBold,
    Bold
}

public enum TextAlignment
{
    Left,
    Center,
    Right
}

public sealed class TextPayload
{
    public string Content { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 42;
    public TextFontWeight FontWeight { get; set; } = TextFontWeight.SemiBold;
    public bool IsItalic { get; set; }
    public bool Uppercase { get; set; }
    public TextAlignment Alignment { get; set; } = TextAlignment.Center;
    public string Color { get; set; } = "#FFFFFF";
    public double StrokeWidthPx { get; set; }
    public string StrokeColor { get; set; } = "#000000";
    public bool ShadowEnabled { get; set; }
    public string ShadowColor { get; set; } = "#000000";
}
