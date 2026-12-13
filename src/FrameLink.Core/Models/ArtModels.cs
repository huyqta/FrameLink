namespace FrameLink.Core.Models;

public sealed class ArtItem
{
    public long Id { get; set; }
    public string LocalPath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? CropRect { get; set; }
    public string? Matte { get; set; }
    public string AddedAt { get; set; } = "";
}

/// <summary>Ảnh nằm trên TV (từ get_content_list).</summary>
public sealed record TvArtContent(string ContentId, string? CategoryId, string? Matte, int? Width, int? Height);

public sealed class ArtCollection
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>JSON: {"from":"06:00","to":"12:00","brightness":6}</summary>
    public string? Schedule { get; set; }
}

public sealed class Macro
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>JSON [{"key":"KEY_HOME","delayMs":500}]</summary>
    public string Steps { get; set; } = "[]";
    public string? Hotkey { get; set; }
}

public sealed record MacroStep(string Key, int DelayMs = 400, bool Hold = false, int HoldMs = 0);
