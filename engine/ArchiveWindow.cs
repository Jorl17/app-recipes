using System;
using System.IO;

namespace AppRecipes;

/// <summary>
/// A view of a file that starts where the archive of a setup starts, so
/// that position 0 of this stream is the first byte of the archive. A setup
/// file is the program followed by the archive, and the offsets in the
/// archive count from the start of the archive. Reading and writing go
/// through to the file, and nothing before the start can be reached.
/// </summary>
sealed class ArchiveWindow : Stream
{
    readonly Stream file;
    readonly long start;
    readonly bool leaveOpen;

    public ArchiveWindow(Stream file, long start, bool leaveOpen = false)
    {
        this.file = file;
        this.start = start;
        this.leaveOpen = leaveOpen;
        if (file.Position < start) file.Position = start;
    }

    public override bool CanRead => file.CanRead;
    public override bool CanSeek => file.CanSeek;
    public override bool CanWrite => file.CanWrite;
    public override long Length => file.Length - start;

    public override long Position
    {
        get => file.Position - start;
        set => file.Position = start + Math.Max(0, value);
    }

    public override int Read(byte[] buffer, int offset, int count) => file.Read(buffer, offset, count);
    public override void Write(byte[] buffer, int offset, int count) => file.Write(buffer, offset, count);
    public override void Flush() => file.Flush();
    public override void SetLength(long value) => file.SetLength(start + value);

    public override long Seek(long offset, SeekOrigin origin) => origin switch
    {
        SeekOrigin.Begin => file.Seek(start + Math.Max(0, offset), SeekOrigin.Begin) - start,
        SeekOrigin.Current => Math.Max(file.Seek(offset, SeekOrigin.Current), start) - start,
        _ => Math.Max(file.Seek(offset, SeekOrigin.End), start) - start,
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing && !leaveOpen) file.Dispose();
        base.Dispose(disposing);
    }
}
