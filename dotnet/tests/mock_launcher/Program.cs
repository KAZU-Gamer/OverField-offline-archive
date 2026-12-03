// Mock of the game's QuickSDK side: hosts \.\pipe\<pid>\quickpc, starts PCSDKUI.exe, prints received messages.
using System.Diagnostics; using System.IO.Pipes; using System.Text;
var dir = AppContext.BaseDirectory;
var name = "quickpc" + Environment.ProcessId;
var sdk = Path.Combine(dir, "launcher_Data", "Plugins", "Win", "PCSDK_release", "PCSDKUI.exe");
var msgs = new List<string>();
var t = Task.Run(() => {
  for (int i = 0; i < 2; i++) {
    using var s = new NamedPipeServerStream(name, PipeDirection.InOut, 1);
    s.WaitForConnection();
    var b = new byte[65536]; int n = s.Read(b, 0, b.Length);
    msgs.Add(Encoding.UTF8.GetString(b, 0, n));
  }
});
Thread.Sleep(300);
var p = Process.Start(new ProcessStartInfo(sdk, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
var ok = t.Wait(20000);
Thread.Sleep(500);
Console.WriteLine($"SDK_KILLED={p.HasExited}");
foreach (var m in msgs) Console.WriteLine("MSG " + m);
Console.WriteLine(ok ? "RESULT=OK" : "RESULT=TIMEOUT");
