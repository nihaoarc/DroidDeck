using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

public sealed partial class ScreenLayer {
    readonly Canvas marks=new Canvas{IsHitTestVisible=false,ClipToBounds=true};
    readonly Border layoutArea=new Border{Background=new SolidColorBrush(Color.FromArgb(48,0,0,0)),VerticalAlignment=VerticalAlignment.Top,Visibility=Visibility.Collapsed,Cursor=Cursors.Cross};
    GamePad gameKeys;
    GameMap activeMap;
    bool inGame;
    int gameRotation=-1;
    int lastVideo=-1;
    KeyEditor editor;
    int dragging=-2;
    double offX,offY;
    int Angle {get{return DeviceScreen.ResolveRotation(Program.Rotation,Program.Video);}}
    bool Landscape {get{return DeviceScreen.Landscape(Angle);}}
    bool Playing {get{return touch!=null&&inGame&&editor==null&&toolDialog==null&&!toolMenu.IsOpen;}}
    void SetupGame(UniformGrid strip){
        Focusable=true;
        InputMethod.SetIsInputMethodEnabled(this,false);
        layoutArea.Child=marks;
        root.Children.Insert(1,layoutArea);
        layoutArea.MouseLeftButtonDown+=StartDrag;
        layoutArea.MouseMove+=OnDrag;
        layoutArea.MouseLeftButtonUp+=FinishDrag;
        layoutArea.LostMouseCapture+=delegate{dragging=-2;};
        SetupTools(strip);
        PreviewKeyDown+=delegate(object sender,KeyEventArgs e){DispatchKey(e,true,Keyboard.Modifiers);};
        PreviewKeyUp+=delegate(object sender,KeyEventArgs e){DispatchKey(e,false,Keyboard.Modifiers);};
        Deactivated+=delegate{CancelInput();};
        // A modal WPF child needs to exit its own dispatcher frame before
        // native teardown of the owner, including a lost touch connection.
        Closing+=delegate{if(toolDialog!=null&&toolDialog.IsVisible)toolDialog.Close();};
        Closed+=delegate{
            closed=true;
            toolMenu.IsOpen=false;
            if(editor!=null)editor.Close();
            CancelInput();
        };
    }
    void DispatchKey(KeyEventArgs e,bool pressed,ModifierKeys modifiers){
        if(!inGame&&pressed){TypingKey(e);return;}
        if(!Playing||closed||gameKeys==null)return;
        // Leave system shortcuts alone, but always release held game keys.
        if(pressed&&(modifiers&(ModifierKeys.Alt|ModifierKeys.Windows|ModifierKeys.Control))!=0)return;
        if(pressed&&e.Key==Key.Escape){
            e.Handled=true;
            if(!e.IsRepeat)Toggle(false);
            return;
        }
        int vk=GamePad.VK(e);
        if(!GameMap.Allowed(vk))return;
        e.Handled=true;
        if(pressed&&e.IsRepeat)return;
        if(pressed&&(Native.GetForegroundWindow()!=hwnd||!IsKeyboardFocusWithin))return;
        if(gameRotation!=Angle||lastVideo!=Program.Video)RefreshGame();
        gameKeys.Apply(vk,pressed);
    }
    void CancelInput(){
        ResetTyping();
        if(touch!=null)touch.ReleaseAll();
        if(gameKeys!=null)gameKeys.Cancel();
        EndTouch();
    }
    void RefreshGame(bool force=false){
        int angle=Angle, video=Program.Video;
        if(!force&&angle==gameRotation&&lastVideo==video)return;
        bool landscape=DeviceScreen.Landscape(angle);
        var next=GameMap.Load(landscape);
        var keys=touch==null?null:new GamePad(touch,next,angle);
        CancelInput();
        activeMap=next;gameKeys=keys;
        lastVideo=video;gameRotation=angle;
        if(editor!=null)editor.Orientation(landscape);
        if(toolMenu.IsOpen)UpdateButtons();
        DrawMap();
    }
    void SetFocusMode(bool enabled,bool focus=true){
        if(hwnd==IntPtr.Zero||closed||!focus)return;
        if(enabled)FocusGame();
        else FocusOwner();
    }
    void FocusGame(){
        if(closed||!Playing||!IsVisible)return;
        if(Native.GetForegroundWindow()!=hwnd){
            Native.SetForegroundWindow(hwnd);
            Activate();
        }
        if(!IsKeyboardFocused)Keyboard.Focus(this);
    }
    void Toggle(bool enable,bool focus=true){
        if(touch==null||editor!=null||closed)return;
        RefreshGame(true);
        inGame=enable;
        SetFocusMode(Playing,focus);
        UpdateButtons();
    }
    void GameTick(){
        RefreshGame();
        if(Playing){
            IntPtr focus=Native.GetForegroundWindow();
            if(focus==owner&&owner!=IntPtr.Zero)FocusGame();
            else if(focus==hwnd){if(!IsKeyboardFocused)Keyboard.Focus(this);}else if(gameKeys!=null)gameKeys.Cancel();
        }
        else if(inputClient!=null&&IsActive&&Native.GetForegroundWindow()==hwnd&&
                (wake.Inactive ? !IsKeyboardFocused : !inputClient.IsKeyboardFocused))FocusTyping();
    }
    void OpenEditor(){
        if(touch==null)return;
        if(editor!=null){editor.Activate();return;}
        RefreshGame(true);
        var ed=new KeyEditor(activeMap,DeviceScreen.Landscape(gameRotation));
        editor=ed;
        ed.RenderMap=DrawMap;
        SetFocusMode(false);
        layoutArea.Visibility=Visibility.Visible;
        layoutArea.Height=pad.Height;
        UpdateButtons();
        DrawMap();
        ed.WindowStartupLocation=WindowStartupLocation.Manual;
        var area=System.Windows.Forms.Screen.FromHandle(owner).WorkingArea;
        double dpi=scale/96.0;
        double left=x0+cw+16*dpi;
        if(left+ed.Width*dpi>area.Right)left=x0-(ed.Width+16)*dpi;
        ed.Left=Math.Max(area.Left+4,left)/dpi;
        ed.MaxHeight=Math.Min(740,Math.Max(1,area.Height/dpi-18));
        ed.Top=Math.Max(area.Top/dpi+9,Math.Min(y0/dpi,area.Bottom/dpi-ed.MaxHeight-9));
        ed.Owner=this;
        ed.Closed+=delegate{
            editor=null;ed.RenderMap=null;
            if(closed)return;
            marks.Children.Clear();
            layoutArea.Visibility=Visibility.Collapsed;
            gameRotation=-1;
            Toggle(ed.Saved||inGame);
        };
        ed.Show();ed.Activate();
    }
    Rect ImageRect(){
        int v=Program.Video;
        int w=v/10000,h=v%10000;
        if(cw<1||ch<1||scale<1||w<1||h<1)return new Rect(0,0,1,1);
        double f=Math.Min((double)cw/w,(double)ch/h);
        double iw=Math.Round(w*f),ih=Math.Round(h*f),unit=96.0/scale;
        return new Rect(Math.Floor((cw-iw)/2)*unit,Math.Floor((ch-ih)/2)*unit,iw*unit,ih*unit);
    }
    void StartDrag(object sender,MouseButtonEventArgs e){
        if(editor==null||editor.Landscape!=Landscape)return;
        Point p=e.GetPosition(layoutArea);Rect box=ImageRect();
        if(!box.Contains(p))return;
        var m=editor.Draft;
        double dist=Double.PositiveInfinity;
        dragging=-2;offX=offY=0;
        for(int i=-1;i<m.Actions.Count;i++){
            double cx=box.X+box.Width*(i<0?m.X:m.Actions[i].X);
            double cy=box.Y+box.Height*(i<0?m.Y:m.Actions[i].Y);
            double d=(p-new Point(cx,cy)).Length;
            double range=i<0?Math.Max(24,Math.Min(box.Width,box.Height)*m.Radius):26;
            if(d<=range&&d<dist){dist=d;dragging=i;offX=cx-p.X;offY=cy-p.Y;}
        }
        if(dragging==-2)dragging=editor.Selected;
        layoutArea.CaptureMouse();
        Place(p);e.Handled=true;
    }
    void Place(Point p){
        if(dragging<-1||editor==null)return;
        var box=ImageRect();
        editor.Drag(dragging,(p.X+offX-box.X)/box.Width,(p.Y+offY-box.Y)/box.Height);
    }
    void OnDrag(object sender,MouseEventArgs e){
        if(dragging>=-1&&e.LeftButton==MouseButtonState.Pressed)Place(e.GetPosition(layoutArea));
    }
    void FinishDrag(object sender,MouseButtonEventArgs e){
        Place(e.GetPosition(layoutArea));dragging=-2;
        if(layoutArea.IsMouseCaptured)layoutArea.ReleaseMouseCapture();
        e.Handled=true;
    }
    void Put(UIElement obj,double left,double top){
        Canvas.SetLeft(obj,left);Canvas.SetTop(obj,top);marks.Children.Add(obj);
    }
    void DrawMap(){
        if(editor==null)return;
        marks.Children.Clear();
        if(editor.Landscape!=Landscape)return;
        var m=editor.Draft;
        Rect box=ImageRect();
        double r=Math.Min(box.Width,box.Height)*m.Radius;
        for(int i=-1;i<m.Actions.Count;i++){
            bool stick=i<0,sel=editor.Selected==i;
            double x=box.X+box.Width*(stick?m.X:m.Actions[i].X);
            double y=box.Y+box.Height*(stick?m.Y:m.Actions[i].Y);
            double size=stick?r:22;
            var brush=View.Ink(stick?"#65DFFF":"#FFD684");
            var disk=new Ellipse{Width=size*2,Height=size*2,Stroke=brush,StrokeThickness=sel?2.5:1.5,Fill=View.Ink(stick?"#4E023C5C":"#572F2505")};
            Put(disk,x-size,y-size);
            if(sel){
                var ring=new Ellipse{Width=2*size+9,Height=2*size+9,Stroke=Brushes.White,StrokeThickness=1.3,Opacity=.85,StrokeDashArray=new DoubleCollection{3,3}};
                Put(ring,x-size-4.5,y-size-4.5);
            }
            Put(new Ellipse{Width=9,Height=9,Fill=Brushes.White,Stroke=Brushes.Black,StrokeThickness=1.4},x-4.5,y-4.5);
            string title=stick?"摇杆":(i==0?"跳跃":"动作 "+(i+1))+"  "+GameMap.KeyName(m.Actions[i].Key);
            var tag=new Border{Background=View.Ink("#EB12161F"),CornerRadius=new CornerRadius(7),Padding=new Thickness(8,3,8,3),Child=View.Label(title,12,"#FFFFFF",true)};
            tag.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
            double target=y-size-32;
            if(target<box.Y)target=y+size+5;
            Put(tag,Math.Max(box.X,Math.Min(box.Right-tag.DesiredSize.Width,x-tag.DesiredSize.Width/2)),target);
        }
    }
}
