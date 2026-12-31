using System.Runtime.InteropServices;
using DeskBridge.Core;

namespace DeskBridge;

internal static class Native
{
    internal const uint Marker=ShortcutInputPolicy.OwnMarker;
    internal delegate nint HookProc(int code,nint wp,nint lp);
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] internal struct MONITORINFOEX { public int Size;public RECT Monitor,Work;public uint Flags; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseHook { public POINT Point;public uint Data,Flags,Time;public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct KeyHook { public uint Vk,Scan,Flags,Time;public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct MOUSEINPUT { public int Dx,Dy;public uint Data,Flags,Time;public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] internal struct KEYBDINPUT { public ushort Vk,Scan;public uint Flags,Time;public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] internal struct UNION { [FieldOffset(0)] public MOUSEINPUT Mouse;[FieldOffset(0)] public KEYBDINPUT Key; }
    [StructLayout(LayoutKind.Sequential)] internal struct INPUT { public uint Type; public UNION U; }
    internal delegate bool MonitorProc(nint monitor,nint hdc,ref RECT rect,nint data);
    [DllImport("user32.dll",SetLastError=true)] internal static extern nint SetWindowsHookEx(int id,HookProc proc,nint module,uint thread);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] internal static extern nint CallNextHookEx(nint hook,int code,nint wp,nint lp);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] internal static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] internal static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll",SetLastError=true)] internal static extern uint SendInput(uint count,INPUT[] input,int size);
    [DllImport("user32.dll")] internal static extern bool EnumDisplayMonitors(nint hdc,nint clip,MonitorProc callback,nint data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern bool GetMonitorInfo(nint monitor,ref MONITORINFOEX info);
    [DllImport("shcore.dll")] internal static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")] internal static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("wtsapi32.dll")] internal static extern bool WTSRegisterSessionNotification(nint hwnd,uint flags);
    [DllImport("wtsapi32.dll")] internal static extern bool WTSUnRegisterSessionNotification(nint hwnd);
    [DllImport("user32.dll",SetLastError=true)] internal static extern nint OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] internal static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern bool GetUserObjectInformation(nint handle,int index,System.Text.StringBuilder name,uint length,out uint needed);
    internal static bool InteractiveDesktop()
    {
        nint d=OpenInputDesktop(0,false,1); if(d==0) return false;
        try { var b=new System.Text.StringBuilder(128);return GetUserObjectInformation(d,2,b,256,out _) && b.ToString().Equals("Default",StringComparison.OrdinalIgnoreCase); } finally { CloseDesktop(d); }
    }
    internal static List<DisplayInfo> Displays()
    {
        List<DisplayInfo> result=[];
        EnumDisplayMonitors(0,0,(nint h,nint dc,ref RECT r,nint data)=> {
            var m=new MONITORINFOEX {Size=Marshal.SizeOf<MONITORINFOEX>(),Device=""};
            if(GetMonitorInfo(h,ref m)) {
                uint x=96,y=96; _=GetDpiForMonitor(h,0,out x,out y);
                result.Add(new(m.Device,$"{Environment.MachineName} · Display {result.Count+1}",new(m.Monitor.Left,m.Monitor.Top,m.Monitor.Right-m.Monitor.Left,m.Monitor.Bottom-m.Monitor.Top),x==0?96:x,y==0?96:y,(m.Flags&1)!=0));
            } return true;
        },0);
        return result;
    }
    internal static void InjectKey(int vk,int scan,bool extended,bool down)
    {
        // Virtual keys preserve layout selection on the receiving Windows session; scan codes retain left/right/extended identity.
        Send(new INPUT {Type=1,U=new UNION {Key=new KEYBDINPUT {Vk=(ushort)vk,Scan=(ushort)scan,Flags=(extended?1u:0)|(down?0u:2u),Extra=Marker}}});
    }
    internal static void TypeUnicode(string text)
    {
        if(!InteractiveDesktop())throw new InvalidOperationException("Protected desktop is unavailable");
        var inputs=UnicodeInputPlan(text);if(inputs.Length==0)return;
        uint sent=SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<INPUT>());
        if(sent==inputs.Length)return;
        // Best effort for a partial insertion. Never release unrelated physical
        // modifiers; the plan contains only its own text/control keys.
        foreach(var original in inputs.Where(p=>(p.U.Key.Flags&2)==0)) {var release=original;release.U.Key.Flags|=2;_=SendInput(1,[release],Marshal.SizeOf<INPUT>());}
        throw new InvalidOperationException("Windows rejected text input; elevated/secure windows are unsupported");
    }
    internal static INPUT[] UnicodeInputPlan(string text)
    {
        List<INPUT> result=[];
        for(int i=0;i<text.Length;i++) {
            char c=text[i];if(c=='\r'&&i+1<text.Length&&text[i+1]=='\n')i++;
            ushort vk=c is '\r' or '\n'?(ushort)13:c=='\t'?(ushort)9:(ushort)0;
            ushort scan=vk==0?c:(ushort)0;uint flags=vk==0?4u:0u;
            result.Add(new(){Type=1,U=new(){Key=new(){Vk=vk,Scan=scan,Flags=flags,Extra=Marker}}});result.Add(new(){Type=1,U=new(){Key=new(){Vk=vk,Scan=scan,Flags=flags|2,Extra=Marker}}});
        }
        return result.ToArray();
    }
    internal static void InjectMouse(uint flags,int data=0,int x=0,int y=0) => Send(new INPUT {Type=0,U=new UNION {Mouse=new MOUSEINPUT {Dx=x,Dy=y,Data=unchecked((uint)data),Flags=flags,Extra=Marker}}});
    internal static void PageKey(int key)
    {
        if(!InteractiveDesktop())throw new InvalidOperationException("Desktop unavailable.");
        SubmitPage(key,k=>(GetAsyncKeyState(k)&0x8000)!=0,
            pair=>SendInput((uint)pair.Length,pair,Marshal.SizeOf<INPUT>()),
            k=>InjectKey(k,0,true,false));
    }
    internal static void SubmitPage(int key,Func<int,bool> held,Func<INPUT[],uint> send,Action<int> release)
    {
        if(key is not (33 or 34)||new[]{16,17,18,91,92,33,34}.Any(held))
            throw new InvalidOperationException("Release navigation keys and modifiers first.");
        INPUT Stroke(uint flags)=>new(){Type=1,U=new(){Key=new(){Vk=(ushort)key,Flags=flags,Extra=Marker}}};
        // One ordered extended down/up pair. Never replay a partial insertion.
        uint sent=send([Stroke(1),Stroke(3)]);
        if(sent==2)return;
        if(sent==1)release(key);
        throw new InvalidOperationException("Windows rejected the page command.");
    }
    internal static void ShortcutKeys(ShortcutAction action)
    {
        var held=new[] {160,161,162,163,164,165,91,92}.Where(k=>(GetAsyncKeyState(k)&0x8000)!=0);
        var plan=ShortcutKeyPlan.Build(action,held);
        var inputs=plan.Select(k=>new INPUT {Type=1,U=new UNION {Key=new KEYBDINPUT {Vk=(ushort)k.Code,Flags=(k.Down?0u:2u)|(k.Code is 163 or 165 or 91 or 92 or 166 or 167?1u:0u),Extra=Marker}}}).ToArray();
        if(SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<INPUT>())!=inputs.Length) {
            // A partial native insertion must not leave the synthesized Ctrl/V down.
            foreach(int k in new[] {86,162})try {InjectKey(k,0,false,false);}catch(InvalidOperationException) { }
            throw new InvalidOperationException("Windows rejected the shortcut. Elevated/secure windows are unsupported.");
        }
    }
    internal static void Move(Vec point)
    {
        var b=SystemInformation.VirtualScreen;
        int x=(int)Math.Round((point.X-b.X)*65535/Math.Max(1,b.Width-1));
        int y=(int)Math.Round((point.Y-b.Y)*65535/Math.Max(1,b.Height-1));
        InjectMouse(0x8000|0x4000|0x0001,0,Math.Clamp(x,0,65535),Math.Clamp(y,0,65535));
    }
    private static void Send(INPUT input)
    {
        INPUT[] inputs=[input];
        int size=Marshal.SizeOf<INPUT>();
        var timing=NativeInputTiming.Current;
        uint sent;
        if(timing?.InOutput==true){
            timing.BeginSend();
            try{sent=SendInput(1,inputs,size);}
            finally{timing.EndSend();}
        }else sent=SendInput(1,inputs,size);
        if(sent!=1)throw new InvalidOperationException("Windows rejected input. Protected/elevated windows are unsupported.");
    }
    internal static nint ForwardBrokerHook(int code,nint message,nint data)
    {
#if WHEEL_LAB
        // Test records are not USER's CWPSTRUCT. Forward the original private
        // message-hook arguments when exercising the low-level decoders.
        if(PrivateHookPair.Next is {} forward)return forward();
#endif
        var timing=NativeInputTiming.Current;
        if(timing?.HookWindow!=true)return CallNextHookEx(0,code,message,data);
        timing.BeginNext();
        try{return CallNextHookEx(0,code,message,data);}
        finally{timing.EndNext();}
    }
}
