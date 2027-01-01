using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Velopack;
using Velopack.Sources;

namespace AO2DCLauncher;

public partial class MainWindow : Window
{
    private static readonly (string File, string Sha256)[] Targets =
    {
        ("default.xex", "76de620af99c6a1f4c15972b726074e9c6219950842a50aecd45971dcf98bf38"),
        ("AO4.Main.xex", "bedc9c918716454fdf6573af154073052272597c8b43329ed24c62b62cc2c137"),
        ("Engine.BuildInfo.xex", "575af0d4d5ceb1e51c1a0fc5c918d35467d02b06fc11dc6fa765c7c5b5cb0e52")
    };
    private const string TuName = "TU_12K22DB_000001C000000.000000000008B";
    private const string TuHash = "12a417208649711a53687ea33be0049409b965cae7cd82d9406ed2bd536f5675";
    private static readonly string[] DlcNames = { "8BBB0270061C248F30443C9885CB502300E2C03D45", "9DDFDADC8879D83BEE746E3C54945866E095576745" };
    private string? _source, _kitPath, _tuPath;
    private bool _busy, _verified, _checkingUpdates, _startupChecked, _restartingForUpdate;
    private bool _gameRunning;
    private DependencyReport? _dependencies;
    private FsrPreference _fsrPreference;
    private int _buildJobsPreference;
    private CancellationTokenSource? _kitDownloadCts;
    private static string LauncherVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.5.1";
    private readonly string _logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AO2DCLauncher", "launcher.log");
    private string PathsFile => Path.Combine(Path.GetDirectoryName(_logPath)!, "install-paths.json");
    private string BuildPreferenceFile => Path.Combine(Path.GetDirectoryName(_logPath)!, "build-fsr-preference.txt");
    private string BuildJobsFile => Path.Combine(Path.GetDirectoryName(_logPath)!, "build-jobs-preference.txt");
    private string SettingsFile => Path.Combine(_kitPath!, "settings", "hardware.toml");
    private string BuildFolder => Path.Combine(_kitPath!, "out", "build", "win-amd64-release");
    private string GameExe => Path.Combine(BuildFolder, "ArmyOfTwoTDC X360 Recomp.exe");
    private string BuildMarker => Path.Combine(_kitPath!, ".launcher-build-tu1-ok");
    private bool HasKit() => _kitPath is not null &&
        File.Exists(Path.Combine(_kitPath, "build_from_dump.bat")) &&
        File.Exists(Path.Combine(_kitPath, "ao2dc_manifest.toml"));
    private bool HasSource() => _source is not null && (File.Exists(_source) || Directory.Exists(_source));
    private bool HasTuSelection() => HasKit() && (_tuPath is not null && File.Exists(_tuPath) ||
        File.Exists(Path.Combine(_kitPath!, "title_update", TuName)));
    private bool HasOutput() => HasKit() && File.Exists(GameExe) &&
        new[] { "ao2dc_AO4_Main.dll", "ao2dc_Engine_BuildInfo.dll", "rexruntime.dll", "rexgpu-xenos.dll" }
          .All(f => File.Exists(Path.Combine(BuildFolder, f)));
    private bool ReadyToPlay() => _verified && HasOutput() && File.Exists(BuildMarker);
    private bool Locked => _busy || _checkingUpdates || _gameRunning;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"US release  /  Launcher v{LauncherVersion}";
        TryLog($"Launcher v{LauncherVersion} started.");
        try
        {
            if (File.Exists(PathsFile))
            {
                var paths = JsonSerializer.Deserialize<string?[]>(File.ReadAllText(PathsFile));
                if (paths?.Length == 3)
                {
                    _source = paths[0]; _kitPath = paths[1]; _tuPath = paths[2];
                }
            }
        }
        catch (Exception ex) { TryLog($"Could not restore paths: {ex.Message}"); }
        LoadBuildPreference();
        LoadJobsPreference();
        InitializeFeatures();
        RefreshPaths(); LoadSettings(); UpdateButtons();
    }

    private void LoadBuildPreference()
    {
        try
        {
            _fsrPreference = BuildRecovery.ParsePreference(File.Exists(BuildPreferenceFile) ? File.ReadAllText(BuildPreferenceFile) : null);
        }
        catch (Exception ex) { TryLog("Could not load build preference: " + ex.Message); _fsrPreference = FsrPreference.Auto; }
        SelectTag(FsrBuildModeBox, _fsrPreference.ToString());
        FsrBuildModeBox.SelectionChanged += FsrBuildMode_Changed;
    }

    private void FsrBuildMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Locked) return;
        FsrPreference choice = BuildRecovery.ParsePreference(SelectedTag(FsrBuildModeBox));
        if (choice == _fsrPreference) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BuildPreferenceFile)!);
            string temp = BuildPreferenceFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, choice.ToString());
            File.Move(temp, BuildPreferenceFile, overwrite: true);
            _fsrPreference = choice;
            TryLog("FSR build preference saved: " + choice);
        }
        catch (Exception ex)
        {
            FsrBuildModeBox.SelectionChanged -= FsrBuildMode_Changed;
            SelectTag(FsrBuildModeBox, _fsrPreference.ToString());
            FsrBuildModeBox.SelectionChanged += FsrBuildMode_Changed;
            ReportError("Build preference not saved", ex);
        }
    }

    private bool? LastFsrBuild()
    {
        try { return HasKit() && HasOutput() && File.Exists(BuildMarker) ? BuildRecovery.MarkerFsr(File.ReadAllText(BuildMarker)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void RefreshFsrBuildStatus()
    {
        bool? last = LastFsrBuild();
        FsrBuildStatus.Text = last switch
        {
            true => "Last successful build: includes FSR.",
            false => "Last successful build: no FSR. Use Bilinear output scaling.",
            null => "FSR support not recorded for this build. Build again to verify."
        };
        FsrScalingItem.IsEnabled = last != false;
    }

    private void LoadJobsPreference()
    {
        for (int jobs = 1; jobs <= BuildResources.MaxJobs; jobs++)
        {
            string label = jobs switch { 1 => "1 job — minimum parallelism", 2 => "2 jobs — low memory", 4 => "4 jobs — balanced",
                8 => "8 jobs — performance", _ => jobs + " jobs" };
            BuildJobsBox.Items.Add(new ComboBoxItem { Content = label, Tag = BuildResources.PreferenceTag(jobs) });
        }
        try { _buildJobsPreference = BuildResources.ParsePreference(File.Exists(BuildJobsFile) ? File.ReadAllText(BuildJobsFile) : null); }
        catch (Exception ex) { TryLog("Could not restore build job preference: " + ex.Message); _buildJobsPreference = 0; }
        SelectTag(BuildJobsBox, BuildResources.PreferenceTag(_buildJobsPreference));
        BuildJobsBox.SelectionChanged += BuildJobs_Changed;
    }

    private void BuildJobs_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Locked) return;
        int choice = BuildResources.ParsePreference(SelectedTag(BuildJobsBox));
        if (choice == _buildJobsPreference) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BuildJobsFile)!);
            string temp = BuildJobsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, BuildResources.PreferenceTag(choice));
            File.Move(temp, BuildJobsFile, overwrite: true);
            _buildJobsPreference = choice;
            TryLog("Compilation job preference saved: " + BuildResources.PreferenceTag(choice));
            RefreshResources();
        }
        catch (Exception ex)
        {
            BuildJobsBox.SelectionChanged -= BuildJobs_Changed;
            SelectTag(BuildJobsBox, BuildResources.PreferenceTag(_buildJobsPreference));
            BuildJobsBox.SelectionChanged += BuildJobs_Changed;
            ReportError("Build job preference not saved", ex);
        }
    }

    private void RefreshResources_Click(object sender, RoutedEventArgs e) => RefreshResources();

    private BuildResourcePlan RefreshResources()
    {
        var hardware = BuildResources.Read(_kitPath);
        var plan = BuildResources.Plan(hardware, _buildJobsPreference);
        ResourceSummaryText.Text = BuildResources.Summary(hardware, plan);
        ResourceWarningText.Text = (plan.BlockReason is null ? "" : plan.BlockReason + "\n") + string.Join("\n", plan.Warnings);
        GameResourceText.Text = ResourceSummaryText.Text + (plan.BlockReason is not null ? "\nBuild blocked: free disk space first." :
            plan.Warnings.Length > 0 ? "\nReview resource warnings in Settings before building." : "");
        return plan;
    }

    private BuildResourcePlan? ConfirmBuildResources()
    {
        var plan = RefreshResources();
        TryLog("Build resources: " + ResourceSummaryText.Text);
        if (plan.BlockReason is not null)
        {
            TryLog("Resource preflight blocked: " + plan.BlockReason);
            MessageBox.Show(plan.BlockReason, "Insufficient build space", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = "Build not started — free disk space and use Build only";
            return null;
        }
        foreach (string warning in plan.Warnings) TryLog("Resource warning: " + warning);
        if (plan.Warnings.Length > 0 && MessageBox.Show(string.Join("\n\n", plan.Warnings) +
            $"\n\nContinue with at most {plan.Jobs} concurrent compiler jobs? The launcher will not delete files, change system RAM settings, or clear the build cache.",
            "Build resource warnings", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            TryLog("Build canceled at resource preflight. Existing files preserved.");
            StatusText.Text = "Build not started — adjust resources and use Build only";
            return null;
        }
        return plan;
    }

    private void RefreshPaths()
    {
        IsoPathBox.Text = _source ?? "";
        KitPathBox.Text = _kitPath ?? "";
        TuPathBox.Text = File.Exists(_tuPath) ? _tuPath! : (HasKit() && File.Exists(Path.Combine(_kitPath!, "title_update", TuName)) ? Path.Combine(_kitPath!, "title_update", TuName) : _tuPath ?? "");
        IsoInfoText.Text = HasSource() ? (Directory.Exists(_source) ? "Extracted disc folder" : "Disc image — built-in read-only extraction") : "Choose an ISO or a folder containing default.xex.";
        RefreshResources();
        RefreshFeatureState();
        DlcStatus.Text = HasKit() ? $"{DlcNames.Count(n => File.Exists(Path.Combine(_kitPath!, "dlc", n)))} of 2 supported DLC packages present." : "Select the native build kit first.";
    }
    private void RememberPaths()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathsFile)!);
            File.WriteAllText(PathsFile, JsonSerializer.Serialize(new[] { _source, _kitPath, _tuPath }));
        }
        catch (Exception ex) { TryLog($"Could not remember paths: {ex.Message}"); }
        RefreshPaths(); UpdateButtons();
    }
    private void BrowseIso_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select your Xbox 360 ISO", Filter = "Disc image (*.iso)|*.iso", CheckFileExists = true };
        if (dialog.ShowDialog() == true) { _source = dialog.FileName; RememberPaths(); }
    }
    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the extracted disc folder containing default.xex" };
        if (dialog.ShowDialog() == true) { _source = dialog.FolderName; RememberPaths(); }
    }
    private async void BrowseKit_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the extracted native build kit" };
        if (dialog.ShowDialog() != true) return;
        _kitPath = dialog.FolderName; _verified = false; RememberPaths(); LoadSettings();
        if (HasKit() && Directory.Exists(Path.Combine(_kitPath!, "assets"))) await VerifyInstalled();
    }
    private void BrowseTu_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select your Title Update 1 package", Filter = "All files (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog() == true) { _tuPath = dialog.FileName; RememberPaths(); }
    }

    private void ManualKit_Click(object sender, RoutedEventArgs e) => OpenExternal(BuildKitDownloader.ReleasePage);
    private async void DownloadKit_Click(object sender, RoutedEventArgs e)
    {
        if (Locked) return;
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a short local parent folder for the new build kit",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog() != true) return;
        string parent = dialog.FolderName;
        string target = BuildKitDownloader.TargetDirectory(parent);
        if (Directory.Exists(target) || File.Exists(target))
        {
            MessageBox.Show("A kit folder already exists there. Use Choose folder to select the existing kit or choose a different parent folder.",
                "Existing build kit", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (target.Length > BuildKitDownloader.MaxProjectPath)
        {
            MessageBox.Show("Choose a shorter local folder. The upstream build requires a project path of at most 96 characters with FSR.",
                "Build kit path", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show($"Download official upstream AO2DC-Recomp {BuildKitDownloader.Version} (about {BuildKitDownloader.ExpectedBytes / 1048576d:F0} MiB) from GitHub and extract into:\n{target}\n\nThe launcher checks the pinned SHA-256 before extraction. Your existing kits, game files, saves and settings will not be overwritten. The new kit will be selected; your own ISO and Title Update 1 are still required.",
            "Download build kit", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        using var cts = new CancellationTokenSource();
        _kitDownloadCts = cts;
        SetBusy(true, "Downloading verified upstream build kit");
        Progress.IsIndeterminate = false; Progress.Value = 0;
        CancelKitButton.Visibility = Visibility.Visible; CancelKitButton.IsEnabled = true;
        try
        {
            var progress = new Progress<KitProgress>(p =>
            {
                if (_kitDownloadCts != cts || cts.IsCancellationRequested) return;
                StatusText.Text = p.Status;
                Progress.Value = Math.Clamp(p.Percent, 0, 100);
            });
            string installed = await Task.Run(() => BuildKitDownloader.InstallAsync(parent, progress, cts.Token,
                line => Dispatcher.BeginInvoke(new Action(() => TryLog(line)))));
            _kitPath = installed; _verified = false;
            RememberPaths(); LoadSettings();
            StatusText.Text = "Build kit ready — select game source and Title Update 1";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            TryLog("Build kit download canceled; previous installation unchanged.");
            StatusText.Text = "Download canceled — prior kit unchanged";
        }
        catch (Exception ex) { ReportError("Build kit setup failed", ex); }
        finally
        {
            _kitDownloadCts = null; CancelKitButton.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }
    private void CancelKit_Click(object sender, RoutedEventArgs e)
    {
        if (_kitDownloadCts is null) return;
        CancelKitButton.IsEnabled = false;
        StatusText.Text = "Canceling build-kit download or extraction…";
        _kitDownloadCts.Cancel();
    }
    private void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenExternal(Path.GetDirectoryName(_logPath)!);
    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(LogBox.Text);
            MessageBox.Show("Recent diagnostics copied. Review and redact personal paths or sensitive details before sharing.", "Diagnostics");
        }
        catch (Exception ex) { ReportError("Could not copy diagnostics", ex); }
    }
    private void OpenKit_Click(object sender, RoutedEventArgs e)
    {
        if (HasKit()) OpenExternal(_kitPath!);
    }
    private void OpenExternal(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { TryLog($"Could not open: {ex.Message}"); }
    }
    private void UpdateButtons(string? status = null)
    {
        bool toolsReady = _dependencies?.Ready == true;
        ExtractButton.IsEnabled = !Locked && toolsReady && HasSource() && HasKit() && HasTuSelection();
        BuildButton.IsEnabled = !Locked && toolsReady && HasKit() && HasTuSelection() && Directory.Exists(Path.Combine(_kitPath!, "assets"));
        VerifyButton.IsEnabled = !Locked && HasKit();
        CheckDependenciesButton.IsEnabled = !Locked;
        GitCheckButton.IsEnabled = !Locked && GitExe(_dependencies) is not null;
        InstallDependenciesButton.IsEnabled = !Locked && _dependencies?.WingetPath is not null && _dependencies.Installable.Count > 0;
        VsSetupButton.IsEnabled = !Locked && _dependencies?.Items.Any(i => i.PackageId is null && !i.Ready) == true;
        PlayButton.IsEnabled = !Locked && ReadyToPlay();
        InputsPanel.IsEnabled = !Locked;
        SettingsPanel.IsEnabled = !Locked;
        LibraryPanel.IsEnabled = !Locked;
        PerformancePanel.IsEnabled = !Locked;
        ModPanel.IsEnabled = !Locked;
        UpdateButton.IsEnabled = !Locked;
        InstallState.Text = ReadyToPlay() ? "Installed — ready to play" : _verified ? "Files verified — build required" : "Installation not verified";
        if (status is not null) StatusText.Text = status;
        else if (!Locked) StatusText.Text = ReadyToPlay() ? "Ready to play" :
            _kitPath is not null && !HasKit() ? "Choose the folder containing build_from_dump.bat and ao2dc_manifest.toml" :
            HasKit() && _dependencies?.Ready == false ? "Missing build tools — check Build dependencies" :
            ExtractButton.IsEnabled ? "Ready to install" : "Select the required files";
    }
    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        Progress.IsIndeterminate = busy;
        if (!busy) Progress.Value = _verified ? 100 : 0;
        UpdateButtons(status ?? StatusText.Text);
    }
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupChecked) return;
        _startupChecked = true;
        await CheckDependencies();
        if (HasKit() && Directory.Exists(Path.Combine(_kitPath!, "assets"))) await VerifyInstalled();
        await CheckLauncherUpdatesAsync(startup: true);
    }
    private async void Update_Click(object sender, RoutedEventArgs e) => await CheckLauncherUpdatesAsync(startup: false);
    private async Task<DependencyReport> ScanDependencies()
    {
        DependenciesStatus.Text = "Checking build tools…";
        var report = await Task.Run(DependencyChecker.ScanAsync);
        _dependencies = report;
        DependenciesStatus.Text = report.Ready ? $"All {report.Items.Count} build tools detected" : "Missing or outdated: " + report.Missing;
        DependenciesDetails.Text = string.Join(Environment.NewLine, report.Items.Select(i =>
            (i.Ready ? "Ready: " : "Action needed: ") + i.Name + " — " + i.Detail));
        if (report.WingetPath is null && report.Installable.Count > 0)
            DependenciesDetails.Text += Environment.NewLine + "WinGet unavailable. Install or update Microsoft App Installer, or install these tools from their official sites.";
        foreach (var item in report.Items)
            TryLog($"Dependency {(item.Ready ? "ready" : "missing")}: {item.Name} — {item.Detail}" +
                (item.Executable is null ? "" : $" ({item.Executable})"));
        UpdateButtons(StatusText.Text);
        return report;
    }
    private async Task CheckDependencies()
    {
        if (Locked) return;
        SetBusy(true, "Checking build dependencies");
        try
        {
            var report = await ScanDependencies();
            StatusText.Text = report.Ready ? "Build dependencies detected" : "Missing build tools — see Build dependencies";
        }
        catch (Exception ex)
        {
            _dependencies = null;
            DependenciesStatus.Text = "Dependency check failed — see Diagnostics";
            TryLog("Dependency check failed: " + ex.Message);
            StatusText.Text = "Dependency check failed — retry";
        }
        finally { SetBusy(false); }
    }
    private async void CheckDependencies_Click(object sender, RoutedEventArgs e) => await CheckDependencies();
    private static string? GitExe(DependencyReport? report) =>
        report?.Items.FirstOrDefault(i => i.PackageId == "Git.Git" && i.Ready)?.Executable;

    private void ShowGitResult(GitProbeResult result)
    {
        string label = result.Remote == GitRemote.ReXGlue ? "ReXGlue SDK" : "FidelityFX (optional)";
        TryLog($"GitHub access: {label} — {result.Description}. No credentials requested by the probe.");
    }

    private async void GitCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Locked || _dependencies is not { } report || GitExe(report) is not string git) return;
        SetBusy(true, "Testing public GitHub repositories");
        GitCheckStatus.Text = "Checking GitHub with the detected Git executable…";
        try
        {
            var results = await Task.WhenAll(
                BuildRecovery.ProbeAsync(git, report.BuildPath, GitRemote.ReXGlue),
                BuildRecovery.ProbeAsync(git, report.BuildPath, GitRemote.FidelityFx));
            foreach (var result in results) ShowGitResult(result);
            GitCheckStatus.Text = $"ReXGlue SDK: {results[0].Description}. FidelityFX (optional): {results[1].Description}.";
            StatusText.Text = results[0].Reachable ? (results[1].Reachable ? "GitHub repositories reachable" :
                "Git works — optional FSR unavailable; Automatic can build without it") :
                "GitHub SDK access not confirmed — the supplied kit may already contain the SDK";
        }
        catch (Exception ex) { ReportError("GitHub check failed", ex); }
        finally { SetBusy(false); }
    }
    private async Task<DependencyReport> RequireDependencies()
    {
        if (_fsrPreference == FsrPreference.Enabled && _kitPath is not null)
            _ = BuildRecovery.Decide(_fsrPreference, Path.GetFullPath(_kitPath).Length, null, null);
        StatusText.Text = "Checking build dependencies";
        var report = await ScanDependencies();
        if (!report.Ready) throw new IOException("Missing or outdated build tools: " + report.Missing +
            ". Use Build dependencies to install them and then recheck. Your game files do not need to be extracted again.");
        return report;
    }
    private void VsSetup_Click(object sender, RoutedEventArgs e)
    {
        if (Locked) return;
        if (MessageBox.Show("In Visual Studio Installer, install or modify Visual Studio 2022 Build Tools and choose Desktop development with C++ (including Windows SDK and CMake tools). Then return here and check dependencies. Open setup?", "Visual Studio C++ tools", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
        OpenExternal(_dependencies?.VisualStudioInstaller ?? "https://visualstudio.microsoft.com/downloads/#build-tools-for-visual-studio-2022");
    }
    private async void InstallDependencies_Click(object sender, RoutedEventArgs e)
    {
        if (Locked) return;
        SetBusy(true, "Checking missing dependencies");
        try
        {
            var report = await ScanDependencies();
            if (report.WingetPath is null || report.Installable.Count == 0)
            {
                StatusText.Text = report.Ready ? "Build dependencies detected" : "Manual setup required — see Build dependencies";
                return;
            }
            var packages = report.Installable;
            string description = string.Join(Environment.NewLine, packages.Select(i => i.Name + " (" + i.PackageId + ")"));
            if (MessageBox.Show("Install these packages from the WinGet community source?\n\n" + description +
                "\n\nInstallers open interactively; review their prompts, licenses and any administrator requests. This can require several GB. No game files will be changed. Visual Studio C++ setup is handled separately.",
                "Install missing dependencies", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            { StatusText.Text = "Dependency installation canceled"; return; }
            foreach (var package in packages)
            {
                StatusText.Text = "Installing " + package.Name + " — follow installer prompts";
                TryLog("Starting interactive WinGet installer: " + package.PackageId);
                var start = new ProcessStartInfo(report.WingetPath)
                {
                    UseShellExecute = false, CreateNoWindow = false,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                };
                foreach (string arg in DependencyChecker.InstallArguments(package.PackageId!)) start.ArgumentList.Add(arg);
                using var process = Process.Start(start) ?? throw new IOException("Could not start WinGet.");
                await process.WaitForExitAsync();
                TryLog($"WinGet {package.PackageId} exited with code {process.ExitCode}.");
                if (process.ExitCode != 0)
                {
                    TryLog("Installer did not report success; stopping remaining installations. Recheck and try again if needed.");
                    break;
                }
            }
            // Registry PATH is re-read, plus standard locations, without restarting or changing the global environment.
            var recheck = await ScanDependencies();
            StatusText.Text = recheck.Ready ? "Dependencies ready — use Build only for existing game files" :
                "Some tools remain missing — see Build dependencies; restart launcher if required";
        }
        catch (Exception ex)
        {
            TryLog("Dependency installation error: " + ex.Message);
            StatusText.Text = "Dependency installation did not complete — recheck tools";
            MessageBox.Show(ex.Message, "Dependency installation", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { SetBusy(false); }
    }
    private static string BackupName(string path) => path + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
    private static bool Same(string a, string b) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    private static bool Within(string a, string b) => Same(a, b) || Path.GetFullPath(a).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private async void Extract_Click(object sender, RoutedEventArgs e)
    {
        if (Locked || !ExtractButton.IsEnabled) return;
        if (!ConfirmBuild("Import your disc and run the selected native build kit? Existing assets and title update folders, if replaced, will be backed up.")) return;
        SetBusy(true, "Importing game");
        string kit = _kitPath!, source = _source!, assets = Path.Combine(kit, "assets");
        string stage = Path.Combine(kit, ".import-" + Guid.NewGuid().ToString("N"));
        try
        {
            var deps = await RequireDependencies();
            await ValidateSelectedTu();
            var initialDisk = BuildResources.Read(kit).KitFreeSpace;
            if (initialDisk is long bytes && bytes < BuildResources.MinimumBuildDisk)
                throw new IOException("Less than 2 GiB is free on the build-kit drive. Free unrelated disk space before importing or building. No existing assets were replaced.");
            if (!Same(source, assets) && File.Exists(source) && initialDisk is long free &&
                free - new FileInfo(source).Length < BuildResources.RecommendedDisk &&
                free >= new FileInfo(source).Length + 256L * 1024 * 1024 &&
                MessageBox.Show("After extracting this ISO, estimated free build space may be below the recommended 15 GB. Existing backups also consume space. Import anyway? You can use Build only later after freeing unrelated files.",
                    "Low projected storage", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                TryLog("Import canceled after projected build-space warning. Existing files preserved.");
                StatusText.Text = "Import not started — free disk space";
                return;
            }
            _verified = false;
            if (!Same(source, assets))
            {
                if (Within(source, assets) || Within(stage, source))
                    throw new IOException("Choose a source outside the existing assets folder and separate from the build kit.");
                if (File.Exists(source) && new DriveInfo(Path.GetPathRoot(kit)!).AvailableFreeSpace < new FileInfo(source).Length + 256L * 1024 * 1024)
                    throw new IOException("Free at least the ISO size plus 256 MiB for extraction, and additional space for the build.");
                TryLog($"Importing into: {stage}");
                Progress.IsIndeterminate = false; Progress.Value = 0;
                var progress = new Progress<double>(p => Progress.Value = Math.Clamp(p, 0, 100));
                await Task.Run(() =>
                {
                    if (Directory.Exists(source)) CopyTree(source, stage);
                    else DiscImage.Extract(source, stage, progress);
                });
                Progress.IsIndeterminate = true;
                StatusText.Text = "Verifying disc hashes";
                if (!await VerifyAssetsAsync(stage)) throw new IOException("Unsupported disc layout or hashes. Existing files were not replaced.");
                SwapDirectory(stage, assets);
            }
            await InstallSelectedTu();
            await BuildCore(deps);
        }
        catch (Exception ex) { ReportError("Installation failed", ex); }
        finally
        {
            if (Directory.Exists(stage)) TryLog($"Uninstalled staging files preserved: {stage}");
            RefreshPaths(); LoadSettings(); SetBusy(false);
        }
    }
    private static void CopyTree(string source, string dest)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked source directories are not supported.");
        Directory.CreateDirectory(dest);
        foreach (string file in Directory.EnumerateFiles(source))
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked files are not supported.");
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
        }
        foreach (string directory in Directory.EnumerateDirectories(source))
            CopyTree(directory, Path.Combine(dest, Path.GetFileName(directory)));
    }
    private void SwapDirectory(string staging, string destination)
    {
        string? backup = null;
        if (Directory.Exists(destination))
        {
            backup = BackupName(destination);
            Directory.Move(destination, backup);
            TryLog($"Previous files preserved: {backup}");
        }
        try { Directory.Move(staging, destination); }
        catch
        {
            if (backup is not null && !Directory.Exists(destination)) Directory.Move(backup, destination);
            throw;
        }
    }
    private async Task<string> ValidateSelectedTu()
    {
        string installed = Path.Combine(_kitPath!, "title_update", TuName);
        string file = File.Exists(_tuPath) ? _tuPath! : installed;
        if (!File.Exists(file) || !string.Equals(await HashAsync(file), TuHash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Title Update 1 is missing or its SHA-256 does not match the supported US update.");
        if (!File.Exists(_tuPath)) TryLog("Using the verified Title Update 1 already in the build kit.");
        return file;
    }
    private async Task InstallSelectedTu()
    {
        string source = await ValidateSelectedTu();
        string directory = Path.Combine(_kitPath!, "title_update");
        string target = Path.Combine(directory, TuName);
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Count() == 1 &&
            File.Exists(target) && string.Equals(await HashAsync(target), TuHash, StringComparison.OrdinalIgnoreCase))
        {
            _tuPath = target; RememberPaths(); return;
        }
        string stage = Path.Combine(_kitPath!, ".tu-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        File.Copy(source, Path.Combine(stage, TuName));
        if (!string.Equals(await HashAsync(Path.Combine(stage, TuName)), TuHash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The copied title update failed validation.");
        SwapDirectory(stage, directory);
        _tuPath = target; RememberPaths();
    }
    private async Task<bool> VerifyAll()
    {
        if (!HasKit()) return false;
        if (!await VerifyAssetsAsync(Path.Combine(_kitPath!, "assets"))) return false;
        string tu = Path.Combine(_kitPath!, "title_update");
        string file = Path.Combine(tu, TuName);
        if (!File.Exists(file) || Directory.EnumerateFileSystemEntries(tu).Count() != 1 ||
            !string.Equals(await HashAsync(file), TuHash, StringComparison.OrdinalIgnoreCase))
        { TryLog("Title Update 1 is missing, mismatched or accompanied by extra files."); return false; }
        TryLog("Required Title Update 1 verified.");
        return true;
    }
    private async void Verify_Click(object sender, RoutedEventArgs e) => await VerifyInstalled();
    private async Task VerifyInstalled()
    {
        if (Locked || !HasKit()) return;
        SetBusy(true, "Verifying installed files");
        try { _verified = await VerifyAll(); StatusText.Text = _verified ? (ReadyToPlay() ? "Ready to play" : "Verified — build once to enable Play") : "Verification failed — see Diagnostics"; }
        catch (Exception ex) { _verified = false; ReportError("Verification failed", ex); }
        finally { SetBusy(false); }
    }
    private bool ConfirmBuild(string message) => MessageBox.Show(message + "\n\nOnly run a trusted build kit. Its C++ compiler dependencies are required and the first build may take 30–90 minutes." +
        (_fsrPreference == FsrPreference.Auto ? "\n\nAutomatic FSR mode will skip the optional SDK when unavailable and may retry a failed FSR download once without FSR." : ""),
        "Local recompilation", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    private async void Build_Click(object sender, RoutedEventArgs e)
    {
        if (Locked || !BuildButton.IsEnabled || !ConfirmBuild("Build the verified game files with the selected kit?")) return;
        SetBusy(true, "Checking build prerequisites");
        try
        {
            var deps = await RequireDependencies();
            var disk = BuildResources.Read(_kitPath).KitFreeSpace;
            if (disk is long bytes && bytes < BuildResources.MinimumBuildDisk)
                throw new IOException("Less than 2 GiB is free on the build-kit drive. Free unrelated disk space before starting. No existing assets were replaced.");
            await InstallSelectedTu();
            await BuildCore(deps);
        }
        catch (Exception ex) { ReportError("Build failed", ex); }
        finally { RefreshPaths(); LoadSettings(); SetBusy(false); }
    }
    private async Task BuildCore(DependencyReport deps)
    {
        // Check actual free resources before invalidating any existing successful build marker.
        var resources = ConfirmBuildResources();
        if (resources is null) return;
        _verified = false;
        if (File.Exists(BuildMarker)) File.Delete(BuildMarker);
        StatusText.Text = "Verifying game and title update";
        _verified = await VerifyAll();
        if (!_verified) throw new IOException("Game or title update verification failed.");
        int pathLength = Path.GetFullPath(_kitPath!).Length;
        string? legacyFlag = Environment.GetEnvironmentVariable("AO2DC_FSR");
        GitProbeResult? probe = null;
        if (BuildRecovery.NeedsFsrProbe(_fsrPreference, pathLength, legacyFlag))
        {
            StatusText.Text = "Checking optional FidelityFX SDK";
            string git = GitExe(deps) ?? throw new IOException("Git is not available. Recheck build dependencies.");
            probe = await BuildRecovery.ProbeAsync(git, deps.BuildPath, GitRemote.FidelityFx);
            ShowGitResult(probe);
            GitCheckStatus.Text = "FidelityFX (optional): " + probe.Description + ".";
        }
        var decision = BuildRecovery.Decide(_fsrPreference, pathLength, legacyFlag, probe);
        TryLog($"FSR build: {(decision.Enabled ? "enabled" : "disabled")} — {decision.Reason}.");
        // Both attempts use the same verified files and incremental build directory.
        var attempt = await BuildRecovery.RunWithFallbackAsync(_fsrPreference, decision.Enabled,
            enabled => RunNativeBuild(deps, enabled, resources.Jobs),
            () => TryLog("Optional FidelityFX download failed. Retrying once without FSR; no ISO re-import or asset changes."));
        bool fsrEnabled = attempt.FsrEnabled;
        if (attempt.ExitCode != 0 || !HasOutput())
        {
            string stage = attempt.Log.Stage ?? "Native build";
            string hint = fsrEnabled && attempt.Log.FidelityFxDownloadFailed
                ? "FidelityFX could not be downloaded. Set FidelityFX build support to Automatic or Disabled in Settings and use Build only."
                : attempt.Log.PythonInterpreterMissing
                ? "CMake could not find Python 3. Run Check dependencies, install Python if missing, and use Build only. If it is already detected, check Diagnostics for a stale CMake Python path."
                : "Review the first native error in Diagnostics, then use Build only. No ISO re-import is needed if the files remain verified.";
            throw new IOException($"{stage}: build exited with code {attempt.ExitCode} or did not produce all required output files. {hint}");
        }
        File.WriteAllText(BuildMarker, BuildRecovery.Marker(TuHash, fsrEnabled));
        TryLog($"Native build completed with FSR {(fsrEnabled ? "enabled" : "disabled")}.");
        StatusText.Text = fsrEnabled ? "Build complete — ready to play" : "Build complete (no FSR) — ready to play";
    }

    private async Task<NativeBuildResult> RunNativeBuild(DependencyReport deps, bool fsrEnabled, int jobs)
    {
        StatusText.Text = "Compiling locally — " + (fsrEnabled ? "FSR enabled" : "FSR disabled");
        var start = new ProcessStartInfo("cmd.exe") { WorkingDirectory = _kitPath! };
        start.ArgumentList.Add("/d"); start.ArgumentList.Add("/c"); start.ArgumentList.Add("build_from_dump.bat");
        BuildRecovery.ApplyBuildEnvironment(start, deps.BuildPath, fsrEnabled);
        BuildResources.ApplyJobLimit(start, jobs);
        TryLog($"Compiler job limit: {jobs} (CMAKE_BUILD_PARALLEL_LEVEL; per-build child environment only).");
        var log = new BuildAttemptLog();
        NinjaBatch? batch = null;
        var elapsed = Stopwatch.StartNew();
        string memory = "unknown", disk = "unknown";
        bool lowDiskLogged = false;
        void SampleResources()
        {
            var current = BuildResources.Read(_kitPath);
            memory = BuildResources.FormatGiB(current.AvailableMemory);
            disk = BuildResources.FormatGiB(current.KitFreeSpace);
            if (!lowDiskLogged && current.KitFreeSpace is long space && space < BuildResources.MinimumBuildDisk)
            {
                lowDiskLogged = true;
                TryLog("WARNING: build drive is below 2 GiB free. Free unrelated storage if safe; do not delete files used by the running build. The launcher does not automatically stop or delete anything.");
            }
        }
        void ShowActivity()
        {
            string progress = batch is null ? "" : $"Current Ninja batch: {batch.Completed}/{batch.Total} • ";
            BuildActivityText.Text = $"{progress}{jobs} jobs max • {elapsed.Elapsed.ToString(@"hh\:mm\:ss")} elapsed • Free RAM {memory} • Free build space {disk}";
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => { SampleResources(); ShowActivity(); };
        BuildActivityText.Visibility = Visibility.Visible;
        SampleResources(); ShowActivity(); timer.Start();
        try
        {
            int result = await RunProcessAsync(start, line =>
            {
                string? stage = log.Observe(line);
                if (stage is not null) { StatusText.Text = stage; batch = null; ShowActivity(); }
                else if (BuildResources.ParseNinjaBatch(line) is NinjaBatch next) { batch = next; ShowActivity(); }
            });
            TryLog($"Build exited with code {result} (FSR {(fsrEnabled ? "enabled" : "disabled")}; {jobs} jobs max; elapsed {elapsed.Elapsed.ToString(@"hh\:mm\:ss")}).");
            return new(result, log, fsrEnabled);
        }
        finally
        {
            timer.Stop();
            BuildActivityText.Visibility = Visibility.Collapsed;
            RefreshResources();
        }
    }

    private async void Play_Click(object sender, RoutedEventArgs e)
    {
        if (Locked || !ReadyToPlay()) return;
        SetBusy(true, "Checking game files");
        try
        {
            _verified = await VerifyAll();
            if (!_verified || !ReadyToPlay()) throw new IOException("Game files or build are not verified.");
            if (!ConfirmCompatibleScaling()) return;
            var free = BuildResources.Read(_kitPath).KitFreeSpace;
            if (free is long available && available < 2L * 1024 * 1024 * 1024 && MessageBox.Show("Less than 2 GiB free on the kit drive. The first launch may install about 1.4 GB of HD textures and compile shaders. Free disk space if possible. Launch anyway?", "Low game disk space", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            var start = PrepareGameStart();
            using var bridge = PrepareRuntimeBridge(start);
            using var process = Process.Start(start) ?? throw new IOException("Could not start game.");
            bridge?.Start(process.Id);
            _gameRunning = true;
            SetBusy(false, "Game running");
            await MonitorGameAsync(process);
            bridge?.Dispose();
            await FinishSessionTrace();
            TryLog($"Game exited with code {process.ExitCode}.");
            if (process.ExitCode == 0) StatusText.Text = "Game closed";
        }
        catch (Exception ex) { ReportError("Launch failed", ex); }
        finally { _runtimeBridge = null; _gameRunning = false; SetBusy(false); LoadSettings(); }
    }
    private void ReportError(string title, Exception ex)
    {
        TryLog($"{title}: {ex.Message}"); StatusText.Text = title + " — see Diagnostics";
        MessageBox.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    private void ImportDlc_Click(object sender, RoutedEventArgs e)
    {
        if (Locked || !HasKit()) { MessageBox.Show("Select the native build kit first."); return; }
        var dialog = new OpenFileDialog { Title = "Choose your DLC packages", Multiselect = true, Filter = "All files (*.*)|*.*" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (dialog.FileNames.Any(f => !DlcNames.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)))
                throw new IOException("Only the two supported DLC package filenames are accepted. DLC is optional.");
            string dest = Path.Combine(_kitPath!, "dlc"); Directory.CreateDirectory(dest);
            foreach (string file in dialog.FileNames)
            {
                string target = Path.Combine(dest, Path.GetFileName(file));
                if (Same(file, target)) continue;
                if (File.Exists(target)) { TryLog("DLC already exists; skipped: " + target); continue; }
                File.Copy(file, target); TryLog("DLC copied: " + target);
            }
            RefreshPaths();
        }
        catch (Exception ex) { ReportError("DLC import failed", ex); }
    }
    private static string? ReadSetting(string text, string key)
    {
        // Upstream hardware.toml is a flat generated cvar file.
        var pattern = @"(?m)^[ \t]*" + Regex.Escape(key) + @"[ \t]*=[ \t]*(?<v>""[^""\r\n]*""|true|false|[0-9]+)[ \t]*(?=#|\r?$)";
        var matches = Regex.Matches(text, pattern);
        if (matches.Count != 1) return null;
        return matches[0].Groups["v"].Value.Trim('"');
    }
    private static string WriteSetting(string text, string key, string value)
    {
        var pattern = @"(?m)^(?<prefix>[ \t]*" + Regex.Escape(key) + @"[ \t]*=[ \t]*)(?<v>""[^""\r\n]*""|true|false|[0-9]+)(?<suffix>[ \t]*(?:#[^\r\n]*)?)(?=\r?$)";
        var matches = Regex.Matches(text, pattern);
        if (matches.Count != 1) throw new IOException($"Unsupported or missing setting: {key}. Open the full settings file instead.");
        return Regex.Replace(text, pattern, m => m.Groups["prefix"].Value + value + m.Groups["suffix"].Value);
    }
    private static string WriteOptional(string text, string key, string value, string defaultValue)
    {
        if (Regex.IsMatch(text, @"(?m)^[ \t]*" + Regex.Escape(key) + @"[ \t]*="))
            return WriteSetting(text, key, value);
        if (value == defaultValue) return text;
        return text.TrimEnd('\r', '\n') + Environment.NewLine + key + " = " + value + Environment.NewLine;
    }
    private static void SelectTag(ComboBox box, string? value)
    {
        box.SelectedIndex = -1;
        foreach (var item in box.Items.OfType<ComboBoxItem>())
            if (string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase)) { box.SelectedItem = item; break; }
    }
    private static string? SelectedTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;
    private void LoadSettings()
    {
        RefreshFsrBuildStatus();
        try
        {
            if (!HasKit() || !File.Exists(SettingsFile))
            {
                SettingsInfo.Text = "Select a build kit containing settings/hardware.toml.";
                SettingsFields.IsEnabled = false;
                return;
            }
            string text = File.ReadAllText(SettingsFile);
            LoadFeatureSettings(text);
            bool? Bool(string key) => bool.TryParse(ReadSetting(text, key), out bool v) ? v : null;
            FullscreenBox.IsChecked = Bool("fullscreen"); FullscreenBox.IsEnabled = FullscreenBox.IsChecked.HasValue;
            KeyboardBox.IsChecked = Bool("mnk_mode"); KeyboardBox.IsEnabled = KeyboardBox.IsChecked.HasValue;
            MouseBox.IsChecked = Bool("mnk_mouse"); MouseBox.IsEnabled = MouseBox.IsChecked.HasValue;
            string? width = ReadSetting(text, "window_width"), height = ReadSetting(text, "window_height");
            SelectTag(WindowSizeBox, width + "," + height);
            WindowSizeBox.IsEnabled = width is not null && height is not null;
            string? scaling = ReadSetting(text, "present_effect");
            SelectTag(ScalingBox, scaling); ScalingBox.IsEnabled = scaling is not null;
            SelectTag(RendererBox, ReadSetting(text, "gpu_backend") ?? "d3d12");
            SelectTag(ResolutionBox, ReadSetting(text, "resolution_scale") ?? "1");
            SelectTag(FrameRateBox, ReadSetting(text, "ao2dc_frame_rate") ?? "0");
            SettingsInfo.Text = "Edit the selected kit's hardware settings. Changes take effect on next launch; unlisted values are preserved.";
            if (LastFsrBuild() == false && scaling == "fsr")
                SettingsInfo.Text += " This build has no FSR; select Bilinear or confirm the switch when launching.";
            SettingsFields.IsEnabled = true;
        }
        catch (Exception ex) { SettingsInfo.Text = "Could not read settings: " + ex.Message; SettingsFields.IsEnabled = false; TryLog(SettingsInfo.Text); }
    }
    private void ReloadSettings_Click(object sender, RoutedEventArgs e) => LoadSettings();
    private void OpenSettings_Click(object sender, RoutedEventArgs e)
    {
        if (HasKit() && File.Exists(SettingsFile)) OpenExternal(SettingsFile);
    }
    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!CanChangeGameFiles() || !File.Exists(SettingsFile)) return;
        try
        {
            string file = SettingsFile, original = File.ReadAllText(file), updated = original;
            // Refuse sectioned TOML; our supported upstream configuration is flat.
            if (Regex.IsMatch(original, @"(?m)^\s*\[")) throw new IOException("This configuration has TOML sections. Use the full settings file instead.");
            void SetBool(CheckBox box, string key)
            {
                if (box.IsEnabled && box.IsChecked is bool v) updated = WriteSetting(updated, key, v ? "true" : "false");
            }
            SetBool(FullscreenBox, "fullscreen"); SetBool(KeyboardBox, "mnk_mode"); SetBool(MouseBox, "mnk_mouse");
            if (WindowSizeBox.IsEnabled && SelectedTag(WindowSizeBox) is string size)
            {
                string[] dimensions = size.Split(',');
                updated = WriteSetting(updated, "window_width", dimensions[0]);
                updated = WriteSetting(updated, "window_height", dimensions[1]);
            }
            if (ScalingBox.IsEnabled && SelectedTag(ScalingBox) is string scaling)
            {
                if (scaling == "fsr" && LastFsrBuild() == false && ReadSetting(original, "present_effect") != "fsr")
                    throw new IOException("This build does not include FSR. Enable FSR build support and rebuild before selecting it.");
                updated = WriteSetting(updated, "present_effect", "\"" + scaling + "\"");
            }
            if (SelectedTag(RendererBox) is string renderer)
                updated = WriteOptional(updated, "gpu_backend", "\"" + renderer + "\"", "\"d3d12\"");
            if (SelectedTag(ResolutionBox) is string scale)
                updated = WriteOptional(updated, "resolution_scale", scale, "1");
            if (SelectedTag(FrameRateBox) is string rate && rate != (ReadSetting(original, "ao2dc_frame_rate") ?? "0"))
            {
                updated = WriteOptional(updated, "ao2dc_frame_rate", rate, "0");
                if (rate == "60") updated = WriteOptional(updated, "video_mode_refresh_rate", "60", "");
                updated = WriteOptional(updated, "readback_resolve", rate == "60" ? "\"fast\"" : "\"full\"", "");
            }
            updated = AppendFeatureSettings(original, updated);
            if (updated != original)
            {
                ReplaceHardwareSettings(file, updated);
            }
            LoadSettings();
            SettingsInfo.Text = "Settings saved. Restart the game to apply changes.";
        }
        catch (Exception ex) { ReportError("Settings not saved", ex); }
    }
    private void ReplaceHardwareSettings(string file, string updated)
    {
        string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, updated);
        File.Replace(tmp, file, BackupName(file));
        TryLog("Hardware settings saved; original backed up.");
    }

    private bool ConfirmCompatibleScaling()
    {
        if (LastFsrBuild() != false || !File.Exists(SettingsFile)) return true;
        string original = File.ReadAllText(SettingsFile);
        if (ReadSetting(original, "present_effect") != "fsr") return true;
        if (MessageBox.Show("The last build does not include FSR, but your game settings request it. Switch to Bilinear output scaling and play? The original settings file will be backed up.",
            "Output scaling", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
        if (Regex.IsMatch(original, @"(?m)^\s*\[")) throw new IOException("Use the full settings file to change present_effect to bilinear before playing.");
        ReplaceHardwareSettings(SettingsFile, WriteSetting(original, "present_effect", "\"bilinear\""));
        LoadSettings();
        return true;
    }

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
        if (_busy || _checkingUpdates || _gameRunning) return;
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
            if (_busy || _gameRunning) return; // Never interrupt an extraction, build or game.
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

    private async Task<int> RunProcessAsync(ProcessStartInfo start, Action<string>? onLine = null)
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
            {
                TryLog(prefix + line);
                onLine?.Invoke(line);
            }
        }
        var stdout = Pump(process.StandardOutput, "");
        var stderr = Pump(process.StandardError, "[stderr] ");
        await Task.WhenAll(process.WaitForExitAsync(), stdout, stderr);
        return process.ExitCode;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if ((!_busy && !_checkingUpdates && !_gameRunning) || _restartingForUpdate) return;
        e.Cancel = true;
        MessageBox.Show("Wait for the current operation or game to finish before closing.", "Work in progress");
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




