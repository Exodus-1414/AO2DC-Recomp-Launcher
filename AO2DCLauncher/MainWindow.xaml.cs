using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.RegularExpressions;
using Velopack;
using Velopack.Sources;
using System.Windows;

namespace AO2DCLauncher;

public partial class MainWindow : Window
{
    // Target release documented in the upstream BUILDING.md.
    private static readonly (string File, string Sha256)[] Targets =
    {
        ("default.xex", "76de620af99c6a1f4c15972b726074e9c6219950842a50aecd45971dcf98bf38"),
        ("AO4.Main.xex", "bedc9c918716454fdf6573af154073052272597c8b43329ed24c62b62cc2c137"),
        ("Engine.BuildInfo.xex", "575af0d4d5ceb1e51c1a0fc5c918d35467d02b06fc11dc6fa765c7c5b5cb0e52")
    };
    private const string ToolPage = "https://github.com/XboxDev/extract-xiso/releases/latest";
    private const string TuName = "TU_12K22DB_000001C000000.000000000008B";
    private const string TuHash = "12a417208649711a53687ea33be0049409b965cae7cd82d9406ed2bd536f5675";
    private string? _isoPath, _kitPath, _toolPath;
    private bool _busy, _verified;
    private bool _checkingUpdates, _startupChecked;
    private bool _restartingForUpdate;
    private static string LauncherVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.3.1";
    private readonly string _logPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AO2DCLauncher", "launcher.log");

