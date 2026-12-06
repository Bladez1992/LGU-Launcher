using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LGULauncher;

/// <summary>Per-game config shipped in the GameConfigs folder next to LGULauncher.exe.</summary>
public class GameConfig
{
    public string? Zip { get; set; }               // name of the zip in the library, e.g. "Super Game.zip"
    public string? DisplayName { get; set; }       // name shown in My Games
    public string? Installer { get; set; }         // installer path inside the zip (optional)
    public List<string>? InstalledExe { get; set; } // candidate paths of the game's exe (env vars allowed)
    public string? Arguments { get; set; }         // command-line arguments (optional)
    public string? ShortcutName { get; set; }      // Start Menu shortcut that starts the game (auto-filled by the launcher)
    public string? IconPath { get; set; }          // exe/ico to take the game's icon from when it starts from a .bat (optional)
}

/// <summary>A game in the My Games tab (persisted to library.json).</summary>
public class GameEntry
{
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string InstallerName { get; set; } = "";
    public string IconPath { get; set; } = ""; // exe/ico used for the icon when the game starts from a .bat/.cmd

    private ImageSource? _icon;
    private string? _iconFor;

    /// <summary>The game's own icon, taken from its exe (cached; falls back to the LGU logo).</summary>
    [JsonIgnore]
    public ImageSource Icon
    {
        get
        {
            var key = ExePath + "|" + IconPath;
            if (_icon == null || !string.Equals(_iconFor, key, StringComparison.OrdinalIgnoreCase))
            {
                _icon = IconLoader.Load(ExePath, IconPath);
                _iconFor = key;
            }
            return _icon;
        }
    }

    [JsonIgnore]
    public string Subtitle => File.Exists(ExePath) ? "Installed" : "⚠ Program not found - click Play to locate it";
}

/// <summary>An extracted installer package in the My Installers tab.</summary>
public class InstallerEntry
{
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public bool SetUp { get; set; }
    public string Subtitle => SetUp ? "✓ Added to My Games" : "Not set up yet";
}

public class LauncherData
{
    public List<GameEntry> Games { get; set; } = new();
    public Dictionary<string, string> InstallerChoices { get; set; } = new();
    public Dictionary<string, DateTime> InstallStarted { get; set; } = new(); // UTC time each installer was last launched
}

/// <summary>A Start Menu / desktop shortcut resolved to the program it launches.</summary>
public record ShortcutInfo(string Name, string Target, string Arguments);

/// <summary>The program (and arguments) the launcher decided starts the installed game.</summary>
public record Detection(string Exe, string? Args, string? ShortcutName);

internal static class IconLoader
{
    private static ImageSource? _fallback;

    // Executables that are almost never the game itself (installers, crash handlers, redistributables...).
    internal static readonly string[] IgnoredNames =
        { "unins", "uninst", "crash", "vc_redist", "vcredist", "dxsetup", "dotnet", "directx", "oalinst", "redist", "updater" };

    public static bool IsScript(string path) =>
        path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

    /// <summary>The exe sitting in the same folder as a .bat/.cmd (preferring one named like the script), or null.</summary>
    public static string? FindExeBeside(string scriptPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(scriptPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            var good = Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                .Where(f => !IgnoredNames.Any(n => Path.GetFileName(f).Contains(n, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (good.Count == 0) return null;
            var stem = Path.GetFileNameWithoutExtension(scriptPath);
            return good.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
                   ?? good.OrderByDescending(f => new FileInfo(f).Length).First();
        }
        catch { return null; }
    }

    /// <summary>The file the game's icon should come from, or null if none can be found.</summary>
    public static string? ResolveIconSource(string exePath, string? iconPath)
    {
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            var p = Environment.ExpandEnvironmentVariables(iconPath);
            if (File.Exists(p)) return p;
        }
        if (IsScript(exePath)) return FindExeBeside(exePath);
        return File.Exists(exePath) ? exePath : null;
    }

    private static ImageSource Fallback
    {
        get
        {
            if (_fallback == null)
            {
                var img = new BitmapImage(new Uri("pack://application:,,,/Assets/lgu_logo.png"));
                img.Freeze();
                _fallback = img;
            }
            return _fallback;
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static ImageSource Load(string exePath, string? iconPath = null)
    {
        try
        {
            var source = ResolveIconSource(exePath, iconPath);
            if (source != null)
            {
                var large = new IntPtr[1];
                if (ExtractIconEx(source, 0, large, null, 1) > 0 && large[0] != IntPtr.Zero)
                {
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(
                            large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally { DestroyIcon(large[0]); }
                }
            }
        }
        catch { /* fall through to the default icon */ }
        return Fallback;
    }
}
