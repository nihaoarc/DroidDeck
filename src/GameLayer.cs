using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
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
    Button gameButton,editButton;
    int dragging=-2;
    double offX,offY;
    int Angle {get{return DeviceScreen.ResolveRotation(Program.Rotation,Program.Video);}}
    bool Landscape {get{return DeviceScreen.Landscape(Angle);}}
    bool Playing {get{return touch!=null&&inGame&&editor==null;}}
    internal static readonly string WindowName="DroidDeck 导航";
    void SetupGame(UniformGrid strip){
        Focusable=true;
        InputMethod.SetIsInputMethodEnabled(this,false);
        Title=WindowName;
        layoutArea.Child=marks;
        root.Children.Insert(1,layoutArea);
        layoutArea.MouseLeftButtonDown+=StartDrag;
        layoutArea.MouseMove+=OnDrag;
        layoutArea.MouseLeftButtonUp+=FinishDrag;
        layoutArea.LostMouseCapture+=delegate{dragging=-2;};
        bar.Child=null;
        var tools=new Grid{Margin=new Thickness(4,0,6,0),MaxWidth=660};
        tools.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3.6,GridUnitType.Star)});
        tools.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.2,GridUnitType.Star),MaxWidth=85});
        tools.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MaxWidth=72});
        tools.Children.Add(strip);strip.Margin=new Thickness(0,2,4,3);
        gameButton=View.ActionButton("游戏",delegate{Toggle(!inGame);});
        editButton=View.ActionButton("键位",OpenEditor);
        foreach(Button b in new[]{gameButton,editButton}){
            b.Height=34;b.FontFamily=new FontFamily("Microsoft YaHei UI");
            b.Focusable=false;b.Margin=new Thickness(2,0,2,0);
            b.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(b,b==gameButton?1:2);tools.Children.Add(b);
        }
        bar.Child=tools;
        UpdateButtons();
        PreviewKeyDown+=delegate(object sender,KeyEventArgs e){DispatchKey(e,true);};
        PreviewKeyUp+=delegate(object sender,KeyEventArgs e){DispatchKey(e,false);};
        Deactivated+=delegate{CancelInput();};
        Closed+=delegate{
            if(editor!=null)editor.Close();
            CancelInput();
        };
    }
    void UpdateButtons(){
        if(touch==null){
            foreach(Button button in new[]{gameButton,editButton}){
                button.IsEnabled=false;
                ToolTipService.SetShowOnDisabled(button,true);
                button.ToolTip="当前使用基础反控，手机未启用多点触控通道。";
                AutomationProperties.SetHelpText(button,(string)button.ToolTip);
            }
            return;
        }
        gameButton.Content=inGame?"游戏中":"游戏";
        gameButton.Background=View.Ink(inGame?"#096BCD":"#33353B");
        gameButton.ToolTip=inGame?"退出游戏模式，恢复普通键盘输入 (Esc)":"启用游戏键位";
        AutomationProperties.SetName(gameButton,inGame?"游戏中":"游戏");
        gameButton.IsEnabled=editor==null;
        editButton.ToolTip="切换游戏方案或调整键位  ·  "+GameProfiles.CurrentName;
        editButton.Background=View.Ink(editor!=null?"#096BCD":"#33353B");
    }
    void DispatchKey(KeyEventArgs e,bool pressed){
        if(!Playing||closed||gameKeys==null)return;
        if(pressed&&e.Key==Key.Escape){
            e.Handled=true;
            if(!e.IsRepeat)Toggle(false);
            return;
        }
        int vk=GamePad.VK(e);
        if(!GameMap.Allowed(vk))return;
        if(pressed&&(Keyboard.Modifiers&(ModifierKeys.Alt|ModifierKeys.Windows|ModifierKeys.Control))!=0)return;
        e.Handled=true;
        if(pressed&&e.IsRepeat)return;
        if(pressed&&(Native.GetForegroundWindow()!=hwnd||!IsKeyboardFocusWithin))return;
        if(gameRotation!=Angle||lastVideo!=Program.Video)RefreshGame();
        gameKeys.Apply(vk,pressed);
    }
    void CancelInput(){
        if(touch!=null)touch.ReleaseAll();
        if(gameKeys!=null)gameKeys.Cancel();
        EndTouch();
    }
    void RefreshGame(){
        int angle=Angle, video=Program.Video;
        if(angle==gameRotation&&lastVideo==video)return;
        CancelInput();
        lastVideo=video;gameRotation=angle;
        activeMap=GameMap.Load(Landscape);
        gameKeys=touch==null?null:new GamePad(touch,activeMap,angle);
        if(editor!=null)editor.Orientation(Landscape);
        DrawMap();
    }
    void SetFocusMode(bool enabled){
        if(hwnd==IntPtr.Zero||closed)return;
        int flags=Native.GetWindowLong(hwnd,-20);
        Native.SetWindowLong(hwnd,-20,enabled?(flags&~0x08000000):(flags|0x08000000));
        if(enabled)FocusGame();
        else if(owner!=IntPtr.Zero)Native.SetForegroundWindow(owner);
    }
    void FocusGame(){
        if(closed||!Playing||!IsVisible)return;
        if(Native.GetForegroundWindow()!=hwnd){
            Native.SetForegroundWindow(hwnd);
            Activate();
        }
        if(!IsKeyboardFocusWithin)Keyboard.Focus(this);
    }
    void Toggle(bool enable){
        if(touch==null||editor!=null||closed)return;
        CancelInput();
        inGame=enable;
        RefreshGame();
        SetFocusMode(Playing);
        UpdateButtons();
    }
    void GameTick(){
        RefreshGame();
        if(Playing){
            IntPtr focus=Native.GetForegroundWindow();
            if(focus==owner&&owner!=IntPtr.Zero)FocusGame();
            else if(focus==hwnd){if(!IsKeyboardFocusWithin)Keyboard.Focus(this);}else if(gameKeys!=null)gameKeys.Cancel();
        }
    }
    void OpenEditor(){
        if(touch==null)return;
        if(editor!=null){editor.Activate();return;}
        CancelInput();
        RefreshGame();
        var ed=new KeyEditor(activeMap,Landscape);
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
        ed.Top=Math.Max(area.Top+4,Math.Min(y0,area.Bottom-640*dpi))/dpi;
        new WindowInteropHelper(ed).Owner=owner;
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
