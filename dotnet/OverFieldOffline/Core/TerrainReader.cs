using System.Text;

namespace OverFieldOffline.Core;

/// <summary>
/// The terrain of the 3D map, taken from the installed game: the triangles of every mesh collider placed in the scene.
/// The tool ships no terrain and keeps no copy: a field takes about a second to read.
/// </summary>
public static class TerrainReader
{
    static readonly Dictionary<uint, (string Bundle, string Scene)> Scenes = new()
    {
        [1] = ("scenebattle001_scene_白天", "BuildPlayer-SceneBattle001_Day"),
        [2] = ("scenebattle002_scene", "BuildPlayer-SceneBattle002_1"),
        [3] = ("scenebattle001_scene_夜晚", "BuildPlayer-SceneBattle001_Night"),
        [4] = ("scenebattle002_scene", "BuildPlayer-SceneBattle002_2_blue_v2"),
        [5] = ("scenebattle003_scene", "BuildPlayer-SceneBattle003_Day"),
        [1001] = ("scenechristmas_scene", "BuildPlayer-SceneChristmas"),
        [1002] = ("scenehotpot_scene", "BuildPlayer-SceneHotpot"),
        [1003] = ("sceneschool_scene", "BuildPlayer-SceneSchool_Tod"),
        [9999] = ("home_scene", "BuildPlayer-Home_Day_001_Modify"),
    };
    const int MaxTriangles = 2_000_000;
    static readonly object Gate = new(); // one at a time: a scene takes a few hundred MB while it is read

    /// <summary>Corner coordinates, 9 per triangle.</summary>
    public static float[] Read(uint scene)
    {
        if (!Scenes.TryGetValue(scene, out var at)) throw new InvalidOperationException("対応するフィールド地図がありません。");
        lock (Gate)
        {
            var game = new GameBundles(AppConfig.Load().GameDir);
            return Extract(game, game.Find($"assets_scenes_{at.Bundle}.bundle"), at.Scene, scene == 4 ? 180 : 1500);
        }
    }

    // ------------------------------------------------------------------ extraction
    /// <summary>The scene's bundle and those its objects point into, opened as they are needed.</summary>
    sealed class Assets : IDisposable
    {
        readonly GameBundles _game;
        readonly GameBundles.Entry _main;
        readonly Dictionary<string, AssetFile> _files = new();
        readonly Dictionary<string, (BundleFile Bundle, BundleFile.Node Node)> _nodes = new();
        readonly Dictionary<string, string> _where = new(); // file name -> bundle path
        readonly Dictionary<string, BundleFile> _open = new();
        int _indexed; // 0 nothing, 1 the dependencies, 2 all

        public Assets(GameBundles game, GameBundles.Entry main) { _game = game; _main = main; Open(game.Need(main)); }

        void Open(string path)
        {
            if (_open.ContainsKey(path)) return;
            var b = _open[path] = new BundleFile(path);
            foreach (var n in b.Nodes) _nodes[n.Name.ToLowerInvariant()] = (b, n);
        }

        void Index(IEnumerable<GameBundles.Entry> entries)
        {
            foreach (var path in entries.Select(_game.PathOf))
            {
                if (path == null) continue;
                try { using var b = new BundleFile(path); foreach (var n in b.Nodes) _where.TryAdd(n.Name.ToLowerInvariant(), path); }
                catch (Exception e) when (e is IOException or InvalidDataException) { }
            }
        }

        (BundleFile Bundle, BundleFile.Node Node)? Node(string name)
        {
            if (_nodes.TryGetValue(name, out var n)) return n;
            if (!name.StartsWith("cab-")) return null; // the engine's built-in resources
            while (!_where.ContainsKey(name))
            {
                if (_indexed == 0) Index(_main.Deps.Select(i => _game.Entries[i]));
                else if (_indexed == 1) Index(_game.Entries);
                else return null;
                _indexed++;
            }
            Open(_where[name]);
            return _nodes[name];
        }

        public AssetFile? File(string name)
        {
            name = name.ToLowerInvariant();
            if (_files.TryGetValue(name, out var f)) return f;
            return Node(name) is { } n ? _files[name] = new AssetFile(n.Bundle, n.Node) : null;
        }

        public byte[]? Resource(string path, long offset, long size) =>
            Node(path.Split('/')[^1].ToLowerInvariant()) is { } n ? n.Bundle.Read(n.Node.Offset + offset, size) : null;

        /// <summary>Follows a PPtr; null when it is empty or its file is not there.</summary>
        public (AssetFile File, long Id)? Follow(AssetFile from, object ptr)
        {
            var d = (Dictionary<string, object>)ptr; int file = (int)(long)d["m_FileID"]; var id = (long)d["m_PathID"];
            if (id == 0) return null;
            return (file == 0 ? from : File(from.Externals[file - 1])) is { } f ? (f, id) : null;
        }

