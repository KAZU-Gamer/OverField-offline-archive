using System.Buffers.Binary;
using System.Text;
using K4os.Compression.LZ4;

namespace OverFieldOffline.Core;

/// <summary>
/// Paid purchases (2026-12-03 retest: 「有償商品の購入が一時停止になる」).
///
/// The official hot fix downloaded on 2026-11-25 (YooAsset cache bundle assets_resbundle_codepatch_standalone,
/// TextAsset Assembly-CSharp.patch, an InjectFix patch) replaces both Inutan.ShopSystem.Pay overloads with a body
/// that only shows Tips_TransientClose_Text (「一時停止」). The client therefore never sends CreatePayOrderReq;
/// the official game shows the same message. Nothing on the server side can change that.
///
/// For offline play the two Pay entries are dropped from the patch's fix list (the other 7 fixes stay), so the
/// original ShopSystem.Pay runs: CreatePayOrderReq -> the local server delivers the goods at once. The rewritten
/// bundle keeps the original file size (YooAsset checks the cache file size at boot). The original is backed up
/// under data/codepatch_backup (and beside the cache file as __data.offline_orig) and put back by `setup capture` / `restore`, together with PCSDKUI.exe, so the
/// official client is never left with purchases enabled.
/// </summary>
public static class PayPatch
{
    static string CacheRoot(string gameDir) => Path.Combine(gameDir, @"launcher_Data\yoo\DefaultPackage\CacheFiles");
    public static string BackupDir => Path.Combine(AppConfig.DataDir, "codepatch_backup");

    // ------------------------------------------------------------------ UnityFS (single LZ4 block)
    sealed class Bundle
    {
        public byte[] File = Array.Empty<byte>();
        public int SizeFieldPos;      // i64 size, u32 csz, u32 usz, u32 flags
        public int HeaderEnd;         // before the 16-byte alignment
        public uint Flags;
        public byte[] BlocksInfo = Array.Empty<byte>();
        public byte[] Raw = Array.Empty<byte>();
    }

    static string CStr(byte[] d, ref int p) { int e = Array.IndexOf(d, (byte)0, p); var s = Encoding.UTF8.GetString(d, p, e - p); p = e + 1; return s; }
    static int Align16(int p) => (p + 15) / 16 * 16;

    static byte[] Lz4Decode(byte[] src, int off, int len, int ulen)
    {
        var dst = new byte[ulen];
        if (LZ4Codec.Decode(src, off, len, dst, 0, ulen) != ulen) throw new InvalidDataException("LZ4 展開に失敗");
        return dst;
    }

    static byte[] Lz4Encode(byte[] src)
    {
        var dst = new byte[LZ4Codec.MaximumOutputSize(src.Length)];
        int n = LZ4Codec.Encode(src, 0, src.Length, dst, 0, dst.Length, LZ4Level.L12_MAX);
        return dst[..n];
    }

