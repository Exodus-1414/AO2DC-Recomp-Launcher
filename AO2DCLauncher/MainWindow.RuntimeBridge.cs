using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AO2DCLauncher;

public partial class MainWindow
{
    private RuntimeBridgeSession? _runtimeBridge;
    private Window? _bridgeWindow;
    private RuntimeBridgeSession? PrepareRuntimeBridge(ProcessStartInfo start)
    {
        // Even if inherited from a developer shell, only a new, explicit bridge may be used.
        start.Environment.Remove("AO2DC_BRIDGE_PIPE");start.Environment.Remove("AO2DC_BRIDGE_TOKEN");
        start.Environment.Remove("AO2DC_NATIVE_AUDIO_PROBE");
        if(EnableAudioProbeBox.IsChecked==true)
        {
            start.Environment["AO2DC_NATIVE_AUDIO_PROBE"]="1";
            EnableAudioProbeBox.IsChecked=false;
            TryLog("Audio fingerprint diagnostic requested for this Play. Requires a locally prepared native build; Ctrl+F11 captures five seconds.");
        }
        if(EnableBridgeBox.IsChecked!=true)return null;
        RuntimeBridgeSession? bridge=null;
        try
        {
            bridge=new RuntimeBridgeSession();bridge.Configure(start);
            _runtimeBridge=bridge;
            return bridge;
        }
        catch(Exception)
        {
            bridge?.Dispose();start.Environment.Remove("AO2DC_BRIDGE_PIPE");start.Environment.Remove("AO2DC_BRIDGE_TOKEN");
            TryLog("Runtime bridge unavailable; launching normally.");return null;
        }
    }
    private void OpenBridge_Click(object sender,RoutedEventArgs e)
    {
        if(_bridgeWindow!=null){_bridgeWindow.Activate();return;}
        var win=new Window{Owner=this,Title="Native runtime connection",Width=670,Height=620,MinWidth=540,MinHeight=420,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=new SolidColorBrush(Color.FromRgb(21,19,17)),Foreground=Brushes.White};
        _bridgeWindow=win;
        var panel=new StackPanel{Margin=new Thickness(20)};
        TextBlock Text(string value,int font=14)
        {
            var t=new TextBlock{Text=value,FontSize=font,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
            panel.Children.Add(t);return t;
        }
        Text("Native runtime connection",24).FontWeight=FontWeights.Bold;
        Text("Only an explicitly adapter-enabled native build can connect. Stock build kits do not implement this protocol. A request is not confirmation of a gameplay effect.");
        var state=Text("No session");state.Foreground=new SolidColorBrush(Color.FromRgb(211,186,145));
        var mode=Text("Session: unknown");
        var names=new[]{"God mode","Unlimited ammunition","Free purchases","Unlimited special resource","Zero reload delay","No recoil","Unlimited sprint resource","Zero ability cooldown"};
        var rows=new List<(uint Bit,CheckBox Check,TextBlock Status)>();bool updating=false;
        for(int i=0;i<names.Length;i++)
        {
            uint bit=1u<<i;var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            var status=new TextBlock{Text="Unavailable",Foreground=new SolidColorBrush(Color.FromRgb(211,186,145)),Margin=new Thickness(10,0,0,0)};
            DockPanel.SetDock(status,Dock.Right);row.Children.Add(status);
            var c=new CheckBox{Content=names[i],Foreground=Brushes.White,IsEnabled=false};row.Children.Add(c);panel.Children.Add(row);
            c.Checked+=(_,_)=>{if(!updating)_runtimeBridge?.SetRequested(bit,true);};
            c.Unchecked+=(_,_)=>{if(!updating)_runtimeBridge?.SetRequested(bit,false);};
            rows.Add((bit,c,status));
        }
        var off=new Button{Content="Disable all requests",Padding=new Thickness(9),Margin=new Thickness(0,12,0,10)};
        off.Click+=(_,_)=>_runtimeBridge?.DisableAll();panel.Children.Add(off);
        Text("Host-confirmed means the adapter accepted the policy, not that gameplay was verified. Unknown, online and stale sessions cannot accept requests. Mask loading is not part of protocol v1.");
        void Refresh()
        {
            var s=_runtimeBridge?.Snapshot??new BridgeSnapshot("No game session with bridge enabled");
            state.Text=s.State=="Connected"&&!s.Fresh?"Adapter heartbeat stale":s.State;
            mode.Text="Session: "+s.Mode+" • supported features: "+System.Numerics.BitOperations.PopCount(s.Supported);
            updating=true;
            foreach(var row in rows)
            {
                bool allowed=s.CanRequest(row.Bit);row.Check.IsEnabled=allowed;
                row.Check.IsChecked=allowed&&(s.Requested&row.Bit)!=0;
                row.Status.Text=!allowed?"Unavailable":(s.Confirmed&row.Bit)!=0?"Host-confirmed":(s.Requested&row.Bit)!=0?"Requested":"Off";
            }
            updating=false;off.IsEnabled=s.Fresh;
        }
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};timer.Tick+=(_,_)=>Refresh();
        win.Closed+=(_,_)=>{timer.Stop();_runtimeBridge?.DisableAll();_bridgeWindow=null;};
        win.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Refresh();timer.Start();win.Show();
    }
}


