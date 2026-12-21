using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

internal static class ProfileUI {
    internal static void SetLabel(Button button,string name,string tip){
        var current=button.Content as DockPanel;
        if(current==null){
            current=new DockPanel{Margin=new Thickness(7,0,7,0)};
            var arrow=new System.Windows.Shapes.Path{Data=Geometry.Parse("M 1,2 L 5,6 L 9,2"),Stroke=View.Ink("#D4DEED"),
                StrokeThickness=1.65,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center,
                HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(5,0,0,0)};
            DockPanel.SetDock(arrow,Dock.Right);current.Children.Add(arrow);
            var text=View.Label("",13,"#F3F6FA",true);text.TextTrimming=TextTrimming.CharacterEllipsis;
            current.Children.Add(text);button.Content=current;
        }
        ((TextBlock)current.Children[1]).Text=name;
        AutomationProperties.SetName(button,"游戏方案 "+name);
        button.ToolTip=tip+"  ·  "+name;
    }
    internal static void Menu(Button anchor,string selected,Action<GameProfile> change){
        var menu=new ContextMenu {PlacementTarget=anchor,Placement=PlacementMode.Bottom,
            MinWidth=196,MaxWidth=370,MaxHeight=345,FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=13};
        foreach(var entry in GameProfiles.All()){
            var profile=entry;
            var label=new TextBlock{Text=profile.Name,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=285};
            var item=new MenuItem{Header=label,IsChecked=entry.Id==selected,MinHeight=34,ToolTip=entry.Name};
            AutomationProperties.SetName(item,entry.Name);
            item.Click+=delegate{
                anchor.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {change(profile);}));
            };
            menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }
}
internal sealed class NewGameDialog:Window {
    readonly TextBox name;
    readonly TextBlock note;
    internal GameProfile Created;
    internal NewGameDialog(Window parent){
        Owner=parent;Title="新建游戏方案";Width=332;SizeToContent=SizeToContent.Height;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;UseLayoutRounding=true;FontFamily=new FontFamily("Microsoft YaHei UI");
        Background=View.Ink("#191B21");Foreground=Brushes.White;
        var body=new StackPanel{Margin=new Thickness(20,18,20,18)};Content=body;
        body.Children.Add(View.Label("游戏名称",15,"#FFFFFF",true));
        name=new TextBox {MaxLength=64,FontSize=15,VerticalContentAlignment=VerticalAlignment.Center,Height=38,Margin=new Thickness(0,10,0,0),
            BorderThickness=new Thickness(0),Padding=new Thickness(9,3,9,3),Foreground=Brushes.White,Background=View.Ink("#30343D"),CaretBrush=Brushes.White};
        InputMethod.SetIsInputMethodEnabled(this,true);InputMethod.SetIsInputMethodEnabled(name,true);
        AutomationProperties.SetName(name,"游戏名称");body.Children.Add(name);
        note=View.Label("新方案从默认键位开始，横竖屏分别保存。",12,"#BFC8D5");
        note.Margin=new Thickness(0,10,0,15);note.TextWrapping=TextWrapping.Wrap;body.Children.Add(note);
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(row);
        var cancel=View.ActionButton("取消",delegate{DialogResult=false;});cancel.Width=74;cancel.IsCancel=true;row.Children.Add(cancel);
        var confirm=View.ActionButton("创建方案",Create,true);confirm.Width=96;confirm.Margin=new Thickness(10,0,0,0);confirm.IsDefault=true;row.Children.Add(confirm);
        Loaded+=delegate{name.Focus();Keyboard.Focus(name);};
    }
    void Create(){
        try{Created=GameProfiles.Create(name.Text);DialogResult=true;}
        catch(Exception e){
            note.Text=e is ArgumentException||e is InvalidOperationException?e.Message:"创建失败，请检查数据目录是否可写。";
            note.Foreground=View.Ink("#FFBB9A");name.Focus();name.SelectAll();
        }
    }
}
internal sealed partial class KeyEditor {
    string profileId,profileName;
    GameMap initial;
    Button profileButton;
    void CreateProfileHeader(){
        profileId=GameProfiles.CurrentId;profileName=GameProfiles.CurrentName;initial=Draft.Copy();
        var row=new DockPanel{Margin=new Thickness(0,0,0,14)};
        var create=View.ActionButton("＋ 新建",CreateProfile);create.Width=78;
        create.Margin=new Thickness(8,0,0,0);create.ToolTip="为其他游戏新建独立方案";
        DockPanel.SetDock(create,Dock.Right);row.Children.Add(create);
        profileButton=View.ActionButton("",delegate{
            assigning=-1;UpdateLabels();
            try{ProfileUI.Menu(profileButton,profileId,SelectProfile);}
            catch(Exception){ShowError("无法打开游戏列表，请检查数据目录。");}
        });
        ProfileUI.SetLabel(profileButton,profileName,"选择要编辑的游戏方案");
        row.Children.Add(profileButton);layout.Children.Add(row);
    }
    bool CanSwitch(){
        if(GameProfiles.Same(initial,Draft))return true;
        return MessageBox.Show(this,"「"+profileName+"」的键位还未保存。放弃此次修改并切换吗？",
            "切换游戏方案",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
    void CreateProfile(){
        if(!CanSwitch())return;
        assigning=-1;UpdateLabels();
        var dialog=new NewGameDialog(this);
        if(dialog.ShowDialog()==true)LoadProfile(dialog.Created);
    }
    void SelectProfile(GameProfile p){
        if(p.Id==profileId||!CanSwitch())return;
        LoadProfile(p);
    }
    void LoadProfile(GameProfile p){
        try{
            var next=GameProfiles.Load(p.Id,Landscape);
            profileId=p.Id;profileName=p.Name;initial=next.Copy();Draft=next;
            Selected=-1;ProfileUI.SetLabel(profileButton,p.Name,"选择要编辑的游戏方案");
            Refresh();
        }catch(Exception){ShowError("打开方案失败，请重新选择。");}
    }
}
