using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;

// Only the active game window sends key transitions here.
// Contacts are kept separate: 0 mouse, 1 joystick, 2..9 action buttons.
internal sealed class GamePad {
    readonly TouchBridge sink;
    readonly HashSet<int> down = new HashSet<int>();
    readonly GameMap map;
    readonly int rotation;
    readonly bool land;
    bool stick;
    internal bool HasPressedKeys { get { return down.Count != 0; } }
    public GamePad(TouchBridge device,GameMap layout,int angle){
        sink=device; map=layout; rotation=angle; land=DeviceScreen.Landscape(angle);
    }
    public static void Project(double x,double y,int angle,out int px,out int py) {
        double u=x,v=y;
        if(angle==1){u=1-y;v=x;}
        if(angle==2){u=1-x;v=1-y;}
        if(angle==3){u=y;v=1-x;}
        px=Math.Max(0,Math.Min(DeviceScreen.Width-1,(int)(u*DeviceScreen.Width)));
        py=Math.Max(0,Math.Min(DeviceScreen.Height-1,(int)(v*DeviceScreen.Height)));
    }
    public bool Apply(int key,bool pressed){
        key=GameMap.Normalize(key);
        int k=Array.IndexOf(map.Keys,key);
        int i=k<0?map.Actions.FindIndex(a=>a.Key==key):-1;
        if(k<0&&i<0)return false;
        if(!(pressed?down.Add(key):down.Remove(key)))return true;
        if(k>=0) UpdateStick();
        else if(pressed){
            int x,y;
            GameBind act=map.Actions[i];
            Project(act.X,act.Y,rotation,out x,out y);
            sink.Down(i+2,x,y);
        }else sink.Up(i+2);
        return true;
    }
    int V(int k){return down.Contains(map.Keys[k])?1:0;}
    void UpdateStick(){
        double dx=V(3)-V(1),dy=V(2)-V(0);
        double length=Math.Sqrt(dx*dx+dy*dy);
        if(length==0){
            if(stick)sink.Up(1);
            stick=false;return;
        }
        int x,y;
        if(!stick){
            Project(map.X,map.Y,rotation,out x,out y);
            sink.Down(1,x,y);
            stick=true;
        }
        double r=map.Radius/length;
        double aspect=DeviceScreen.Aspect;
        Project(map.X+dx*r*(land?aspect:1),map.Y+dy*r*(land?1:aspect),rotation,out x,out y);
        sink.Move(1,x,y);
    }
    public void Cancel(){
        down.Clear();
        if(stick)sink.Up(1);
        stick=false;
        for(int i=0;i<map.Actions.Count;i++)sink.Up(i+2);
    }
    public static int VK(KeyEventArgs e) {
        Key k=e.Key;
        if(k==Key.System)k=e.SystemKey;
        else if(k==Key.ImeProcessed)k=e.ImeProcessedKey;
        else if(k==Key.DeadCharProcessed)k=e.DeadCharProcessedKey;
        return GameMap.Normalize(KeyInterop.VirtualKeyFromKey(k));
    }
}
