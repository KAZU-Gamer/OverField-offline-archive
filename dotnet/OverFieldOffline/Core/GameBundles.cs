using System.Buffers.Binary;
using System.Text;
using K4os.Compression.LZ4;

namespace OverFieldOffline.Core;

/// <summary>
/// Read-only access to the asset bundles of the installed game (YooAsset package "DefaultPackage"): the list of bundles
/// from the manifest the game uses, and the file of each (shipped with the game, or downloaded into its cache).
/// Nothing is ever written there.
/// </summary>
public sealed class GameBundles
{
    public sealed record Entry(string Name, string Hash, int[] Deps);
    readonly string _shipped, _cache;
    public List<Entry> Entries { get; } = new();

    public GameBundles(string gameDir)
    {
        var data = Path.Combine(gameDir, "launcher_Data");
        _shipped = Path.Combine(data, @"StreamingAssets\yoo\DefaultPackage");
        _cache = Path.Combine(data, @"yoo\DefaultPackage\CacheFiles");
        Parse(File.ReadAllBytes(Manifest(Path.Combine(data, @"yoo\DefaultPackage\ManifestFiles"), _shipped)));
    }

    /// <summary>The manifest in use: the version the game noted after its last update, else the newest one there is.</summary>
    static string Manifest(params string[] dirs)
    {
        foreach (var dir in dirs.Where(Directory.Exists))
        {
            var note = Path.Combine(dir, "PackageManifest_DefaultPackage.version");
            if (File.Exists(note) && Path.Combine(dir, $"PackageManifest_DefaultPackage_{File.ReadAllText(note).Trim()}.bytes") is var f && File.Exists(f)) return f;
            if (Directory.GetFiles(dir, "PackageManifest_DefaultPackage_*.bytes").OrderDescending().FirstOrDefault() is { } newest) return newest;
        }
        throw new FileNotFoundException("ゲームのデータが見つかりません。ツールのゲームフォルダの設定を確認してください。");
    }

    void Parse(byte[] d)
    {
        int p = 0;
        int I32() { var v = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p)); p += 4; return v; }
        int U16() { var v = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p)); p += 2; return v; }
        string Str() { int n = U16(); var s = Encoding.UTF8.GetString(d, p, n); p += n; return s; }
        void Skip() { int n = U16(); p += n; }
        void Skips() { for (int n = U16(); n > 0; n--) Skip(); }
        int[] Ints() { var a = new int[U16()]; for (int i = 0; i < a.Length; i++) a[i] = I32(); return a; }
        I32(); Skip(); p += 3; I32(); Skip(); Skip(); Skip(); // sign, file version, flags, name style, pipeline, package, version
        for (int n = I32(); n > 0; n--) { Skip(); Skip(); Skip(); Skips(); I32(); } // assets: address, path, GUID, tags, bundle
        for (int n = I32(); n > 0; n--)
        {
            var name = Str(); I32(); var hash = Str(); Skip(); p += 8;
            if (d[p++] != 0) hash = ""; // encrypted: none so far
            Skips();
            Entries.Add(new(name, hash, Ints()));
        }
    }

    public Entry Find(string name) => Entries.FirstOrDefault(e => e.Name == name) ?? throw new FileNotFoundException("ゲームのデータにこのファイルがありません: " + name);

    /// <summary>The file of a bundle; null when the game has not downloaded it.</summary>
    public string? PathOf(Entry e)
    {
        if (e.Hash.Length < 2) return null;
        var f = Path.Combine(_shipped, e.Hash + ".bundle");
        if (File.Exists(f)) return f;
        f = Path.Combine(_cache, e.Hash[..2], e.Hash, "__data");
        return File.Exists(f) ? f : null;
    }

    public string Need(Entry e) => PathOf(e) ?? throw new FileNotFoundException("必要なゲームのデータがまだダウンロードされていません。一度ゲームを起動して更新を済ませてください。");
}

/// <summary>One UnityFS file (LZ4 or uncompressed blocks), read block by block.</summary>
public sealed class BundleFile : IDisposable
{
    public sealed record Node(string Name, long Offset, long Size);
    readonly FileStream _f;
    readonly (long Start, int U, int C, int Comp, long Off)[] _blocks;
    readonly Dictionary<int, byte[]> _cache = new();
    readonly Queue<int> _order = new();
    const int CachedBlocks = 2048;
    public List<Node> Nodes { get; } = new();

