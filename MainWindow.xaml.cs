using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace LGULauncher;

public partial class MainWindow : Window
{
    // ---- Change this if your library link ever changes ----
    private const string LibraryUrl =
        "https://os5.mycloud.com/action/share/88d8cda0-d26f-4b32-8e48-d8857f13ed2d";

    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LGU Launcher");
    private static readonly string InstallersDir = Path.Combine(Root, "Installers");
    private static readonly string DownloadsDir = Path.Combine(Root, "Downloads");
    private static readonly string DataFile = Path.Combine(Root, "library.json");

    // Per-game config files live next to LGULauncher.exe so they can be shipped with it.
    private static string AppDir => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    private static readonly string ConfigDir = Path.Combine(AppDir, "GameConfigs");

    private static string[] IgnoredNames => IconLoader.IgnoredNames;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    private readonly ObservableCollection<GameEntry> _games = new();
    private readonly ObservableCollection<InstallerEntry> _installers = new();
    private readonly HashSet<string> _busy = new(StringComparer.OrdinalIgnoreCase);
    private LauncherData _data = new();

    public MainWindow()
    {
        InitializeComponent();
        Dark.ApplyTitleBar(this);
        GameList.ItemsSource = _games;
        InstallerList.ItemsSource = _installers;
        Directory.CreateDirectory(InstallersDir);
        Directory.CreateDirectory(DownloadsDir);
        Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x14, 0x19, 0x22);
        LoadData();
        RefreshAll();
        Loaded += async (_, _) => await InitWebViewAsync();
    }

    // ================================================================ WebView2
    private async Task InitWebViewAsync()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Root, "WebView2"));
            await Web.EnsureCoreWebView2Async(env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (Dark.Confirm(this, "WebView2 required",
                    "LGU Launcher needs the Microsoft WebView2 Runtime, which isn't installed.\n\nOpen the download page?",
                    "Open download page", "Close"))
            {
                Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });
            }
            Close();
            return;
        }

        // Ask web pages for their dark theme (sites that support prefers-color-scheme will follow it).
        try { Web.CoreWebView2.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark; } catch { }

        Web.CoreWebView2.DownloadStarting += OnDownloadStarting;
        Web.CoreWebView2.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            Web.CoreWebView2.Navigate(e.Uri);
        };
        Web.CoreWebView2.Navigate(LibraryUrl);
    }

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var fileName = Path.GetFileName(e.ResultFilePath);
        if (!fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return; // not a game archive: let WebView2 handle it normally

        var zipStem = Path.GetFileNameWithoutExtension(fileName);
        var zipPath = UniquePath(Path.Combine(DownloadsDir, SanitizeName(fileName)));

        e.ResultFilePath = zipPath;
        e.Handled = true; // hide the default download popup; we show our own progress

        var op = e.DownloadOperation;
        Progress.Visibility = Visibility.Visible;
        Progress.IsIndeterminate = true;
        StatusText.Text = $"Downloading {zipStem}…";

        op.BytesReceivedChanged += (_, _) =>
        {
            var total = op.TotalBytesToReceive ?? 0;
            if (total > 0)
            {
                Progress.IsIndeterminate = false;
                Progress.Value = 100.0 * op.BytesReceived / total;
                StatusText.Text = $"Downloading {zipStem}… {op.BytesReceived / 1048576} / {total / 1048576} MB";
            }
            else
            {
                StatusText.Text = $"Downloading {zipStem}… {op.BytesReceived / 1048576} MB";
            }
        };

        op.StateChanged += async (_, _) =>
        {
            if (op.State == CoreWebView2DownloadState.Completed)
            {
                await ReceiveDownloadAsync(zipPath, zipStem);
            }
            else if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                Progress.Visibility = Visibility.Collapsed;
                StatusText.Text = $"Download of {zipStem} failed ({op.InterruptReason}).";
                TryDelete(zipPath);
            }
        };
    }

    // ================================================================ Download -> installer
    private async Task ReceiveDownloadAsync(string zipPath, string zipStem)
    {
        InstallerEntry? entry = null;
        try
        {
            Progress.IsIndeterminate = true;
            StatusText.Text = $"Unpacking {zipStem}…";
            var dest = Path.Combine(InstallersDir, SanitizeName(zipStem));

            await Task.Run(() =>
            {
                Directory.CreateDirectory(dest);
                ZipFile.ExtractToDirectory(zipPath, dest, overwriteFiles: true);
            });

            TryDelete(zipPath);
            RefreshInstallers();
            entry = _installers.FirstOrDefault(i => i.Folder == dest);
            Tabs.SelectedItem = InstallersTab;
            if (entry != null) InstallerList.SelectedItem = entry;
            StatusText.Text = $"{zipStem} downloaded. Installer is in My Installers.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not unpack {zipStem}.";
            Dark.Info(this, "Unpacking failed", ex.Message);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
        }

        if (entry != null &&
            Dark.Confirm(this, "Download complete",
                $"{entry.Name} has been downloaded.\n\nLaunch the installer now?", "Launch installer", "Not now"))
        {
            await RunInstallerAsync(entry);
        }
    }

    // ================================================================ Installer flow
    private async Task RunInstallerAsync(InstallerEntry entry)
    {
        if (!_busy.Add(entry.Folder))
        {
            Dark.Info(this, "Already running", "The installer for this game is already running.");
            return;
        }

        try
        {
            var installer = ChooseInstaller(entry);
            if (installer == null) return;

            _data.InstallStarted[entry.Folder] = DateTime.UtcNow;
            SaveData();
            StatusText.Text = $"Running the installer for {entry.Name}…";
            Process? proc;
            try
            {
                proc = Process.Start(new ProcessStartInfo(installer)
                {
                    WorkingDirectory = Path.GetDirectoryName(installer)!,
                    UseShellExecute = true // lets Windows show the UAC prompt if the installer needs it
                });
            }
            catch (Win32Exception ex)
            {
                StatusText.Text = "The installer was not started.";
                Dark.Info(this, "Could not start the installer", ex.Message);
                return;
            }

            if (proc != null)
            {
                using (proc) await proc.WaitForExitAsync();
            }
            else
            {
                Dark.Info(this, "Installer running", "Click OK once the installer has finished.");
            }

            StatusText.Text = "Installer closed. Looking for the shortcuts it created…";
            await Task.Delay(1000); // give the installer a moment to finish writing shortcuts
            var cfg = FindConfig(entry.Name);
            var found = DetectInstalledGame(entry, cfg, offerLater: true);
            if (found == null)
            {
                StatusText.Text = $"{entry.Name}: not added yet. Use \"Set installed EXE…\" when the install is complete.";
                return;
            }
            CompleteSetup(entry, found, cfg);
        }
        finally
        {
            _busy.Remove(entry.Folder);
        }
    }

    private string? ChooseInstaller(InstallerEntry entry)
    {
        var cfg = FindConfig(entry.Name);
        if (!string.IsNullOrWhiteSpace(cfg?.Installer))
        {
            var full = Path.GetFullPath(Path.Combine(entry.Folder, cfg!.Installer!));
            if (full.StartsWith(Path.GetFullPath(entry.Folder), StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                return full;
        }

        if (_data.InstallerChoices.TryGetValue(entry.Folder, out var saved) && File.Exists(saved))
            return saved;

        var candidates = FindInstallers(entry.Folder);
        if (candidates.Count == 0)
        {
            Dark.Info(this, "No installer found", "No .exe or .msi file was found in this download.");
            return null;
        }

        // Pick automatically when there's only one candidate, or exactly one that is named like an installer
        // (setup.exe, install.exe, ...). Only ask when it's genuinely ambiguous.
        string? pick = candidates[0];
        bool ambiguous = candidates.Count > 1 && candidates.Count(LooksLikeInstaller) != 1;
        if (ambiguous)
        {
            var idx = Dark.Choose(this, "Choose installer", $"Which file installs {entry.Name}?",
                candidates.Select(c => Path.GetRelativePath(entry.Folder, c)).ToList(), "Run");
            pick = idx >= 0 ? candidates[idx] : null;
        }
        if (pick != null)
        {
            _data.InstallerChoices[entry.Folder] = pick;
            SaveData();
        }
        return pick;
    }

    private static bool LooksLikeInstaller(string f)
    {
        var n = Path.GetFileName(f);
        return n.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
               n.Contains("install", StringComparison.OrdinalIgnoreCase);
    }

    // Returns installer candidates, best first. Installers are .exe files; an .msi is only
    // considered if the package contains no .exe at all.
    private static List<string> FindInstallers(string folder)
    {
        var files = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories).ToList();
        var pool = files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList();
        if (pool.Count == 0)
            pool = files.Where(f => f.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)).ToList();

        var likely = pool.Where(f => !IgnoredNames.Any(i =>
            Path.GetFileName(f).Contains(i, StringComparison.OrdinalIgnoreCase))).ToList();
        if (likely.Count > 0) pool = likely;

        return pool.OrderByDescending(f => LooksLikeInstaller(f) ? 1 : 0)
                   .ThenBy(f => f.Count(c => c == Path.DirectorySeparatorChar))
                   .ThenByDescending(f => new FileInfo(f).Length)
                   .ToList();
    }

    // ================================================================ Detecting the installed game
    // Works out which program starts the game, using the shortcuts the installer just created.
    private Detection? DetectInstalledGame(InstallerEntry entry, GameConfig? cfg, bool offerLater)
    {
        var shortcuts = new List<ShortcutInfo>();
        if (_data.InstallStarted.TryGetValue(entry.Folder, out var started))
            shortcuts = FindShortcutsSince(started.AddSeconds(-2), entry.Folder);

        static Detection From(ShortcutInfo s) => new(s.Target, s.Arguments, s.Name);

        // 1. The config names the shortcut to use (shipped with the launcher).
        if (!string.IsNullOrWhiteSpace(cfg?.ShortcutName))
        {
            var named = shortcuts.FirstOrDefault(s =>
                string.Equals(s.Name, cfg!.ShortcutName, StringComparison.OrdinalIgnoreCase));
            if (named != null) return From(named);
        }

        // 2. A path listed in the config exists on this machine.
        var cfgExe = ResolveConfiguredExe(cfg);
        if (cfgExe != null)
        {
            var match = shortcuts.FirstOrDefault(s => SamePath(s.Target, cfgExe));
            return new Detection(cfgExe, match?.Arguments, match?.Name ?? cfg?.ShortcutName);
        }

        // 3. Exactly one new shortcut: that's the game.
        if (shortcuts.Count == 1) return From(shortcuts[0]);

        // 4. Several shortcuts: ask which one starts the game.
        if (shortcuts.Count > 1)
        {
            var items = shortcuts.Select(s => $"{s.Name}   —   {s.Target}").ToList();
            items.Add("None of these - browse for the program…");
            var idx = Dark.Choose(this, "Which shortcut starts the game?",
                $"The installer for {entry.Name} created these shortcuts. Select the one that starts the game.",
                items, "Use this one");
            if (idx < 0) return null;
            if (idx < shortcuts.Count) return From(shortcuts[idx]);
            var picked = BrowseForExe(entry.Name, cfg);
            return picked == null ? null : new Detection(picked, null, null);
        }

        // 5. Nothing detected: ask the user to browse.
        if (offerLater)
        {
            var choice = Dark.Ask(this, "Installation finished?",
                $"The installer for {entry.Name} has closed, but no new shortcuts were found.\n\n" +
                "Select the program that starts the game so it can be added to My Games.\n\n" +
                "(If the installer is still working in the background, choose Later and use \"Set installed EXE…\" when it's done.)",
                "Select program…", "Later");
            if (choice != 0) return null;
        }
        var exe = BrowseForExe(entry.Name, cfg);
        return exe == null ? null : new Detection(exe, null, null);
    }

    // Shortcuts (Start Menu + desktop, current user and all users) created or changed since 'sinceUtc'.
    private List<ShortcutInfo> FindShortcutsSince(DateTime sinceUtc, string installerFolder)
    {
        var result = new List<ShortcutInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        var instDir = Path.GetFullPath(installerFolder).TrimEnd('\\') + "\\";

        var roots = new (string Path, bool Recurse)[]
        {
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"), true),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"), true),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), false)
        };

        foreach (var (root, recurse) in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.lnk",
                    new EnumerationOptions { RecurseSubdirectories = recurse, IgnoreInaccessible = true }).ToList();
            }
            catch { continue; }

            foreach (var lnk in files)
            {
                try
                {
                    var fi = new FileInfo(lnk);
                    var stamp = fi.CreationTimeUtc > fi.LastWriteTimeUtc ? fi.CreationTimeUtc : fi.LastWriteTimeUtc;
                    if (stamp < sinceUtc) continue;
                }
                catch { continue; }

                var name = Path.GetFileNameWithoutExtension(lnk);
                if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("uninst", StringComparison.OrdinalIgnoreCase)) continue;

                var info = ResolveShortcut(lnk);
                if (info == null) continue;

                var target = info.Target;
                var ext = Path.GetExtension(target).ToLowerInvariant();
                if (ext is not (".exe" or ".bat" or ".cmd")) continue;
                if (!File.Exists(target)) continue;
                if (target.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) continue;   // msiexec, cmd, ...
                if (target.StartsWith(instDir, StringComparison.OrdinalIgnoreCase)) continue;   // the installer itself
                var file = Path.GetFileName(target);
                if (IgnoredNames.Any(n => file.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                if (!seen.Add(target + "|" + info.Arguments)) continue;                         // same exe on desktop + Start Menu

                result.Add(info);
            }
        }
        return result;
    }

    private static ShortcutInfo? ResolveShortcut(string lnkPath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic sc = shell.CreateShortcut(lnkPath);
            string target = Environment.ExpandEnvironmentVariables((string)(sc.TargetPath ?? ""));
            string args = (string)(sc.Arguments ?? "");
            if (string.IsNullOrWhiteSpace(target)) return null; // e.g. MSI "advertised" shortcuts
            return new ShortcutInfo(Path.GetFileNameWithoutExtension(lnkPath), target, args);
        }
        catch { return null; }
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // Adds the game to My Games, writes the detected exe into its config file, then asks whether to keep the installer.
    private void CompleteSetup(InstallerEntry entry, Detection d, GameConfig? cfg)
    {
        var gameName = string.IsNullOrWhiteSpace(cfg?.DisplayName) ? entry.Name : cfg!.DisplayName!;
        var args = !string.IsNullOrWhiteSpace(cfg?.Arguments) ? cfg!.Arguments! : d.Args ?? "";
        var existing = _data.Games.FirstOrDefault(g =>
            string.Equals(g.InstallerName, entry.Name, StringComparison.OrdinalIgnoreCase));

        var game = existing ?? new GameEntry { Name = gameName, InstallerName = entry.Name };
        game.ExePath = d.Exe;
        game.Arguments = args;
        if (!string.IsNullOrWhiteSpace(cfg?.IconPath)) game.IconPath = cfg!.IconPath!;
        if (existing == null) _data.Games.Add(game);
        SaveData();

        var configPath = UpdateConfigFile(entry.Name, gameName, d.Exe, d.ShortcutName, d.Args);

        RefreshAll();
        Tabs.SelectedItem = GamesTab;
        GameList.SelectedItem = _games.FirstOrDefault(g => g.InstallerName == entry.Name);
        StatusText.Text = $"{gameName} was added to My Games.";
        EnsureIcon(game); // .bat launchers: make sure there is an icon source

        var configNote = configPath != null
            ? $"Its config file was updated: GameConfigs\\{Path.GetFileName(configPath)}"
            : "(The config file in the GameConfigs folder could not be updated - is the folder read-only?)";

        var keep = Dark.Confirm(this, "Keep installer?",
            $"{gameName} was added to My Games.\n{configNote}\n\nDo you want to keep the installer files? Keep them if you may want to reinstall later, or delete them to free up disk space.",
            "Keep installer", "Delete installer");
        if (!keep)
        {
            try
            {
                Directory.Delete(entry.Folder, true);
                _data.InstallerChoices.Remove(entry.Folder);
                _data.InstallStarted.Remove(entry.Folder);
                SaveData();
                StatusText.Text = $"{gameName} was added to My Games. Installer deleted.";
            }
            catch (Exception ex)
            {
                Dark.Info(this, "Could not delete the installer", ex.Message);
            }
            RefreshAll();
        }
    }

    // ================================================================ Config files
    private static string StripZip(string s) =>
        s.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;

    private static GameConfig? FindConfig(string name) => FindConfigEntry(name)?.Cfg;

    private static (string Path, GameConfig Cfg)? FindConfigEntry(string name)
    {
        if (!Directory.Exists(ConfigDir)) return null;
        var want = SanitizeName(StripZip(name));
        foreach (var file in Directory.EnumerateFiles(ConfigDir, "*.json"))
        {
            if (Path.GetFileName(file).StartsWith('_')) continue; // _example.json etc. are ignored
            try
            {
                var cfg = JsonSerializer.Deserialize<GameConfig>(File.ReadAllText(file), JsonOpts);
                if (cfg == null) continue;
                var stem = !string.IsNullOrWhiteSpace(cfg.Zip)
                    ? StripZip(Path.GetFileName(cfg.Zip))
                    : Path.GetFileNameWithoutExtension(file);
                if (string.Equals(SanitizeName(stem), want, StringComparison.OrdinalIgnoreCase))
                    return (file, cfg);
            }
            catch { /* ignore malformed config files */ }
        }
        return null;
    }

    /// <summary>Records the detected exe in the game's config file (creating the file if needed). Returns its path, or null on failure.</summary>
    private static string? UpdateConfigFile(string name, string displayName, string exe, string? shortcutName, string? args, string? iconPath = null)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var found = FindConfigEntry(name);
            var cfg = found?.Cfg ?? new GameConfig { Zip = SanitizeName(name) + ".zip", DisplayName = displayName };
            var path = found?.Path ?? Path.Combine(ConfigDir, SanitizeName(name) + ".json");

            var portable = ToPortablePath(exe);
            cfg.InstalledExe ??= new List<string>();
            cfg.InstalledExe.RemoveAll(p => string.Equals(p, portable, StringComparison.OrdinalIgnoreCase));
            cfg.InstalledExe.Insert(0, portable);

            if (!string.IsNullOrWhiteSpace(shortcutName)) cfg.ShortcutName = shortcutName;
            if (!string.IsNullOrWhiteSpace(args) && string.IsNullOrWhiteSpace(cfg.Arguments)) cfg.Arguments = args;
            if (!string.IsNullOrWhiteSpace(iconPath)) cfg.IconPath = ToPortablePath(iconPath);

            File.WriteAllText(path, JsonSerializer.Serialize(cfg, JsonOpts));
            return path;
        }
        catch { return null; }
    }

    // C:\Program Files (x86)\Foo\foo.exe -> %ProgramFiles(x86)%\Foo\foo.exe, so the config works on other PCs.
    private static string ToPortablePath(string path)
    {
        string? bestValue = null, bestVar = null;
        foreach (var v in new[] { "ProgramFiles(x86)", "ProgramFiles", "LocalAppData", "AppData", "ProgramData", "UserProfile" })
        {
            var val = Environment.GetEnvironmentVariable(v)?.TrimEnd('\\');
            if (string.IsNullOrEmpty(val)) continue;
            if (path.StartsWith(val + "\\", StringComparison.OrdinalIgnoreCase) &&
                (bestValue == null || val.Length > bestValue.Length))
            {
                bestValue = val;
                bestVar = v;
            }
        }
        return bestValue == null ? path : "%" + bestVar + "%" + path[bestValue.Length..];
    }

    private static string ConfigKey(GameEntry g) => string.IsNullOrEmpty(g.InstallerName) ? g.Name : g.InstallerName;

    private static string? ResolveConfiguredExe(GameConfig? cfg)
    {
        if (cfg?.InstalledExe == null) return null;
        foreach (var p in cfg.InstalledExe)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            var expanded = Environment.ExpandEnvironmentVariables(p);
            if (File.Exists(expanded)) return expanded;
        }
        return null;
    }

    private string? BrowseForExe(string gameName, GameConfig? cfg)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Select the installed program for {gameName}",
            Filter = "Programs (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };

        string? start = null;
        foreach (var p in cfg?.InstalledExe ?? new List<string>())
        {
            var dir = Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(p));
            while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
            if (!string.IsNullOrEmpty(dir)) { start = dir; break; }
        }
        dlg.InitialDirectory = start ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    // ================================================================ My Games
    private GameEntry? SelectedGame()
    {
        if (GameList.SelectedItem is GameEntry g) return g;
        Dark.Info(this, "LGU Launcher", "Select a game in the list first.");
        return null;
    }

    private void Launch(GameEntry g)
    {
        if (!File.Exists(g.ExePath))
        {
            var cfg = FindConfig(ConfigKey(g));
            var found = ResolveConfiguredExe(cfg);
            if (found == null)
            {
                if (!Dark.Confirm(this, "Program not found",
                        $"{g.Name} can't be found at:\n{g.ExePath}\n\nWould you like to locate it?", "Locate…", "Cancel"))
                    return;
                found = BrowseForExe(g.Name, cfg);
                if (found == null) return;
            }
            g.ExePath = found;
            SaveData();
            RefreshGames();
            UpdateConfigFile(ConfigKey(g), g.Name, found, null, null);
        }

        try
        {
            Process.Start(new ProcessStartInfo(g.ExePath)
            {
                WorkingDirectory = Path.GetDirectoryName(g.ExePath)!,
                Arguments = g.Arguments ?? "",
                UseShellExecute = true
            });
            StatusText.Text = $"Launched {g.Name}.";
        }
        catch (Exception ex)
        {
            Dark.Info(this, "Could not start the game", ex.Message);
        }
    }

    private void Play_Click(object sender, RoutedEventArgs e) { if (SelectedGame() is { } g) Launch(g); }

    private void GameList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    { if (GameList.SelectedItem is GameEntry g) Launch(g); }

    private void ChangeExe_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame() is not { } g) return;
        var exe = BrowseForExe(g.Name, FindConfig(ConfigKey(g)));
        if (exe == null) return;
        g.ExePath = exe;
        g.IconPath = "";
        SaveData();
        RefreshGames();
        EnsureIcon(g);
        var saved = UpdateConfigFile(ConfigKey(g), g.Name, exe, null, null) != null;
        StatusText.Text = $"{g.Name} will now start {Path.GetFileName(exe)}." + (saved ? " Config file updated." : "");
    }

    private void OpenGameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame() is not { } g) return;
        if (File.Exists(g.ExePath))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{g.ExePath}\"") { UseShellExecute = true });
        else
            Dark.Info(this, "Folder not found", "The game's program could not be found.");
    }

    // If the game starts from a .bat/.cmd and no exe sits next to it, ask the user for an exe or ico to take the icon from.
    private void EnsureIcon(GameEntry g)
    {
        if (!IconLoader.IsScript(g.ExePath)) return;
        if (IconLoader.ResolveIconSource(g.ExePath, g.IconPath) != null) return;

        var choice = Dark.Ask(this, "Choose an icon",
            $"{g.Name} starts from a script ({Path.GetFileName(g.ExePath)}) and no program was found next to it to take an icon from.\n\n" +
            "Select an .exe or .ico file to use as its icon.",
            "Select file…", "Skip");
        if (choice == 0) PickIcon(g);
    }

    private bool PickIcon(GameEntry g)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = $"Select an .exe or .ico for {g.Name}",
            Filter = "Icon sources (*.exe;*.ico)|*.exe;*.ico|All files (*.*)|*.*",
            CheckFileExists = true
        };
        var dir = Path.GetDirectoryName(g.ExePath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) != true) return false;

        g.IconPath = dlg.FileName;
        SaveData();
        RefreshGames();
        UpdateConfigFile(ConfigKey(g), g.Name, g.ExePath, null, null, dlg.FileName);
        StatusText.Text = $"Icon for {g.Name} updated.";
        return true;
    }

    private void SetIcon_Click(object sender, RoutedEventArgs e)
    { if (SelectedGame() is { } g) PickIcon(g); }

    private void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame() is not { } g) return;
        if (!Dark.Confirm(this, "Remove game",
                $"Remove {g.Name} from My Games?\n\nThis does not uninstall the game - use Windows' Installed apps for that.",
                "Remove", "Cancel")) return;
        _data.Games.Remove(g);
        SaveData();
        RefreshAll();
    }

    // ================================================================ My Installers
    private InstallerEntry? SelectedInstaller()
    {
        if (InstallerList.SelectedItem is InstallerEntry i) return i;
        Dark.Info(this, "LGU Launcher", "Select an installer in the list first.");
        return null;
    }

    private async void RunInstaller_Click(object sender, RoutedEventArgs e)
    { if (SelectedInstaller() is { } i) await RunInstallerAsync(i); }

    private async void InstallerList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    { if (InstallerList.SelectedItem is InstallerEntry i) await RunInstallerAsync(i); }

    private void SetInstalledExe_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstaller() is not { } i) return;
        var cfg = FindConfig(i.Name);
        var d = DetectInstalledGame(i, cfg, offerLater: false);
        if (d != null) CompleteSetup(i, d, cfg);
    }

    private void OpenInstallerFolder_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstaller() is { } i)
            Process.Start(new ProcessStartInfo(i.Folder) { UseShellExecute = true });
    }

    private void DeleteInstaller_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedInstaller() is not { } i) return;
        if (!Dark.Confirm(this, "Delete installer", $"Delete the installer files for {i.Name}?", "Delete", "Cancel")) return;
        try
        {
            Directory.Delete(i.Folder, true);
            _data.InstallerChoices.Remove(i.Folder);
            SaveData();
            RefreshAll();
            StatusText.Text = $"Installer for {i.Name} deleted.";
        }
        catch (Exception ex)
        {
            Dark.Info(this, "Could not delete", ex.Message);
        }
    }

    // ================================================================ Lists & data
    private void RefreshAll() { RefreshGames(); RefreshInstallers(); }

    private void RefreshGames()
    {
        var selected = (GameList.SelectedItem as GameEntry)?.Name;
        _games.Clear();
        foreach (var g in _data.Games.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)) _games.Add(g);
        if (selected != null) GameList.SelectedItem = _games.FirstOrDefault(g => g.Name == selected);
        GamesEmpty.Visibility = _games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshInstallers()
    {
        var selected = (InstallerList.SelectedItem as InstallerEntry)?.Name;
        _installers.Clear();
        if (Directory.Exists(InstallersDir))
        {
            foreach (var dir in Directory.EnumerateDirectories(InstallersDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(dir);
                _installers.Add(new InstallerEntry
                {
                    Name = name,
                    Folder = dir,
                    SetUp = _data.Games.Any(g => string.Equals(g.InstallerName, name, StringComparison.OrdinalIgnoreCase))
                });
            }
        }
        if (selected != null) InstallerList.SelectedItem = _installers.FirstOrDefault(i => i.Name == selected);
        InstallersEmpty.Visibility = _installers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadData()
    {
        try
        {
            if (File.Exists(DataFile))
                _data = JsonSerializer.Deserialize<LauncherData>(File.ReadAllText(DataFile), JsonOpts) ?? new();
        }
        catch { _data = new(); }
    }

    private void SaveData()
    {
        try { File.WriteAllText(DataFile, JsonSerializer.Serialize(_data, JsonOpts)); } catch { }
    }

    // ================================================================ Toolbar
    private void Back_Click(object s, RoutedEventArgs e) { if (Web.CanGoBack) Web.GoBack(); }
    private void Forward_Click(object s, RoutedEventArgs e) { if (Web.CanGoForward) Web.GoForward(); }
    private void Reload_Click(object s, RoutedEventArgs e) => Web.Reload();
    private void Home_Click(object s, RoutedEventArgs e) => Web.CoreWebView2?.Navigate(LibraryUrl);

    // ================================================================ Helpers
    private static string SanitizeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "Game" : name;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(p)) return p;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
