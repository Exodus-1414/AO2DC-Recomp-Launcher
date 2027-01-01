using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AO2DCLauncher;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Instantiate the real native window on the STA test thread without showing it.
        // No game files, actual mouse events, file dialogs or installed game are involved.
        var studio=new MaskStudioWindow();
        T Find<T>(string name) where T:class=>studio.FindName(name) as T??throw new Exception("Missing control "+name);
        byte[] Pixel()
        {
            var source=Find<Image>("Artwork").Source as BitmapSource??throw new Exception("Missing bitmap");
            if(source.PixelWidth!=1024||source.PixelHeight!=1024)throw new Exception("Invalid project dimensions");
            var bytes=new byte[4];source.CopyPixels(new Int32Rect(512,512,1,1),bytes,4,0);return bytes;
        }
        void Equal(byte[] expected,string step){if(!Pixel().SequenceEqual(expected))throw new Exception("Unexpected pixel at "+step);}
        void Click(string name)=>Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Equal(new byte[]{0,0,0,0},"initial");
        Find<TextBox>("ColorBox").Text="#FF0000";
        Find<Slider>("OpacitySlider").Value=100;
        Click("FillButton");Equal(new byte[]{0,0,255,255},"fill red");
        Click("UndoButton");Equal(new byte[]{0,0,0,0},"undo");
        Click("RedoButton");Equal(new byte[]{0,0,255,255},"redo");
        Click("ClearButton");Equal(new byte[]{0,0,0,0},"clear");
        Click("UndoButton");Equal(new byte[]{0,0,255,255},"undo clear");
        Find<CheckBox>("GuideBox").IsChecked=false;
        if(Find<Image>("Guide").Opacity!=0)throw new Exception("Guide toggle failed");
        Equal(new byte[]{0,0,255,255},"guide independence");
        Console.WriteLine("Native Mask Studio smoke: constructor, fill, undo, redo, clear and independent guide passed.");
    }
}

