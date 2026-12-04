using System.Buffers.Binary;

namespace EventTriage.Core.Crashes;

/// <summary>
/// Reads the fixed header of a Windows kernel crash dump. Only the header is read (the first 4 KB), so even a
/// multi-GB MEMORY.DMP is cheap. Layout: DUMP_HEADER64 ("PAGE" + "DU64") has BugCheckCode at 0x38, its four
/// parameters at 0x40, DumpType at 0xF98 and SystemTime (FILETIME) at 0xFA8. The 32-bit header ("PAGE" + "DUMP")
/// has BugCheckCode at 0x20 and four 32-bit parameters at 0x24.
/// </summary>
public static class MinidumpReader
{
    public const int HeaderBytes = 0x1000;

    public static CrashDumpInfo? TryRead(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var info = new FileInfo(path);
        return TryRead(stream, path, info.LastWriteTime, info.Length);
    }

    /// <summary>Returns null if the stream is not a kernel crash dump.</summary>
    public static CrashDumpInfo? TryRead(Stream stream, string path, DateTime fileTime, long size)
    {
        var buffer = new byte[HeaderBytes];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        return Parse(buffer.AsSpan(0, read), path, fileTime, size);
    }

    public static CrashDumpInfo? Parse(ReadOnlySpan<byte> h, string path, DateTime fileTime, long size)
    {
        if (h.Length < 0x40 || !h[..4].SequenceEqual("PAGE"u8)) return null;
        var valid = h.Slice(4, 4);

        if (valid.SequenceEqual("DU64"u8) && h.Length >= 0x60)
        {
            var code = BinaryPrimitives.ReadUInt32LittleEndian(h[0x38..]);
            var p = new ulong[4];
            for (var i = 0; i < 4; i++) p[i] = BinaryPrimitives.ReadUInt64LittleEndian(h[(0x40 + i * 8)..]);

            var kind = "Crash dump";
            var time = fileTime;
            if (h.Length >= 0xFB0)
            {
                kind = KindName(BinaryPrimitives.ReadUInt32LittleEndian(h[0xF98..]));
                var ft = BinaryPrimitives.ReadInt64LittleEndian(h[0xFA8..]);
                if (ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc())
                {
                    var t = DateTime.FromFileTimeUtc(ft).ToLocalTime();
                    // Trust the header time only if it's plausible (the file can be copied, so its time can lie).
                    if (t.Year >= 2000 && t <= DateTime.Now.AddDays(1)) time = t;
                }
            }
            return new CrashDumpInfo(path, time, kind, code, p, size);
        }

        if (valid.SequenceEqual("DUMP"u8) && h.Length >= 0x34)
        {
            var code = BinaryPrimitives.ReadUInt32LittleEndian(h[0x20..]);
            var p = new ulong[4];
            for (var i = 0; i < 4; i++) p[i] = BinaryPrimitives.ReadUInt32LittleEndian(h[(0x24 + i * 4)..]);
            return new CrashDumpInfo(path, fileTime, "Crash dump (32-bit)", code, p, size);
        }

        return null;
    }

    public static string KindName(uint dumpType) => dumpType switch
    {
        1 => "Complete memory dump",
        2 => "Kernel memory dump",       // summary dump
        4 => "Small memory dump (minidump)",
        5 => "Kernel memory dump",       // bitmap
        6 => "Live kernel dump",
        8 => "Kernel memory dump",
        9 => "Kernel and user memory dump",
        0xA => "Complete memory dump",
        _ => "Crash dump",
    };
}
