using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Fm.Ifc;

/// <summary>
/// Keeps the 3D geometry of a model in a file next to it (<c>model.ifc.geom</c>), so the next opening reads the
/// finished geometry instead of computing it again. The cache belongs to one exact IFC file: when the file is
/// replaced or changed (size, date or content), the cache is not used and is made again.
/// </summary>
public static class GeometryCache
{
    /// <summary>Raise when the geometry is built differently, so older caches are made again.</summary>
    public const int FormatVersion = 1;
    public const string Extension = ".geom";
    private static readonly byte[] Magic = "FMGEOM"u8.ToArray();
    private const int SampleBytes = 64 * 1024;

    public static string PathFor(string ifcPath) => ifcPath + Extension;

    /// <summary>Reads the cached geometry of a model, or null if there is none or it belongs to another file.</summary>
    public static ModelGeometry? TryLoad(string ifcPath, CancellationToken ct = default)
    {
        var cachePath = PathFor(ifcPath);
        try
        {
            if (!File.Exists(cachePath) || !File.Exists(ifcPath)) return null;
            using var fs = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            using var header = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true);
            if (!header.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic)) return null;
            if (header.ReadInt32() != FormatVersion) return null;
            var stamp = Stamp.Of(ifcPath);
            if (header.ReadInt64() != stamp.Length || header.ReadInt64() != stamp.Ticks) return null;
            if (!header.ReadBytes(32).AsSpan().SequenceEqual(stamp.Fingerprint)) return null;

            using var z = new DeflateStream(fs, CompressionMode.Decompress);
            using var br = new BinaryReader(new BufferedStream(z, 1 << 20), Encoding.UTF8);
            var strategy = br.ReadString();
            var skipped = br.ReadInt32();
            var skippedLabels = ReadArray<int>(br);
            var offset = (br.ReadDouble(), br.ReadDouble(), br.ReadDouble());
            var count = br.ReadInt32();
            var meshes = new List<ElementMesh>(count);
            for (int i = 0; i < count; i++)
            {
                if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                meshes.Add(new ElementMesh
                {
                    Label = br.ReadInt32(),
                    IfcType = string.Intern(br.ReadString()),
                    R = br.ReadSingle(), G = br.ReadSingle(), B = br.ReadSingle(), A = br.ReadSingle(),
                    Positions = ReadArray<float>(br),
                    Normals = ReadArray<float>(br),
                    Indices = ReadArray<int>(br),
                });
            }
            return new ModelGeometry
            {
                Meshes = meshes,
                Offset = offset,
                SkippedShapes = skipped,
                SkippedShapeLabels = skippedLabels,
                Strategy = strategy,
                FromCache = true,
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; } // a broken or unreadable cache is simply made again
    }

    /// <summary>Writes the cache. Returns false if it could not be written (e.g. a read-only shared folder).</summary>
    public static bool Save(string ifcPath, ModelGeometry geometry)
    {
        var cachePath = PathFor(ifcPath);
        var tmp = cachePath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            var stamp = Stamp.Of(ifcPath);
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            {
                using (var header = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true))
                {
                    header.Write(Magic);
                    header.Write(FormatVersion);
                    header.Write(stamp.Length);
                    header.Write(stamp.Ticks);
                    header.Write(stamp.Fingerprint);
                }
                using var z = new DeflateStream(fs, CompressionLevel.Fastest);
                using var bw = new BinaryWriter(new BufferedStream(z, 1 << 20), Encoding.UTF8);
                bw.Write(geometry.Strategy ?? "");
                bw.Write(geometry.SkippedShapes);
                WriteArray(bw, geometry.SkippedShapeLabels.ToArray());
                bw.Write(geometry.Offset.X); bw.Write(geometry.Offset.Y); bw.Write(geometry.Offset.Z);
                bw.Write(geometry.Meshes.Count);
                foreach (var m in geometry.Meshes)
                {
                    bw.Write(m.Label);
                    bw.Write(m.IfcType);
                    bw.Write(m.R); bw.Write(m.G); bw.Write(m.B); bw.Write(m.A);
                    WriteArray(bw, m.Positions);
                    WriteArray(bw, m.Normals);
                    WriteArray(bw, m.Indices);
                }
            }
            // The IFC file may have changed while the geometry was being built
            if (!Stamp.Of(ifcPath).SameAs(stamp)) { File.Delete(tmp); return false; }
            File.Move(tmp, cachePath, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { /* nothing to do */ }
            return false;
        }
    }

    /// <summary>Deletes the cache of a model file (if any).</summary>
    public static void Delete(string ifcPath)
    {
        try { File.Delete(PathFor(ifcPath)); }
        catch (Exception) { /* only tidying up */ }
    }

    private static void WriteArray<T>(BinaryWriter bw, T[] data) where T : unmanaged
    {
        bw.Write(data.Length);
        bw.Write(MemoryMarshal.AsBytes(data.AsSpan()));
    }

    private static T[] ReadArray<T>(BinaryReader br) where T : unmanaged
    {
        var n = br.ReadInt32();
        if (n < 0 || n > 500_000_000) throw new InvalidDataException("Bad array length.");
        var data = new T[n];
        var bytes = MemoryMarshal.AsBytes(data.AsSpan());
        int read = 0;
        while (read < bytes.Length)
        {
            var r = br.Read(bytes[read..]);
            if (r == 0) throw new EndOfStreamException();
            read += r;
        }
        return data;
    }

    /// <summary>Identifies one exact version of a file: size, change date and a hash of its start and end.</summary>
    private sealed record Stamp(long Length, long Ticks, byte[] Fingerprint)
    {
        public static Stamp Of(string path)
        {
            var info = new FileInfo(path);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var buffer = new byte[Math.Min(fs.Length, 2L * SampleBytes)];
            if (fs.Length <= 2L * SampleBytes) fs.ReadExactly(buffer);
            else
            {
                fs.ReadExactly(buffer, 0, SampleBytes);
                fs.Seek(-SampleBytes, SeekOrigin.End);
                fs.ReadExactly(buffer, SampleBytes, SampleBytes);
            }
            return new Stamp(info.Length, info.LastWriteTimeUtc.Ticks, SHA256.HashData(buffer));
        }

        public bool SameAs(Stamp other) =>
            Length == other.Length && Ticks == other.Ticks && Fingerprint.AsSpan().SequenceEqual(other.Fingerprint);
    }
}
