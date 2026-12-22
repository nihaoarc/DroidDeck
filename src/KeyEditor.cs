using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Markup;
using System.Collections.Generic;

internal static class View {
    internal static Brush Ink(string hex){
        var color=(Color)ColorConverter.ConvertFromString(hex);
        var b=new SolidColorBrush(color);b.Freeze();return b;
    }
    internal static TextBlock Label(string name,double size,string hex,bool bold=false){
        return new TextBlock{Text=name,FontSize=size,Foreground=Ink(hex),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center};
    }
    static ControlTemplate tmpl;
    internal static Button ActionButton(string title,Action act,bool primary=false){
        if(tmpl==null)tmpl=(ControlTemplate)XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>
        <Grid><Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='8'/>
        <Border x:Name='wash' Background='Transparent' CornerRadius='8'/>
        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' Margin='{TemplateBinding Padding}'/>
        <Border x:Name='focus' BorderThickness='2' BorderBrush='Transparent' CornerRadius='8'/></Grid>
        <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='wash' Property='Background' Value='#1FFFFFFF'/></Trigger>
        <Trigger Property='IsPressed' Value='True'><Setter TargetName='wash' Property='Background' Value='#33000000'/></Trigger>
        <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='focus' Property='BorderBrush' Value='#80C8FF'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.48'/></Trigger>
        </ControlTemplate.Triggers></ControlTemplate>");
        var b=new Button{Content=title,Height=35,FontSize=13,FontWeight=FontWeights.Medium,Foreground=Brushes.White,Background=Ink(primary?"#0766D1":"#33353B"),BorderThickness=new Thickness(0),Cursor=Cursors.Hand,Template=tmpl};
        AutomationProperties.SetName(b,title);
        b.Click+=delegate{act();};return b;
    }
}
internal sealed partial class KeyEditor:Window {
    internal GameMap Draft;
    internal readonly bool Landscape;
    internal bool Saved;
    internal int Selected=-1;
    internal Action RenderMap;
    readonly StackPanel actionList=new StackPanel();
    readonly List<Button> keys=new List<Button>();
    readonly TextBlock hint=View.Label("",12,"#B8C0D0");
    readonly TextBlock percentage=View.Label("",12,"#BDC9DE");
    readonly Slider distance=new Slider();
    readonly Button add,save;
    readonly StackPanel layout=new StackPanel();
    int assigning=-1;
    bool updating;
    bool wrongOrientation;
    static readonly string[] Arrows={"上","左","下","右"};
    public KeyEditor(GameMap map,bool landscape) {
        Draft=map.Copy();Landscape=landscape;
        Title="游戏键位  ·  "+(landscape?"横屏":"竖屏"); Width=330;
        Background=View.Ink("#18191E");Foreground=Brushes.White;FontFamily=new FontFamily("Microsoft YaHei UI");
        ShowInTaskbar=false;ResizeMode=ResizeMode.NoResize;SizeToContent=SizeToContent.Height;MaxHeight=Math.Min(740,SystemParameters.WorkArea.Height-18);
        UseLayoutRounding=true;InputMethod.SetIsInputMethodEnabled(this,false);
        var panel=new DockPanel{Margin=new Thickness(18,15,18,16)};
        Content=panel;
        var bottom=new StackPanel();
        DockPanel.SetDock(bottom,Dock.Bottom);panel.Children.Add(bottom);
        hint.TextWrapping=TextWrapping.Wrap;hint.MinHeight=36;hint.Margin=new Thickness(0,10,0,10);bottom.Children.Add(hint);
        var footer=new Grid();bottom.Children.Add(footer);
        var reset=View.ActionButton("恢复默认",delegate{Draft=GameProfiles.DefaultFor(profileId,Landscape);Selected=-1;Refresh();});
        reset.Width=80;reset.HorizontalAlignment=HorizontalAlignment.Left;footer.Children.Add(reset);
        var cancel=View.ActionButton("取消",Close);cancel.Width=60;cancel.Margin=new Thickness(0,0,112,0);cancel.HorizontalAlignment=HorizontalAlignment.Right;footer.Children.Add(cancel);
        save=View.ActionButton("保存并启用",Commit,true);save.Width=104;save.HorizontalAlignment=HorizontalAlignment.Right;footer.Children.Add(save);
        var scroller=new ScrollViewer{Content=layout,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        panel.Children.Add(scroller);
        CreateProfileHeader();
        var header=View.Label("移动摇杆",16,"#F4F7FD",true);header.Margin=new Thickness(0,0,0,10);layout.Children.Add(header);
        var keyRow=new UniformGrid{Rows=1,Columns=4};layout.Children.Add(keyRow);
        for(int i=0;i<4;i++){
            int index=i;
            var group=new StackPanel{Margin=new Thickness(2,0,2,0)};
            keyRow.Children.Add(group);
            var name=View.Label(Arrows[i],12,"#B4C0D0");name.HorizontalAlignment=HorizontalAlignment.Center;name.Margin=new Thickness(0,0,0,6);group.Children.Add(name);
            var b=View.ActionButton("",delegate{CaptureKey(index);});b.Height=36;keys.Add(b);group.Children.Add(b);
        }
        var sliderRow=new DockPanel{Margin=new Thickness(0,13,0,15)};layout.Children.Add(sliderRow);
        sliderRow.Children.Add(View.Label("半径",13,"#E2E6EF"));
        DockPanel.SetDock(percentage,Dock.Right);percentage.TextAlignment=TextAlignment.Right;percentage.Width=48;sliderRow.Children.Add(percentage);
        distance.Margin=new Thickness(9,0,1,0);distance.Minimum=3.5;distance.Maximum=24;
        distance.SmallChange=.5;distance.LargeChange=1;distance.TickFrequency=.1;distance.IsSnapToTickEnabled=true;
        distance.ToolTip="按手机画面短边的百分比设置摇杆半径";
        AutomationProperties.SetName(distance,"摇杆半径");
        distance.ValueChanged+=delegate{
            if(updating)return;
            assigning=-1;Selected=-1;Draft.Radius=distance.Value/100;ClampStick(Draft.X,Draft.Y);UpdateLabels();
        };
        sliderRow.Children.Add(distance);
        layout.Children.Add(new Border{Height=1,Background=View.Ink("#34363F")});
        var actionsHeader=new DockPanel{Margin=new Thickness(0,12,0,2)};layout.Children.Add(actionsHeader);
        add=View.ActionButton("＋ 添加动作",AddAction);add.Width=92;add.Height=31;
        DockPanel.SetDock(add,Dock.Right);actionsHeader.Children.Add(add);actionsHeader.Children.Add(View.Label("动作按键",16,"#F4F7FD",true));
        layout.Children.Add(actionList);
        PreviewKeyDown+=OnKey;
        Refresh();
    }
    void AddAction(){
        if(Draft.Actions.Count>=8)return;
        int vk=0;foreach(char c in "EQRFCVBGZX1234567890T")if(Index(c)<0){vk=c;break;}
        int n=Draft.Actions.Count;
        Draft.Actions.Add(new GameBind{X=.72-((n-1)%3)*.15,Y=.58-((n-1)/3)*.17,Key=vk});
        Selected=n;Refresh();CaptureKey(n+4);
    }
    internal void ClampStick(double x,double y){
        Draft.FitStick(Landscape,x,y);
    }
    internal void Drag(int index,double x,double y){
        if(wrongOrientation)return;
        Selected=index;assigning=-1;
        if(index<0)ClampStick(x,y);
        else{
         Draft.Actions[index].X=Math.Max(0,Math.Min(1,x));
         Draft.Actions[index].Y=Math.Max(0,Math.Min(1,y));
        }
        UpdateLabels();
    }
    internal void Orientation(bool land){
        if((land!=Landscape)==wrongOrientation)return;
        wrongOrientation=!wrongOrientation;save.IsEnabled=!wrongOrientation;UpdateLabels();
    }
    void Refresh(){
        updating=true;distance.Value=Draft.Radius*100;updating=false;
        assigning=-1;
        actionList.Children.Clear();if(keys.Count>4)keys.RemoveRange(4,keys.Count-4);
        add.IsEnabled=Draft.Actions.Count<8;
        for(int j=0;j<Draft.Actions.Count;j++){
            int id=j;
            var row=new DockPanel{Margin=new Thickness(0,7,0,0)};actionList.Children.Add(row);
            string title=id==0?"跳跃":"动作 "+(id+1);
            if(id!=0){
                var del=View.ActionButton("×",delegate{Draft.Actions.RemoveAt(id);Selected=-1;Refresh();});
                del.ToolTip="移除此动作";del.Width=32;del.Margin=new Thickness(6,0,0,0);
                AutomationProperties.SetName(del,"移除"+title);
                DockPanel.SetDock(del,Dock.Right);row.Children.Add(del);
            }
            var b=View.ActionButton("",delegate{CaptureKey(4+id);});
            if(id==0)b.Margin=new Thickness(0,0,38,0);
            b.Width=77;keys.Add(b);DockPanel.SetDock(b,Dock.Right);row.Children.Add(b);
            var label=View.ActionButton("◎   "+title,delegate{Selected=id;assigning=-1;UpdateLabels();});
            label.Width=105;label.HorizontalAlignment=HorizontalAlignment.Left;label.Background=Brushes.Transparent;
            label.ToolTip="选择后，在投屏画面上点击定位";row.Children.Add(label);
        }
        UpdateLabels();
    }
    void UpdateLabels(){
        percentage.Text=Draft.Radius.ToString("0.0%"); 
        for(int i=0;i<keys.Count;i++){
            int vk=Get(i);
            string label=GameMap.KeyName(vk);
            keys[i].Content=assigning==i?"按新键":label;
            keys[i].FontSize=(label.Length>5||assigning==i)?11:13;
            keys[i].Background=View.Ink(assigning==i?"#086DCA":i>=4&&Selected==i-4?"#244F69":"#34363F");
            string name=i<4?Arrows[i]:i==4?"跳跃":"动作 "+(i-3);
            string tip="修改"+name+"键";
            keys[i].ToolTip=tip;
            AutomationProperties.SetName(keys[i],tip+" "+label);
        }
        hint.Foreground=View.Ink("#BFC7D6");
        hint.Text=wrongOrientation?"请转回"+(Landscape?"横屏":"竖屏")+"继续调整。":
            assigning>=0?"按下新键，已占用的键位会自动交换。按 Esc 取消。":
            "在投屏画面上拖动圆圈，对准游戏控件。\n点击上方按键，再按下新键。";
        if(RenderMap!=null)RenderMap();
    }
    void CaptureKey(int id){
        assigning=assigning==id?-1:id;Selected=id<4?-1:id-4;UpdateLabels();
    }
    int Index(int vk){
        for(int i=0;i<Draft.Actions.Count+4;i++)if(Get(i)==vk)return i;
        return -1;
    }
    int Get(int i){return i<4?Draft.Keys[i]:Draft.Actions[i-4].Key;}
    void Set(int i,int vk){if(i<4)Draft.Keys[i]=vk;else Draft.Actions[i-4].Key=vk;}
    void OnKey(object sender,KeyEventArgs e){
        if(e.Key==Key.Escape){e.Handled=true;if(assigning>=0){assigning=-1;UpdateLabels();}else Close();return;}
        if(assigning<0||e.Key==Key.System)return;
        e.Handled=true;
        if(e.IsRepeat)return;
        BindKey(GamePad.VK(e));
    }
    internal void BindKey(int vk){
        if(assigning<0)return;
        if(!GameMap.Allowed(vk)){ShowError("请使用字母、数字、方向键、空格等单个按键。");return;}
        int used=Index(vk);
        if(used>=0)Set(used,Get(assigning));
        Set(assigning,vk);assigning=-1;UpdateLabels();
    }
    void ShowError(string text){hint.Foreground=View.Ink("#FFB899");hint.Text=text;}
    void Commit(){
        var err=Draft.Error(Landscape);
        if(!String.IsNullOrEmpty(err)){ShowError(err);return;}
        try{GameProfiles.Enable(profileId,Landscape,Draft);Saved=true;Close();}
        catch(Exception){ShowError("保存失败，请检查键位文件夹的写入权限。");}
    }
}
