namespace OverFieldOffline.Core;

/// <summary>Raw Snappy block format (as used by Snappier on the client).</summary>
public static class Snappy
{
    public static byte[] Decompress(ReadOnlySpan<byte> src)
    {
        int pos = 0;
        ulong len = 0; int shift = 0;
        while (true)
        {
            byte b = src[pos++];
            len |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) break;
            shift += 7;
        }
        var dst = new byte[len];
        int o = 0;
        while (pos < src.Length)
        {
            byte tag = src[pos++];
            int kind = tag & 3;
            if (kind == 0)
            {
                int ln = tag >> 2;
                if (ln >= 60)
                {
                    int extra = ln - 59; ln = 0;
                    for (int i = 0; i < extra; i++) ln |= src[pos + i] << (8 * i);
                    pos += extra;
                }
                ln += 1;
                src.Slice(pos, ln).CopyTo(dst.AsSpan(o));
                pos += ln; o += ln;
                continue;
            }
            int len2, off;
            if (kind == 1) { len2 = ((tag >> 2) & 7) + 4; off = ((tag >> 5) << 8) | src[pos]; pos += 1; }
            else if (kind == 2) { len2 = (tag >> 2) + 1; off = src[pos] | (src[pos + 1] << 8); pos += 2; }
            else { len2 = (tag >> 2) + 1; off = src[pos] | (src[pos + 1] << 8) | (src[pos + 2] << 16) | (src[pos + 3] << 24); pos += 4; }
            if (off <= 0 || off > o) throw new InvalidDataException("snappy: bad offset");
            for (int i = 0; i < len2; i++) { dst[o] = dst[o - off]; o++; }
        }
        if ((ulong)o != len) throw new InvalidDataException("snappy: length mismatch");
        return dst;
    }
}
