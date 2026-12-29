using System.Buffers.Binary;
using System.Text;
using K4os.Compression.LZ4;

namespace OverFieldOffline.Core;

/// <summary>
/// 花火大会の演出の追加（0.5.1）. The client maps the firework ID of FireworksStartNotice to a prefab through its own
/// table FireworksParty (PBStaticConfigure bundle, downloaded by the hot fix of 2026-11-25 into the YooAsset cache).
/// All 7 rows (10000..10006) point to 烟火大会01; the bundle System also holds 烟火大会圣诞 (Christmas) and 烟火大会马年
/// (Year of the Horse), each with its own timeline (31 launches, 0..900 s) and BGM, but no row points to them.
///
/// While the server runs, the cached table is rewritten so that 10005 -> 烟火大会圣诞 and 10006 -> 烟火大会马年
/// (10004 is dropped to keep the TextAsset length; an unknown protobuf field pads it to the same size). The block that
/// holds the table is merged with the one before it and compressed again (LZ4HC), which leaves room for the longer
/// paths; the file keeps its original size (YooAsset checks the size of cache files). The original is backed up like
/// the code patch (PayPatch: data/codepatch_backup and __data.offline_orig) and put back by PayPatch.Restore.
/// </summary>
public static class FireworksPatch
{
    public const uint Normal = 10000, Christmas = 10005, HorseYear = 10006;
    const string BundleName = "assets_development_excel_scripts_pbstaticconfigure_resbundle_pbstaticconfigure.bundle";
    const string Base = "System/FireworksParty/";
    const string LocalSuffix = ".offline_orig";

    static byte[] VarInt(ulong n) { var o = new List<byte>(); while (n >= 0x80) { o.Add((byte)(n | 0x80)); n >>= 7; } o.Add((byte)n); return o.ToArray(); }
    static byte[] Ld(int field, byte[] b) => new byte[] { (byte)(field << 3 | 2) }.Concat(VarInt((ulong)b.Length)).Concat(b).ToArray();
    static byte[] Row(uint id, string prefab) => Ld(1, new byte[] { 0x08 }.Concat(VarInt(id)).Concat(Ld(2, Encoding.UTF8.GetBytes(Base + prefab))).ToArray());

    /// <summary>The official table: 10000..10006 -> 烟火大会01.</summary>
    static byte[] Original() => Ld(1, Enumerable.Range(10000, 7).SelectMany(i => Row((uint)i, "烟火大会01.prefab")).ToArray());

    /// <summary>The rewritten table, same length as <paramref name="len"/>.</summary>
    static byte[]? Patched(int len)
    {
        var rows = new uint[] { 10000, 10001, 10002, 10003 }.SelectMany(i => Row(i, "烟火大会01.prefab"))
            .Concat(Row(Christmas, "烟火大会圣诞.prefab")).Concat(Row(HorseYear, "烟火大会马年.prefab")).ToArray();
        for (int pad = 0; pad < 300; pad++)
        {
            var o = Ld(1, rows.Concat(Ld(15, new byte[pad])).ToArray());
            if (o.Length == len) return o;
            if (o.Length > len) return null;
        }
        return null;
    }

    // ------------------------------------------------------------------ UnityFS with any number of LZ4 blocks
    sealed class Bundle
    {
        public byte[] File = Array.Empty<byte>();
        public int SizeFieldPos, HeaderEnd, DataStart;
        public uint Flags;
        public byte[] BlocksInfo = Array.Empty<byte>();
        public List<(int U, int C, ushort F, int Off)> Blocks = new();
        public int DirPos; // in BlocksInfo, after the block table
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

