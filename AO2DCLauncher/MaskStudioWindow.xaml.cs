using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AO2DCLauncher;

public partial class MaskStudioWindow : Window
{
    private const int Size = 1024, Stride = Size * 4, HistoryLimit = 10, FileLimit = 30 * 1024 * 1024;
    private static readonly Rect Bounds = new(0,0,Size,Size);
    private readonly Stack<BitmapSource> _undo = new(), _redo = new();
    private BitmapSource _art = Blank();
    private BitmapSource? _customGuide;
    private readonly List<Point> _points = new();
    private Stroke? _stroke;
    private bool _dirty;
    private sealed record Stroke(string Tool, Color Color, double Width, double Opacity,
        bool Mirror, bool Fill, string Emblem, string Text, double StampSize, double Rotation);

    public MaskStudioWindow()
    {
        InitializeComponent();
        Artwork.Source = _art;
        ResetGuide();
        Closing+=(_,e)=>{if(_dirty && MessageBox.Show(this,"Close with unsaved artwork or guide changes?","Mask Studio",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)e.Cancel=true;};
        PreviewKeyDown+=Studio_KeyDown;
        UpdateHistory();
    }

    private static BitmapSource Blank() => Freeze(BitmapSource.Create(Size,Size,96,96,PixelFormats.Pbgra32,null,new byte[Size*Stride],Stride));
    private static T Freeze<T>(T value) where T : Freezable { if(value.CanFreeze)value.Freeze(); return value; }
    private static BitmapSource Render(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using(var dc = visual.RenderOpen()) { dc.DrawRectangle(Brushes.Transparent,null,Bounds); draw(dc); }
        var bmp = new RenderTargetBitmap(Size,Size,96,96,PixelFormats.Pbgra32);
        bmp.Render(visual); return Freeze(bmp);
    }
    private static DrawingImage PreviewImage(Action<DrawingContext> draw)
    {
        var group = new DrawingGroup();
        using(var dc = group.Open()) { dc.DrawRectangle(Brushes.Transparent,null,Bounds); dc.PushClip(new RectangleGeometry(Bounds)); draw(dc); dc.Pop(); }
        return Freeze(new DrawingImage(group));
    }
    private void Status(string message) => StudioStatus.Text = message;
    private static string Choice(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";
    private bool TryInk(out Color color)
    {
        var text = ColorBox.Text.Trim();
        if(text.Length == 7 && text[0]=='#' && uint.TryParse(text.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var rgb))
        { color=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb); return true; }
        color=Colors.Transparent; return false;
    }
    private void Color_Changed(object sender,TextChangedEventArgs e)
    { if(InkSwatch != null && ColorBox != null && TryInk(out var c))InkSwatch.Background = new SolidColorBrush(c); }
    private void Swatch_Click(object sender,RoutedEventArgs e) { if(sender is Button { Tag: string value })ColorBox.Text=value; }
    private Point Position(MouseEventArgs e)
    { var p=e.GetPosition(Surface);return new Point(Math.Clamp(p.X,0,Size),Math.Clamp(p.Y,0,Size)); }

    private void Surface_Down(object sender,MouseButtonEventArgs e)
    {
        if(_stroke!=null)return;
        var tool=Choice(ToolBox);
        if(!TryInk(out var color) && tool!="Eraser"){Status("Enter a color in #RRGGBB format.");return;}
        _stroke = new(tool,color,SizeSlider.Value,OpacitySlider.Value/100,MirrorBox.IsChecked==true,
            FilledBox.IsChecked==true,Choice(EmblemBox),StampText.Text,StampSizeSlider.Value,RotationSlider.Value);
        _points.Clear(); _points.Add(Position(e));
        Surface.CaptureMouse(); UpdateHistory(); RefreshPreview(); e.Handled=true;
    }
    private void Surface_Move(object sender,MouseEventArgs e)
    {
        if(_stroke is null || e.LeftButton!=MouseButtonState.Pressed)return;
        var point=Position(e);
        if(_stroke.Tool is "Brush" or "Eraser")
        {
            if((point-_points[^1]).Length<1)return;
            // Keep long strokes bounded. Retain the beginning and latest endpoint.
            if(_points.Count>=4096)for(int i=_points.Count-2;i>0;i-=2)_points.RemoveAt(i);
            _points.Add(point);
        }
        else { if(_points.Count==1)_points.Add(point);else _points[^1]=point; }
        RefreshPreview();
    }
    private void Surface_Up(object sender,MouseButtonEventArgs e)
    {
        var stroke=_stroke;
        if(stroke is null)return;
        if(_points.Count==1)_points.Add(Position(e));else if(stroke.Tool is "Brush" or "Eraser")_points.Add(Position(e));else _points[^1]=Position(e);
        _stroke=null; Surface.ReleaseMouseCapture(); Preview.Source=null;
        try
        {
            var overlay=Render(dc=>DrawStroke(dc,stroke,_points,false));
            var next=stroke.Tool=="Eraser"?Erase(_art,overlay):Render(dc=>{dc.DrawImage(_art,Bounds);dc.DrawImage(overlay,Bounds);});
            Commit(next); Status(stroke.Tool+" applied");
        }
        catch(Exception ex){Status("Stroke failed: "+ex.Message);}
        finally{_points.Clear();UpdateHistory();}
        e.Handled=true;
    }
    private void Surface_Lost(object sender,MouseEventArgs e)
    { if(_stroke!=null){_stroke=null;_points.Clear();Preview.Source=null;UpdateHistory();Status("Stroke canceled");} }
    private void RefreshPreview()
    {
        if(_stroke is not { } stroke)return;
        Preview.Source=PreviewImage(dc=>DrawStroke(dc,stroke,_points,true));
    }
    private static BitmapSource Erase(BitmapSource source,BitmapSource mask)
    {
        // WPF renders premultiplied BGRA. Scale every component by remaining alpha.
        byte[] pixels=new byte[Size*Stride], alpha=new byte[pixels.Length];
        source.CopyPixels(pixels,Stride,0);mask.CopyPixels(alpha,Stride,0);
        MaskPixels.Erase(pixels,alpha);
        return Freeze(BitmapSource.Create(Size,Size,96,96,PixelFormats.Pbgra32,null,pixels,Stride));
    }
    private static void DrawStroke(DrawingContext dc,Stroke s,IReadOnlyList<Point> points,bool preview)
    {
        if(points.Count==0)return;
        // Draw both mirrored paths into a single opacity group to avoid doubling alpha at the center.
        var b=new SolidColorBrush(s.Tool=="Eraser"?(preview?Colors.Silver:Colors.White):s.Color);
        var pen=new Pen(b,s.Width){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
        dc.PushOpacity(s.Tool=="Eraser"&&preview ? Math.Min(.55,s.Opacity) : s.Opacity);
        DrawOne(dc,s,points,b,pen);
        if(s.Mirror)
        {
            dc.PushTransform(new MatrixTransform(-1,0,0,1,Size,0));
            DrawOne(dc,s,points,b,pen);dc.Pop();
        }
        dc.Pop();
    }
    private static void DrawOne(DrawingContext dc,Stroke s,IReadOnlyList<Point> points,Brush brush,Pen pen)
    {
        var start=points[0];var end=points[^1]; var rect=new Rect(start,end);
        Brush? fill=s.Fill?brush:null;
        switch(s.Tool)
        {
            case "Brush":case "Eraser":
                dc.DrawEllipse(brush,null,start,s.Width/2,s.Width/2);
                if(points.Count>1)dc.DrawGeometry(null,pen,Polygon(points,false));
                break;
            case "Line":dc.DrawLine(pen,start,end);break;
            case "Rectangle":dc.DrawRectangle(fill,pen,rect);break;
            case "Ellipse":dc.DrawEllipse(fill,pen,new Point(rect.X+rect.Width/2,rect.Y+rect.Height/2),rect.Width/2,rect.Height/2);break;
            case "Triangle":dc.DrawGeometry(fill,pen,Polygon(new[]{new Point(rect.X+rect.Width/2,rect.Top),new Point(rect.Right,rect.Bottom),new Point(rect.Left,rect.Bottom)}));break;
            case "Diamond":dc.DrawGeometry(fill,pen,Polygon(new[]{new Point(rect.X+rect.Width/2,rect.Top),new Point(rect.Right,rect.Y+rect.Height/2),new Point(rect.X+rect.Width/2,rect.Bottom),new Point(rect.Left,rect.Y+rect.Height/2)}));break;
            case "Emblem stamp":
                dc.PushTransform(new TranslateTransform(end.X,end.Y)); dc.PushTransform(new RotateTransform(s.Rotation));dc.PushTransform(new ScaleTransform(s.StampSize/100,s.StampSize/100));
                DrawEmblem(dc,s.Emblem,brush,s.Fill); dc.Pop();dc.Pop();dc.Pop();break;
            case "Text stamp":
                if(string.IsNullOrWhiteSpace(s.Text))break;
                var text=new FormattedText(s.Text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),Math.Max(12,s.StampSize/3),brush,1);
                dc.PushTransform(new TranslateTransform(end.X,end.Y));dc.PushTransform(new RotateTransform(s.Rotation));
                dc.DrawText(text,new Point(-text.Width/2,-text.Height/2));dc.Pop();dc.Pop();break;
        }
    }
    private static Geometry Polygon(IReadOnlyList<Point> points,bool closed=true)
    {
        var geo=new StreamGeometry();
        if(points.Count>0)using(var ctx=geo.Open()){ctx.BeginFigure(points[0],closed,closed);if(points.Count>1)ctx.PolyLineTo(points.Skip(1).ToArray(),true,false);}
        return Freeze(geo);
    }
    private static void DrawEmblem(DrawingContext dc,string name,Brush b,bool filled)
    {
        var pen=new Pen(b,4){LineJoin=PenLineJoin.Round}; Brush? f=filled?b:null;
        void Shape(params Point[] p)=>dc.DrawGeometry(f,pen,Polygon(p));
        Point P(double x,double y)=>new(x,y);
        switch(name)
        {
            case "Shield":Shape(P(-42,-44),P(42,-44),P(37,11),P(24,32),P(0,49),P(-24,32),P(-37,11));break;
            case "Star":
                Shape(Enumerable.Range(0,10).Select(i=>{double a=-Math.PI/2+i*Math.PI/5,r=i%2==0?47:20;return P(Math.Cos(a)*r,Math.Sin(a)*r);}).ToArray());break;
            case "Double chevron":
                for(int y=-25;y<=15;y+=40)Shape(P(-44,y-10),P(0,y+14),P(44,y-10),P(44,y+1),P(0,y+25),P(-44,y+1));break;
            case "Lightning":Shape(P(-4,-47),P(33,-47),P(8,-7),P(35,-7),P(-16,47),P(-3,6),P(-32,6));break;
            case "Compass":Shape(P(0,-48),P(12,-12),P(48,0),P(12,12),P(0,48),P(-12,12),P(-48,0),P(-12,-12));break;
            case "Cross":Shape(P(-13,-45),P(13,-45),P(13,-13),P(45,-13),P(45,13),P(13,13),P(13,45),P(-13,45),P(-13,13),P(-45,13),P(-45,-13),P(-13,-13));break;
            case "Diamond grid":foreach(var p in new[]{P(0,-24),P(-24,0),P(24,0),P(0,24)})Shape(P(p.X,p.Y-17),P(p.X+17,p.Y),P(p.X,p.Y+17),P(p.X-17,p.Y));break;
            case "Ring":dc.DrawEllipse(null,new Pen(b,filled?16:4),P(0,0),39,39);break;
        }
    }

    private void Push(Stack<BitmapSource> stack,BitmapSource image)
    {
        if(stack.Count>=HistoryLimit){var recent=stack.Take(HistoryLimit-1).Reverse().ToArray();stack.Clear();foreach(var item in recent)stack.Push(item);}
        stack.Push(image);
    }
    private void Commit(BitmapSource next){Push(_undo,_art);_redo.Clear();_art=next;_dirty=true;Artwork.Source=_art;UpdateHistory();}
    private void UpdateHistory(){UndoButton.IsEnabled=_stroke==null&&_undo.Count>0;RedoButton.IsEnabled=_stroke==null&&_redo.Count>0;}
    private void Studio_KeyDown(object sender,KeyEventArgs e)
    {
        if(Keyboard.Modifiers!=ModifierKeys.Control || Keyboard.FocusedElement is TextBox)return;
        if(e.Key==Key.Z){Undo_Click(this,new RoutedEventArgs());e.Handled=true;}
        else if(e.Key==Key.Y){Redo_Click(this,new RoutedEventArgs());e.Handled=true;}
        else if(e.Key==Key.S){SaveProject_Click(this,new RoutedEventArgs());e.Handled=true;}
    }
    private void Undo_Click(object sender,RoutedEventArgs e){if(_stroke!=null||_undo.Count==0)return;Push(_redo,_art);_art=_undo.Pop();_dirty=true;Artwork.Source=_art;UpdateHistory();Status("Undo");}
    private void Redo_Click(object sender,RoutedEventArgs e){if(_stroke!=null||_redo.Count==0)return;Push(_undo,_art);_art=_redo.Pop();_dirty=true;Artwork.Source=_art;UpdateHistory();Status("Redo");}
    private void Clear_Click(object sender,RoutedEventArgs e){if(_stroke!=null)return;Commit(Blank());Status("Cleared artwork");}
    private void Fill_Click(object sender,RoutedEventArgs e)
    {if(_stroke!=null)return;if(!TryInk(out var c)){Status("Enter a color in #RRGGBB format.");return;}var brush=new SolidColorBrush(c){Opacity=OpacitySlider.Value/100};Commit(Render(dc=>{dc.DrawImage(_art,Bounds);dc.DrawRectangle(brush,null,Bounds);}));Status("Filled artwork");}
    private void Guide_Changed(object sender,RoutedEventArgs e)
    {if(Guide!=null&&GuideBox!=null&&GuideOpacity!=null)Guide.Opacity=GuideBox.IsChecked==true?GuideOpacity.Value/100:0;}
    private void ResetGuide()
    {
        _customGuide=null;
        Guide.Source=PreviewImage(dc=>{
            var pen=new Pen(new SolidColorBrush(Color.FromRgb(234,217,165)),3);
            var dashed=new Pen(pen.Brush,2){DashStyle=DashStyles.Dash};
            dc.DrawLine(dashed,new Point(512,40),new Point(512,984));dc.DrawLine(dashed,new Point(40,445),new Point(984,445));
            dc.DrawGeometry(null,pen,Geometry.Parse("M512,125 C765,125 856,280 825,520 C800,740 661,874 512,918 C363,874 224,740 199,520 C168,280 259,125 512,125 Z M512,498 L477,615 547,615 Z"));
            dc.DrawEllipse(null,pen,new Point(345,445),99,49);dc.DrawEllipse(null,pen,new Point(679,445),99,49);
        });
        Guide_Changed(this,new RoutedEventArgs());
    }
    private void ResetGuide_Click(object sender,RoutedEventArgs e){ResetGuide();_dirty=true;Status("Generic alignment guide restored");}
    private static BitmapSource LoadRaster(Stream stream,bool exact=false)
    {
        // Read dimensions before decoding pixel data; bound decoded raster size.
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand);
        var frame=decoder.Frames[0];int w=frame.PixelWidth,h=frame.PixelHeight;
        if(w<=0||h<=0||w>4096||h>4096||(long)w*h>16_000_000||(exact&&(w!=Size||h!=Size)))throw new InvalidDataException("Unsupported image dimensions (maximum 4096 × 4096, project 1024 × 1024).");
        var converted=new FormatConvertedBitmap(frame,PixelFormats.Pbgra32,null,0);
        double scale=Math.Min((double)Size/w,(double)Size/h);
        return Render(dc=>dc.DrawImage(converted,new Rect((Size-w*scale)/2,(Size-h*scale)/2,w*scale,h*scale)));
    }
    private void Import(bool guide)
    {
        if(_stroke!=null)return;
        var dialog=new OpenFileDialog{Filter="Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",Title=guide?"Import your UV guide":"Import artwork"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            using var fs=File.OpenRead(dialog.FileName);if(fs.Length>FileLimit)throw new InvalidDataException("Image exceeds 30 MB.");
            var bitmap=LoadRaster(fs);
            if(guide){_customGuide=bitmap;Guide.Source=bitmap;_dirty=true;Status("Custom guide imported");}
            else {Commit(bitmap);Status("Artwork imported");}
        }catch(Exception ex){Status("Import failed: "+ex.Message);}
    }
    private void ImportArt_Click(object sender,RoutedEventArgs e)=>Import(false);
    private void ImportGuide_Click(object sender,RoutedEventArgs e)=>Import(true);
    private static byte[] Png(BitmapSource bmp)
    {var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bmp));using var ms=new MemoryStream();encoder.Save(ms);return ms.ToArray();}
    private void Export_Click(object sender,RoutedEventArgs e)
    {
        if(_stroke!=null)return;var dialog=new SaveFileDialog{Filter="PNG texture|*.png",FileName="mask-texture.png",OverwritePrompt=true};
        if(dialog.ShowDialog(this)!=true)return;
        try{File.WriteAllBytes(dialog.FileName,Png(_art));Status("Transparent PNG exported (guide excluded)");}catch(Exception ex){Status("Export failed: "+ex.Message);}
    }
    private static string DataUrl(BitmapSource bmp)=>"data:image/png;base64,"+Convert.ToBase64String(Png(bmp));
    private static BitmapSource ProjectImage(JsonElement element)
    {
        string? value=element.GetString();const string prefix="data:image/png;base64,";
        if(value==null||!value.StartsWith(prefix,StringComparison.Ordinal)||value.Length>FileLimit)throw new InvalidDataException("Invalid project image.");
        var bytes=Convert.FromBase64String(value[prefix.Length..]);
        if(bytes.Length<8||!bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))throw new InvalidDataException("Project image is not PNG.");
        using var stream=new MemoryStream(bytes,false);return LoadRaster(stream,true);
    }
    private void SaveProject_Click(object sender,RoutedEventArgs e)
    {
        if(_stroke!=null)return;
        var dialog=new SaveFileDialog{Filter="Mask project|*.json",FileName="mask-project.json",OverwritePrompt=true};if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var json=JsonSerializer.Serialize(new {version=1,art=DataUrl(_art),guide=_customGuide==null?null:DataUrl(_customGuide),settings=new{color=ColorBox.Text,size=SizeSlider.Value,mirror=MirrorBox.IsChecked==true,showGuide=GuideBox.IsChecked==true,opacity=GuideOpacity.Value,inkOpacity=OpacitySlider.Value,filled=FilledBox.IsChecked==true,stampSize=StampSizeSlider.Value,rotation=RotationSlider.Value}});
            File.WriteAllText(dialog.FileName,json);_dirty=false;Status("Project saved");
        }catch(Exception ex){Status("Save failed: "+ex.Message);}
    }
    private void OpenProject_Click(object sender,RoutedEventArgs e)
    {
        if(_stroke!=null)return;if(_dirty && MessageBox.Show(this,"Open another project without saving current changes?","Mask Studio",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;var dialog=new OpenFileDialog{Filter="Mask project|*.json"};if(dialog.ShowDialog(this)!=true)return;
        try
        {
            using var fs=File.OpenRead(dialog.FileName);if(fs.Length>FileLimit)throw new InvalidDataException("Project exceeds 30 MB.");
            using var doc=JsonDocument.Parse(fs);var root=doc.RootElement;
            if(root.GetProperty("version").GetInt32()!=1)throw new InvalidDataException("Unknown project version.");
            var art=ProjectImage(root.GetProperty("art"));var guide=root.GetProperty("guide");var bitmap=guide.ValueKind==JsonValueKind.Null?null:ProjectImage(guide);
            // Only mutate the current project after both rasters decode successfully.
            _undo.Clear();_redo.Clear();_art=art;Artwork.Source=_art;UpdateHistory();if(bitmap==null)ResetGuide();else{_customGuide=bitmap;Guide.Source=bitmap;}
            if(root.TryGetProperty("settings",out var s)&&s.ValueKind==JsonValueKind.Object)
            {
                if(s.TryGetProperty("color",out var color)&&color.ValueKind==JsonValueKind.String&&color.GetString() is {Length:7} ink&&ink[0]=='#'&&uint.TryParse(ink.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out _))ColorBox.Text=ink;
                void Number(string key,Slider slider){if(s.TryGetProperty(key,out var item)&&item.ValueKind==JsonValueKind.Number&&item.TryGetDouble(out double v)&&double.IsFinite(v))slider.Value=Math.Clamp(v,slider.Minimum,slider.Maximum);}
                void Bool(string key,CheckBox box){if(s.TryGetProperty(key,out var item)&&item.ValueKind is JsonValueKind.True or JsonValueKind.False)box.IsChecked=item.GetBoolean();}
                Number("size",SizeSlider);Number("opacity",GuideOpacity);Number("inkOpacity",OpacitySlider);Number("stampSize",StampSizeSlider);Number("rotation",RotationSlider);Bool("mirror",MirrorBox);Bool("showGuide",GuideBox);Bool("filled",FilledBox);
            }
            Guide_Changed(this,new RoutedEventArgs());_dirty=false;Status("Project opened");
        }catch(Exception ex){Status("Open failed: "+ex.Message);}
    }
}

