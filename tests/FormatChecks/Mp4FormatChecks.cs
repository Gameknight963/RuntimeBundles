using System.Buffers.Binary;
using System.Text;
using RuntimeBundles;

internal static class Mp4FormatChecks
{
    internal static void Run(byte[] movie, Action<bool, string> require)
    {
        int sizes = Find(movie, "stsz"), offsets = Find(movie, "stco"), timing = Find(movie, "stts");
        byte[] bad = (byte[])movie.Clone();
        Write(bad, sizes + 8, uint.MaxValue);
        Reject(bad, require, "Oversized sample count");
        bad = (byte[])movie.Clone();
        Write(bad, sizes + 4, uint.MaxValue);
        Reject(bad, require, "Samples exceeding media size");
        bad = (byte[])movie.Clone();
        Write(bad, offsets + 8, 0);
        Reject(bad, require, "Chunk outside media data");
        bad = (byte[])movie.Clone();
        Write(bad, offsets + 4, uint.MaxValue);
        Reject(bad, require, "Truncated chunk table");
        bad = (byte[])movie.Clone();
        Write(bad, timing + 8, uint.MaxValue);
        Reject(bad, require, "Sample count mismatch");
        bad = (byte[])movie.Clone();
        Encoding.ASCII.GetBytes("stz2").CopyTo(bad, sizes - 4);
        Write(bad, sizes + 4, 32);
        Reject(bad, require, "Invalid compact table width");
        Random random = new(34791);
        int mediaStart = Find(movie, "mdat");
        for (int i = 0; i < 1000; i++)
        {
            byte[] mutated = (byte[])movie.Clone();
            int offset = random.Next(mediaStart);
            mutated[offset] ^= (byte)(1 << random.Next(8));
            try { _ = Mp4VideoInfo.Read(mutated); }
            catch (InvalidDataException) { }
            catch (NotSupportedException) { }
            require(true, "Bounded MP4 metadata mutation " + i);
        }
    }

    private static void Reject(byte[] bytes, Action<bool, string> require, string message)
    {
        try { Mp4VideoInfo.Read(bytes); }
        catch (InvalidDataException) { require(true, message); return; }
        throw new Exception("Malformed MP4 accepted: " + message);
    }

    private static int Find(byte[] bytes, string name)
    {
        byte[] tag = Encoding.ASCII.GetBytes(name);
        for (int i = 4; i <= bytes.Length - 4; i++)
            if (bytes.AsSpan(i, 4).SequenceEqual(tag)) return i + 4;
        throw new Exception("Fixture missing " + name);
    }

    private static void Write(byte[] bytes, int offset, uint value)
    { BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset, 4), value); }
}