    static Bundle? Read(byte[] d)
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
        if ((b.Flags & 0x80) != 0) return null;
        if (ver >= 7) p = Align16(p);
        var comp = b.Flags & 0x3f;
        b.BlocksInfo = comp == 0 ? d[p..(p + csz)] : comp is 2 or 3 ? Lz4Decode(d, p, csz, usz) : throw new InvalidDataException("blocksInfo の圧縮形式が未対応");
        p += csz;
        if ((b.Flags & 0x200) != 0) p = Align16(p);
        b.DataStart = p;
        var bi = b.BlocksInfo;
        int q = 16, nb = BinaryPrimitives.ReadInt32BigEndian(bi.AsSpan(q)); q += 4;
        int off = p;
        for (int i = 0; i < nb; i++, q += 10)
        {
            int u = (int)BinaryPrimitives.ReadUInt32BigEndian(bi.AsSpan(q)), c = (int)BinaryPrimitives.ReadUInt32BigEndian(bi.AsSpan(q + 4));
            var f = BinaryPrimitives.ReadUInt16BigEndian(bi.AsSpan(q + 8));
            if ((f & 0x3f) is not (0 or 2 or 3)) return null;
            b.Blocks.Add((u, c, f, off)); off += c;
        }
        if (off > d.Length) return null;
        b.DirPos = q;
        return b;
    }

    static byte[] Block(Bundle b, int i)
    {
        var (u, c, f, off) = b.Blocks[i];
        return (f & 0x3f) == 0 ? b.File[off..(off + c)] : Lz4Decode(b.File, off, c, u);
    }

    /// <summary>Index of the block holding uncompressed offset <paramref name="pos"/>.</summary>
    static int BlockAt(Bundle b, long pos)
    {
        long s = 0;
        for (int i = 0; i < b.Blocks.Count; i++) { if (pos < s + b.Blocks[i].U) return i; s += b.Blocks[i].U; }
        return -1;
    }

    static long BlockStart(Bundle b, int i) => b.Blocks.Take(i).Sum(x => (long)x.U);

    /// <summary>Finds <paramref name="pat"/> in the uncompressed data (block by block, with overlap).</summary>
    static long Find(Bundle b, byte[] pat)
    {
        long start = 0; byte[] carry = Array.Empty<byte>();
        for (int i = 0; i < b.Blocks.Count; i++)
        {
            var cur = carry.Concat(Block(b, i)).ToArray();
            int k = cur.AsSpan().IndexOf(pat);
            if (k >= 0) return start - carry.Length + k;
            start += b.Blocks[i].U;
            carry = cur[Math.Max(0, cur.Length - pat.Length)..];
        }
        return -1;
    }

