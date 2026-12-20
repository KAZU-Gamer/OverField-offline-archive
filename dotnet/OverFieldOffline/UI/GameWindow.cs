using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OverFieldOffline.UI;

/// <summary>Brings the running game to the front, and presses its map shortcut (M). Game files and memory are not touched.</summary>
static class GameWindow
{
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit, Size = 32)] struct Union { [FieldOffset(0)] public Keyboard Keyboard; }
    [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public Union Data; }

    /// <summary>The window of the one running game from the configured folder; zero when there is none or several.</summary>
    static IntPtr Find()
    {
        var root = Path.GetFullPath(Core.AppConfig.Load().GameDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var found = new List<IntPtr>();
        foreach (var p in Process.GetProcessesByName("launcher"))
            using (p)
                try
                {
                    if (p.MainWindowHandle != IntPtr.Zero && p.MainModule?.FileName is { } path && Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        found.Add(p.MainWindowHandle);
                }
                catch { } // another user's process: not ours
        return found.Count == 1 ? found[0] : IntPtr.Zero;
    }

    public static bool BringToFront() => Find() is var w && w != IntPtr.Zero && SetForegroundWindow(w);

    public static async Task OpenMap()
    {
        var window = Find();
        if (window == IntPtr.Zero) throw new InvalidOperationException("起動中のOverFieldを1つだけ開いてください。");
        if (!SetForegroundWindow(window)) throw new InvalidOperationException("ゲーム画面を手前に表示してから、ゲーム内でMキーを押してください。");
        await Task.Delay(180);
        if (GetForegroundWindow() != window) throw new InvalidOperationException("ゲーム画面を確認できなかったため、キー入力を中止しました。");
        var input = new[] { new Input { Type = 1, Data = new() { Keyboard = new() { Key = 0x4d } } }, new Input { Type = 1, Data = new() { Keyboard = new() { Key = 0x4d, Flags = 2 } } } };
        if (SendInput(2, input, Marshal.SizeOf<Input>()) != 2) throw new InvalidOperationException("ゲーム内でMキーを押して地図を開いてください。");
    }
}
