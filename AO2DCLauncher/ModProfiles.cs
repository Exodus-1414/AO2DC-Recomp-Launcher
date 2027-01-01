using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AO2DCLauncher;

// Configuration-only mods for the documented pinned runtime. No assets, code, DLLs,
// arbitrary flags, scripts, memory injection, profile unlocks or unsupported cheats.
internal static class ModProfiles
{
    internal const int MaxBytes = 65536;
    internal const string Target = "AO2DC-Recomp-1.7";
    internal static readonly string[] ConfigKeys = {"gpu_backend","resolution_scale","ao2dc_frame_rate","video_mode_refresh_rate","readback_resolve","present_effect","vsync","show_fps","fullscreen","window_width","window_height","mnk_mode","mnk_mouse","mnk_invert_y","mnk_sensitivity","ao2dc_disable_ssao","ao2dc_readback_on_access","start_claims_player_one","ao2dc_texture_pool_mb","audio_mute","audio_limiter","audio_maxqframes","anisotropic_override"};
    internal static IEnumerable<string> Keys => ConfigKeys.Concat(LauncherFeatures.Bindings.Select(b=>b.Key));
    internal static IReadOnlyDictionary<string,string> Parse(string text)
    {
        if(System.Text.Encoding.UTF8.GetByteCount(text)>MaxBytes)throw new IOException("Configuration profile is too large (64 KiB maximum).");
        using var doc=JsonDocument.Parse(text,new JsonDocumentOptions{MaxDepth=5});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object)throw new IOException("Expected a configuration profile object.");
        var root=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        foreach(var p in doc.RootElement.EnumerateObject())if(!root.TryAdd(p.Name,p.Value))throw new IOException("Duplicate profile field: "+p.Name);
        if(root.Count!=3||!root.TryGetValue("format",out var format)||format.ValueKind!=JsonValueKind.Number||!format.TryGetInt32(out int ver)||ver!=1||!root.TryGetValue("target",out var target)||target.ValueKind!=JsonValueKind.String||target.GetString()!=Target||!root.TryGetValue("settings",out var settings)||settings.ValueKind!=JsonValueKind.Object)throw new IOException("Unsupported profile format/target. Expected format 1, target AO2DC-Recomp-1.7 and settings object.");
        var edited=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var p in settings.EnumerateObject())
        {
            string key=p.Name;
            if(!Keys.Contains(key,StringComparer.Ordinal)||edited.ContainsKey(key))throw new IOException("Unknown or duplicate configuration setting: "+key);
            string raw=p.Value.ValueKind switch{JsonValueKind.String=>p.Value.GetString()!,JsonValueKind.Number=>p.Value.GetRawText(),JsonValueKind.True=>"true",JsonValueKind.False=>"false",_=>throw new IOException("Invalid value type for "+key)};
            // Match the actual JSON type as well as the allowlisted scalar value.
            bool isString=key is "gpu_backend" or "readback_resolve" or "present_effect"||key.StartsWith("keybind_",StringComparison.Ordinal);
            bool isBool=key is "vsync" or "show_fps" or "fullscreen" or "mnk_mode" or "mnk_mouse" or "mnk_invert_y" or "ao2dc_disable_ssao" or "ao2dc_readback_on_access" or "start_claims_player_one" or "audio_mute" or "audio_limiter";
            if(isString ? p.Value.ValueKind!=JsonValueKind.String : isBool ? p.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) : p.Value.ValueKind!=JsonValueKind.Number)throw new IOException("Wrong value type for "+key);
            edited.Add(key,Validate(key,raw));
        }
        if(edited.Count==0)throw new IOException("Profile contains no settings.");
        if(edited.TryGetValue("ao2dc_frame_rate",out var rate)&&rate=="60"&&(!edited.TryGetValue("readback_resolve",out var readback)||readback!="\"fast\""||!edited.TryGetValue("video_mode_refresh_rate",out var refresh)||refresh!="60"))throw new IOException("Experimental 60 FPS profiles must also specify fast readback and a 60 Hz video mode.");
        return edited;
    }
    internal static string Validate(string key,string raw)
    {
        if(LauncherFeatures.Bindings.Any(b=>b.Key==key))return LauncherFeatures.BindingValue(raw);
        return key switch
        {
            "gpu_backend" when raw is "d3d12" or "vulkan" => "\""+raw+"\"",
            "resolution_scale" when raw is "1" or "2" => raw,
            "ao2dc_frame_rate" when raw is "0" or "60" => raw,
            "video_mode_refresh_rate" when raw=="60" => raw,
            "readback_resolve" when raw is "fast" or "full" => "\""+raw+"\"",
            "present_effect" when raw is "bilinear" or "fsr" => "\""+raw+"\"",
            "vsync" or "show_fps" or "fullscreen" or "mnk_mode" or "mnk_mouse" or "mnk_invert_y" or "ao2dc_disable_ssao" or "ao2dc_readback_on_access" or "start_claims_player_one" or "audio_mute" or "audio_limiter" when raw is "true" or "false" => raw,
            "window_width" when raw is "1280" or "1600" or "1920" or "2560" => raw,
            "window_height" when raw is "720" or "900" or "1080" or "1440" => raw,
            "mnk_sensitivity" => LauncherFeatures.Sensitivity(raw),
            "ao2dc_texture_pool_mb" when raw is "0" or "256" => raw,
            "audio_maxqframes" when int.TryParse(raw,out int frames)&&frames>=4&&frames<=64 => raw,
            "anisotropic_override" when raw is "-1" or "2" or "3" or "4" or "5" => raw,
            _=>throw new IOException("Unsupported profile value for "+key)
        };
    }
    internal static string Export(string hardware)
    {
        var values=new Dictionary<string,object>();
        foreach(string key in Keys)
        {
            string? raw=LauncherFeatures.Read(hardware,key);
            if(raw is null)continue;
            string literal;
            try{literal=Validate(key,raw);}catch(IOException){continue;}
            if(literal.StartsWith('"')) values[key]=literal.Trim('"');
            else if(literal is "true" or "false") values[key]=literal=="true";
            else values[key]=double.Parse(literal,CultureInfo.InvariantCulture);
        }
        if(values.TryGetValue("ao2dc_frame_rate",out var rate)&&rate is double number&&number==60)
        {
            // Avoid exporting an incomplete or inconsistent 60 FPS configuration.
            if(!values.TryGetValue("readback_resolve",out var readback)||(readback as string)!="fast"||!values.TryGetValue("video_mode_refresh_rate",out var refresh)||refresh is not double hz||hz!=60)values.Remove("ao2dc_frame_rate");
        }
        string json=JsonSerializer.Serialize(new{format=1,target=Target,settings=values},new JsonSerializerOptions{WriteIndented=true});
        Parse(json);return json;
    }
}
