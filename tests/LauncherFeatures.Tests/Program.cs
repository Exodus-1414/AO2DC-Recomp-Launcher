using AO2DCLauncher;
int count=0;
void Check(bool condition,string label){count++;if(!condition)throw new Exception("Launcher feature test: "+label);}
void Reject(Action action,string label){bool rejected=false;try{action();}catch(IOException){rejected=true;}Check(rejected,label);}
string original="window_width = 1920\r\nwindow_height = 1080\r\nreadback_resolve = \"full\" # retained\r\nreadback_resolve_formats = \"38\"\r\nreadback_memexport_fast = false\r\nmnk_sensitivity = 1.25\r\nkeybind_a = \"Space,Return\"\r\n";
foreach(string name in new[]{"Low-end","Performance","Balanced","Quality"}){
 string changed=LauncherFeatures.Apply(original,LauncherFeatures.Preset(name));
 Check(LauncherFeatures.Read(changed,"gpu_backend")=="d3d12","D3D12 "+name);
 Check(LauncherFeatures.Read(changed,"ao2dc_frame_rate")=="0","original FPS "+name);
 Check(LauncherFeatures.Read(changed,"resolution_scale")== (name=="Quality"?"2":"1"),"resolution "+name);
 Check(LauncherFeatures.Read(changed,"present_effect")=="bilinear","FSR-safe "+name);
 Check(changed.Contains("readback_resolve_formats = \"38\"\r\nreadback_memexport_fast = false"),"keep unrelated readbacks");
 Check(changed.Contains(" # retained\r\n"),"preserve inline comment");
 Check(LauncherFeatures.Read(changed,"keybind_a")=="Space,Return","keep bindings");
 Check(LauncherFeatures.Apply(changed,LauncherFeatures.Preset(name))==changed,"idempotent preset");
}
Check(LauncherFeatures.Read(original,"mnk_sensitivity")=="1.25","decimal read");
Check(LauncherFeatures.Sensitivity("0.1")=="0.10","min sensitivity");
Check(LauncherFeatures.Sensitivity("5")=="5.00","max sensitivity");
Reject(()=>LauncherFeatures.Sensitivity("NaN"),"no NaN");Reject(()=>LauncherFeatures.Sensitivity("5.1"),"max guard");Reject(()=>LauncherFeatures.Sensitivity("0"),"min guard");
Check(LauncherFeatures.BindingValue("Space, Return,Space")=="\"Space,Return\"","trim deduplicate keys");
Reject(()=>LauncherFeatures.BindingValue("W\nvsync=false"),"no multiline injection");
Reject(()=>LauncherFeatures.BindingValue("BogusKey"),"unknown key");
Reject(()=>LauncherFeatures.Apply("vsync = true\nvsync = false\n",new Dictionary<string,string>{{"vsync","false"}}),"reject duplicate");
Reject(()=>LauncherFeatures.Apply("[display]\nvsync=true",new Dictionary<string,string>{{"vsync","false"}}),"reject sections");
Reject(()=>LauncherFeatures.Apply("vsync = [true]",new Dictionary<string,string>{{"vsync","false"}}),"reject unsupported value");
Reject(()=>LauncherFeatures.Apply(original,new Dictionary<string,string>{{"vsync","false\nother=true"}}),"reject injection");
Check(LauncherFeatures.IsStagingName(".import-"+new string('a',32)),"import staging");
Check(LauncherFeatures.IsStagingName(".tu-import-"+new string('a',32)),"TU staging");
Check(!LauncherFeatures.IsStagingName("assets-backup-"+new string('a',32))&&!LauncherFeatures.IsStagingName("..\\assets")&&!LauncherFeatures.IsStagingName("cache"),"protected paths not staging");
Check(LauncherFeatures.Duration(3661)=="1h 01m"&&LauncherFeatures.Duration(-1)=="0h 00m","duration");
string dir=Path.Combine(Path.GetTempPath(),"ao2dc-feature-test-"+Guid.NewGuid().ToString("N"));
try{
 string file=Path.Combine(dir,"history.txt");LauncherFeatures.AtomicWrite(file,"one");LauncherFeatures.AtomicWrite(file,"two");Check(File.ReadAllText(file)=="two","atomic replace");
 LauncherFeatures.AtomicWrite(file,new string('x',100000)+"END");string tail=LauncherFeatures.Tail(file,100);Check(tail.Length==100&&tail.EndsWith("END"),"bounded log suffix");
 LauncherFeatures.NoLinks(dir);Check(Directory.GetFiles(dir).Length==1,"temporary file removed");
}finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
string Profile(string values)=>"{\"format\":1,\"target\":\"AO2DC-Recomp-1.7\",\"settings\":"+values+"}";
var profile=ModProfiles.Parse(Profile("{\"vsync\":false,\"readback_resolve\":\"fast\",\"mnk_sensitivity\":1.5}"));
Check(profile["vsync"]=="false"&&profile["readback_resolve"]=="\"fast\""&&profile["mnk_sensitivity"]=="1.50","valid mod profile");
Check(ModProfiles.Parse(ModProfiles.Export(original)).ContainsKey("readback_resolve"),"export roundtrip");
Reject(()=>ModProfiles.Parse(Profile("{\"god_mode\":true}")),"unsupported cheat refused");
Reject(()=>ModProfiles.Parse(Profile("{\"vsync\":false,\"vsync\":true}")),"duplicate profile setting");
Reject(()=>ModProfiles.Parse(Profile("{\"vsync\":\"false\"}")),"reject wrong JSON type");
Reject(()=>ModProfiles.Parse(Profile("{\"resolution_scale\":8}")),"unsupported scale");
Reject(()=>ModProfiles.Parse(Profile("{\"ao2dc_frame_rate\":60}")),"60 requires dependencies");
Check(ModProfiles.Parse(Profile("{\"ao2dc_frame_rate\":60,\"readback_resolve\":\"fast\",\"video_mode_refresh_rate\":60}")).Count==3,"valid experimental dependencies");
Reject(()=>ModProfiles.Parse(Profile("{\"present_effect\":\"fsr2\"}")),"unsupported effect");
Reject(()=>ModProfiles.Parse(Profile("{\"log_file\":\"other.log\"}")),"unrelated path blocked");
Reject(()=>ModProfiles.Parse(new string(' ',ModProfiles.MaxBytes+1)),"bounded profile");
Console.WriteLine($"{count} launcher feature checks passed.");
