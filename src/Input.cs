using System.Drawing;
using System.Runtime.InteropServices;

namespace ACEDive;

// All requests are single gestures. No held keys/buttons span a model request.
internal static class Input
{
    [StructLayout(LayoutKind.Explicit, Size=40)]
    internal struct Native
    {
        [FieldOffset(0)] public uint Kind;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Wheel;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Unicode;
        [FieldOffset(12)] public uint KeyFlags;
    }

    [DllImport("user32")] private static extern uint SendInput(uint length, Native[] inputs, int size);
    [DllImport("user32")] private static extern int GetSystemMetrics(int key);

    internal static Native[] Build(Step step, View previous)
    {
        if (step.Action is "key" or "type")
        {
            var rows = new List<Native>();
            void Press(ushort key, ushort text, uint flags)
            {
                rows.Add(new Native { Kind=1, Key=key, Unicode=text, KeyFlags=flags });
                rows.Add(new Native { Kind=1, Key=key, Unicode=text, KeyFlags=flags|2 });
            }
            if (step.Action == "type")
                foreach (char ch in step.Value) Press(0, ch, 4);
            else
            {
                ushort key = Step.Keys[step.Value];
                Press(key, 0, key is >= 37 and <= 40 ? 1u : 0u);
            }
            return rows.ToArray();
        }
        if (step.Action is not ("click" or "scroll")) throw new DiveError("无可执行操作");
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
        return step.Action == "click"
            ? [move, new Native { Flags=2 }, new Native { Flags=4 }]
            : [move, new Native { Flags=0x800, Wheel=120*step.Delta }];
    }

    internal static bool Validate(View previous, View fresh, Step step, uint inputAtReview)
    {
        if (!previous.IsCurrent(fresh,step)) return false;
        Target target = previous.Owner;
        if (step.Target != null)
        {
            var hit=Desktop.HitAt(previous.Location(step));
            if (!previous.Matches(hit) || !fresh.Matches(hit)) return false;
        }
        else if (!previous.OwnerBounds.IntersectsWith(previous.Bounds))
            throw new DiveError("输入焦点不在当前屏幕");
        if (new[] { 1,2,4,16,17,18,91,92 }.Any(k => Desktop.GetAsyncKeyState(k) < 0))
            throw new DiveError("检测到按住的按键或鼠标，操作已取消");
        if (Desktop.Bounds(target) != previous.OwnerBounds || !Desktop.Foreground(target) ||
            Desktop.Focus(target) != fresh.Focus || Desktop.InputTime() != inputAtReview)
            throw new DiveError("检测到用户操作或焦点变化，已让出控制");
        return true;
    }

    public static bool TrySendChecked(View previous, View fresh, Step step, uint inputAtReview, CancellationToken token)
    {
        Native[] batch = Build(step,previous);
        if (!Validate(previous,fresh,step,inputAtReview)) return false;
        token.ThrowIfCancellationRequested();
        int size = Marshal.SizeOf<Native>();
        int count = (int)SendInput((uint)batch.Length, batch, size);
        if (count == batch.Length) return true;
        if (count > 0 && (step.Action == "click" && count == 2 ||
                          step.Action is "type" or "key" && count % 2 == 1))
            SendInput(1, [batch[count]], size);
        throw new DiveError("输入未完全送达，请核对窗口，不要直接重试");
    }
}