    public BundleFile(string path)
    {
        _f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.RandomAccess);
        try
        {
            var h = Bytes(0, (int)Math.Min(256, _f.Length));
            if (h.Length < 64 || !h.AsSpan(0, 8).SequenceEqual("UnityFS\0"u8)) throw new InvalidDataException("ゲームのデータの形式が想定と違います。");
            int p = 8; var ver = U32(h, p); p += 4;
            for (int i = 0; i < 2; i++) p = Array.IndexOf(h, (byte)0, p) + 1;
            var size = BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(p));
            int csz = (int)U32(h, p + 8), usz = (int)U32(h, p + 12); var flags = U32(h, p + 16); p += 20;
            if (ver >= 7) p = (p + 15) / 16 * 16;
            bool atEnd = (flags & 0x80) != 0;
            var info = Unpack(Bytes(atEnd ? size - csz : p, csz), usz, (int)(flags & 0x3f));
            long off = atEnd ? p : p + csz;
            if ((flags & 0x200) != 0) off = (off + 15) / 16 * 16;
            int q = 16; _blocks = new (long, int, int, int, long)[(int)U32(info, q)]; q += 4;
            long start = 0;
            for (int i = 0; i < _blocks.Length; i++, q += 10)
            {
                int u = (int)U32(info, q), c = (int)U32(info, q + 4);
                _blocks[i] = (start, u, c, BinaryPrimitives.ReadUInt16BigEndian(info.AsSpan(q + 8)) & 0x3f, off);
                start += u; off += c;
            }
            int n = (int)U32(info, q); q += 4;
            for (; n > 0; n--)
            {
                long o = BinaryPrimitives.ReadInt64BigEndian(info.AsSpan(q)), s = BinaryPrimitives.ReadInt64BigEndian(info.AsSpan(q + 8)); q += 20;
                int e = Array.IndexOf(info, (byte)0, q);
                Nodes.Add(new(Encoding.UTF8.GetString(info, q, e - q), o, s)); q = e + 1;
            }
        }
        catch { _f.Dispose(); throw; }
    }

    static uint U32(byte[] d, int p) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
    byte[] Bytes(long off, int n) { var b = new byte[n]; _f.Position = off; _f.ReadExactly(b); return b; }

    static byte[] Unpack(byte[] src, int size, int comp)
    {
        if (comp == 0) return src;
        if (comp is not (2 or 3)) throw new InvalidDataException("ゲームのデータの圧縮形式に対応していません。");
        var dst = new byte[size];
        if (LZ4Codec.Decode(src, 0, src.Length, dst, 0, size) != size) throw new InvalidDataException("ゲームのデータを展開できません。");
        return dst;
    }

    byte[] Block(int i)
    {
        if (_cache.TryGetValue(i, out var b)) return b;
        b = Unpack(Bytes(_blocks[i].Off, _blocks[i].C), _blocks[i].U, _blocks[i].Comp);
        if (_order.Count >= CachedBlocks) _cache.Remove(_order.Dequeue());
        _cache[i] = b; _order.Enqueue(i);
        return b;
    }

    /// <summary>Bytes of the uncompressed data.</summary>
    public byte[] Read(long pos, long count)
    {
        var o = new byte[checked((int)count)];
        int lo = 0, hi = _blocks.Length - 1, done = 0;
        while (lo < hi) { int mid = (lo + hi + 1) / 2; if (_blocks[mid].Start <= pos) lo = mid; else hi = mid - 1; }
        for (int i = lo; done < o.Length; i++)
        {
            if (i >= _blocks.Length) throw new InvalidDataException("ゲームのデータが途中で切れています。");
            var b = Block(i); int from = (int)(pos + done - _blocks[i].Start), n = Math.Min(b.Length - from, o.Length - done);
            Buffer.BlockCopy(b, from, o, done, n); done += n;
        }
        return o;
    }

    public void Dispose() => _f.Dispose();
}

