using Microsoft.Win32;
using System.IO;
using System.Windows;

namespace AO2DCLauncher;

public partial class MainWindow
{
    private string ProfilesFolder => Path.Combine(FeatureFolder,"config-profiles");
    private IReadOnlyDictionary<string,string>? _selectedMod;
    private void BrowseMod_Click(object sender,RoutedEventArgs e)
    {
        if(Locked)return;
        try
        {
            Directory.CreateDirectory(ProfilesFolder);
            var dialog=new OpenFileDialog{InitialDirectory=ProfilesFolder,Title="Select a local configuration profile",Filter="Configuration profiles (*.json)|*.json",CheckFileExists=true};
            if(dialog.ShowDialog()!=true)return;
            _selectedMod=null;ApplyModButton.IsEnabled=false;
            if(new FileInfo(dialog.FileName).Length>ModProfiles.MaxBytes)throw new IOException("Configuration profile is too large (64 KiB maximum).");
            var mod=ModProfiles.Parse(File.ReadAllText(dialog.FileName));
            _selectedMod=mod;ModPreview.Text=Path.GetFileName(dialog.FileName)+"\n\n"+string.Join("\n",mod.Select(v=>v.Key+" = "+v.Value));ApplyModButton.IsEnabled=true;
        }
        catch(Exception ex){ModPreview.Text="Profile rejected: "+ex.Message;ReportError("Mod profile rejected",ex);}
    }
    private void ApplyMod_Click(object sender,RoutedEventArgs e)
    {
        if(!CanChangeGameFiles()||_selectedMod is null||!File.Exists(SettingsFile))return;
        try
        {
            if(_selectedMod.TryGetValue("present_effect",out var effect)&&effect=="\"fsr\""&&LastFsrBuild()!=true)throw new IOException("FSR cannot be enabled by a profile unless the launcher recorded a successful FSR-enabled build.");
            string original=File.ReadAllText(SettingsFile),updated=LauncherFeatures.Apply(original,_selectedMod);
            if(LauncherFeatures.Read(updated,"ao2dc_frame_rate")=="60"&&(LauncherFeatures.Read(updated,"readback_resolve")!="fast"||LauncherFeatures.Read(updated,"video_mode_refresh_rate")!="60"))throw new IOException("Resulting 60 FPS configuration must retain fast readback and a 60 Hz video mode.");
            if(MessageBox.Show("Apply the previewed profile to the selected kit? Only supported configuration values are changed; original settings are backed up. Experimental graphics can be unstable. No game code or files are patched.","Apply configuration mod",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
            if(updated!=original)ReplaceHardwareSettings(SettingsFile,updated);LoadSettings();TryLog("Configuration profile applied; restart game. No native rebuild needed.");
            ModStatusText.Text="Profile applied; restart the game. Use Restore settings backup to revert.";
        }
        catch(Exception ex){ReportError("Configuration mod not applied",ex);}
    }
    private void ExportMod_Click(object sender,RoutedEventArgs e)
    {
        if(Locked||!HasKit()||!File.Exists(SettingsFile))return;
        try
        {
            Directory.CreateDirectory(ProfilesFolder);
            string profile=ModProfiles.Export(File.ReadAllText(SettingsFile));
            var dialog=new SaveFileDialog{InitialDirectory=ProfilesFolder,FileName="AO2DC-config-profile.json",Filter="Configuration profile (*.json)|*.json",OverwritePrompt=true};
            if(dialog.ShowDialog()!=true)return;
            LauncherFeatures.AtomicWrite(dialog.FileName,profile);ModStatusText.Text="Supported current settings exported. Unsupported settings and all local paths/game content were omitted.";
        }
        catch(Exception ex){ReportError("Configuration profile not exported",ex);}
    }
    private void OpenProfiles_Click(object sender,RoutedEventArgs e)
    {try{Directory.CreateDirectory(ProfilesFolder);OpenExternal(ProfilesFolder);}catch(Exception ex){ReportError("Profiles folder unavailable",ex);}}
}