    private string ToolConfigPath => Path.Combine(Path.GetDirectoryName(_logPath)!, "extractor-path.txt");

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"US release • v{LauncherVersion} • Local ISO extraction";
        TryLog($"Disc importer v{LauncherVersion} started.");
        var preferred = Path.Combine(AppContext.BaseDirectory, "tools", "extract-xiso.exe");
        if (File.Exists(preferred)) SetTool(preferred);
        var projectTool = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "tools", "extract-xiso.exe"));
        if (_toolPath is null && File.Exists(projectTool)) SetTool(projectTool);
        if (_toolPath is null)
        {
            try
            {
                if (File.Exists(ToolConfigPath))
                {
                    string saved = File.ReadAllText(ToolConfigPath).Trim();
                    if (Path.IsPathFullyQualified(saved) && File.Exists(saved)) SetTool(saved);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        TryLog("Select an ISO, the build kit and extract-xiso.exe. Then click Extract ISO.");
        UpdateButtons("Waiting for input");
    }

    private void BrowseIso_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select your Xbox 360 ISO",
            Filter = "Disc image (*.iso)|*.iso",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        _isoPath = dialog.FileName;
        IsoPathBox.Text = _isoPath;
        var size = new FileInfo(_isoPath).Length;
        IsoInfoText.Text = $"{size / 1073741824d:F2} GiB • Original image";
        _verified = false;
        TryLog($"Selected ISO: {_isoPath}");
        UpdateButtons();
    }

    private async void BrowseKit_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select the folder containing build_from_dump.bat" };
        if (dialog.ShowDialog() != true) return;
        _kitPath = dialog.FolderName;
        KitPathBox.Text = _kitPath;
        _verified = false;
        TryLog($"Selected build kit: {_kitPath}");
        UpdateButtons();
        if (HasKit() && File.Exists(Path.Combine(_kitPath, "assets", "default.xex")))
        {
            SetBusy(true, "Checking existing assets");
            try
            {
                _verified = await VerifyAssetsAsync(Path.Combine(_kitPath, "assets"));
                UpdateButtons(_verified ? "Existing assets verified" : "Existing assets not verified");
            }
            catch (Exception ex) { TryLog(ex.Message); }
            finally { SetBusy(false); }
        }
    }

    private void BrowseTool_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose extract-xiso.exe from XboxDev",
            Filter = "extract-xiso.exe|extract-xiso.exe|Executable (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() == true) SetTool(dialog.FileName);
    }

    private void SetTool(string path)
    {
        _toolPath = Path.GetFullPath(path);
        ToolPathBox.Text = _toolPath;
        TryLog($"Selected extractor: {_toolPath}");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ToolConfigPath)!);
            File.WriteAllText(ToolConfigPath, _toolPath);
        }
        catch (IOException) { TryLog("Could not remember extractor location."); }
        catch (UnauthorizedAccessException) { TryLog("Could not remember extractor location."); }
        UpdateButtons();
    }

    private void DownloadTool_Click(object sender, RoutedEventArgs e) => OpenExternal(ToolPage);
    private void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenExternal(Path.GetDirectoryName(_logPath)!);
    private void OpenExternal(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { TryLog($"Could not open: {ex.Message}"); }
    }

    private bool HasKit() => _kitPath is not null && File.Exists(Path.Combine(_kitPath, "build_from_dump.bat"));
    private void UpdateButtons(string? status = null)
    {
        bool hasIso = _isoPath is not null && File.Exists(_isoPath);
        bool hasTool = _toolPath is not null && File.Exists(_toolPath);
        ExtractButton.IsEnabled = !_busy && hasIso && HasKit() && hasTool;
        BuildButton.IsEnabled = !_busy && HasKit() && _verified;
        InputsPanel.IsEnabled = !_busy;
        UpdateButton.IsEnabled = !_busy && !_checkingUpdates;
        if (status is not null) StatusText.Text = status;
        else if (_busy) return;
        else if (_verified) StatusText.Text = "Assets verified";
        else if (_kitPath is not null && !HasKit()) StatusText.Text = "Wrong build-kit folder";
        else StatusText.Text = ExtractButton.IsEnabled ? "Ready to extract" : "Waiting for input";
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        Progress.IsIndeterminate = busy;
        Progress.Value = !busy && _verified ? 100 : 0;
        UpdateButtons(status ?? StatusText.Text);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupChecked) return;
        _startupChecked = true;
        await CheckLauncherUpdatesAsync(startup: true);
    }

    private async void Update_Click(object sender, RoutedEventArgs e) =>
        await CheckLauncherUpdatesAsync(startup: false);

    private static string? GetUpdateRepository()
    {
        // Written by the release workflow from the repository that published this app.
        // No credentials or arbitrary user-supplied update URLs are accepted.
        var config = Path.Combine(AppContext.BaseDirectory, "update-repository.txt");
        if (!File.Exists(config)) return null;
        var repo = File.ReadAllText(config).Trim();
        if (!Regex.IsMatch(repo, @"\A[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+\z")) return null;
        var parts = repo.Split('/');
        if (parts[1] is "." or "..") return null;
        return $"https://github.com/{repo}";
    }

    private async Task CheckLauncherUpdatesAsync(bool startup)
    {
        if (_busy || _checkingUpdates) return;
        _checkingUpdates = true;
        UpdateButtons(StatusText.Text);
        try
        {
            var repo = GetUpdateRepository();
            if (repo is null)
            {
                UpdateStatus.Text = "Not connected to GitHub";
                if (!startup) MessageBox.Show(
                    "This source build has no update feed. Install the Setup.exe generated by your repository's release workflow.",
                    "Launcher updates", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var manager = new UpdateManager(new GithubSource(repo, null, false));
            if (!manager.IsInstalled)
            {
                UpdateStatus.Text = "Install release to update";
                if (!startup) MessageBox.Show("Install the packaged launcher from your GitHub Releases page first.", "Launcher updates");
                return;
            }

            UpdateStatus.Text = "Checking GitHub…";
            TryLog($"Checking launcher releases: {repo}");
            var update = await manager.CheckForUpdatesAsync();
            if (update is null)
            {
                UpdateStatus.Text = "Up to date";
                TryLog("No newer stable launcher release found.");
                return;
            }

            UpdateStatus.Text = $"v{update.TargetFullRelease.Version} available";
            TryLog($"New launcher release available: {update.TargetFullRelease.Version}");
            if (_busy) return; // Never interrupt an extraction or build.
            if (MessageBox.Show(
                $"Launcher version {update.TargetFullRelease.Version} is available. Download it and restart the launcher? Game files and build-kit contents will not be updated.",
                "Launcher update", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            SetBusy(true, "Downloading update");
            try
            {
                UpdateStatus.Text = "Downloading…";
                Progress.IsIndeterminate = false;
                Progress.Value = 0;
                await manager.DownloadUpdatesAsync(update, percent =>
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Progress.Value = Math.Clamp(percent, 0, 100);
                        UpdateStatus.Text = $"Downloading {Math.Clamp(percent, 0, 100)}%";
                    })));
                UpdateStatus.Text = "Restarting…";
                TryLog("Launcher update downloaded; applying and restarting.");
                _restartingForUpdate = true;
                manager.ApplyUpdatesAndRestart(update);
            }
            finally
            {
                _restartingForUpdate = false;
                SetBusy(false);
            }
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = "Update check failed";
            TryLog($"Launcher update error: {ex.Message}");
            if (!startup) MessageBox.Show("The update could not be completed. The current launcher can still be used. See the activity log.", "Launcher updates");
        }
        finally
        {
            _checkingUpdates = false;
            UpdateButtons(StatusText.Text);
        }
    }

    private static bool IsUnder(string file, string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private async void Extract_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ExtractButton.IsEnabled || _isoPath is null || _kitPath is null || _toolPath is null) return;
        var iso = _isoPath;
        var kit = _kitPath;
        var tool = _toolPath;
        var assets = Path.Combine(kit, "assets");
        if (IsUnder(iso, assets) || IsUnder(tool, assets))
        {
            MessageBox.Show("Move the original ISO or extraction utility outside the assets folder first.",
                "Unsafe folder location", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (Directory.Exists(assets) &&
            MessageBox.Show("If validation passes, the current assets folder will be renamed to a backup and replaced with the newly extracted files. Continue?",
                "Preserve existing assets", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        string stage = Path.Combine(kit, $".iso-import-{Guid.NewGuid():N}");
        string extracted = Path.Combine(stage, "disc");
        _verified = false;
        SetBusy(true, "Extracting ISO");
        try
        {
            if (Path.GetPathRoot(kit) is string root && root.Length > 0 && !root.StartsWith(@"\\"))
            {
                var drive = new DriveInfo(root);
                if (drive.AvailableFreeSpace < new FileInfo(iso).Length + 256L * 1024 * 1024)
                    throw new IOException("Not enough free space on the build-kit drive. Free at least the ISO size plus 256 MiB.");
            }
            Directory.CreateDirectory(stage);
            TryLog($"Temporary destination: {extracted}");
            // Documented extract mode: extract-xiso <iso> -d <directory>.
            // No rewrite flags, and arguments are passed directly (no shell).
            var start = new ProcessStartInfo(tool) { WorkingDirectory = stage };
            start.ArgumentList.Add(iso);
            start.ArgumentList.Add("-d");
            start.ArgumentList.Add(extracted);
            TryLog("Starting extract-xiso. This can take several minutes.");
            int exit = await RunProcessAsync(start);
            if (exit != 0) throw new IOException($"Extractor exited with code {exit}. Check the log.");
            if (!Directory.Exists(extracted))
                throw new IOException("Extractor did not create the requested output folder.");
            StatusText.Text = "Verifying extracted files";
            if (!await VerifyAssetsAsync(extracted))
            {
                TryLog("The extracted files do not match the documented build target. The current assets folder was not changed.");
                StatusText.Text = "Extraction needs review";
                return;
            }

            string? backup = null;
            if (Directory.Exists(assets))
            {
                backup = Path.Combine(kit, $"assets-backup-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
                Directory.Move(assets, backup);
                TryLog($"Previous assets preserved: {backup}");
            }
            try { Directory.Move(extracted, assets); }
            catch
            {
                if (backup is not null && !Directory.Exists(assets)) Directory.Move(backup, assets);
                throw;
            }
            _verified = true;
            TryLog($"Verified game files staged: {assets}");
            TryLog("Extraction complete. You can stop here or use Run build when ready.");
            StatusText.Text = "Extraction complete";
            try
            {
                if (Directory.Exists(stage) && !Directory.EnumerateFileSystemEntries(stage).Any())
                    Directory.Delete(stage);
            }
            catch (IOException) { /* Harmless leftover empty staging folder. */ }
            catch (UnauthorizedAccessException) { /* Harmless leftover empty staging folder. */ }
        }
        catch (Exception ex)
        {
            TryLog($"Extraction failed: {ex.Message}");
            StatusText.Text = "Extraction failed";
        }
        finally
        {
            if (!_verified && Directory.Exists(stage)) TryLog($"Partial or unverified extraction preserved at: {stage}");
            SetBusy(false);
        }
    }

    private async Task<bool> VerifyAssetsAsync(string directory)
    {
        bool all = true;
        foreach (var (name, expected) in Targets)
        {
            string file = Path.Combine(directory, name);
            if (!File.Exists(file))
            {
                TryLog($"MISSING: {name}");
                all = false;
                continue;
            }
            string actual = await HashAsync(file);
            bool matches = string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
            TryLog($"{(matches ? "MATCH" : "MISMATCH")}: {name} SHA-256 {actual}");
            if (!matches) TryLog($"Expected: {expected}");
            all &= matches;
        }
        foreach (var file in new[] { "AO4.Splash.xex" })
        {
            if (File.Exists(Path.Combine(directory, file))) continue;
            TryLog($"MISSING: {file}");
            all = false;
        }
        foreach (var folder in new[] { "Data", "Movies", "Content" })
        {
            if (Directory.Exists(Path.Combine(directory, folder))) continue;
            TryLog($"MISSING directory: {folder}");
            all = false;
        }
        TryLog(all ? "Disc layout and target hashes match." : "Disc layout or target hashes did not match.");
        return all;
    }

    private static Task<string> HashAsync(string file) => Task.Run(() =>
    {
        using var input = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    });

    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !_verified || _kitPath is null) return;
        var kit = _kitPath;
        SetBusy(true, "Checking build prerequisites");
        try
        {
            _verified = await VerifyAssetsAsync(Path.Combine(kit, "assets"));
            if (!_verified) { StatusText.Text = "Assets not verified"; return; }
            var tu = Path.Combine(kit, "title_update", TuName);
            if (!File.Exists(tu) || !string.Equals(await HashAsync(tu), TuHash, StringComparison.OrdinalIgnoreCase))
            {
                TryLog($"Required Title Update 1 is missing or mismatched: {tu}");
                StatusText.Text = "Check Title Update 1";
                return;
            }
            if (MessageBox.Show("Run the existing build kit? Its compiler dependencies are still required.",
                "Start build", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            { StatusText.Text = "Assets verified"; return; }
            StatusText.Text = "Building";
            var start = new ProcessStartInfo("cmd.exe") { WorkingDirectory = kit };
            start.ArgumentList.Add("/d");
            start.ArgumentList.Add("/c");
            start.ArgumentList.Add("build_from_dump.bat");
            start.Environment["AO2DC_NO_PAUSE"] = "1";
            int result = await RunProcessAsync(start);
            TryLog($"Build exited with code {result}.");
            StatusText.Text = result == 0 ? "Build finished" : "Build failed — see log";
        }
        catch (Exception ex) { TryLog($"Build error: {ex.Message}"); StatusText.Text = "Build error"; }
        finally { SetBusy(false); }
    }

    private async Task<int> RunProcessAsync(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start process.");
        process.StandardInput.Close();
        async Task Pump(StreamReader reader, string prefix)
        {
            while (await reader.ReadLineAsync() is string line)
                TryLog(prefix + line);
        }
        var stdout = Pump(process.StandardOutput, "");
        var stderr = Pump(process.StandardError, "[stderr] ");
        await Task.WhenAll(process.WaitForExitAsync(), stdout, stderr);
        return process.ExitCode;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_busy || _restartingForUpdate) return;
        e.Cancel = true;
        MessageBox.Show("Wait for extraction or the build to finish before closing.", "Work in progress");
    }

    private void TryLog(string line)
    {
        string text = $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}";
        // Bound the on-screen text while preserving full diagnostic output on disk.
        if (LogBox.Text.Length > 200000) LogBox.Text = LogBox.Text.Substring(LogBox.Text.Length - 100000);
        LogBox.AppendText(text);
        LogBox.ScrollToEnd();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            File.AppendAllText(_logPath, text);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
