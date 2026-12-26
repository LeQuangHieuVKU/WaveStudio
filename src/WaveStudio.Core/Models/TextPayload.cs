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
    public TextAlignment Alignment { get; set; } = TextAlignment.Center;
    public string Color { get; set; } = "#FFFFFF";
}