/// <summary>
/// One serialized file of a bundle (Unity 2021, format 22). The bundles of the game carry their type trees, so objects
/// are read by them: a class is a dictionary, a vector an object[] (byte[] for bytes), the rest long / double / bool.
/// </summary>
public sealed class AssetFile
{
    public const int GameObject = 1, Transform = 4, Mesh = 43, TextAsset = 49, MeshCollider = 64, RectTransform = 224;
    sealed class Field { public string Type = "", Name = ""; public bool Align; public List<Field> Children = new(); }
    readonly BundleFile _bundle;
    readonly long _data;
    readonly List<(int Class, Field? Tree)> _types = new();
    readonly Dictionary<long, (long Offset, uint Size, int Type)> _objects = new();
    public string Name { get; }
    /// <summary>File names of the externals (m_FileID - 1), lower case.</summary>
    public List<string> Externals { get; } = new();
    /// <summary>Object IDs in file order.</summary>
    public List<long> Order { get; } = new();

    // Unity's own table of common type tree strings: offsets with the top bit set point into it
    static readonly Dictionary<int, string> Common = BuildCommon();
    static Dictionary<int, string> BuildCommon()
    {
        var d = new Dictionary<int, string>(); int off = 0;
        foreach (var s in "AABB|AnimationClip|AnimationCurve|AnimationState|Array|Base|BitField|bitset|bool|char|ColorRGBA|Component|data|deque|double|dynamic_array|FastPropertyName|first|float|Font|GameObject|Generic Mono|GradientNEW|GUID|GUIStyle|int|list|long long|map|Matrix4x4f|MdFour|MonoBehaviour|MonoScript|m_ByteSize|m_Curve|m_EditorClassIdentifier|m_EditorHideFlags|m_Enabled|m_ExtensionPtr|m_GameObject|m_Index|m_IsArray|m_IsStatic|m_MetaFlag|m_Name|m_ObjectHideFlags|m_PrefabInternal|m_PrefabParentObject|m_Script|m_StaticEditorFlags|m_Type|m_Version|Object|pair|PPtr<Component>|PPtr<GameObject>|PPtr<Material>|PPtr<MonoBehaviour>|PPtr<MonoScript>|PPtr<Object>|PPtr<Prefab>|PPtr<Sprite>|PPtr<TextAsset>|PPtr<Texture>|PPtr<Texture2D>|PPtr<Transform>|Prefab|Quaternionf|Rectf|RectInt|RectOffset|second|set|short|size|SInt16|SInt32|SInt64|SInt8|staticvector|string|TextAsset|TextMesh|Texture|Texture2D|Transform|TypelessData|UInt16|UInt32|UInt64|UInt8|unsigned int|unsigned long long|unsigned short|vector|Vector2f|Vector3f|Vector4f|m_ScriptingClassIdentifier|Gradient|Type*|int2_storage|int3_storage|BoundsInt|m_CorrespondingSourceObject|m_PrefabInstance|m_PrefabAsset|FileSize|Hash128|RenderingLayerMask|fixed_array|EntityId|LoadableObjectId|LoadableSceneId".Split('|')) { d[off] = s; off += s.Length + 1; }
        return d;
    }

