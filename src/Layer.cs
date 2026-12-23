using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Markup;
using System.Windows.Controls.Primitives;
public sealed partial class ScreenLayer:Window {
 // Android accessibility global action IDs, shared by the toolbar and mouse.
 const int BackAction=1,HomeAction=2,RecentsAction=3;
 readonly IntPtr owner;
 IntPtr hwnd;
 readonly TouchBridge touch;
 readonly Grid root=new Grid();
 readonly Border pad=new Border();
 readonly Border bar=new Border();
 readonly DispatcherTimer sync=new DispatcherTimer(DispatcherPriority.Normal);
 readonly DispatcherTimer scroll=new DispatcherTimer();
 readonly Stopwatch stamp=Stopwatch.StartNew();
 int x0=-1,y0=-1,cw,ch,seen=-1,scale;
 bool closed,down,scrolling,checking,hasPointer;
 double wheelX,wheelY,wheelTo;
 long lastMove,nextOrientationRead,nextPlacementCheck;
 public bool Failed;
 public ScreenLayer(IntPtr ownerWindow,TouchBridge bridge):this(ownerWindow,bridge,VideoSettings.Default){}
 internal ScreenLayer(IntPtr ownerWindow,TouchBridge bridge,VideoSettings settings) {
  videoSettings=settings;
  owner=ownerWindow;touch=bridge;WindowStyle=WindowStyle.None;AllowsTransparency=true;
  Background=Brushes.Transparent;ShowInTaskbar=false;ShowActivated=false;ResizeMode=ResizeMode.NoResize;
  Title=WindowName;WindowStartupLocation=WindowStartupLocation.Manual;
  Width=1;Height=1;Left=-5000;Top=-5000;UseLayoutRounding=true;
  Content=root;
  // The layered window is hit-test transparent at alpha zero. Leave the video
  // fully transparent in basic mode so scrcpy handles its own pointer input.
  if(touch!=null){
   pad.Background=new SolidColorBrush(Color.FromArgb(1,0,0,0));
   pad.Cursor=Cursors.Arrow;
  }else pad.IsHitTestVisible=false;
  pad.VerticalAlignment=VerticalAlignment.Top;
  root.Children.Add(pad);
  bar.Height=ViewerLayout.BarDip;bar.VerticalAlignment=VerticalAlignment.Bottom;
  bar.CornerRadius=new CornerRadius(0,0,12,12);
  bar.Background=new SolidColorBrush(Color.FromRgb(26,27,32));
  bar.BorderBrush=new SolidColorBrush(Color.FromRgb(53,54,62));bar.BorderThickness=new Thickness(0,1,0,0);
  root.Children.Add(bar);
  var strip=new UniformGrid{Rows=1,Columns=3,Margin=new Thickness(6,2,6,3),MaxWidth=550};
  bar.Child=strip;
  strip.Children.Add(KeyButton("最近任务",RecentsAction,"按下滚轮","M 5,3 L 15,3 Q 18,3 18,6 L18,15 Q18,18 15,18 L6,18 Q3,18 3,15 L 3,6 Q3,3 6,3 Z"));
  strip.Children.Add(KeyButton("主页",HomeAction,"侧键 2","M10,2 A8,8 0 1 0 10.01,2 Z"));
  strip.Children.Add(KeyButton("返回",BackAction,"侧键 1 或右键","M16,3 L5,9.5 Q3,10.5 5,11.5 L16,18 Q17.5,18.8 17.5,17 L17.5,4 Q17.5,2.2 16,3 Z"));
  SetupGame(strip);
  pad.MouseDown+=Press;pad.MouseMove+=Motion;pad.MouseUp+=Release;
  pad.LostMouseCapture+=delegate{EndTouch();};
  pad.MouseWheel+=Wheel;
  scroll.Interval=TimeSpan.FromMilliseconds(12);
  scroll.Tick+=ScrollStep;
  sync.Interval=TimeSpan.FromMilliseconds(30);
  sync.Tick+=delegate{Follow();};
  SourceInitialized+=delegate{
   hwnd=new WindowInteropHelper(this).Handle;
   Native.SetWindowLong(hwnd,-20,Native.GetWindowLong(hwnd,-20)|0x08000000|0x80);
   HwndSource.FromHwnd(hwnd).AddHook(Hook);
  };
  Closed+=delegate{closed=true;sync.Stop();EndTouch();};
 }
 IntPtr Hook(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled){
  if(msg==0x8){CancelInput();} if(msg==0x21&&!Playing){handled=true;return new IntPtr(3);}
  return IntPtr.Zero;
 }
 Button KeyButton(string title,int action,string shortcut,string data){
  var b=new Button {Focusable=false,ToolTip=title+"  ·  "+shortcut,Cursor=Cursors.Hand,Tag=action};
  AutomationProperties.SetName(b,title);
  AutomationProperties.SetHelpText(b,shortcut);
  b.Content=new System.Windows.Shapes.Path{Data=Geometry.Parse(data),Stroke=Brushes.WhiteSmoke,StrokeThickness=1.85,StrokeLineJoin=PenLineJoin.Round,Width=20,Height=20,Stretch=Stretch.Uniform};
  b.Template=(ControlTemplate)XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
   <Border x:Name='bg' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Background='Transparent' Margin='2,0' CornerRadius='9'><ContentPresenter VerticalAlignment='Center' HorizontalAlignment='Center'/></Border>
   <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bg' Property='Background' Value='#393C43'/></Trigger>
   <Trigger Property='IsPressed' Value='True'><Setter TargetName='bg' Property='Background' Value='#326FC9'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
  b.Click+=delegate{Navigate(action);};return b;
 }
 public void Begin(bool resumeGame=false,bool focus=true){
  new WindowInteropHelper(this).Owner=owner;
  Show();Follow();
  if(closed)return;
  sync.Start();
  if(resumeGame)Toggle(true,focus);
 }
 async void UpdateOrientation(){
  if(checking)return;
  checking=true;int rev=Program.Revision;
  try{
   int rot=await Task.Run(() => Program.ReadRotation());
   if(closed)return;
   bool current=rot>=0 && rot<=3 && rot==DeviceScreen.ResolveRotation(rot,Program.Video);
   if(current)Program.Rotation=rot;
   seen=rev;
   // A 180-degree flip need not cause a new texture. Retry sooner during rotation.
   nextOrientationRead=stamp.ElapsedMilliseconds+(current?2500:650);
  }finally{checking=false;}
 }
 void Follow(){
  if(closed)return;
  if(!Native.IsWindow(owner)){Close();return;}
  if(touch!=null&&!touch.Alive){Failed=true;Close();return;}
  if(CheckSession())return;
  if(Native.IsIconic(owner)||!Native.IsWindowVisible(owner)){
   if(IsVisible){toolMenu.IsOpen=false;CancelInput();Hide();}return;
  }
  if(!IsVisible){Show();cw=0;}
  Native.R r;var p=new Native.P();
  if(!Native.GetClientRect(owner,out r)||!Native.ClientToScreen(owner,ref p)||r.right<10||r.bottom<10)return;
  if(touch!=null){
   if(seen!=Program.Revision||stamp.ElapsedMilliseconds>=nextOrientationRead)UpdateOrientation();
   GameTick();
  }
  int dpi=(int)Native.GetDpiForWindow(owner);if(dpi<72)dpi=96;
  bool changed=x0!=p.x||y0!=p.y||cw!=r.right||ch!=r.bottom||scale!=dpi;
  if(!changed&&stamp.ElapsedMilliseconds<nextPlacementCheck)return;
  var client=new System.Drawing.Rectangle(p.x,p.y,r.right,r.bottom);
  var work=System.Windows.Forms.Screen.FromHandle(owner).WorkingArea;
  bool placed=ViewerLayout.Reserve(owner,client,work,dpi);
  nextPlacementCheck=stamp.ElapsedMilliseconds+(placed?750:60);
  if(!changed)return;
  x0=p.x;y0=p.y;cw=r.right;ch=r.bottom;scale=dpi;
  AlignControls(ch,dpi);
  Native.SetWindowPos(hwnd,IntPtr.Zero,x0,y0,cw,ch+ViewerLayout.BarPixels(dpi),0x0014);
 }
 void AlignControls(int videoHeight,int dpi){
  // The input surface, editor and mouse mapping share the full client height.
  pad.Height=layoutArea.Height=videoHeight*96.0/dpi;
  bar.Height=ViewerLayout.BarPixels(dpi)*96.0/dpi;
  DrawMap();
 }
 static bool Map(double mx,double my,int w,int h,int video,int rotation,bool clamp,out int x,out int y){
  x=y=0;
  int vw=video/10000,vh=video%10000;
  if(w<1||h<1||vw<1||vh<1)return false;
  double ratio=Math.Min((double)w/vw,(double)h/vh);
  double aw=Math.Round(vw*ratio),ah=Math.Round(vh*ratio);
  if(aw<1||ah<1)return false;
  double nx=(Math.Floor(mx)-Math.Floor((w-aw)/2)+0.5)/aw,ny=(Math.Floor(my)-Math.Floor((h-ah)/2)+0.5)/ah;
  if(!clamp&&(nx<0||nx>=1||ny<0||ny>=1))return false;
  rotation=DeviceScreen.ResolveRotation(rotation,video);
  GamePad.Project(nx,ny,rotation,out x,out y);
  return true;
 }
 public static bool MapTest(){
  int w=DeviceScreen.Width,h=DeviceScreen.Height;
  if(w<1||h<1)return false;
  int x,y;
  for(int angle=0;angle<4;angle++){
   int vw=angle%2==0?w:h,vh=angle%2==0?h:w,video=vw*10000+vh;
   // Actual image starts at x=20 in a letterboxed window.
   if(Map(19,0,vw+40,vh,video,angle,false,out x,out y))return false;
   if(!Map(20,0,vw+40,vh,video,angle,false,out x,out y))return false;
   int left=(angle==1||angle==2)?w-1:0,top=(angle==2||angle==3)?h-1:0;
   if(x!=left||y!=top)return false;
   if(!Map(vw+19,vh-1,vw+40,vh,video,angle,false,out x,out y))return false;
   if(x!=w-1-left||y!=h-1-top)return false;
   if(!Map(vw-1,vh-1,2*vw,2*vh,video,angle,false,out x,out y))return false;
   if(Math.Abs(x-w/2)>1||Math.Abs(y-h/2)>1)return false;
  }
  return true;
 }
 bool At(Point q,bool clamp,out int x,out int y){
  return Map(q.X*scale/96.0,q.Y*scale/96.0,cw,ch,Program.Video,Program.Rotation,clamp,out x,out y);
 }
 void FocusOwner(){if(Playing)FocusGame();else if(Native.GetForegroundWindow()!=owner)Native.SetForegroundWindow(owner);}
 void Navigate(int action){
  if(closed)return;
  CancelInput();FocusOwner();
  string shell="-s "+Program.Target+" shell ";
  Task.Run(delegate{
   string result=PhoneLink.Adb(shell+"cmd accessibility call-system-action "+action);
   if(result.IndexOf("unknown command",StringComparison.OrdinalIgnoreCase)>=0 ||
      result.IndexOf("not found",StringComparison.OrdinalIgnoreCase)>=0)
     PhoneLink.Adb(shell+"input keyevent "+(action==BackAction?4:action==HomeAction?3:187));
  });
 }
 static bool HandleMouseNavigation(MouseButtonEventArgs e,Action<int> navigate){
  int action;
  switch(e.ChangedButton){
   case MouseButton.Right:
   case MouseButton.XButton1:action=BackAction;break;
   case MouseButton.XButton2:action=HomeAction;break;
   case MouseButton.Middle:action=RecentsAction;break;
   default:return false;
  }
  // Consume both edges, but dispatch only once per click.
  e.Handled=true;
  if(e.RoutedEvent==Mouse.MouseDownEvent)navigate(action);
  return true;
 }
 void Press(object sender,MouseButtonEventArgs e){
  if(HandleMouseNavigation(e,Navigate))return;
  if(e.ChangedButton!=MouseButton.Left)return;
  FocusOwner();EndTouch();int x,y;
  if(!At(e.GetPosition(pad),false,out x,out y))return;
  hasPointer=pad.CaptureMouse();down=true;lastMove=0;touch.Down(x,y);e.Handled=true;
 }
 void Motion(object sender,MouseEventArgs e){
  if(!down)return;
  if(e.LeftButton!=MouseButtonState.Pressed){EndTouch();return;}
  if(stamp.ElapsedMilliseconds-lastMove<7)return;
  lastMove=stamp.ElapsedMilliseconds;
  int x,y;if(At(e.GetPosition(pad),true,out x,out y))touch.Move(x,y);
 }
 void Release(object sender,MouseButtonEventArgs e){
  if(HandleMouseNavigation(e,Navigate))return;
  if(e.ChangedButton!=MouseButton.Left||!down)return;
  int x,y;if(At(e.GetPosition(pad),true,out x,out y))touch.Move(x,y);
  EndTouch();e.Handled=true;
 }
 void EndTouch(){
  scroll.Stop();scrolling=false;down=false;if(touch!=null)touch.Up();
  if(hasPointer&&pad.IsMouseCaptured){hasPointer=false;pad.ReleaseMouseCapture();}
 }
 void Wheel(object sender,MouseWheelEventArgs e){
  if(down)return;
  FocusOwner();
  var q=e.GetPosition(pad);int x,y;
  if(!At(q,false,out x,out y))return;
  if(!scrolling){
   wheelX=q.X;wheelY=q.Y;wheelTo=wheelY;
   double height=pad.ActualHeight;
   wheelY=wheelTo=Math.Max(height*.24,Math.Min(height*.76,wheelY));
   At(new Point(wheelX,wheelY),true,out x,out y);
   touch.Down(x,y);scrolling=true;scroll.Start();
  }
  wheelTo=Math.Max(15,Math.Min(pad.ActualHeight-15,wheelTo+(e.Delta/120.0)*pad.ActualHeight*0.15));
  e.Handled=true;
 }
 void ScrollStep(object sender,EventArgs e){
  if(!scrolling||Math.Abs(wheelTo-wheelY)<1){EndTouch();return;}
  wheelY+=(wheelTo-wheelY)*.38;
  int x,y;if(At(new Point(wheelX,wheelY),true,out x,out y))touch.Move(x,y);
 }
}
