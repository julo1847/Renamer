// tools/PackSetup/Program.cs
// C# 12 / .NET 8 / Windows x64 / Offline Setup Overlay Packer

using System.Buffers.Binary;
using System.IO.Compression;

if (args.Length < 4)
{
    Console.Error.WriteLine("Usage: PackSetup <stubSetupExe> <appExe> <aiDir|--light> <outputSetupExe>");
    return 1;
}

string stubExe = Path.GetFullPath(args[0]);
string appExe = Path.GetFullPath(args[1]);
bool lightMode = args[2].Equals("--light", StringComparison.OrdinalIgnoreCase) || args[2] == "-";
string aiDir = lightMode ? string.Empty : Path.GetFullPath(args[2]);
string outExe = Path.GetFullPath(args[3]);

if (!File.Exists(stubExe)) throw new FileNotFoundException("Stub Setup introuvable.", stubExe);
if (!File.Exists(appExe)) throw new FileNotFoundException("Renamer.exe introuvable.", appExe);
if (!lightMode && !Directory.Exists(aiDir)) throw new DirectoryNotFoundException($"Dossier AI introuvable : {aiDir}");

string? outDir = Path.GetDirectoryName(outExe);
if (!string.IsNullOrEmpty(outDir))
    Directory.CreateDirectory(outDir);

string tmpOut = outExe + ".tmp";
if (File.Exists(tmpOut)) File.Delete(tmpOut);

Console.WriteLine($"Copie du stub Setup ({new FileInfo(stubExe).Length / 1048576.0:0.0} Mo)...");
File.Copy(stubExe, tmpOut, overwrite: true);

int entryCount = 0;
long payloadOffset;
long payloadLength;

using (var fs = new FileStream(tmpOut, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 131072))
{
    fs.Seek(0, SeekOrigin.End);
    payloadOffset = fs.Position;

    using (var overlayStream = new ZeroBasedWriteStream(fs, payloadOffset))
    using (var zip = new ZipArchive(overlayStream, ZipArchiveMode.Create, leaveOpen: true))
    {
        AddFileToZip(zip, appExe, "Renamer.exe", CompressionLevel.NoCompression);
        entryCount++;

        if (!lightMode)
        {
            foreach (string file in Directory.EnumerateFiles(aiDir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                    continue;

                string rel = Path.GetRelativePath(aiDir, file).Replace('\\', '/');
                var level = name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? CompressionLevel.NoCompression
                    : CompressionLevel.Fastest;

                Console.WriteLine($"Empaquetage ai/{rel} ({new FileInfo(file).Length / 1048576.0:0.0} Mo)...");
                AddFileToZip(zip, file, $"ai/{rel}", level);
                entryCount++;
            }
        }
    }

    fs.Seek(0, SeekOrigin.End);
    payloadLength = fs.Position - payloadOffset;

    Span<byte> trailer = stackalloc byte[24];
    BinaryPrimitives.WriteInt64LittleEndian(trailer[..8], payloadOffset);
    BinaryPrimitives.WriteInt64LittleEndian(trailer[8..16], payloadLength);
    "RENAMR01"u8.CopyTo(trailer[16..]);
    fs.Write(trailer);
}

File.Move(tmpOut, outExe, overwrite: true);
Console.WriteLine($"OK : {outExe} ({new FileInfo(outExe).Length / 1048576.0:0.0} Mo, {entryCount} fichiers empaquetés)");
return 0;

static void AddFileToZip(ZipArchive zip, string sourceFile, string entryName, CompressionLevel level)
{
    var entry = zip.CreateEntry(entryName, level);
    using var entryStream = entry.Open();
    using var src = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, 131072);
    src.CopyTo(entryStream, 131072);
}

internal sealed class ZeroBasedWriteStream : Stream
{
    private readonly Stream _inner;
    private readonly long _baseOffset;

    public ZeroBasedWriteStream(Stream inner, long baseOffset)
    {
        _inner = inner;
        _baseOffset = baseOffset;
        _inner.Seek(_baseOffset, SeekOrigin.Begin);
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => Math.Max(0, _inner.Length - _baseOffset);

    public override long Position
    {
        get => _inner.Position - _baseOffset;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override void Flush() => _inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => _baseOffset + offset,
            SeekOrigin.Current => _inner.Position + offset,
            SeekOrigin.End => _inner.Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (target < _baseOffset)
            throw new IOException("Position avant le début du payload ZIP.");

        return _inner.Seek(target, SeekOrigin.Begin) - _baseOffset;
    }

    public override void SetLength(long value) => _inner.SetLength(_baseOffset + value);
}
