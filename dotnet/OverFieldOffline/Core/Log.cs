namespace OverFieldOffline.Core;

public static class Log
{
    static readonly object Lock = new();
    static StreamWriter? _file;
    public static event Action<string>? Line;

    public static void OpenFile(string path)
    {
        lock (Lock)
        {
            _file?.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        }
    }

    static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:HH:mm:ss} {level} {msg}";
        lock (Lock) { _file?.WriteLine(line); }
        try { Line?.Invoke(line); } catch { }
    }

    public static void Info(string m) => Write("INFO ", m);
    public static void Warn(string m) => Write("WARN ", m);
    public static void Error(string m) => Write("ERROR", m);
}