        public void Dispose() { foreach (var b in _open.Values) b.Dispose(); }
    }

    /// <summary>Product of two row-major 3×4 matrices.</summary>
    static double[] Multiply(double[] a, double[] b)
    {
        var o = new double[12];
        for (int r = 0; r < 12; r += 4)
            for (int c = 0; c < 4; c++)
                o[r + c] = a[r] * b[c] + a[r + 1] * b[4 + c] + a[r + 2] * b[8 + c] + (c == 3 ? a[r + 3] : 0);
        return o;
    }

    static float[] Extract(GameBundles game, GameBundles.Entry entry, string sceneFile, double reach)
    {
        using var assets = new Assets(game, entry);
        var scene = assets.File(sceneFile) ?? throw new InvalidDataException("ゲームのデータの構成が想定と違うため、地形を読み取れません。");
        var placed = new Dictionary<(AssetFile, long), double[]>();
        double[] World(AssetFile file, long id)
        {
            if (placed.TryGetValue((file, id), out var m)) return m;
            var t = file.Read(id);
            double[] N(string name, string keys) { var o = (Dictionary<string, object>)t[name]; return keys.Select(k => (double)o[k.ToString()]).ToArray(); }
            var v = N("m_LocalPosition", "xyz"); var s = N("m_LocalScale", "xyz"); var q = N("m_LocalRotation", "xyzw");
            double x = q[0], y = q[1], z = q[2], w = q[3];
            m = new[]
            {
                (1 - 2 * (y * y + z * z)) * s[0], 2 * (x * y - z * w) * s[1], 2 * (x * z + y * w) * s[2], v[0],
                2 * (x * y + z * w) * s[0], (1 - 2 * (x * x + z * z)) * s[1], 2 * (y * z - x * w) * s[2], v[1],
                2 * (x * z - y * w) * s[0], 2 * (y * z + x * w) * s[1], (1 - 2 * (x * x + y * y)) * s[2], v[2],
            };
            if (assets.Follow(file, t["m_Father"]) is { } parent) m = Multiply(World(parent.File, parent.Id), m);
            return placed[(file, id)] = m;
        }
        var meshes = new Dictionary<(AssetFile, long), (float[] V, int[] T)?>();
        var result = new List<float>(4_000_000);
        var p = new double[9];
        foreach (var id in scene.Order)
        {
            if (scene.Class(id) != AssetFile.MeshCollider) continue;
            var collider = scene.Read(id);
            if (assets.Follow(scene, collider["m_Mesh"]) is not { } at) continue;
            if (!meshes.TryGetValue(at, out var mesh)) meshes[at] = mesh = ReadMesh(assets, at.File, at.Id);
            if (mesh is not { } shape || assets.Follow(scene, collider["m_GameObject"]) is not { } owner) continue;
            double[]? m = null;
            foreach (Dictionary<string, object> c in (object[])owner.File.Read(owner.Id)["m_Component"])
                if (assets.Follow(owner.File, c["component"]) is { } part && part.File.Class(part.Id) is AssetFile.Transform or AssetFile.RectTransform) { m = World(part.File, part.Id); break; }
            if (m == null) continue;
            var (vs, ts) = shape;
            for (int i = 0; i + 2 < ts.Length; i += 3)
            {
                bool keep = true;
                for (int k = 0; k < 3 && keep; k++)
                {
                    int a = ts[i + k] * 3; double x = vs[a], y = vs[a + 1], z = vs[a + 2];
                    for (int r = 0; r < 3; r++) p[k * 3 + r] = x * m[r * 4] + y * m[r * 4 + 1] + z * m[r * 4 + 2] + m[r * 4 + 3];
                    keep = Math.Abs(p[k * 3]) < reach && Math.Abs(p[k * 3 + 2]) < reach && Math.Abs(p[k * 3 + 1]) < 2000; // false for NaN too
                }
                if (!keep) continue;
                double ux = p[3] - p[0], uy = p[4] - p[1], uz = p[5] - p[2], vx = p[6] - p[0], vy = p[7] - p[1], vz = p[8] - p[2];
                double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                if (Math.Sqrt(nx * nx + ny * ny + nz * nz) <= .015) continue; // specks
                foreach (var c in p) result.Add((float)c);
            }
        }
        int n = result.Count / 9;
        if (n < 100) throw new InvalidDataException("地形のデータが見つかりません。");
        if (n <= MaxTriangles) return result.ToArray();
        var less = new float[MaxTriangles * 9]; // spread evenly over the scene
        for (int i = 0; i < MaxTriangles; i++) result.CopyTo((int)((long)i * n / MaxTriangles) * 9, less, i * 9, 9);
        return less;
    }

