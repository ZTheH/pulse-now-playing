using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulse;

/// <summary>
/// User-editable settings, loaded from config.json beside the executable.
/// Every field has a sane default, so a missing or broken file is never fatal.
/// </summary>
public sealed class AppConfig
{
    // Timing and placement
    public int DisplayMs { get; set; } = 3200;
    public string Position { get; set; } = "top-center";
    public int OffsetX { get; set; } = 28;
    public int OffsetY { get; set; } = 28;
    public int Width { get; set; } = 400;
    public int ArtSize { get; set; } = 64;
    public int CornerRadius { get; set; } = 18;
    public int Padding { get; set; } = 12;

    // Colours (#AARRGGBB or #RRGGBB)
    public string BackgroundColor { get; set; } = "#E60E0E12";
    public string BorderColor { get; set; } = "#1FFFFFFF";
    public string TitleColor { get; set; } = "#FFFFFFFF";
    public string ArtistColor { get; set; } = "#99FFFFFF";
    public string SourceColor { get; set; } = "#59FFFFFF";

    // Accent
    public bool AccentFromArt { get; set; } = true;
    public string FallbackAccent { get; set; } = "#FF1DB954";
    public double AccentWashOpacity { get; set; } = 0.14;

    // Type
    public double TitleFontSize { get; set; } = 15.0;
    public double ArtistFontSize { get; set; } = 12.5;
    public string FontFamily { get; set; } = "Segoe UI Variable Display, Segoe UI";

    // Behaviour
    public bool ShowProgressBar { get; set; } = true;
    public bool ShowSourceApp { get; set; } = false;
    public bool ShowOnPlayPause { get; set; } = true;
    public bool ClickThrough { get; set; } = true;

    // When the Spotify desktop app is read from its window title (no art available),
    // look the cover up by artist + title via the public iTunes Search API.
    public bool OnlineArtFallback { get; set; } = true;

    // Animation
    public int FadeInMs { get; set; } = 220;
    public int FadeOutMs { get; set; } = 320;
    public int SlideDistance { get; set; } = 18;

    // Filters: match against the media app's identifier, case-insensitive substring.
    // OnlyApps wins when it is non-empty.
    public string[] IgnoredApps { get; set; } = Array.Empty<string>();
    public string[] OnlyApps { get; set; } = Array.Empty<string>();

    [JsonIgnore]
    public static string FilePath =>
        Path.Combine(AppContext.BaseDirectory, "config.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, Options);
                if (cfg != null) return cfg.Sanitised();
            }
        }
        catch
        {
            // Fall through to defaults rather than crashing on a typo.
        }
        return new AppConfig();
    }

    private AppConfig Sanitised()
    {
        DisplayMs = Math.Clamp(DisplayMs, 500, 60_000);
        Width = Math.Clamp(Width, 240, 1200);
        ArtSize = Math.Clamp(ArtSize, 32, 160);
        CornerRadius = Math.Clamp(CornerRadius, 0, 40);
        Padding = Math.Clamp(Padding, 0, 40);
        FadeInMs = Math.Clamp(FadeInMs, 0, 3000);
        FadeOutMs = Math.Clamp(FadeOutMs, 0, 3000);
        SlideDistance = Math.Clamp(SlideDistance, 0, 200);
        AccentWashOpacity = Math.Clamp(AccentWashOpacity, 0.0, 1.0);
        TitleFontSize = Math.Clamp(TitleFontSize, 8, 48);
        ArtistFontSize = Math.Clamp(ArtistFontSize, 8, 48);
        IgnoredApps ??= Array.Empty<string>();
        OnlyApps ??= Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(Position)) Position = "top-center";
        if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = "Segoe UI";
        return this;
    }

    /// <summary>True when this media source should produce an overlay.</summary>
    public bool AllowsApp(string appId)
    {
        appId ??= string.Empty;

        if (OnlyApps.Length > 0)
        {
            foreach (var a in OnlyApps)
                if (!string.IsNullOrWhiteSpace(a) &&
                    appId.Contains(a, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        foreach (var a in IgnoredApps)
            if (!string.IsNullOrWhiteSpace(a) &&
                appId.Contains(a, StringComparison.OrdinalIgnoreCase))
                return false;

        return true;
    }
}
