using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AO2DCLauncher;

internal record Unlock(uint Id,DateTime? DateUtc);
internal record BackupEntry(string RelativePath,long Size,string Hash);
internal record BackupInfo(int Count,long Bytes);
internal record FrameStats(int Count,double FramesPerSecond,double P50,double P95,double P99,double Max,int Over167,int Over367,int Over50);
internal static class PlayerTools
{
    internal const string Title="454109AB";
    internal const long TraceMaxBytes=32L*1024*1024;
    private const int MaxManifestBytes=2*1024*1024;
    private const int MaxFiles=4096;
    private const long MaxBackupBytes=2L*1024*1024*1024;
    internal static string ReadSmall(string file,int limit)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>limit)throw new IOException("File exceeds the supported size limit.");
        using var reader=new StreamReader(stream);return reader.ReadToEnd();
    }
    // SDK state may be the older unlocked array or the newer timestamped table.
    // Only recognize these narrow formats; unknown/corrupt data is never counted as zero.
    internal static IReadOnlyList<Unlock> Achievements(string text)
    {
        if(text.Length>1024*1024)throw new IOException("Achievement state exceeds the size limit.");
        var lines=text.Split('\n').Select(l=>l.Trim()).Where(l=>l.Length>0&&!l.StartsWith('#')).ToList();
        var result=new Dictionary<uint,Unlock>();
        if(lines.Count==1&&Regex.IsMatch(lines[0],@"\Aunlocked\s*=\s*\[\s*(?:[0-9]+(?:\s*,\s*[0-9]+)*\s*,?\s*)?\]\z"))
        {
            string raw=lines[0][(lines[0].IndexOf('[')+1)..lines[0].LastIndexOf(']')];
            foreach(string item in raw.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            {
                if(!uint.TryParse(item,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||!result.TryAdd(id,new(id,null)))throw new IOException("Malformed or duplicate achievement ID.");
            }
            return result.Values.OrderBy(x=>x.Id).ToArray();
        }
        if(lines.Count==0)throw new IOException("Empty achievement state; no verified unlock count.");
        if(lines[0]=="[unlocked]"&&lines.Count==1)return Array.Empty<Unlock>();
        for(int i=0;i<lines.Count;i++)
        {
            var section=Regex.Match(lines[i],@"\A\[unlocked\.(?<id>[0-9]+)\]\z");
            if(!section.Success||!uint.TryParse(section.Groups["id"].Value,out uint id)||++i>=lines.Count)throw new IOException("Unsupported achievement state format.");
            var timestamp=Regex.Match(lines[i],@"\Afiletime\s*=\s*(?<t>[0-9]+)\z");
            if(!timestamp.Success||!long.TryParse(timestamp.Groups["t"].Value,out long t)) throw new IOException("Invalid achievement timestamp.");
            DateTime? date=null;if(t>0){try{date=DateTime.FromFileTimeUtc(t);}catch(ArgumentOutOfRangeException){throw new IOException("Achievement timestamp is out of range.");}}
            if(!result.TryAdd(id,new(id,date)))throw new IOException("Duplicate achievement ID.");
        }
        return result.Values.OrderBy(x=>x.Id).ToArray();
    }
    internal static bool SafeSavePath(string value)
    {
        if(value.Length>512||value.Contains('\\')||value.Contains(':')||value.Any(char.IsControl))return false;
        string[] p=value.Split('/');
        if(p.Length==2&&p[0]=="achievements"&&p[1]==Title+".toml")return true;
        if(p.Length<3||!Regex.IsMatch(p[0],@"\A[0-9A-Fa-f]{16}\z")||p[0]=="0000000000000000"||p[1]!=Title)return false;
        return p.Skip(2).All(s=>s.Length is >0 and <=255&&s!="."&&s!=".."&&!s.EndsWith('.')&&!s.EndsWith(' ')&&!s.Any(c=>"<>\"|?*".Contains(c))&&!Regex.IsMatch(s,@"\A(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$)(?:\.|\z)",RegexOptions.IgnoreCase));
    }
    private static string Quoted(string value)
    {
        // This inspector accepts the exact unescaped path/hash/format literals written by F6.
        if(value.Length<2||value[0]!='"'||value[^1]!='"'||value[1..^1].Contains('"')||value[1..^1].Contains('\\'))throw new IOException("Unsupported manifest string.");
        return value[1..^1];
    }
    private static long Number(string value)
    {
        if(!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long n)||n<0)throw new IOException("Invalid manifest number.");return n;
    }
    internal static (IReadOnlyList<BackupEntry> Entries,long Bytes) ParseBackup(string text)
    {
        if(text.Length>MaxManifestBytes)throw new IOException("Backup manifest too large.");
        var header=new Dictionary<string,string>();var files=new List<Dictionary<string,string>>();Dictionary<string,string>? entry=null;
        foreach(string raw in text.Split('\n'))
        {
            string line=raw.Trim();if(line.Length==0||line.StartsWith('#'))continue;
            if(line=="[[files]]"){if(files.Count>=MaxFiles)throw new IOException("Too many backup entries.");entry=new();files.Add(entry);continue;}
            int equals=line.IndexOf('=');if(equals<=0)throw new IOException("Invalid manifest line.");
            string key=line[..equals].Trim(),value=line[(equals+1)..].Trim();
            if(!(entry??header).TryAdd(key,value))throw new IOException("Duplicate manifest field.");
        }
        string Get(Dictionary<string,string> d,string k)=>d.TryGetValue(k,out string? v)?v:throw new IOException("Missing manifest field: "+k);
        if(Quoted(Get(header,"format"))!="ao2dc-save-backup"||Number(Get(header,"version"))!=1||Quoted(Get(header,"title"))!=Title)throw new IOException("Unsupported title or backup format.");
        long bytes=Number(Get(header,"bytes_total"));
        if(bytes>MaxBackupBytes||Number(Get(header,"files_total"))!=files.Count||files.Count==0)throw new IOException("Invalid backup totals or inspector limit exceeded.");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var result=new List<BackupEntry>();long total=0;
        foreach(var file in files)
        {
            if(file.Count!=3)throw new IOException("Unsupported backup entry.");string path=Quoted(Get(file,"path")),hash=Quoted(Get(file,"sha256"));long n=Number(Get(file,"size"));
            if(!SafeSavePath(path)||!seen.Add(path)||!Regex.IsMatch(hash,@"\A[0-9a-fA-F]{64}\z")||n>MaxBackupBytes-total)throw new IOException("Invalid or duplicate backup file path, checksum or size.");
            total+=n;result.Add(new(path,n,hash));
        }
        if(total!=bytes)throw new IOException("Backup byte count does not match manifest.");return(result,total);
    }
    private static void CheckAncestors(string file)
    {
        // Never follow symlinks or junctions, including in the selected directory's ancestors.
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backup paths are not supported.");
        for(DirectoryInfo? d=new(Path.GetDirectoryName(Path.GetFullPath(file))!);d is not null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked backup folders are not supported.");
    }
    internal static BackupInfo VerifyBackup(string directory)
    {
        string manifest=Path.Combine(directory,"manifest.toml");CheckAncestors(manifest);
        var info=ParseBackup(ReadSmall(manifest,MaxManifestBytes));
        foreach(var item in info.Entries)
        {
            string file=Path.Combine(directory,"files",item.RelativePath.Replace('/',Path.DirectorySeparatorChar));CheckAncestors(file);
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length!=item.Size||!Convert.ToHexString(SHA256.HashData(stream)).Equals(item.Hash,StringComparison.OrdinalIgnoreCase))throw new IOException("Backup file length or SHA-256 mismatch: "+Path.GetFileName(file));
        }
        return new(info.Entries.Count,info.Bytes);
    }
    internal static FrameStats AnalyzeTrace(string file)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>TraceMaxBytes)throw new IOException("Trace exceeds 32 MiB. Capture a shorter session.");
        using var reader=new StreamReader(stream);string? line;bool header=false;var frames=new List<double>();
        while((line=reader.ReadLine()) is not null)
        {
            if(line.Length>1024)throw new IOException("Unsupported trace row.");if(line.StartsWith('#')||string.IsNullOrWhiteSpace(line))continue;
            if(!header){if(line!="swap,host_us,frame_us,guest_us,cp_delay_us,guest_frame_us,rb_wait_us,rb_count,mx_wait_us,cp_idle_us")throw new IOException("Unsupported frame trace header.");header=true;continue;}
            string[] fields=line.Split(',');if(fields.Length!=10||!ulong.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out ulong us)||us>600_000_000||frames.Count>=300000)throw new IOException("Invalid or too many frame trace rows.");
            // A zero interval is not a measured frame; skip it rather than invent infinite FPS.
            if(us>0)frames.Add(us/1000d);
        }
        if(!header||frames.Count<2)throw new IOException("Not enough completed frame trace data.");
        frames.Sort();double Percentile(double q)=>frames[Math.Clamp((int)Math.Ceiling(q*frames.Count)-1,0,frames.Count-1)];
        return new(frames.Count,frames.Count*1000d/frames.Sum(),Percentile(.5),Percentile(.95),Percentile(.99),frames[^1],frames.Count(x=>x>16.7),frames.Count(x=>x>36.7),frames.Count(x=>x>50));
    }
    internal static (long Bytes,int Files,bool Truncated) InventoryCache(string root)
    {
        if(!Directory.Exists(root))return(0,0,false);
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked cache folder not inspected.");
        long bytes=0;int count=0,entries=0;var dirs=new Stack<string>();dirs.Push(root);
        while(dirs.TryPop(out string? dir))foreach(string path in Directory.EnumerateFileSystemEntries(dir))
        {
            if(++entries>10000)return(bytes,count,true);var a=File.GetAttributes(path);if((a&FileAttributes.ReparsePoint)!=0)continue;
            if((a&FileAttributes.Directory)!=0)dirs.Push(path);else{bytes+=new FileInfo(path).Length;count++;}
        }
        return(bytes,count,false);
    }
}