    public AssetFile(BundleFile bundle, BundleFile.Node node)
    {
        _bundle = bundle; Name = node.Name;
        var h = bundle.Read(node.Offset, 48);
        if (BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(8)) != 22 || h[16] != 0) throw new InvalidDataException("ゲームのデータの形式が想定と違います。");
        var d = bundle.Read(node.Offset + 48, BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(20)));
        _data = node.Offset + BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(32));
        int p = 0;
        int I32() { var v = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p)); p += 4; return v; }
        string CStr() { int e = Array.IndexOf(d, (byte)0, p); var s = Encoding.UTF8.GetString(d, p, e - p); p = e + 1; return s; }
        void Align() => p = (p + 3) & ~3; // the metadata starts at 48: aligned alike
        CStr(); I32();
        if (d[p++] == 0) throw new InvalidDataException("ゲームのデータに型情報がありません。");
        for (int n = I32(); n > 0; n--)
        {
            int cls = I32(); p += 3; if (cls == 114) p += 16; p += 16; // stripped, script index, (script hash), type hash
            int nodes = I32(), strings = I32(), at = p, text = p + nodes * 32; p = text + strings;
            int deps = I32(); p += deps * 4;
            string S(uint o)
            {
                if ((o & 0x80000000) != 0) return Common.GetValueOrDefault((int)(o & 0x7fffffff), "?");
                int b = text + (int)o, e = Array.IndexOf(d, (byte)0, b); return Encoding.UTF8.GetString(d, b, e - b);
            }
            Field? tree = null;
            if (cls is GameObject or Transform or RectTransform or Mesh or MeshCollider or TextAsset)
            {
                var stack = new List<Field>();
                for (int i = 0; i < nodes; i++, at += 32)
                {
                    int level = d[at + 2];
                    var f = new Field
                    {
                        Type = S(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at + 4))), Name = S(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at + 8))),
                        Align = (BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(at + 20)) & 0x4000) != 0,
                    };
                    stack.RemoveRange(level, stack.Count - level);
                    if (level > 0) stack[level - 1].Children.Add(f); else tree = f;
                    stack.Add(f);
                }
            }
            _types.Add((cls, tree));
        }
        for (int n = I32(); n > 0; n--)
        {
            Align();
            var id = BinaryPrimitives.ReadInt64LittleEndian(d.AsSpan(p)); var o = BinaryPrimitives.ReadInt64LittleEndian(d.AsSpan(p + 8)); p += 16;
            var size = (uint)I32(); _objects[id] = (o, size, I32()); Order.Add(id);
        }
        for (int n = I32(); n > 0; n--) { I32(); Align(); p += 8; } // scripts
        for (int n = I32(); n > 0; n--) { CStr(); p += 20; Externals.Add(CStr().Replace('\\', '/').Split('/')[^1].ToLowerInvariant()); }
    }

    public int Class(long id) => _objects.TryGetValue(id, out var o) ? _types[o.Type].Class : throw new InvalidDataException($"ゲームのデータに参照先がありません（{Name}: {id}）。");

    public Dictionary<string, object> Read(long id)
    {
        Class(id);
        var (off, size, type) = _objects[id];
        var d = _bundle.Read(_data + off, size); int p = 0;
        return (Dictionary<string, object>)Value(_types[type].Tree ?? throw new InvalidDataException("未対応の種類のデータです。"), d, ref p);
    }

    static object Value(Field f, byte[] d, ref int p)
    {
        bool align = f.Align; object v;
        var s = d.AsSpan(p);
        switch (f.Type)
        {
            case "SInt8": v = (long)(sbyte)s[0]; p++; break;
            case "UInt8" or "char": v = (long)s[0]; p++; break;
            case "bool": v = s[0] != 0; p++; break;
            case "SInt16" or "short": v = (long)BinaryPrimitives.ReadInt16LittleEndian(s); p += 2; break;
            case "UInt16" or "unsigned short": v = (long)BinaryPrimitives.ReadUInt16LittleEndian(s); p += 2; break;
            case "SInt32" or "int": v = (long)BinaryPrimitives.ReadInt32LittleEndian(s); p += 4; break;
            case "UInt32" or "unsigned int" or "Type*": v = (long)BinaryPrimitives.ReadUInt32LittleEndian(s); p += 4; break;
            case "SInt64" or "long long": v = BinaryPrimitives.ReadInt64LittleEndian(s); p += 8; break;
            case "UInt64" or "unsigned long long" or "FileSize": v = (long)BinaryPrimitives.ReadUInt64LittleEndian(s); p += 8; break;
            case "float": v = (double)BinaryPrimitives.ReadSingleLittleEndian(s); p += 4; break;
            case "double": v = BinaryPrimitives.ReadDoubleLittleEndian(s); p += 8; break;
            case "string" or "TypelessData": // bytes as they are: a TextAsset may hold binary data
            {
                int n = BinaryPrimitives.ReadInt32LittleEndian(s); p += 4;
                v = d.AsSpan(p, n).ToArray(); p += n;
                align |= f.Type == "string" || f.Children.Any(c => c.Align);
                break;
            }
            default:
                if (f.Children.Count > 0 && f.Children[0].Type == "Array")
                {
                    align |= f.Children[0].Align;
                    int n = BinaryPrimitives.ReadInt32LittleEndian(s); p += 4;
                    if (n < 0 || n > d.Length) throw new InvalidDataException("ゲームのデータを読み取れません。");
                    var item = f.Children[0].Children[1];
                    if (item.Type is "UInt8" or "SInt8" or "char") { v = d.AsSpan(p, n).ToArray(); p += n; }
                    else { var a = new object[n]; for (int i = 0; i < n; i++) a[i] = Value(item, d, ref p); v = a; }
                }
                else
                {
                    var o = new Dictionary<string, object>();
                    foreach (var c in f.Children) o[c.Name] = Value(c, d, ref p);
                    v = o;
                }
                break;
        }
        if (align) p = (p + 3) & ~3;
        return v;
    }
}
