// Standalone simulation policy. No game process, memory, files or runtime adapter.
namespace AO2DCLauncher;

public enum CheatSession { Unknown, Online, Solo, LocalCoop }
[Flags]
public enum CheatFeature
{
    Damage=1, Ammo=2, Purchases=4, Special=8, ReloadWait=16, Recoil=32,
    SprintCost=64, Cooldown=128
}

public sealed class OfflineCheatPolicy
{
    public const CheatFeature All = (CheatFeature)255;
    private readonly object _gate=new();
    private CheatSession _session=CheatSession.Unknown;
    private CheatFeature _capabilities, _enabled;
    private long _epoch;
    private static bool Offline(CheatSession mode)=>mode is CheatSession.Solo or CheatSession.LocalCoop;
    private static bool One(CheatFeature feature)
    { int value=(int)feature;return value>0&&value<=128&&(value&(value-1))==0; }
    public long Begin(CheatSession mode,CheatFeature verifiedCapabilities)
    {
        lock(_gate)
        {
            _session=mode;
            _capabilities=Offline(mode)?verifiedCapabilities&All:0;
            _enabled=0;
            if(++_epoch==0)_epoch++;
            return _epoch;
        }
    }
    public bool Set(CheatFeature feature,bool enabled,long epoch)
    {
        lock(_gate)
        {
            if(epoch==0||epoch!=_epoch||!Offline(_session)||!One(feature)||(_capabilities&feature)==0)return false;
            if(enabled)_enabled|=feature;else _enabled&=~feature;
            return true;
        }
    }
    public void DisableAll(){lock(_gate)_enabled=0;}
    public int Adjust(CheatFeature feature,int amount,long epoch,CheatSession observed,bool local)
    {
        lock(_gate)
            return amount>0&&epoch!=0&&epoch==_epoch&&local&&observed==_session&&Offline(observed)&&
                One(feature)&&(_enabled&_capabilities&feature)!=0?0:amount;
    }
}

