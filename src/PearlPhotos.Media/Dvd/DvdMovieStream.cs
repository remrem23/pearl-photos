using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using StatStg = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace PearlPhotos.Media.Dvd;

/// <summary>
/// T100: a DVD movie's parts read as one file (read only, seekable). The MPEG program stream allows plain joining: a
/// decoder reading it sees one movie, across the 1 GB VOB boundaries. Files are opened when first read and shared, so
/// the movie can be moved to the Recycle Bin while it plays elsewhere.
/// </summary>
public sealed class DvdMovieStream : Stream
{
    private readonly DvdMoviePart[] parts;
    private readonly long[] starts;
    private readonly Dictionary<string, FileStream> open = new(StringComparer.OrdinalIgnoreCase);
    private long position;

    public DvdMovieStream(DvdMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);
        parts = movie.Parts.ToArray();
        starts = new long[parts.Length];
        long start = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            starts[index] = start;
            start += parts[index].Length;
        }

        Length = start;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position
    {
        get => position;
        set => position = Math.Clamp(value, 0, Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var total = 0;
        while (buffer.Length > 0 && position < Length)
        {
            var index = Array.BinarySearch(starts, position);
            if (index < 0)
            {
                index = ~index - 1;
            }

            var part = parts[index];
            var within = position - starts[index];
            var wanted = (int)Math.Min(buffer.Length, part.Length - within);
            var file = Open(part.Path);
            file.Position = part.Offset + within;
            var read = file.Read(buffer[..wanted]);
            if (read <= 0)
            {
                // A part shorter than the disc says (a damaged copy): the rest of it reads as nothing.
                position = starts[index] + part.Length;
                continue;
            }

            position += read;
            total += read;
            buffer = buffer[read..];
        }

        return total;
    }

    public override long Seek(long offset, SeekOrigin origin)
        => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            _ => Length + offset,
        };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var file in open.Values)
            {
                file.Dispose();
            }

            open.Clear();
        }

        base.Dispose(disposing);
    }

    private FileStream Open(string path)
    {
        if (!open.TryGetValue(path, out var file))
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            open[path] = file;
        }

        return file;
    }
}

/// <summary>A .NET stream as a COM IStream (read only), for Media Foundation's byte stream on a stream.</summary>
[SupportedOSPlatform("windows")]
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class ReadOnlyComStream : IStream
{
    private readonly Stream stream;
    private readonly object gate = new();

    public ReadOnlyComStream(Stream stream)
    {
        this.stream = stream;
    }

    public void Read(byte[] pv, int cb, IntPtr pcbRead)
    {
        int read;
        lock (gate)
        {
            read = stream.Read(pv, 0, cb);
        }

        if (pcbRead != IntPtr.Zero)
        {
            Marshal.WriteInt32(pcbRead, read);
        }
    }

    public void Seek(long dlibMove, int dwOrigin, IntPtr plibNewPosition)
    {
        long now;
        lock (gate)
        {
            now = stream.Seek(dlibMove, (SeekOrigin)dwOrigin);
        }

        if (plibNewPosition != IntPtr.Zero)
        {
            Marshal.WriteInt64(plibNewPosition, now);
        }
    }

    public void Stat(out StatStg pstatstg, int grfStatFlag)
    {
        pstatstg = new StatStg { type = 2, cbSize = stream.Length, grfMode = 0 };
    }

    public void Write(byte[] pv, int cb, IntPtr pcbWritten) => throw new COMException("Read only.", unchecked((int)0x80030005));

    public void SetSize(long libNewSize) => throw new COMException("Read only.", unchecked((int)0x80030005));

    public void CopyTo(IStream pstm, long cb, IntPtr pcbRead, IntPtr pcbWritten) => throw new NotSupportedException();

    public void Commit(int grfCommitFlags)
    {
    }

    public void Revert()
    {
    }

    public void LockRegion(long libOffset, long cb, int dwLockType) => throw new COMException("Not supported.", unchecked((int)0x80030001));

    public void UnlockRegion(long libOffset, long cb, int dwLockType) => throw new COMException("Not supported.", unchecked((int)0x80030001));

    public void Clone(out IStream ppstm) => throw new NotSupportedException();
}
