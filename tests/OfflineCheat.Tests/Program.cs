using AO2DCLauncher;

static void Check(bool value,string label){if(!value)throw new Exception(label);}
var p=new OfflineCheatPolicy();
Check(p.Adjust(CheatFeature.Damage,20,0,CheatSession.Solo,true)==20,"initial");
var epoch=p.Begin(CheatSession.Solo,OfflineCheatPolicy.All);
var flags=Enum.GetValues<CheatFeature>();
foreach(var f in flags)
{
    Check(p.Adjust(f,20,epoch,CheatSession.Solo,true)==20,"defaults off");
    Check(p.Set(f,true,epoch),"enable");
    Check(p.Adjust(f,20,epoch,CheatSession.Solo,true)==0,"local");
    Check(p.Adjust(f,20,epoch,CheatSession.Solo,false)==20,"remote");
    Check(p.Adjust(f,20,epoch,CheatSession.Unknown,true)==20,"unknown");
    Check(p.Adjust(f,20,epoch,CheatSession.Online,true)==20,"online");
    Check(p.Adjust(f,-20,epoch,CheatSession.Solo,true)==-20,"negative");
}
Check(!p.Set((CheatFeature)3,true,epoch),"reject combination");
Check(!p.Set((CheatFeature)256,true,epoch),"reject unknown");
p.DisableAll();Check(p.Adjust(CheatFeature.Damage,20,epoch,CheatSession.Solo,true)==20,"disable");
var next=p.Begin(CheatSession.LocalCoop,CheatFeature.Ammo);
Check(!p.Set(CheatFeature.Ammo,true,epoch),"stale epoch");
Check(!p.Set(CheatFeature.Damage,true,next),"unsupported");
Check(p.Set(CheatFeature.Ammo,true,next),"local coop");
Check(p.Adjust(CheatFeature.Ammo,9,next,CheatSession.LocalCoop,true)==0,"coop local");
foreach(var session in new[]{CheatSession.Online,CheatSession.Unknown})
{
    next=p.Begin(session,OfflineCheatPolicy.All);
    foreach(var f in flags)
    {Check(!p.Set(f,true,next),"fail closed");Check(p.Adjust(f,9,next,session,true)==9,"unchanged");}
}
Console.WriteLine("Offline policy: all assertions passed.");

var pixels=new byte[]{100,50,200,255, 25,50,75,128, 10,20,30,90};
var mask=new byte[]{0,0,0,255, 0,0,0,128, 0,0,0,0};
MaskPixels.Erase(pixels,mask);
Check(pixels.SequenceEqual(new byte[]{0,0,0,0, 12,25,37,64, 10,20,30,90}),"premultiplied eraser");
try{MaskPixels.Erase(new byte[4],new byte[8]);throw new Exception("bad buffer accepted");}
catch(ArgumentException){}
Console.WriteLine("Mask pixel policy: all assertions passed.");

