using System.IO;
using System.Text.Json;

namespace Snowland;

public sealed class Settings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool HideTaskbar { get; set; }
    public bool TaskbarWasAutoHide { get; set; }
    public bool HolidayMode { get; set; } = true;
    public bool ShowSystemStats { get; set; } = true;
    public string IslandThemeHex { get; set; } = "#0C0E12";
    public double IslandOpacity { get; set; } = 0.92;

    // ---- look
    public string AccentHex { get; set; } = "#7CC8FF";
    public double CornerRadius { get; set; } = 21;

    // ---- winter
    public bool SnowEnabled { get; set; } = true;
    public bool SnowOnCompact { get; set; } = true;
    public int SnowDensity { get; set; } = 26;
    public double SnowSpeed { get; set; } = 1.0;
    public double SnowSize { get; set; } = 1.0;
    public bool Blizzard { get; set; }

    // ---- island
    public double CompactWidth { get; set; } = 152;
    public double TopOffset { get; set; } = 8;
    public int OpenDelayMs { get; set; }
    public double AnimSpeed { get; set; } = 1.0;

    // ---- system
    public bool ShowCompactDate { get; set; } = true;
    public bool FullscreenStrip { get; set; } = true;
    public bool CopyToast { get; set; } = true;

    /// <summary>Back to the factory look. Taskbar and autostart choices are not touched.</summary>
    public void ResetAppearance()
    {
        IslandThemeHex = "#0C0E12";
        IslandOpacity = 0.92;
        AccentHex = "#7CC8FF";
        CornerRadius = 21;

        HolidayMode = true;
        SnowEnabled = true;
        SnowOnCompact = true;
        SnowDensity = 26;
        SnowSpeed = 1.0;
        SnowSize = 1.0;
        Blizzard = false;

        CompactWidth = 152;
        TopOffset = 8;
        OpenDelayMs = 0;
        AnimSpeed = 1.0;

        ShowCompactDate = true;
        FullscreenStrip = true;
        CopyToast = true;
    }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyLand", "settings.json");

    // the settings made while the program was still called Snowland are picked up once
    static string OldFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Snowland", "settings.json");

    public static Settings Load()
    {
        try
        {
            string path = File.Exists(FilePath) ? FilePath : OldFilePath;
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? new();
        }
        catch { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { /* settings are not worth a crash */ }
    }
}