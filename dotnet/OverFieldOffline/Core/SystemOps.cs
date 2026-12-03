using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OverFieldOffline.Core;

/// <summary>hosts redirect, PCSDKUI swap, elevation, game version detection.</summary>
public static class SystemOps
{
    public static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
    const string MarkBegin = "# >>> OverFieldOffline";
    const string MarkEnd = "# <<< OverFieldOffline";
    const string SdkRel = @"launcher_Data\Plugins\Win\PCSDK_release\PCSDKUI.exe";

    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Run this exe elevated with the given arguments and wait. Returns the exit code (-1 if cancelled).</summary>
    public static int RunElevated(string args)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; } // UAC cancelled
    }

    // ---------------------------------------------------------------- hosts
    static (string text, bool bom) ReadHosts()
    {
        var raw = File.ReadAllBytes(HostsPath);
        bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        return (Encoding.UTF8.GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0)), bom);
    }

    static void WriteHosts(string text, bool bom)
    {
        var data = Encoding.UTF8.GetBytes(text);
        if (bom) data = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(data).ToArray();
        File.WriteAllBytes(HostsPath, data);
    }

    static string Strip(string text) => Regex.Replace(text, Regex.Escape(MarkBegin) + ".*?" + Regex.Escape(MarkEnd) + @"\r?\n?", "", RegexOptions.Singleline);

    public static bool HostsInstalled()
    {
        try { return ReadHosts().text.Contains(MarkBegin); } catch { return false; }
    }

    public static void HostsAdd(IEnumerable<string> domains)
    {
        var (text, bom) = ReadHosts();
        text = Strip(text);
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        if (text.Length > 0 && !text.EndsWith("\n")) text += nl;
        text += string.Join(nl, new[] { MarkBegin }.Concat(domains.Select(d => "127.0.0.1 " + d)).Append(MarkEnd)) + nl;
        WriteHosts(text, bom);
        FlushDns();
    }

    public static bool HostsRemove()
    {
        var (text, bom) = ReadHosts();
        var n = Strip(text);
        if (n == text) return false;
        WriteHosts(n, bom);
        FlushDns();
        return true;
    }

    static void FlushDns()
    {
        try { Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); } catch { }
    }

    public static string? ResolveReal(string domain)
    {
        try
        {
            var ip = Dns.GetHostAddresses(domain).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ip == null || IPAddress.IsLoopback(ip)) return null;
            return ip.ToString();
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- PCSDKUI
    public static string SdkPath(string gameDir) => Path.Combine(gameDir, SdkRel);

    public static string SdkState(string gameDir)
    {
        var p = SdkPath(gameDir);
        if (File.Exists(p + ".orig")) return "自動ログイン版";
        return File.Exists(p) ? "オリジナル" : "見つかりません";
    }

    public static void SdkInstallFake(string gameDir, string uid, string username)
    {
        var p = SdkPath(gameDir);
        if (!File.Exists(p) && !File.Exists(p + ".orig")) throw new FileNotFoundException("PCSDKUI.exe が見つかりません: " + p);
        if (!File.Exists(p + ".orig")) File.Copy(p, p + ".orig");
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("PCSDKUI.exe")!)
        using (var f = File.Create(p)) s.CopyTo(f);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(p)!, "fake_sdk.json"), JsonSerializer.Serialize(new { uid, username }));
    }

    public static bool SdkRestore(string gameDir)
    {
        var p = SdkPath(gameDir);
        if (!File.Exists(p + ".orig")) return false;
        File.Copy(p + ".orig", p, true);
        File.Delete(p + ".orig");
        var cfg = Path.Combine(Path.GetDirectoryName(p)!, "fake_sdk.json");
        if (File.Exists(cfg)) File.Delete(cfg);
        return true;
    }

    // ---------------------------------------------------------------- versions / files
    public static string ProgramVersion(string gameDir)
    {
        try { return File.ReadAllText(Path.Combine(gameDir, "version")).Trim(); } catch { return "2026-10-24-12-00-58"; }
    }

    public static string PatchVersion(string gameDir)
    {
        var dir = Path.Combine(gameDir, @"launcher_Data\yoo\DefaultPackage\ManifestFiles");
        try
        {
            var vers = Directory.GetFiles(dir, "PackageManifest_DefaultPackage_*.bytes")
                .Select(f => Regex.Match(Path.GetFileName(f), @"_(\d{4}-\d\d-\d\d-\d\d-\d\d-\d\d)\.bytes$"))
                .Where(m => m.Success).Select(m => m.Groups[1].Value).OrderBy(x => x).ToList();
            if (vers.Count > 0) return vers[^1];
        }
        catch { }
        return ProgramVersion(gameDir);
    }

    static Dictionary<string, string>? _resIndex;
    public static string? FindResource(string gameDir, string urlPath)
    {
        if (_resIndex == null)
        {
            var idx = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in new[] { @"launcher_Data\StreamingAssets\yoo", @"launcher_Data\yoo" })
            {
                var r = Path.Combine(gameDir, root);
                if (!Directory.Exists(r)) continue;
                foreach (var f in Directory.EnumerateFiles(r, "*", SearchOption.AllDirectories)) idx[Path.GetFileName(f)] = f;
            }
            _resIndex = idx;
        }
        var name = Path.GetFileName(Uri.UnescapeDataString(urlPath.Split('?')[0]));
        return _resIndex.TryGetValue(name, out var p) ? p : null;
    }

    public static string? LauncherExe(string gameDir)
    {
        var p = Path.Combine(gameDir, "launcher.exe");
        return File.Exists(p) ? p : null;
    }
}
