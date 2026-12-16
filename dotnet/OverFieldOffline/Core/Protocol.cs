using System.Buffers.Binary;
using System.Reflection;
using System.Text.Json;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Pb;

namespace OverFieldOffline.Core;

/// <summary>A decoded gate frame.</summary>
public sealed record Packet(PacketHead Head, string? Name, byte[] Body);

/// <summary>A message to send: name + serialized body.</summary>
public readonly record struct OutMsg(string Name, byte[] Body)
{
    public static OutMsg Of(IMessage m) => new(m.Descriptor.Name, m.ToByteArray());
}

/// <summary>
/// OverField gate protocol.
///   frame = u16 BE headLen | pb.PacketHead | body(head.body_len) ; head.flag bit0 = raw Snappy body
/// Message ids come from MessageOptions extension 10001 (exported to msgids.json).
/// </summary>
public static class Protocol
{
    public const int StatusOk = 1;
    public static readonly Dictionary<string, MessageDescriptor> ByName = new();
    public static readonly Dictionary<uint, string> NameById = new();
    public static readonly Dictionary<string, uint> IdByName = new();
    static readonly JsonFormatter Json = new(JsonFormatter.Settings.Default.WithFormatEnumsAsIntegers(false));

    static Protocol()
    {
        foreach (var fd in new[] { CommonReflection.Descriptor, PlayerReflection.Descriptor })
            foreach (var md in fd.MessageTypes)
                ByName[md.Name] = md;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("msgids.json")!;
        var ids = JsonSerializer.Deserialize<Dictionary<string, uint>>(s)!;
        foreach (var (k, v) in ids) { IdByName[k] = v; NameById[v] = k; }
    }

    public static IMessage? Parse(string? name, byte[] body)
    {
        if (name == null || !ByName.TryGetValue(name, out var d)) return null;
        return d.Parser.ParseFrom(body);
    }

    public static string ToJson(IMessage m)
    {
        try { return Json.Format(m); } catch { return "{}"; }
    }

    public static string? RspNameFor(string req)
    {
        if (!req.EndsWith("Req")) return null;
        var rsp = req[..^3] + "Rsp";
        return IdByName.ContainsKey(rsp) ? rsp : null;
    }

    /// <summary>Empty response with status = StatusCode_OK when the message has a status field.</summary>
    public static IMessage OkResponse(string rspName)
    {
        var d = ByName[rspName];
        var m = (IMessage)Activator.CreateInstance(d.ClrType)!;
        SetOk(m);
        return m;
    }

    /// <summary>Empty response with status = StatusCode_FAIL: the request could not be handled (an error in its handler).</summary>
    public static IMessage FailResponse(string rspName)
    {
        var m = (IMessage)Activator.CreateInstance(ByName[rspName].ClrType)!;
        SetStatus(m, (int)Pb.StatusCode.Fail);
        return m;
    }

    public static void SetOk(IMessage m) => SetStatus(m, StatusOk);

    static void SetStatus(IMessage m, int status)
    {
        var f = m.Descriptor.FindFieldByName("status");
        if (f is { FieldType: FieldType.Enum, IsRepeated: false })
            f.Accessor.SetValue(m, Enum.ToObject(f.EnumType.ClrType, status));
    }

    public static T ParseOr<T>(byte[]? body) where T : IMessage<T>, new()
    {
        var m = new T();
        if (body is { Length: > 0 }) m.MergeFrom(body);
        return m;
    }

    public static byte[] Encode(string name, byte[] body, uint packetId, uint seqId)
    {
        var head = new PacketHead { PacketId = packetId, MsgId = IdByName[name], Flag = 0, BodyLen = (uint)body.Length, SeqId = seqId };
        var hb = head.ToByteArray();
        var buf = new byte[2 + hb.Length + body.Length];
        BinaryPrimitives.WriteUInt16BigEndian(buf, (ushort)hb.Length);
        hb.CopyTo(buf, 2);
        body.CopyTo(buf, 2 + hb.Length);
        return buf;
    }
}

/// <summary>Incremental frame parser for the gate byte stream.</summary>
public sealed class FrameReader
{
    byte[] _buf = new byte[64 * 1024];
    int _len;

    public List<(Packet pkt, byte[] raw)> Feed(ReadOnlySpan<byte> data)
    {
        if (_len + data.Length > _buf.Length)
            Array.Resize(ref _buf, Math.Max(_buf.Length * 2, _len + data.Length));
        data.CopyTo(_buf.AsSpan(_len));
        _len += data.Length;
        var outList = new List<(Packet, byte[])>();
        int pos = 0;
        while (_len - pos >= 2)
        {
            int hlen = BinaryPrimitives.ReadUInt16BigEndian(_buf.AsSpan(pos));
            if (hlen == 0) { pos += 2; continue; }
            if (_len - pos < 2 + hlen) break;
            var head = PacketHead.Parser.ParseFrom(_buf, pos + 2, hlen);
            int total = 2 + hlen + (int)head.BodyLen;
            if (_len - pos < total) break;
            var raw = _buf.AsSpan(pos + 2 + hlen, (int)head.BodyLen).ToArray();
            var body = raw;
            if ((head.Flag & 1) != 0 && raw.Length > 0)
            {
                try { body = Snappy.Decompress(raw); } catch { body = raw; }
            }
            Protocol.NameById.TryGetValue(head.MsgId, out var name);
            outList.Add((new Packet(head, name, body), raw));
            pos += total;
        }
        if (pos > 0)
        {
            Buffer.BlockCopy(_buf, pos, _buf, 0, _len - pos);
            _len -= pos;
        }
        return outList;
    }
}
