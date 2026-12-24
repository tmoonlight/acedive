using System.Drawing;
using System.Runtime.InteropServices;

namespace ACEDive;

// All requests are single gestures. No held keys/buttons span a model request.
internal static class Input
{
    // INPUT of Windows: 40 bytes in a 64-bit program, 28 in a 32-bit one.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Native
    {
        public uint Kind;
        private Gesture body;
        public int X { readonly get=>body.Mouse.X; set=>body.Mouse.X=value; }
        public int Y { readonly get=>body.Mouse.Y; set=>body.Mouse.Y=value; }
        public int Wheel { readonly get=>body.Mouse.Wheel; set=>body.Mouse.Wheel=value; }
        public uint Flags { readonly get=>body.Mouse.Flags; set=>body.Mouse.Flags=value; }
        public ushort Key { readonly get=>body.Keyboard.Key; set=>body.Keyboard.Key=value; }
        public ushort Unicode { readonly get=>body.Keyboard.Unicode; set=>body.Keyboard.Unicode=value; }
        public uint KeyFlags { readonly get=>body.Keyboard.Flags; set=>body.Keyboard.Flags=value; }
    }
    [StructLayout(LayoutKind.Explicit)]
    private struct Gesture
    {
        [FieldOffset(0)] public MousePart Mouse;
        [FieldOffset(0)] public KeyPart Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MousePart { public int X,Y,Wheel; public uint Flags,Time; public nint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyPart { public ushort Key,Unicode; public uint Flags,Time; public nint Extra; }

    [DllImport("user32")] private static extern uint SendInput(uint length, Native[] inputs, int size);
    [DllImport("user32")] private static extern int GetSystemMetrics(int key);

    internal static Native[] Build(Step step, View previous)
    {
        if (step.Action is "key" or "type")
        {
            var rows = new List<Native>();
            if (step.Action == "type")
            {
                foreach (char ch in step.Value)
                {
                    rows.Add(new Native { Kind=1, Unicode=ch, KeyFlags=4 });
                    rows.Add(new Native { Kind=1, Unicode=ch, KeyFlags=6 });
                }
                return rows.ToArray();
            }
            // Down in order, up in reverse, so modifiers cover the key they modify.
            var keys = Keys.Read(step.Value) ?? throw new DiveError("无法识别按键 " + step.Value);
            void Add(ushort key, uint up) =>
                rows.Add(new Native { Kind=1, Key=key, KeyFlags=(Keys.Extended(key) ? 1u : 0u) | up });
            foreach (ushort key in keys) Add(key, 0);
            foreach (ushort key in keys.Reverse()) Add(key, 2);
            return rows.ToArray();
        }
        if (!step.Clicks && step.Action != "scroll") throw new DiveError("无可执行操作");
        Point p = previous.Location(step);
        static int Absolute(int pixel, int start, int length)
        {
            if (length <= 0 || pixel < start || pixel >= start + length) throw new DiveError("目标已离开屏幕");
            return (int)(((long)(pixel-start)*65536+32768)/length);
        }
        var move = new Native {
            X=Absolute(p.X,GetSystemMetrics(76),GetSystemMetrics(78)),
            Y=Absolute(p.Y,GetSystemMetrics(77),GetSystemMetrics(79)),
            Flags=0xc001
        };
        Native down = new() { Flags=2 }, up = new() { Flags=4 };
        return step.Action switch
        {
            "click" => [move, down, up],
            "double_click" => [move, down, up, down, up],
            "right_click" => [move, new Native { Flags=8 }, new Native { Flags=16 }],
            _ => [move, new Native { Flags=0x800, Wheel=120*step.Delta }]
        };
    }

    // Ups for whatever the first part of a batch left held down.
    internal static Native[] Release(Native[] batch, int sent)
    {
        var held = new List<Native>();
        foreach (var item in batch.Take(sent))
        {
            if (item.Kind == 1)
            {
                if ((item.KeyFlags & 2) != 0) held.RemoveAll(h => h.Key == item.Key && h.Unicode == item.Unicode);
                else held.Add(item with { KeyFlags=item.KeyFlags|2 });
            }
            else if (item.Flags is 2 or 8) held.Add(new Native { Flags=item.Flags*2 });
            else if (item.Flags is 4 or 16) held.RemoveAll(h => h.Flags == item.Flags);
        }
        held.Reverse();
        return held.ToArray();
    }

    public static Drift TrySendChecked(View previous, View fresh, Step step, uint inputAtReview, bool confirmed, CancellationToken token)
    {
        Native[] batch = Build(step,previous);
        if (step.Target == null && !previous.OwnerBounds.IntersectsWith(previous.Bounds))
            throw new DiveError("输入焦点不在当前屏幕");
        Drift drift = View.Check(previous,fresh,step,confirmed,()=>Desktop.Sample(previous,step));
        // Read last. An unchanged clock proves no window change above came from the user.
        if (Desktop.InputTime() != inputAtReview) throw new DiveError("检测到用户操作，已让出控制");
        if (drift != Drift.None) return drift;
        if (new[] { 1,2,4,16,17,18,91,92 }.Any(k => Desktop.GetAsyncKeyState(k) < 0))
            throw new DiveError("检测到按住的按键或鼠标，操作已取消");
        token.ThrowIfCancellationRequested();
        int size = Marshal.SizeOf(typeof(Native));
        int count = (int)SendInput((uint)batch.Length, batch, size);
        if (count == batch.Length) return Drift.None;
        var release = Release(batch, count);
        if (release.Length > 0) SendInput((uint)release.Length, release, size);
        throw new DiveError("输入未完全送达，请核对窗口，不要直接重试");
    }
}
