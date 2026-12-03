// Replacement for OverField's QuickSDK login UI (PCSDKUI.exe).
// The game hosts a named pipe "\\.\pipe\<gamePid>\quickpc" and waits for JSON messages
// ({"action":"init"} then {"action":"loginSuccess",...}). Each message uses its own connection.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1, PebBaseAddress, Reserved2_0, Reserved2_1, UniqueProcessId, InheritedFromUniqueProcessId;
    }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr h, int cls, ref PROCESS_BASIC_INFORMATION pbi, int len, out int ret);

    static string LogPath = Path.Combine(AppContext.BaseDirectory, "fake_sdk_log.txt");

    static void Log(string s)
    {
        try { File.AppendAllText(LogPath, $"{DateTime.Now:yyyy/MM/dd HH:mm:ss}: {s}\r\n"); } catch { }
    }

    static int ParentPid()
    {
        var pbi = new PROCESS_BASIC_INFORMATION();
        using var me = Process.GetCurrentProcess();
        if (NtQueryInformationProcess(me.Handle, 0, ref pbi, Marshal.SizeOf(pbi), out _) == 0)
            return pbi.InheritedFromUniqueProcessId.ToInt32();
        return 0;
    }

    static int FindGamePid()
    {
        var env = Environment.GetEnvironmentVariable("OF_GAME_PID");
        if (int.TryParse(env, out var forced)) return forced;
        int p = ParentPid();
        try
        {
            if (p != 0 && Process.GetProcessById(p).ProcessName.Equals("launcher", StringComparison.OrdinalIgnoreCase))
                return p;
        }
        catch { }
        foreach (var pr in Process.GetProcessesByName("launcher")) return pr.Id;
        return p;
    }

    static bool Send(int pid, string json)
    {
        string name = "quickpc" + pid;
        for (int i = 0; i < 100; i++)
        {
            try
            {
                using var c = new NamedPipeClientStream(".", name, PipeDirection.InOut);
                c.Connect(1000);
                var data = Encoding.UTF8.GetBytes(json);
                c.Write(data, 0, data.Length);
                c.Flush();
                try { c.WaitForPipeDrain(); } catch { }
                Thread.Sleep(100);
                Log("sent to " + name + ": " + json);
                return true;
            }
            catch (Exception e)
            {
                if (i % 10 == 0) Log($"connect {name} retry: {e.Message}");
                Thread.Sleep(300);
            }
        }
        return false;
    }

    static int Main(string[] args)
    {
        Log("start args: " + string.Join(" ", args));
        string uid = "10000001", username = "offline@local";
        try
        {
            var cfg = Path.Combine(AppContext.BaseDirectory, "fake_sdk.json");
            if (File.Exists(cfg))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
                if (doc.RootElement.TryGetProperty("uid", out var u)) uid = u.GetString() ?? uid;
                if (doc.RootElement.TryGetProperty("username", out var n)) username = n.GetString() ?? username;
            }
        }
        catch (Exception e) { Log("config error: " + e.Message); }

        string joined = string.Join(" ", args);
        // Only the login action needs an answer; other actions (pay, userCenter, ...) are ignored.
        if (joined.Length > 0 && !joined.Contains("callLogin"))
        {
            Log("non-login action ignored");
            return 0;
        }
        int pid = FindGamePid();
        Log("game pid " + pid);
        if (!Send(pid, "{\"action\":\"init\",\"params\":{}}")) return 1;
        Thread.Sleep(500);
        var login = new
        {
            action = "loginSuccess",
            @params = new { authToken = "offline-" + uid, timeleft = "-1", uid, userToken = "offline-" + uid, username }
        };
        return Send(pid, JsonSerializer.Serialize(login)) ? 0 : 1;
    }
}
