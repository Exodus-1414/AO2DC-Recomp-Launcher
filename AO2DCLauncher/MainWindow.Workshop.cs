using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AO2DCLauncher;

public partial class MainWindow
{
    private MaskStudioWindow? _maskStudio;
    private void MaskStudio_Click(object sender,RoutedEventArgs e)
    {
        if(_maskStudio!=null){_maskStudio.Activate();return;}
        try
        {
            _maskStudio=new MaskStudioWindow{Owner=this};
            _maskStudio.Closed+=(_,_)=>_maskStudio=null;
            _maskStudio.Show();
        }
        catch(Exception ex)
        {
            _maskStudio=null;
            MessageBox.Show(this,"Mask Studio could not open: "+ex.Message,"Mask Studio",MessageBoxButton.OK,MessageBoxImage.Error);
        }
    }
    private void CheatLab_Click(object sender,RoutedEventArgs e)
    {
        // Explicitly a sandbox. There is no verified adapter for the pinned kit.
        // No process launch, memory access, settings files or game state.
        var lab=new Window{Owner=this,Title="Offline cheat lab — simulation only",Width=740,Height=730,
            MinWidth=600,MinHeight=520,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=new SolidColorBrush(Color.FromRgb(21,19,17)),Foreground=Brushes.White,FontFamily=new FontFamily("Segoe UI")};
        var panel=new StackPanel{Margin=new Thickness(22)};
        TextBlock AddText(string text,int size=14)
        {
            var t=new TextBlock{Text=text,FontSize=size,Foreground=new SolidColorBrush(Color.FromRgb(240,230,212)),
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,9)};panel.Children.Add(t);return t;
        }
        AddText("Offline cheat lab",26).FontWeight=FontWeights.Bold;
        AddText("SIMULATION ONLY — Runtime unavailable for the pinned kit",15).Foreground=new SolidColorBrush(Color.FromRgb(229,180,111));
        AddText("Try a local policy with invented events below. These controls never affect your game, build, saves or launch arguments. All game-side support remains unavailable.");
        var mode=new ComboBox{ItemsSource=new[]{"Offline solo (demo)","Local co-op (demo)","Online (demo)","Unknown (demo)"},SelectedIndex=0,Margin=new Thickness(0,0,0,12)};
        panel.Children.Add(mode);
        var policy=new OfflineCheatPolicy();
        CheatSession Session()=>mode.SelectedIndex switch{0=>CheatSession.Solo,1=>CheatSession.LocalCoop,2=>CheatSession.Online,_=>CheatSession.Unknown};
        long epoch=policy.Begin(Session(),OfflineCheatPolicy.All);
        var features=new (CheatFeature Feature,string Name,int Sample,string Unit)[]{
            (CheatFeature.Damage,"God mode",50,"damage"),(CheatFeature.Ammo,"Unlimited ammunition",5,"rounds"),
            (CheatFeature.Purchases,"Free purchases",500,"credits"),(CheatFeature.Special,"Unlimited special resource",25,"units"),
            (CheatFeature.ReloadWait,"Zero reload delay",1500,"ms"),(CheatFeature.Recoil,"No recoil",10,"units"),
            (CheatFeature.SprintCost,"Unlimited sprint resource",20,"units"),(CheatFeature.Cooldown,"Zero ability cooldown",3000,"ms")
        };
        var rows=new List<(CheckBox Box,TextBlock Result,CheatFeature Feature,int Sample,string Unit)>();
        var local=new CheckBox{Content="Simulated event belongs to the local player",IsChecked=true,Foreground=Brushes.White,Margin=new Thickness(0,0,0,12)};
        panel.Children.Add(local);
        bool updating=false;
        void Refresh()
        {
            foreach(var row in rows)
            {
                int output=policy.Adjust(row.Feature,row.Sample,epoch,Session(),local.IsChecked==true);
                row.Result.Text=$"{row.Sample} → {output} {row.Unit}";
            }
        }
        foreach(var feature in features)
        {
            var row=new Grid{Margin=new Thickness(0,4,0,4)};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(150)});
            var box=new CheckBox{Content=feature.Name,Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center};
            var result=new TextBlock{Foreground=new SolidColorBrush(Color.FromRgb(211,186,145)),HorizontalAlignment=HorizontalAlignment.Right};
            Grid.SetColumn(result,1);row.Children.Add(box);row.Children.Add(result);panel.Children.Add(row);
            rows.Add((box,result,feature.Feature,feature.Sample,feature.Unit));
            void Change(object? _,RoutedEventArgs __){if(!updating){policy.Set(feature.Feature,box.IsChecked==true,epoch);Refresh();}}
            box.Checked+=Change;box.Unchecked+=Change;
        }
        void Reset()
        {
            updating=true;epoch=policy.Begin(Session(),OfflineCheatPolicy.All);
            foreach(var row in rows){row.Box.IsChecked=false;row.Box.IsEnabled=Session() is CheatSession.Solo or CheatSession.LocalCoop;}
            updating=false;Refresh();
        }
        mode.SelectionChanged+=(_,_)=>Reset();local.Checked+=(_,_)=>Refresh();local.Unchecked+=(_,_)=>Refresh();
        var reset=new Button{Content="Disable all simulated cheats",Padding=new Thickness(10),Margin=new Thickness(0,14,0,10)};
        reset.Click+=(_,_)=>Reset();panel.Children.Add(reset);
        AddText("Changing sessions clears all options. Online, unknown and non-local events always preserve the original value. A real implementation needs a separately verified runtime adapter for each feature; this is not a trainer.");
        lab.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Reset();
        lab.ShowDialog();
    }
}

