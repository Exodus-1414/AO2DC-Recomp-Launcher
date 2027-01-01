using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AO2DCLauncher;

public partial class MainWindow
{
    private string ProfilesFolder => Path.Combine(FeatureFolder,"config-profiles");
    private IReadOnlyDictionary<string,string>? _selectedMod;
    private string? _selectedProfileText,_selectedProfileName;
    private void RefreshProfileLibrary()
    {
        ProfileLibraryBox.Items.Clear();
        try
        {
            if(!Directory.Exists(ProfilesFolder))return;
            foreach(string path in Directory.EnumerateFiles(ProfilesFolder,"*.json",SearchOption.TopDirectoryOnly).Take(100))
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)ProfileLibraryBox.Items.Add(new ComboBoxItem{Content=Path.GetFileName(path),Tag=path});
        }
        catch(Exception ex){ModStatusText.Text="Profile library unavailable: "+ex.Message;}
    }
    private void RefreshProfiles_Click(object sender,RoutedEventArgs e)=>RefreshProfileLibrary();
    private string PreviewProfile(IReadOnlyDictionary<string,string> mod)
    {
        string? original=HasKit()&&File.Exists(SettingsFile)?File.ReadAllText(SettingsFile):null;
        return string.Join("\n",mod.Select(v=>v.Key+": "+(original is null?"(no kit)":LauncherFeatures.Read(original,v.Key)??"(runtime default)")+" → "+v.Value));
    }
    private void LoadModProfile(string path)
    {
        _selectedMod=null;_selectedProfileText=null;_selectedProfileName=null;ApplyModButton.IsEnabled=false;StoreProfileButton.IsEnabled=false;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked profile files are not supported.");
        string profile=PlayerTools.ReadSmall(path,ModProfiles.MaxBytes);var mod=ModProfiles.Parse(profile);
        _selectedMod=mod;_selectedProfileText=profile;_selectedProfileName=Path.GetFileName(path);
        ModPreview.Text=_selectedProfileName+"\n\n"+PreviewProfile(mod);ApplyModButton.IsEnabled=true;StoreProfileButton.IsEnabled=true;
    }
    private void LoadLibraryProfile_Click(object sender,RoutedEventArgs e)
    {
        if(Locked||ProfileLibraryBox.SelectedItem is not ComboBoxItem item||item.Tag is not string path)return;
        try{LoadModProfile(path);}catch(Exception ex){ModPreview.Text="Profile rejected: "+ex.Message;ReportError("Mod profile rejected",ex);}
    }
    private void StoreProfile_Click(object sender,RoutedEventArgs e)
    {
        if(Locked||_selectedProfileText is null||_selectedProfileName is null)return;
        try
        {
            Directory.CreateDirectory(ProfilesFolder);ModProfiles.Parse(_selectedProfileText);string target=Path.Combine(ProfilesFolder,_selectedProfileName);
            if(File.Exists(target)){target=Path.Combine(ProfilesFolder,Path.GetFileNameWithoutExtension(_selectedProfileName)+"-"+Guid.NewGuid().ToString("N")[..8]+".json");}
            using(var file=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))using(var writer=new StreamWriter(file))writer.Write(_selectedProfileText);
            ModStatusText.Text="Profile saved to local library. No existing profiles overwritten.";RefreshProfileLibrary();
        }
        catch(Exception ex){ReportError("Profile not stored",ex);}
    }
    private void BrowseMod_Click(object sender,RoutedEventArgs e)
    {
        if(Locked)return;
        try
        {
            Directory.CreateDirectory(ProfilesFolder);
            var dialog=new OpenFileDialog{InitialDirectory=ProfilesFolder,Title="Select a local configuration profile",Filter="Configuration profiles (*.json)|*.json",CheckFileExists=true};
            if(dialog.ShowDialog()!=true)return;
            LoadModProfile(dialog.FileName);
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
            ModPreview.Text=(_selectedProfileName??"Selected profile")+"\n\n"+PreviewProfile(_selectedMod);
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
            LauncherFeatures.AtomicWrite(dialog.FileName,profile);RefreshProfileLibrary();ModStatusText.Text="Supported current settings exported. Unsupported settings and all local paths/game content were omitted.";
        }
        catch(Exception ex){ReportError("Configuration profile not exported",ex);}
    }
    private void OpenProfiles_Click(object sender,RoutedEventArgs e)
    {try{Directory.CreateDirectory(ProfilesFolder);OpenExternal(ProfilesFolder);}catch(Exception ex){ReportError("Profiles folder unavailable",ex);}}
}
