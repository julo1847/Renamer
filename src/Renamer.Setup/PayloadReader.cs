// src/Renamer.Setup/PayloadReader.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer-Setup.exe

using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Renamer.Setup;

public sealed class SubReadStream : Stream
{
    private readonly Stream _inner;
    private readonly long _offset;
    private readonly long _length;
    private long _position;

    public SubReadStream(Stream inner, long offset, long length)
    {
        _inner = inner;
        _offset = offset;
        _length = length;
        _inner.Seek(_offset, SeekOrigin.Begin);
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        long remaining = _length - _position;
        if (remaining <= 0) return 0;
        int toRead = (int)Math.Min(count, remaining);
        _inner.Seek(_offset + _position, SeekOrigin.Begin);
        int read = _inner.Read(buffer, offset, toRead);
        _position += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        long remaining = _length - _position;
        if (remaining <= 0) return 0;
        int toRead = (int)Math.Min(buffer.Length, remaining);
        _inner.Seek(_offset + _position, SeekOrigin.Begin);
        int read = await _inner.ReadAsync(buffer[..toRead], cancellationToken);
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (target < 0 || target > _length)
            throw new IOException("Position hors limites dans le flux intégré.");

        _position = target;
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

public static class PayloadReader
{
    private static readonly byte[] Magic = "RENAMR01"u8.ToArray();
    private const int TrailerSize = 24; // long offset + long length + 8-byte magic

    public static bool HasEmbeddedPayload(string exePath, out long offset, out long length)
    {
        offset = 0;
        length = 0;
        if (!File.Exists(exePath))
            return false;

        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length < TrailerSize)
            return false;

        Span<byte> trailer = stackalloc byte[TrailerSize];
        fs.Seek(-TrailerSize, SeekOrigin.End);
        fs.ReadExactly(trailer);

        if (!trailer[16..].SequenceEqual(Magic))
            return false;

        offset = BinaryPrimitives.ReadInt64LittleEndian(trailer[..8]);
        length = BinaryPrimitives.ReadInt64LittleEndian(trailer[8..16]);

        return offset > 0 && length > 0 && offset + length + TrailerSize <= fs.Length;
    }

    public static bool HasEmbeddedAiPayload(string exePath)
    {
        if (!HasEmbeddedPayload(exePath, out long offset, out long length))
            return false;

        try
        {
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sub = new SubReadStream(fs, offset, length);
            using var zip = new ZipArchive(sub, ZipArchiveMode.Read);
            return zip.Entries.Any(e => !string.IsNullOrEmpty(e.Name) && e.FullName.StartsWith("ai/", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public static async Task ExtractPayloadAsync(
        string exePath,
        string destinationDir,
        bool includeAiModels,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct)
    {
        if (!HasEmbeddedPayload(exePath, out long offset, out long length))
            throw new InvalidOperationException("Cet installateur ne contient pas d'archive intégrée (utilisez PackSetup).");

        Directory.CreateDirectory(destinationDir);

        await using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, useAsync: true);
        using var sub = new SubReadStream(fs, offset, length);
        using var zip = new ZipArchive(sub, ZipArchiveMode.Read);

        var entries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Where(e => includeAiModels || !e.FullName.StartsWith("ai/", StringComparison.OrdinalIgnoreCase))
            .ToList();

        long totalBytes = Math.Max(1, entries.Sum(e => e.Length));
        long copiedBytes = 0;
        byte[] buffer = new byte[131072];

        string destRootFull = Path.GetFullPath(destinationDir).TrimEnd('\\') + "\\";

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            string relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string targetPath = Path.GetFullPath(Path.Combine(destinationDir, relative));
            if (!targetPath.StartsWith(destRootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Chemin non autorisé dans l'archive : {entry.FullName}");

            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            await using var entryStream = entry.Open();
            await using var outStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, useAsync: true);

            int lastPct = -1;
            while (true)
            {
                int read = await entryStream.ReadAsync(buffer, ct);
                if (read == 0) break;

                await outStream.WriteAsync(buffer.AsMemory(0, read), ct);
                copiedBytes += read;

                int pct = (int)Math.Clamp(copiedBytes * 100 / totalBytes, 0, 100);
                if (pct != lastPct)
                {
                    lastPct = pct;
                    double doneMb = copiedBytes / (1024.0 * 1024.0);
                    double totalMb = totalBytes / (1024.0 * 1024.0);
                    progress?.Report((pct, $"Installation : {entry.Name} ({doneMb:0}/{totalMb:0} Mo — {pct}%)"));
                }
            }
        }
    }
}