    static Dictionary<string, object> D(object o) => (Dictionary<string, object>)o;
    static int I(object o) => (int)(long)o;

    static (float[] V, int[] T)? ReadMesh(Assets assets, AssetFile file, long id)
    {
        var m = file.Read(id);
        var data = D(m["m_VertexData"]);
        var raw = (byte[])data["m_DataSize"];
        var far = D(m["m_StreamData"]); var path = Encoding.UTF8.GetString((byte[])far["path"]);
        if (path.Length > 0)
        {
            if (assets.Resource(path, (long)far["offset"], (long)far["size"]) is not { } bytes) return null;
            raw = bytes;
        }
        var packed = D(D(m["m_CompressedMesh"])["m_Vertices"]);
        var v = I(packed["m_NumItems"]) > 0 ? Unpack(packed) : Vertices(raw, I(data["m_VertexCount"]), ((object[])data["m_Channels"]).Select(D).ToArray());
        return v == null ? null : (v, Triangles(m, v.Length / 3));
    }

    /// <summary>The positions of a compressed mesh: numbers of m_BitSize bits over a range.</summary>
    static float[] Unpack(Dictionary<string, object> packed)
    {
        int items = I(packed["m_NumItems"]), bits = I(packed["m_BitSize"]); var data = (byte[])packed["m_Data"];
        double start = (double)packed["m_Start"], scale = bits == 0 ? 0 : (double)packed["m_Range"] / ((1L << bits) - 1);
        var v = new float[items];
        for (long i = 0, at = 0; i < items; i++)
        {
            long q = 0;
            for (int b = 0; b < bits; b++, at++) if ((data[at >> 3] >> (int)(at & 7) & 1) != 0) q |= 1L << b;
            v[i] = (float)(q * scale + start);
        }
        return v;
    }

    /// <summary>The positions (channel 0). The streams follow each other, each aligned to 16 bytes.</summary>
    static float[]? Vertices(byte[] raw, int count, Dictionary<string, object>[] channels)
    {
        if (count == 0 || raw.Length == 0 || channels.Length == 0 || I(channels[0]["dimension"]) == 0) return null;
        int own = I(channels[0]["stream"]), format = I(channels[0]["format"]), first = I(channels[0]["offset"]), stride = 0;
        if (format is not (0 or 1)) return null;
        long offset = 0;
        for (int s = 0; s <= own; s++)
        {
            stride = channels.Where(c => I(c["stream"]) == s).Sum(c => (I(c["dimension"]) & 15) * Size(I(c["format"])));
            if (s < own) offset = (offset + (long)count * stride + 15) & ~15L;
        }
        var v = new float[count * 3];
        for (int i = 0; i < count; i++)
            for (int k = 0; k < 3; k++)
            {
                int at = checked((int)(offset + (long)i * stride + first + k * Size(format)));
                v[i * 3 + k] = format == 0 ? BitConverter.ToSingle(raw, at) : (float)BitConverter.ToHalf(raw, at);
            }
        return v;
    }

    /// <summary>Bytes of one component (VertexAttributeFormat).</summary>
    static int Size(int format) => format switch { 0 or 10 or 11 => 4, 1 or 4 or 5 or 8 or 9 => 2, _ => 1 };

    static int[] Triangles(Dictionary<string, object> m, int vertices)
    {
        var index = (byte[])m["m_IndexBuffer"]; bool wide = I(m["m_IndexFormat"]) != 0;
        var t = new List<int>();
        if (index.Length == 0) return Array.Empty<int>();
        foreach (var sub in ((object[])m["m_SubMeshes"]).Select(D))
        {
            int from = (int)((long)sub["firstByte"] / (wide ? 4 : 2)), end = from + I(sub["indexCount"]), b = I(sub["baseVertex"]);
            int At(int i) => b + (wide ? BitConverter.ToInt32(index, i * 4) : BitConverter.ToUInt16(index, i * 2));
            void Add(int i, int j, int k)
            {
                int x = At(i), y = At(j), z = At(k);
                if ((uint)x < vertices && (uint)y < vertices && (uint)z < vertices) { t.Add(x); t.Add(y); t.Add(z); }
            }
            switch (I(sub["topology"]))
            {
                case 0: for (int i = from; i + 2 < end; i += 3) Add(i, i + 1, i + 2); break;
                case 2: for (int i = from; i + 3 < end; i += 4) { Add(i, i + 1, i + 2); Add(i, i + 2, i + 3); } break; // quads
            }
        }
        return t.ToArray();
    }
}
