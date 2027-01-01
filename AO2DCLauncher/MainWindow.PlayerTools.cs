using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace AO2DCLauncher;

public partial class MainWindow
{
    private string? _sessionTrace;
    [DllImport("shell32.dll",ExactSpelling=true)]
    private static extern int SHGetKnownFolderPath(in Guid folderId,uint flags,IntPtr token,out IntPtr path);
    private static string SavedGamesFolder()
    {
        var id=new Guid("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");
        IntPtr ptr=IntPtr.Zero;
        try
        {
            if(SHGetKnownFolderPath(in id,0,IntPtr.Zero,out ptr)==0&&Marshal.PtrToStringUni(ptr) is string found)return found;
            throw new IOException("Windows Saved Games folder is unavailable. Choose a backup folder manually.");
        }
        finally{if(ptr!=IntPtr.Zero)Marshal.FreeCoTaskMem(ptr);}
    }
    private static string SaveBackupRoot()=>Path.Combine(SavedGamesFolder(),"BrewSparrow","ArmyOfTwoTDC","Backups");
    private void OpenSaveBackups_Click(object sender,RoutedEventArgs e)
    {
        try{string path=SaveBackupRoot();if(Directory.Exists(path))OpenExternal(path);else MessageBox.Show("No F6 Save Manager backups exist at the standard location yet.");}
        catch(Exception ex){ReportError("Save backup folder unavailable",ex);}
    }
    private async void VerifySaveBackup_Click(object sender,RoutedEventArgs e)
    {
        if(Locked)return;
        string initial="";try{string path=SaveBackupRoot();if(Directory.Exists(path))initial=path;}catch(IOException){}
        var dialog=new OpenFolderDialog{Title="Choose one F6 backup folder containing manifest.toml and files",InitialDirectory=initial};
        if(dialog.ShowDialog()!=true)return;
        SetBusy(true,"Verifying save backup (read only)");BackupResultText.Text="Checking manifest and listed file hashes…";
        try
        {
            var info=await Task.Run(()=>PlayerTools.VerifyBackup(dialog.FolderName));
            BackupResultText.Text=$"Verified {info.Count} listed save files • {info.Bytes/1048576d:F2} MiB. Manifest sizes and SHA-256 match. Restore only through F6.";
            TryLog("Save backup verification passed (listed entries only).");
        }
        catch(Exception ex){BackupResultText.Text="Backup not verified: "+ex.Message;TryLog("Save backup verification failed: "+ex.Message);}
        finally{SetBusy(false);}
    }
    private void RefreshAchievements_Click(object sender,RoutedEventArgs e)
    {
        if(Locked||!HasKit())return;
        try
        {
            string file=Path.Combine(_kitPath!,"user","achievements",PlayerTools.Title+".toml");
            if(!File.Exists(file)){AchievementSummary.Text="No local achievement state found. Play and earn an achievement first.";AchievementDetails.Text="";return;}
            var list=PlayerTools.Achievements(PlayerTools.ReadSmall(file,1024*1024));
            AchievementSummary.Text=$"{list.Count} locally recorded unlock(s) • Player 1. Full achievement catalog is not available.";
            AchievementDetails.Text=string.Join(Environment.NewLine,list.Select(x=>$"ID {x.Id}"+(x.DateUtc.HasValue?"    "+x.DateUtc.Value.ToLocalTime().ToString("g"):"    Date not recorded")));
        }
        catch(Exception ex){AchievementSummary.Text="Achievement state unavailable: "+ex.Message;AchievementDetails.Text="";}
    }
    private void ClearPlayerToolState()
    {
        AchievementSummary.Text="Refresh to inspect the selected kit's offline achievement state.";AchievementDetails.Text="";
        CacheStatus.Text="Inspect the cache to check the space it occupies.";
    }
    // The pinned SDK documents a per-swap CSV diagnostic. Only pass a new, launcher-chosen
    // relative path for a single launch; do not alter hardware.toml or add arbitrary extra args.
    private ProcessStartInfo PrepareGameStart()
    {
        var start=new ProcessStartInfo(GameExe){WorkingDirectory=BuildFolder,UseShellExecute=false};
        _sessionTrace=null;
        if(CaptureNextBox.IsChecked!=true)return start;
        CaptureNextBox.IsChecked=false;
        long? free=BuildResources.Read(_kitPath).KitFreeSpace;
        if(free is not long available||available<2L*1024*1024*1024)
        {
            TraceStatus.Text="Capture skipped: at least 2 GiB of known free disk space is required.";TryLog("Optional frame capture skipped due to free space.");return start;
        }
        string name="launcher-frame-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]+".csv";
        try
        {
            string logDir=Path.Combine(BuildFolder,"logs");Directory.CreateDirectory(logDir);
            if((File.GetAttributes(logDir)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked runtime log folders are not supported for capture.");
            _sessionTrace=Path.Combine(logDir,name);
            start.ArgumentList.Add("--ao2dc_frame_trace=logs/"+name);
        }
        catch(Exception ex){_sessionTrace=null;TraceStatus.Text="Optional capture skipped: "+ex.Message;TryLog("Frame trace skipped: "+ex.Message);return start;}
        TraceStatus.Text="Capture enabled for this session. Play the same short section (2–3 minutes), then exit normally. No measured input latency is recorded.";
        TryLog("One-session frame trace requested. No persistent configuration change.");
        return start;
    }
    private async Task AnalyzeTraceFile(string file)
    {
        try
        {
            var stats=await Task.Run(()=>PlayerTools.AnalyzeTrace(file));
            TraceStatus.Text=$"{Path.GetFileName(file)} • {stats.Count:N0} measured swaps (includes loading/menu time)";
            TraceStats.Text=$"Swap rate: {stats.FramesPerSecond:F1}/s\nMedian frame: {stats.P50:F1} ms • 95th: {stats.P95:F1} ms • 99th: {stats.P99:F1} ms\nWorst frame: {stats.Max:F1} ms\nFrames over 16.7 ms: {stats.Over167:N0} • over 36.7 ms: {stats.Over367:N0} • over 50 ms: {stats.Over50:N0}\nThese measure presentation intervals, not end-to-end input latency or in-mission-only FPS.";
            TryLog("Frame trace analysis completed.");
        }
        catch(Exception ex){TraceStatus.Text="Trace unavailable: "+ex.Message;TraceStats.Text="";}
    }
    private async Task FinishSessionTrace()
    {
        string? file=_sessionTrace;_sessionTrace=null;
        if(file is null)return;
        if(!File.Exists(file)){TraceStatus.Text="The selected runtime did not emit a trace. No frame statistics available.";TraceStats.Text="";return;}
        await AnalyzeTraceFile(file);
    }
    private async void AnalyzeTrace_Click(object sender,RoutedEventArgs e)
    {
        if(Locked)return;
        var dialog=new OpenFileDialog{Title="Choose a completed upstream frame trace CSV",Filter="Frame traces (*.csv)|*.csv",CheckFileExists=true,InitialDirectory=HasKit()?Path.Combine(BuildFolder,"logs"):null};
        if(dialog.ShowDialog()!=true)return;
        SetBusy(true,"Analyzing completed frame trace");try{await AnalyzeTraceFile(dialog.FileName);}finally{SetBusy(false);}
    }
    private async void InspectCache_Click(object sender,RoutedEventArgs e)
    {
        if(Locked||!HasKit())return;
        SetBusy(true,"Inspecting shader cache (read only)");
        try
        {
            string cache=Path.Combine(_kitPath!,"cache");
            if(!Directory.Exists(cache)){CacheStatus.Text="No cache directory yet. Normal first launch can compile shaders.";return;}
            var data=await Task.Run(()=>PlayerTools.InventoryCache(cache));
            CacheStatus.Text=$"{data.Files:N0} files, {data.Bytes/1048576d:F1} MiB"+(data.Truncated?" (partial inventory, item limit reached).":".")+" Linked entries are skipped. Existing cache preserved; clearing it can increase stutters.";
        }
        catch(Exception ex){CacheStatus.Text="Cache inspection unavailable: "+ex.Message;}
        finally{SetBusy(false);}
    }
}
