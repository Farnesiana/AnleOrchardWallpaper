using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnleOrchardWallpaper;

public sealed class HostConfig
{
    public string HtmlPath { get; set; } = string.Empty;
    public string Mode { get; set; } = "wallpaper"; // "wallpaper" | "interactive"
    public string MonitorDeviceName { get; set; } = string.Empty; // "" means primary monitor
    public int TargetFps { get; set; } = 30;
    public string WallpaperCameraMode { get; set; } = "keep"; // "keep" | "observe"
    public bool HideHudInWallpaper { get; set; } = true;
    public bool MuteInWallpaper { get; set; } = true;
    public bool PauseOnFullscreen { get; set; } = true;
    public bool PauseOnMaximized { get; set; } = true;
    public bool PauseOnLockScreen { get; set; } = true;
    // Default off: avoids installing a global WH_MOUSE_LL hook unless the user opts in.
    public bool ForwardDesktopClicks { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;
    public bool ManualPaused { get; set; } = false;

    [JsonIgnore]
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AnleOrchardWallpaper");

    [JsonIgnore]
    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");

    [JsonIgnore]
    public static string WebViewProfileDirectory => Path.Combine(DataDirectory, "WebViewProfile");

    [JsonIgnore]
    public static string ImportedSitesDirectory => Path.Combine(DataDirectory, "Sites");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static HostConfig Load()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var loaded = JsonSerializer.Deserialize<HostConfig>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.TargetFps = loaded.TargetFps is 24 or 30 or 45 or 60 ? loaded.TargetFps : 30;
                    loaded.Mode = loaded.Mode is "wallpaper" or "interactive" ? loaded.Mode : "wallpaper";
                    loaded.WallpaperCameraMode = loaded.WallpaperCameraMode is "keep" or "observe"
                        ? loaded.WallpaperCameraMode
                        : "keep";
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults if config file is corrupted.
        }

        return new HostConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string json = JsonSerializer.Serialize(this, JsonOptions);
            string tmpPath = ConfigPath + ".tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, ConfigPath, overwrite: true);
        }
        catch
        {
            // Ignore transient filesystem lock errors during shutdown.
        }
    }
}