    static Bundle? ReadBundle(byte[] d)
    {
        if (d.Length < 64 || Encoding.ASCII.GetString(d, 0, 7) != "UnityFS") return null;
        int p = 8;
        var ver = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p)); p += 4;
        CStr(d, ref p); CStr(d, ref p);
        var b = new Bundle { File = d, SizeFieldPos = p };
        var csz = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p + 8));
        var usz = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p + 12));
        b.Flags = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p + 16));
        p += 20; b.HeaderEnd = p;
        if ((b.Flags & 0x80) != 0) return null; // blocks info at the end: not used by this bundle
        if (ver >= 7) p = Align16(p);
        var comp = b.Flags & 0x3f;
        b.BlocksInfo = comp == 0 ? d[p..(p + csz)] : comp is 2 or 3 ? Lz4Decode(d, p, csz, usz) : throw new InvalidDataException("blocksInfo の圧縮形式が未対応");
        p += csz;
        if ((b.Flags & 0x200) != 0) p = Align16(p);
        var bi = b.BlocksInfo;
        int q = 16, nb = BinaryPrimitives.ReadInt32BigEndian(bi.AsSpan(q)); q += 4;
        if (nb != 1) return null;
        var bu = (int)BinaryPrimitives.ReadUInt32BigEndian(bi.AsSpan(q));
        var bc = (int)BinaryPrimitives.ReadUInt32BigEndian(bi.AsSpan(q + 4));
        var bf = BinaryPrimitives.ReadUInt16BigEndian(bi.AsSpan(q + 8));
        if (p + bc > d.Length) return null;
        b.Raw = (bf & 0x3f) switch { 0 => d[p..(p + bc)], 2 or 3 => Lz4Decode(d, p, bc, bu), _ => throw new InvalidDataException("ブロックの圧縮形式が未対応") };
        return b;
    }

    /// <summary>Same layout, one LZ4HC block holding <paramref name="raw"/>, padded to the original file size.</summary>
    static byte[]? WriteBundle(Bundle b, byte[] raw)
    {
        var block = Lz4Encode(raw);
        var bi = (byte[])b.BlocksInfo.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(bi.AsSpan(20), (uint)raw.Length);
        BinaryPrimitives.WriteUInt32BigEndian(bi.AsSpan(24), (uint)block.Length);
        var comp = b.Flags & 0x3f;
        var biOut = comp == 0 ? bi : Lz4Encode(bi);
        var ms = new MemoryStream();
        ms.Write(b.File, 0, b.HeaderEnd);
        while (ms.Length % 16 != 0) ms.WriteByte(0);
        ms.Write(biOut);
        if ((b.Flags & 0x200) != 0) while (ms.Length % 16 != 0) ms.WriteByte(0);
        ms.Write(block);
        if (ms.Length > b.File.Length) return null;
        ms.SetLength(b.File.Length);
        var o = ms.ToArray();
        BinaryPrimitives.WriteInt64BigEndian(o.AsSpan(b.SizeFieldPos), o.Length);
        BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(b.SizeFieldPos + 8), (uint)biOut.Length);
        BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(b.SizeFieldPos + 12), (uint)bi.Length);
        return o;
    }

    // ------------------------------------------------------------------ InjectFix patch
    static readonly byte[] Bridge = Encoding.ASCII.GetBytes("IFix.ILFixInterfaceBridge");
    static readonly byte[] Wrappers = Encoding.ASCII.GetBytes("IFix.WrappersManagerImpl, ");

    static int Find(byte[] d, byte[] pat, int from = 0) => d.AsSpan(from).IndexOf(pat) is var i and >= 0 ? i + from : -1;

    static string RStr(byte[] d, ref int p)
    {
        int n = 0, sh = 0;
        while (true) { var c = d[p++]; n |= (c & 0x7f) << sh; sh += 7; if (c < 0x80) break; }
        var s = Encoding.UTF8.GetString(d, p, n); p += n; return s;
    }

    sealed record Fix(string Type, string Name, int Start, int End);

    /// <summary>Locates the patch bytes inside the TextAsset and parses its fix list.</summary>
    static (int start, int len, int countPos, List<Fix> fixes, int tail)? ParsePatch(byte[] raw)
    {
        var k = Find(raw, Bridge);
        if (k < 13) return null;
        int start = k - 1 - 8, len = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(start - 4));
        if (len <= 0 || start + len > raw.Length) return null;
        var P = raw.AsSpan(start, len).ToArray();
        int p = 8; RStr(P, ref p);
        int nt = BinaryPrimitives.ReadInt32LittleEndian(P.AsSpan(p)); p += 4;
        var types = new List<string>();
        for (int i = 0; i < nt; i++) types.Add(RStr(P, ref p).Split(',')[0]);
        var w = Find(P, Wrappers);
        if (w < 1 || P[w - 1] >= 0x80) return null;
        p = w - 1; RStr(P, ref p); RStr(P, ref p);
        int countPos = p, cnt = BinaryPrimitives.ReadInt32LittleEndian(P.AsSpan(p)); p += 4;
        if (cnt < 0 || cnt > 10000) return null;
        var fixes = new List<Fix>();
        for (int i = 0; i < cnt; i++)
        {
            int s = p;
            if (P[p++] != 0) return null; // generic fix: not in this patch
            int t = BinaryPrimitives.ReadInt32LittleEndian(P.AsSpan(p)); p += 4;
            var name = RStr(P, ref p);
            int np = BinaryPrimitives.ReadInt32LittleEndian(P.AsSpan(p)); p += 4 + 4 * np + 4;
            fixes.Add(new Fix(t >= 0 && t < types.Count ? types[t] : "?", name, s, p));
        }
        return (start, len, countPos, fixes, p);
    }

    static bool IsPayFix(Fix f) => f.Type == "Inutan.ShopSystem" && f.Name == "Pay";

    /// <summary>Raw TextAsset bytes with the ShopSystem.Pay fixes removed, same length (zero padded).</summary>
    static byte[]? DropPay(byte[] raw)
    {
        var pp = ParsePatch(raw);
        if (pp is not { } x || !x.fixes.Any(IsPayFix)) return null;
        var P = raw.AsSpan(x.start, x.len).ToArray();
        var ms = new MemoryStream();
        ms.Write(P, 0, x.countPos);
        var keep = x.fixes.Where(f => !IsPayFix(f)).ToList();
        ms.Write(BitConverter.GetBytes(keep.Count));
        foreach (var f in keep) ms.Write(P, f.Start, f.End - f.Start);
        ms.Write(P, x.tail, P.Length - x.tail);
        ms.SetLength(x.len);
        var o = (byte[])raw.Clone();
        ms.ToArray().CopyTo(o, x.start);
        return o;
    }

    // ------------------------------------------------------------------ cache files
    /// <summary>The cached code patch bundle (CacheFiles/xx/hash/__data), or null.</summary>
    public static string? FindBundle(string gameDir)
    {
        var root = CacheRoot(gameDir);
        if (!Directory.Exists(root)) return null;
        foreach (var f in Directory.EnumerateFiles(root, "__data", SearchOption.AllDirectories))
        {
            try
            {
                var fi = new FileInfo(f);
                if (fi.Length > 256 * 1024) continue;
                var d = File.ReadAllBytes(f);
                var b = ReadBundle(d);
                if (b != null && Find(b.Raw, Bridge) >= 0) return f;
            }
            catch { }
        }
        return null;
    }

    public static string State(string gameDir)
    {
        try
        {
            var f = FindBundle(gameDir);
            if (f == null) return "コードパッチなし";
            var b = ReadBundle(File.ReadAllBytes(f))!;
            var pp = ParsePatch(b.Raw);
            if (pp == null) return "形式不明";
            return pp.Value.fixes.Any(IsPayFix) ? "公式（課金は一時停止）" : "課金の一時停止を解除済み";
        }
        catch (Exception e) { return "確認できません: " + e.Message; }
    }

    /// <summary>Drops the Pay fixes from the cached patch. Returns a message for the log.</summary>
    public static string Apply(string gameDir)
    {
        var f = FindBundle(gameDir);
        if (f == null) return "コードパッチが見つからないため変更なし";
        var orig = File.ReadAllBytes(f);
        var b = ReadBundle(orig) ?? throw new InvalidDataException("バンドルを読めません");
        var raw = DropPay(b.Raw);
        if (raw == null) return "課金の一時停止は解除済み（変更なし）";
        var outBytes = WriteBundle(b, raw) ?? throw new InvalidDataException("再圧縮後のサイズが元を超えるため変更しません");
        var check = ReadBundle(outBytes);
        if (check == null || !check.Raw.AsSpan().SequenceEqual(raw)) throw new InvalidDataException("再構成したバンドルの検証に失敗");
        var hash = Path.GetFileName(Path.GetDirectoryName(f)!);
        Directory.CreateDirectory(BackupDir);
        var bak = Path.Combine(BackupDir, hash + ".__data");
        if (!File.Exists(bak)) File.WriteAllBytes(bak, orig);
        // a second copy beside the cache file: restore works from any data folder
        if (!File.Exists(f + LocalSuffix)) File.WriteAllBytes(f + LocalSuffix, orig);
        File.WriteAllBytes(f, outBytes);
        return $"コードパッチ {hash} から ShopSystem.Pay の差し替えを外しました（元ファイルは {bak}）";
    }

    /// <summary>Puts every backed-up original back. True when something was restored.</summary>
    const string LocalSuffix = ".offline_orig";

    public static bool Restore(string gameDir)
    {
        bool any = false;
        var root = CacheRoot(gameDir);
        if (Directory.Exists(root))
            foreach (var bak in Directory.EnumerateFiles(root, "__data" + LocalSuffix, SearchOption.AllDirectories).ToList())
            {
                var target = bak[..^LocalSuffix.Length];
                if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(bak))) { File.Copy(bak, target, true); any = true; }
                File.Delete(bak);
            }
        if (Directory.Exists(BackupDir))
            foreach (var bak in Directory.GetFiles(BackupDir, "*.__data"))
            {
                var hash = Path.GetFileName(bak)[..^".__data".Length];
                var target = Path.Combine(root, hash[..2], hash, "__data");
                if (File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(bak))) { File.Copy(bak, target, true); any = true; }
                File.Delete(bak);
            }
        return any;
    }

    /// <summary>Original bundle bytes by hash, for /Resources if YooAsset ever re-downloads it.</summary>
    public static string? Original(string gameDir, string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, "[0-9a-f]{32}");
        if (!m.Success) return null;
        var bak = Path.Combine(BackupDir, m.Value + ".__data");
        if (File.Exists(bak)) return bak;
        var c = Path.Combine(CacheRoot(gameDir), m.Value[..2], m.Value, "__data");
        if (File.Exists(c + LocalSuffix)) return c + LocalSuffix;
        return File.Exists(c) ? c : null;
    }
}
