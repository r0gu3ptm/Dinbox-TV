namespace SignalTV;

// Map an unencrypted DVR transport stream to the live encoder's 90 kHz
// clock. Only transport headers are rewritten, never elementary media.
internal sealed class TransportClock
{
    private const long Mask = (1L << 33) - 1;
    private readonly Dictionary<int,int> counters = [];
    private long? offset;

    private static long ReadStamp(ReadOnlySpan<byte> p) =>
        ((long)(p[0]&14)<<29) | ((long)p[1]<<22) | ((long)(p[2]&254)<<14) | ((long)p[3]<<7) | (uint)(p[4]>>1);

    private static void Stamp(Span<byte> p, long t)
    {
        p[0] = (byte)((p[0]&0xf1) | ((int)(t>>29)&14));
        p[1] = (byte)(t>>22);
        p[2] = (byte)(((t>>14)&254) | 1);
        p[3] = (byte)(t>>7);
        p[4] = (byte)((t<<1) | 1);
    }

    private static int Payload(ReadOnlySpan<byte> packet) =>
        (packet[3]&16)==0 ? 188 : (packet[3]&32)==0 ? 4 : 5+packet[4];

    private static bool Pes(ReadOnlySpan<byte> p, int k) =>
        (p[1]&64)!=0 && k+14<=188 && p[k]==0 && p[k+1]==0 && p[k+2]==1 &&
        p[k+3] is >= 0xc0 and <= 0xef && (p[k+7]&128)!=0;

    private static int Pid(ReadOnlySpan<byte> p) => ((p[1]&31)<<8)+p[2];

    internal static TransportClock? Learn(byte[] live, byte[] archive)
    {
        if (live.Length != archive.Length || live.Length == 0 || live.Length % 188 != 0) return null;
        var map = new TransportClock();
        for (int i=0; i<live.Length; i+=188)
        {
            var a = live.AsSpan(i,188);
            var b = archive.AsSpan(i,188);
            if (a[0]!=71 || b[0]!=71 || Pid(a)!=Pid(b)) return null;
            map.counters.TryAdd(Pid(b),(a[3]-b[3])&15);
            int k = Payload(b);
            if (Pes(b,k) && Pes(a,k))
                map.offset ??= (ReadStamp(a[(k+9)..])-ReadStamp(b[(k+9)..])) & Mask;
        }
        return map.offset != null && map.Convert(archive) is { } aligned &&
            live.AsSpan().SequenceEqual(aligned) ? map : null;
    }

    internal byte[]? Convert(byte[] raw)
    {
        if (raw.Length==0 || raw.Length%188!=0 || offset is not long shift) return null;
        var bytes = (byte[])raw.Clone();
        for (int i=0; i<bytes.Length; i+=188)
        {
            var p = bytes.AsSpan(i,188);
            if (p[0]!=71 || (p[3]&192)!=0 || !counters.TryGetValue(Pid(p),out int delta)) return null;
            p[3] = (byte)((p[3]&240)|((p[3]+delta)&15));
            if ((p[3]&32)!=0 && p[4]>=7 && (p[5]&16)!=0)
            {
                long time = ((long)p[6]<<25) | ((long)p[7]<<17) | ((long)p[8]<<9) | ((long)p[9]<<1) | (uint)(p[10]>>7);
                time = (time+shift)&Mask;
                p[6]=(byte)(time>>25);
                p[7]=(byte)(time>>17);
                p[8]=(byte)(time>>9);
                p[9]=(byte)(time>>1);
                p[10]=(byte)((p[10]&127)|((int)(time&1)<<7));
            }
            int k = Payload(p);
            if (!Pes(p,k)) continue;
            Stamp(p[(k+9)..],(ReadStamp(p[(k+9)..])+shift)&Mask);
            if ((p[k+7]&64)!=0 && k+19<=188)
                Stamp(p[(k+14)..],(ReadStamp(p[(k+14)..])+shift)&Mask);
        }
        return bytes;
    }
}
