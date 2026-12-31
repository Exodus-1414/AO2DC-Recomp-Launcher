using System.Windows;
using Velopack;

namespace AO2DCLauncher;

public partial class App : Application
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Bootstrap before WPF so the installer can handle lifecycle hooks.
        VelopackApp.Build().Run();
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