    /// <summary>
    /// Rewrites the bytes at <paramref name="pos"/> (same length): the block holding them is merged with its
    /// neighbour and compressed again. Null when the result does not fit in the original file size.
    /// </summary>
    static byte[]? Rewrite(Bundle b, long pos, byte[] repl)
    {
        int k = BlockAt(b, pos), k2 = BlockAt(b, pos + repl.Length - 1);
        if (k < 0 || k2 < 0) return null;
        int first = k > 0 ? k - 1 : k, last = Math.Max(k2, first + 1 < b.Blocks.Count ? first + 1 : first);
        var merged = Enumerable.Range(first, last - first + 1).SelectMany(i => Block(b, i)).ToArray();
        repl.CopyTo(merged, (int)(pos - BlockStart(b, first)));
        var comp = Lz4Encode(merged);
        var flags = (ushort)((b.Blocks[k].F & ~0x3f) | 3);
        // blocksInfo: hash (16) + count + blocks + directory (unchanged)
        var bi = new MemoryStream();
        bi.Write(b.BlocksInfo, 0, 16);
        var nb = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(nb, b.Blocks.Count - (last - first)); bi.Write(nb);
        void Entry(int u, int c, ushort f) { var e = new byte[10]; BinaryPrimitives.WriteUInt32BigEndian(e, (uint)u); BinaryPrimitives.WriteUInt32BigEndian(e.AsSpan(4), (uint)c); BinaryPrimitives.WriteUInt16BigEndian(e.AsSpan(8), f); bi.Write(e); }
        for (int i = 0; i < b.Blocks.Count; i++)
        {
            if (i < first || i > last) Entry(b.Blocks[i].U, b.Blocks[i].C, b.Blocks[i].F);
            else if (i == first) Entry(merged.Length, comp.Length, flags);
        }
        bi.Write(b.BlocksInfo, b.DirPos, b.BlocksInfo.Length - b.DirPos);
        var biRaw = bi.ToArray();
        var biOut = (b.Flags & 0x3f) == 0 ? biRaw : Lz4Encode(biRaw);
        var ms = new MemoryStream();
        ms.Write(b.File, 0, b.HeaderEnd);
        while (ms.Length % 16 != 0) ms.WriteByte(0);
        ms.Write(biOut);
        if ((b.Flags & 0x200) != 0) while (ms.Length % 16 != 0) ms.WriteByte(0);
        for (int i = 0; i < b.Blocks.Count; i++)
        {
            if (i < first || i > last) ms.Write(b.File, b.Blocks[i].Off, b.Blocks[i].C);
            else if (i == first) ms.Write(comp);
        }
        if (ms.Length > b.File.Length) return null;
        ms.SetLength(b.File.Length);
        var o = ms.ToArray();
        BinaryPrimitives.WriteInt64BigEndian(o.AsSpan(b.SizeFieldPos), o.Length);
        BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(b.SizeFieldPos + 8), (uint)biOut.Length);
        BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(b.SizeFieldPos + 12), (uint)biRaw.Length);
        return o;
    }

    // ------------------------------------------------------------------ cache file
    static string CacheRoot(string gameDir) => Path.Combine(gameDir, @"launcher_Data\yoo\DefaultPackage\CacheFiles");

    /// <summary>The cached table bundle: its hash from the latest manifest (name, u32 crc, then the 32-char hash).</summary>
    public static string? FindBundle(string gameDir)
    {
        var dir = Path.Combine(gameDir, @"launcher_Data\yoo\DefaultPackage\ManifestFiles");
        if (!Directory.Exists(dir)) return null;
        var name = Encoding.UTF8.GetBytes(BundleName);
        foreach (var mf in Directory.GetFiles(dir, "PackageManifest_DefaultPackage_*.bytes").OrderByDescending(f => f))
        {
            var d = File.ReadAllBytes(mf);
            int i = d.AsSpan().IndexOf(name);
            if (i < 2 || BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(i - 2)) != name.Length) continue;
            int h = i + name.Length + 4;
            if (h + 34 > d.Length || BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(h)) != 32) continue;
            var hash = Encoding.ASCII.GetString(d, h + 2, 32);
            var f = Path.Combine(CacheRoot(gameDir), hash[..2], hash, "__data");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>Whether the Christmas / Year of the Horse shows can be used (the table is rewritten).</summary>
    public static bool Applied { get; private set; }

    public static string State(string gameDir)
    {
        try
        {
            var f = FindBundle(gameDir);
            if (f == null) return "表が見つかりません";
            var b = Read(File.ReadAllBytes(f));
            if (b == null) return "形式不明";
            var orig = Original();
            if (Find(b, Patched(orig.Length)!) >= 0) return "クリスマス・午年を追加済み";
            return Find(b, orig) >= 0 ? "公式（通常のみ）" : "形式不明";
        }
        catch (Exception e) { return "確認できません: " + e.Message; }
    }

    /// <summary>Adds the two shows to the cached table. Returns a message for the log.</summary>
    public static string Apply(string gameDir)
    {
        Applied = false;
        var f = FindBundle(gameDir);
        if (f == null) return "花火大会の表が見つからないため、花火は通常の演出だけです";
        var orig = File.ReadAllBytes(f);
        var b = Read(orig) ?? throw new InvalidDataException("表のバンドルを読めません");
        var table = Original();
        var repl = Patched(table.Length) ?? throw new InvalidDataException("表を同じ長さにできません");
        if (Find(b, repl) >= 0) { Applied = true; return "花火大会の表: クリスマス・午年の演出は追加済み"; }
        long pos = Find(b, table);
        if (pos < 0) return "花火大会の表が想定と違うため変更しません（花火は通常の演出だけです）";
        var outBytes = Rewrite(b, pos, repl) ?? throw new InvalidDataException("再圧縮後のサイズが元を超えるため変更しません");
        // verify: every block decodes and the data equals the original with the table replaced
        var check = Read(outBytes) ?? throw new InvalidDataException("再構成したバンドルを読めません");
        if (Find(check, repl) != pos || check.Blocks.Sum(x => (long)x.U) != b.Blocks.Sum(x => (long)x.U))
            throw new InvalidDataException("再構成したバンドルの検証に失敗");
        var (hash, bak) = Save(f, orig, outBytes);
        Applied = true;
        return $"花火大会の表 {hash} にクリスマス（{Christmas}）・午年（{HorseYear}）の演出を追加しました（元ファイルは {bak}）";
    }

    /// <summary>Backs the file up (once: a later rewrite of the same file keeps the official copy) and writes the new bytes.</summary>
    static (string Hash, string Backup) Save(string f, byte[] orig, byte[] changed)
    {
        var hash = Path.GetFileName(Path.GetDirectoryName(f)!);
        Directory.CreateDirectory(PayPatch.BackupDir);
        var bak = Path.Combine(PayPatch.BackupDir, hash + ".__data");
        if (!File.Exists(bak)) File.WriteAllBytes(bak, File.Exists(f + LocalSuffix) ? File.ReadAllBytes(f + LocalSuffix) : orig);
        if (!File.Exists(f + LocalSuffix)) File.Copy(bak, f + LocalSuffix);
        File.WriteAllBytes(f, changed);
        return (hash, bak);
    }

    // ------------------------------------------------------------------ 物語の解放日時 (Story)
    /// <summary>
    /// The Story table with its release dates (TimeUnlock: 第五章 2026-01-01, 第六章 2026-01-22, spin-offs up to フェス前夜
    /// 2026-04-29) moved from 2026 to 2020, same length. The client compares them with the in-game clock
    /// (StoryModel.IsChapterUnlock, UIPlotTasksSystem.ShowExtraQuestInfo), so a past period picked for a banner shut
    /// chapters and spin-offs that are out on the real date: フェス前夜, with it 星願学園 (Scene 1003, quest 200133) and 第八章
    /// (field 1003 at 3 %) (不具合 2026-12-20).
    /// </summary>
    static byte[] OpenStory(byte[] table)
    {
        var o = (byte[])table.Clone();
        byte[] from = Encoding.ASCII.GetBytes("2026-"), to = Encoding.ASCII.GetBytes("2020-");
        for (int i = 0; i + 19 <= o.Length; i++)
            if (o.AsSpan(i, 5).SequenceEqual(from) && o[i + 10] == ' ' && o[i + 13] == ':' && o[i + 16] == ':') to.CopyTo(o, i);
        return o;
    }

    /// <summary>Removes the release dates of the story from the cached table (after <see cref="Apply"/>, same file and backup).</summary>
    public static string ApplyStory(string gameDir)
    {
        const string Hint = "（過去の期間を選んでいる間、その日時より後に公開された章・外伝は開きません。「現在に戻す」で開きます）";
        var f = FindBundle(gameDir);
        if (f == null) return "物語の表が見つからないため変更しません" + Hint;
        var cur = File.ReadAllBytes(f);
        var b = Read(cur) ?? throw new InvalidDataException("表のバンドルを読めません");
        var table = GameData.TableBytes("Story");
        var repl = OpenStory(table);
        if (Find(b, repl) >= 0) return "物語の表: 章・外伝の解放日時は変更済み";
        long pos = Find(b, table);
        if (pos < 0) return "物語の表が想定と違うため変更しません" + Hint;
        var outBytes = Rewrite(b, pos, repl) ?? throw new InvalidDataException("再圧縮後のサイズが元を超えるため変更しません");
        var check = Read(outBytes) ?? throw new InvalidDataException("再構成したバンドルを読めません");
        if (Find(check, repl) != pos || check.Blocks.Sum(x => (long)x.U) != b.Blocks.Sum(x => (long)x.U))
            throw new InvalidDataException("再構成したバンドルの検証に失敗");
        Save(f, cur, outBytes);
        return "物語の表: 過去の期間を選んでいても、公開済みの章・外伝が開くようにしました（停止すると公式に戻ります）";
    }

    /// <summary>For tests: rewrite a bundle file at any path (no backup).</summary>
    public static bool ApplyToFile(string path)
    {
        var b = Read(File.ReadAllBytes(path));
        if (b == null) return false;
        var table = Original();
        long pos = Find(b, table);
        if (pos < 0) return false;
        var o = Rewrite(b, pos, Patched(table.Length)!);
        if (o == null) return false;
        File.WriteAllBytes(path, o);
        return true;
    }

    /// <summary>All uncompressed data of a bundle (tests).</summary>
    public static byte[]? Data(string path)
    {
        var b = Read(File.ReadAllBytes(path));
        return b == null ? null : Enumerable.Range(0, b.Blocks.Count).SelectMany(i => Block(b, i)).ToArray();
    }
}
