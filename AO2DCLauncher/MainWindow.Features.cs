using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AO2DCLauncher;

public partial class MainWindow
{
    private string FeatureFolder => Path.GetDirectoryName(_logPath)!;
    private string HistoryFile => Path.Combine(FeatureFolder, "kit-history.json");
    private string PlaytimeFile => Path.Combine(FeatureFolder, "playtime-seconds.txt");
    private string RuntimeLog => Path.Combine(BuildFolder, "logs", "ui2.log");
    private List<string> _knownKits = new();
    private long _playSeconds;
    private bool _featureInitialized;
    private void InitializeFeatures()
    {
        try
        {
            if (File.Exists(HistoryFile)) _knownKits = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(HistoryFile)) ?? new();
            if (File.Exists(PlaytimeFile) && long.TryParse(File.ReadAllText(PlaytimeFile), out long saved)) _playSeconds = Math.Clamp(saved, 0, 31536000000L);
        }
        catch (Exception ex) { TryLog("Could not load launcher history: " + ex.Message); }
        foreach (var item in LauncherFeatures.Bindings) BindingActionBox.Items.Add(new ComboBoxItem { Content = item.Label, Tag = item.Key });
        BindingActionBox.SelectedIndex = 0;
        _featureInitialized = true;
        PlaytimeText.Text = "Time running via launcher: " + LauncherFeatures.Duration(_playSeconds);
        RefreshProfileLibrary();
    }
    private void RefreshFeatureState()
    {
        if (!_featureInitialized) return;
        if (HasKit())
        {
            string kit=Path.GetFullPath(_kitPath!);
            if (!_knownKits.Contains(kit, StringComparer.OrdinalIgnoreCase))
            {
                _knownKits.Insert(0,kit);
                _knownKits = _knownKits.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
                try { LauncherFeatures.AtomicWrite(HistoryFile,JsonSerializer.Serialize(_knownKits)); }
                catch (Exception ex) { TryLog("Kit history not saved: " + ex.Message); }
            }
        }
        KitHistoryBox.Items.Clear();
        foreach (string kit in _knownKits.Where(k=>Directory.Exists(k))) KitHistoryBox.Items.Add(kit);
        KitHistoryBox.SelectedItem = _knownKits.FirstOrDefault(k=>string.Equals(k,_kitPath,StringComparison.OrdinalIgnoreCase));
        ClearPlayerToolState();
        FeatureStateText.Text = HasKit() ? "Selected kit • " + (HasOutput() ? "Native output present" : "Native output not yet built") : "No build kit selected.";
        StagingBox.Items.Clear();
        try
        {
            if (HasKit()) foreach (string folder in Directory.EnumerateDirectories(_kitPath!).Where(p=>LauncherFeatures.IsStagingName(Path.GetFileName(p)))) StagingBox.Items.Add(Path.GetFileName(folder));
        }
        catch (Exception ex) { TryLog("Could not list import staging: " + ex.Message); }
        if (StagingBox.Items.Count>0) StagingBox.SelectedIndex=0;
    }
    private bool CanChangeGameFiles()
    {
        if (Locked || !HasKit()) return false;
        var games=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameExe));
        try
        {
            if (games.Length == 0) return true;
            MessageBox.Show("Close the running native game before modifying its files or settings.","Game is running");
            return false;
        }
        finally { foreach (var game in games) game.Dispose(); }
    }
    private void LoadFeatureSettings(string text)
    {
        SelectTag(ReadbackBox,LauncherFeatures.Read(text,"readback_resolve"));
        VsyncBox.IsChecked = (LauncherFeatures.Read(text,"vsync") ?? "true") == "true";
        FpsCounterBox.IsChecked = LauncherFeatures.Read(text,"show_fps") == "true";
        InvertMouseBox.IsChecked = LauncherFeatures.Read(text,"mnk_invert_y") == "true";
        SensitivityBox.Text = LauncherFeatures.Read(text,"mnk_sensitivity") ?? "1.0";
        ReadbackAccessBox.IsChecked = (LauncherFeatures.Read(text,"ao2dc_readback_on_access") ?? "true") == "true";
        AudioMuteBox.IsChecked=LauncherFeatures.Read(text,"audio_mute")=="true";
        AudioLimiterBox.IsChecked=(LauncherFeatures.Read(text,"audio_limiter")??"true")=="true";
        SelectTag(AudioBufferBox,LauncherFeatures.Read(text,"audio_maxqframes")??"16");
        SelectTag(TextureFilterBox,LauncherFeatures.Read(text,"anisotropic_override")??"-1");
        SelectTag(TexturePoolBox,LauncherFeatures.Read(text,"ao2dc_texture_pool_mb")??"256");
        ClaimP1Box.IsChecked=(LauncherFeatures.Read(text,"start_claims_player_one")??"true")=="true";
        LoadBinding(text);
    }
    private string AppendFeatureSettings(string original, string updated)
    {
        string? readback=SelectedTag(ReadbackBox);
        var values = new Dictionary<string,string>();
        void Add(string key,string value,string defaultValue)
        {
            if ((LauncherFeatures.Read(original,key) ?? defaultValue) != value.Trim('"')) values[key]=value;
        }
        if (SelectedTag(FrameRateBox)=="60") values["readback_resolve"]="\"fast\"";
        else if (readback is "fast" or "full") values["readback_resolve"]="\""+readback+"\"";
        Add("vsync",VsyncBox.IsChecked==true?"true":"false","true");
        Add("show_fps",FpsCounterBox.IsChecked==true?"true":"false","false");
        Add("mnk_invert_y",InvertMouseBox.IsChecked==true?"true":"false","false");
        Add("ao2dc_readback_on_access",ReadbackAccessBox.IsChecked==true?"true":"false","true");
        Add("audio_mute",AudioMuteBox.IsChecked==true?"true":"false","false");
        Add("audio_limiter",AudioLimiterBox.IsChecked==true?"true":"false","true");
        Add("start_claims_player_one",ClaimP1Box.IsChecked==true?"true":"false","true");
        if(SelectedTag(AudioBufferBox) is string buffer)Add("audio_maxqframes",buffer,"16");
        if(SelectedTag(TextureFilterBox) is string filter)Add("anisotropic_override",filter,"-1");
        if(SelectedTag(TexturePoolBox) is string pool)Add("ao2dc_texture_pool_mb",pool,"256");
        string sensitivity=LauncherFeatures.Sensitivity(SensitivityBox.Text);
        if (LauncherFeatures.Sensitivity(LauncherFeatures.Read(original,"mnk_sensitivity")??"1.0")!=sensitivity) values["mnk_sensitivity"]=sensitivity;
        return LauncherFeatures.Apply(updated,values);
    }
    private void ApplyPreset_Click(object sender,RoutedEventArgs e)
    {
        if (!CanChangeGameFiles() || !File.Exists(SettingsFile) || SelectedTag(PresetBox) is not string name) return;
        try
        {
            var values=LauncherFeatures.Preset(name);
            if (MessageBox.Show("Apply the "+name+" preset?\n\n"+string.Join("\n",values.Select(v=>v.Key+" = "+v.Value))+"\n\nOnly these values change. A backup is retained. Restart the game to apply.","Performance preset",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes) return;
            string original=File.ReadAllText(SettingsFile),updated=LauncherFeatures.Apply(original,values);
            if (updated!=original) ReplaceHardwareSettings(SettingsFile,updated);
            LoadSettings(); TryLog("Applied "+name+" runtime preset. No native rebuild needed.");
        }
        catch (Exception ex) { ReportError("Preset not applied",ex); }
    }
    private void LoadBinding(string text)
    {
        string? key=SelectedTag(BindingActionBox);
        if (key is null) return;
        BindingValueBox.Text = LauncherFeatures.Read(text,key) ?? LauncherFeatures.Bindings.First(b=>b.Key==key).Default;
    }
    private void BindingAction_Changed(object sender,SelectionChangedEventArgs e)
    {
        if (!_featureInitialized || !HasKit() || !File.Exists(SettingsFile)) return;
        try { LoadBinding(File.ReadAllText(SettingsFile)); } catch (Exception ex) { ReportError("Binding not loaded",ex); }
    }
    private void CaptureBinding_Click(object sender,RoutedEventArgs e)
    { CaptureBindingButton.Content="Press a key…"; CaptureBindingButton.Focus(); }
    private void CaptureBinding_KeyDown(object sender,KeyEventArgs e)
    {
        if ((CaptureBindingButton.Content as string) != "Press a key…") return;
        string name=e.Key.ToString();
        if (name.Length==2 && name[0]=='D' && char.IsDigit(name[1])) name=name[1..];
        else if (name.StartsWith("NumPad",StringComparison.Ordinal)) name="Numpad"+name[6..];
        else if (name is "LeftShift" or "RightShift") name="Shift";
        else if (name=="Back") name="Backspace";
        else if (name=="Enter") name="Return";
        try { LauncherFeatures.BindingValue(name); BindingValueBox.Text=name; }
        catch (IOException) { CaptureBindingButton.Content="Capture key"; e.Handled=true; return; }
        CaptureBindingButton.Content="Capture key"; e.Handled=true;
    }
    private void CaptureBinding_LostFocus(object sender,RoutedEventArgs e) => CaptureBindingButton.Content="Capture key";
    private void SaveBinding_Click(object sender,RoutedEventArgs e)
    {
        if (!CanChangeGameFiles() || !File.Exists(SettingsFile) || SelectedTag(BindingActionBox) is not string key) return;
        try
        {
            string original=File.ReadAllText(SettingsFile), changed=LauncherFeatures.Apply(original,new Dictionary<string,string>{{key,LauncherFeatures.BindingValue(BindingValueBox.Text)}});
            if(changed!=original) ReplaceHardwareSettings(SettingsFile,changed);
            TryLog("Keyboard binding saved: "+key); LoadSettings();
        }
        catch(Exception ex){ ReportError("Binding not saved",ex); }
    }
    private async void DetectGpu_Click(object sender,RoutedEventArgs e)
    {
        DetectGpuButton.IsEnabled=false; GpuText.Text="Detecting Windows display adapters…";
        try
        {
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
            foreach(string arg in new[]{"-NoProfile","-NonInteractive","-Command","Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name + ' — driver ' + $_.DriverVersion }"}) info.ArgumentList.Add(arg);
            using var proc=Process.Start(info)??throw new IOException("Could not start adapter query.");
            var stdout=proc.StandardOutput.ReadToEndAsync(); var stderr=proc.StandardError.ReadToEndAsync();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await proc.WaitForExitAsync(timeout.Token); } catch (OperationCanceledException) { if(!proc.HasExited) proc.Kill(); throw new IOException("Adapter query timed out."); }
            string adapters=(await stdout).Trim(); _=await stderr;
            GpuText.Text=proc.ExitCode==0 && adapters.Length>0?adapters+"\nDetected adapters, not the active renderer. Select the game executable in Windows Graphics settings.":"Adapter detection unavailable. Use Windows Graphics settings.";
        }
        catch(Exception ex){GpuText.Text="Adapter detection unavailable: "+ex.Message;}
        finally{DetectGpuButton.IsEnabled=true;}
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons; public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState { public uint Packet; public XInputGamepad Gamepad; }
    [DllImport("xinput1_4.dll", ExactSpelling=true)]
    private static extern uint XInputGetState(uint index,out XInputState state);
    private void DetectControllers_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            var slots=new List<string>();
            for(uint i=0;i<4;i++)if(XInputGetState(i,out _)==0)slots.Add((i+1).ToString());
            ControllerText.Text=slots.Count==0?"No XInput controllers detected. Other controller APIs are not checked.":"XInput controllers detected in slots: "+string.Join(", ",slots)+". The first controller to press START becomes Player 1; F6 manages Player 2's local profile.";
        }
        catch(Exception ex){ControllerText.Text="XInput detection unavailable: "+ex.Message;}
    }
    private void GraphicsSettings_Click(object sender,RoutedEventArgs e) => OpenExternal("ms-settings:display");
    private void CopyExePath_Click(object sender,RoutedEventArgs e)
    { if (HasKit() && File.Exists(GameExe)) System.Windows.Clipboard.SetText(GameExe); else MessageBox.Show("Build the game first."); }
    private void Game_DragOver(object sender,DragEventArgs e)
    { e.Effects=!Locked&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None; e.Handled=true; }
    private void Game_Drop(object sender,DragEventArgs e)
    {
        e.Handled=true;
        if(Locked || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        try
        {
            string? source=null,tu=null;
            foreach(string file in files)
            {
                if(File.Exists(file)&&string.Equals(Path.GetFileName(file),TuName,StringComparison.OrdinalIgnoreCase)&&tu is null)tu=file;
                else if(File.Exists(file)&&string.Equals(Path.GetExtension(file),".iso",StringComparison.OrdinalIgnoreCase)&&source is null)source=file;
                else if(Directory.Exists(file)&&File.Exists(Path.Combine(file,"default.xex"))&&source is null)source=file;
                else if(File.Exists(file)&&string.Equals(Path.GetFileName(file),"default.xex",StringComparison.OrdinalIgnoreCase)&&source is null)source=Path.GetDirectoryName(file);
                else throw new IOException("Drop one ISO or extracted disc folder/default.xex and optionally the supported TU1 package. Use the existing selectors for other files.");
            }
            _source=source??_source; _tuPath=tu??_tuPath; RememberPaths();
            StatusText.Text="Files selected — verify selections, then click Install & build";
        }
        catch(Exception ex){ReportError("Could not accept dropped files",ex);}
    }
    private async void SwitchKit_Click(object sender,RoutedEventArgs e)
    {
        if(Locked||KitHistoryBox.SelectedItem is not string kit) return;
        if(!File.Exists(Path.Combine(kit,"build_from_dump.bat"))||!File.Exists(Path.Combine(kit,"ao2dc_manifest.toml"))) { MessageBox.Show("This kit is no longer available.");return; }
        if(MessageBox.Show("Switch to this existing kit?\n"+kit+"\n\nNo files or saves will be copied or deleted. A local build marker and verified files are required for Play.","Switch kit",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        _kitPath=kit;_tuPath=null;_verified=false;RememberPaths();LoadSettings();await VerifyInstalled();
    }
    private void RefreshLibrary_Click(object sender,RoutedEventArgs e) => RefreshFeatureState();
    private void OpenRuntimeLogs_Click(object sender,RoutedEventArgs e)
    { if(HasKit()&&Directory.Exists(Path.GetDirectoryName(RuntimeLog)))OpenExternal(Path.GetDirectoryName(RuntimeLog)!);else MessageBox.Show("No runtime log folder yet."); }
    private void OpenSaves_Click(object sender,RoutedEventArgs e)
    { if(HasKit()&&Directory.Exists(Path.Combine(_kitPath!,"user")))OpenExternal(Path.Combine(_kitPath!,"user"));else MessageBox.Show("No user data folder yet. Start the game first."); }
    private void OpenShaderCache_Click(object sender,RoutedEventArgs e)
    { if(HasKit()&&Directory.Exists(Path.Combine(_kitPath!,"cache")))OpenExternal(Path.Combine(_kitPath!,"cache"));else MessageBox.Show("No cache folder yet. The first launch compiles shaders."); }
    private void SaveManagerHelp_Click(object sender,RoutedEventArgs e) => OpenExternal("https://github.com/BrewSparrow/ArmyOfTwoTDC-Recomp/blob/1.7/docs/SAVE_MANAGER.md");
    private void ReleaseNotes_Click(object sender,RoutedEventArgs e) => OpenExternal("https://github.com/BrewSparrow/ArmyOfTwoTDC-Recomp/releases/tag/1.7");
    private void LauncherNotes_Click(object sender,RoutedEventArgs e) => OpenExternal("https://github.com/Exodus-1414/AO2DC-Recomp-Launcher/releases");
    private void RestoreSettings_Click(object sender,RoutedEventArgs e)
    {
        if(!CanChangeGameFiles()||!File.Exists(SettingsFile))return;
        var dialog=new OpenFileDialog{Title="Select a launcher-created hardware settings backup",InitialDirectory=Path.GetDirectoryName(SettingsFile),Filter="Hardware settings backups|hardware.toml-backup-*",CheckFileExists=true};
        if(dialog.ShowDialog()!=true)return;
        try
        {
            if(!string.Equals(Path.GetDirectoryName(dialog.FileName),Path.GetDirectoryName(SettingsFile),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(dialog.FileName).StartsWith("hardware.toml-backup-",StringComparison.OrdinalIgnoreCase))throw new IOException("Select a backup from this kit's settings folder.");
            LauncherFeatures.NoLinks(dialog.FileName);
            string backup=File.ReadAllText(dialog.FileName);
            LauncherFeatures.Apply(backup,new Dictionary<string,string>());
            if(MessageBox.Show("Restore these graphics and input settings? Current settings will be backed up first.","Restore settings",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
            ReplaceHardwareSettings(SettingsFile,backup);LoadSettings();
        }
        catch(Exception ex){ReportError("Settings not restored",ex);}
    }
    private async void RecycleStaging_Click(object sender,RoutedEventArgs e)
    {
        if(!CanChangeGameFiles()||StagingBox.SelectedItem is not string name||!LauncherFeatures.IsStagingName(name))return;
        string folder=Path.Combine(_kitPath!,name);
        if(MessageBox.Show("Send this abandoned import staging folder to the Recycle Bin?\n"+folder+"\n\nThis may contain copied disc data from an interrupted import. Original ISO, active assets, builds, saves and backups are not selected.","Recycle incomplete import",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        SetBusy(true,"Recycling selected staging folder");
        try
        {
            string root=_kitPath!;
            await Task.Run(()=>{
                // Refuse links anywhere in the selected tree, including the kit root/ancestors.
                for(DirectoryInfo? d=new(root);d is not null;d=d.Parent)if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked kit paths are not supported for cleanup.");
                LauncherFeatures.NoLinks(folder);
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(folder,Microsoft.VisualBasic.FileIO.UIOption.AllDialogs,Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin,Microsoft.VisualBasic.FileIO.UICancelOption.ThrowException);
            });
            TryLog("Recycled selected incomplete import folder.");
        }
        catch(Exception ex){ReportError("Staging folder not recycled",ex);}
        finally{RefreshFeatureState();SetBusy(false);}
    }
    private void Shortcut_Click(object sender,RoutedEventArgs e)
    {
        try
        {
            string exe=Environment.ProcessPath??throw new IOException("Launcher executable not detected.");
            if(!string.Equals(Path.GetFileName(exe),"AO2DCLauncher.exe",StringComparison.OrdinalIgnoreCase))throw new IOException("Install the packaged launcher before creating a shortcut.");
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"AO2DC Recomp Launcher.lnk");
            if(File.Exists(path)){MessageBox.Show("A shortcut already exists; it was not overwritten.");return;}
            Type type=Type.GetTypeFromProgID("WScript.Shell")??throw new IOException("Windows shortcut service unavailable.");
            dynamic shell=Activator.CreateInstance(type)!;dynamic shortcut=shell.CreateShortcut(path);
            shortcut.TargetPath=exe;shortcut.WorkingDirectory=Path.GetDirectoryName(exe);shortcut.Description="AO2DC Recomp Launcher";shortcut.Save();
            TryLog("Desktop shortcut created.");
        }
        catch(Exception ex){ReportError("Could not create shortcut",ex);}
    }
    private string LatestRuntimeSummary()
    {
        if(!HasKit()||!File.Exists(RuntimeLog))return "No runtime log yet.";
        try
        {
            string[] lines=LauncherFeatures.Tail(RuntimeLog).Split('\n');
            var recent=lines.Where(l=>l.Contains("Perf frames",StringComparison.OrdinalIgnoreCase)).TakeLast(3);
            string s=string.Join("\n",recent.Select(l=>l.Trim()));
            return "Runtime log updated: "+File.GetLastWriteTime(RuntimeLog).ToString("g")+"\n"+(s.Length>0?s:"No frame timing summaries in the latest log segment.");
        }
        catch(Exception ex){return "Runtime log unavailable: "+ex.Message;}
    }
    private void RefreshRuntime_Click(object sender,RoutedEventArgs e) => RuntimeSummaryText.Text=LatestRuntimeSummary();
    private async Task MonitorGameAsync(Process process)
    {
        var sw=Stopwatch.StartNew();
        DateTime started=DateTime.UtcNow;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        void Sample()
        {
            try
            {
                process.Refresh();if(process.HasExited)return;
                string state=process.MainWindowHandle!=IntPtr.Zero&&!process.Responding?"Window not responding (may be loading)":"Process running";
                RuntimeSessionText.Text=state+" • "+sw.Elapsed.ToString(@"hh\:mm\:ss")+" • Working set "+(process.WorkingSet64/1048576)+" MiB";
                if(File.Exists(RuntimeLog)&&File.GetLastWriteTimeUtc(RuntimeLog)>=started)RuntimeSummaryText.Text=LatestRuntimeSummary();
                PlaytimeText.Text="Time running via launcher: "+LauncherFeatures.Duration(_playSeconds+(long)sw.Elapsed.TotalSeconds);
            }
            catch(Exception ex){RuntimeSessionText.Text="Process sample unavailable: "+ex.Message;}
        }
        timer.Tick+=(_,_)=>Sample();
        RuntimeSessionText.Text="Starting game — first launch may install ~1.4 GB of HD textures and compile shaders.";
        RuntimeSummaryText.Text="Waiting for this session's log…";timer.Start();
        try{await process.WaitForExitAsync();}
        finally
        {
            timer.Stop();sw.Stop();_playSeconds+=(long)sw.Elapsed.TotalSeconds;
            try{LauncherFeatures.AtomicWrite(PlaytimeFile,_playSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));}catch(Exception ex){TryLog("Playtime not saved: "+ex.Message);}
            PlaytimeText.Text="Time running via launcher: "+LauncherFeatures.Duration(_playSeconds);
        }
        int code=process.ExitCode;
        RuntimeSessionText.Text=code==0?"Game exited normally (code 0).":"Game exited with code "+code+" — inspect runtime logs; no automatic restart.";
        RuntimeSummaryText.Text=LatestRuntimeSummary();
        if(code!=0) StatusText.Text="Game exited unexpectedly — see Diagnostics";
    }
    private void ExportDiagnostics_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog{FileName="AO2DC-diagnostics.txt",Filter="Text file|*.txt"};
        if(MessageBox.Show("Export recent launcher and runtime logs locally? Logs may contain personal paths or other sensitive data. Review before sharing. Nothing is uploaded.","Export diagnostics",MessageBoxButton.YesNo)!=MessageBoxResult.Yes||dialog.ShowDialog()!=true)return;
        try
        {
            string report="Launcher "+LauncherVersion+"\n"+RuntimeSessionText.Text+"\n"+LatestRuntimeSummary()+"\n\nLAUNCHER LOG (recent)\n"+(File.Exists(_logPath)?LauncherFeatures.Tail(_logPath):"")+"\n\nRUNTIME LOG (recent)\n"+(HasKit()&&File.Exists(RuntimeLog)?LauncherFeatures.Tail(RuntimeLog):"");
            File.WriteAllText(dialog.FileName,report);TryLog("Local diagnostic report exported; review before sharing.");
        }
        catch(Exception ex){ReportError("Could not export diagnostics",ex);}
    }
}
