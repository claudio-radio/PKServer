using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using PKForge.Domain;

namespace PKServer.Web;

/// <summary>Os ícones de caixa, recortados da folha única do Showdown: mesmo tamanho e estilo em todas as gerações.</summary>
/// <remarks>Só lê o formato da folha que vem no PKForge: PNG RGBA de 8 bits, sem entrelaçamento.</remarks>
public sealed class BoxIcons(string sheetPath)
{
    private const int Pixel = 4;
    private readonly Lazy<(byte[] Pixels, int Width, int Height)> _sheet = new(() => Decode(File.ReadAllBytes(sheetPath)));
    private readonly ConcurrentDictionary<int, byte[]> _cut = new();

    public byte[]? Get(int index)
    {
        if (index < 0) return null;
        var (pixels, width, height) = _sheet.Value;
        var (x, y) = (index % ShowdownCatalog.SheetColumns * ShowdownCatalog.IconWidth, index / ShowdownCatalog.SheetColumns * ShowdownCatalog.IconHeight);
        if (y + ShowdownCatalog.IconHeight > height) return null;
        return _cut.GetOrAdd(index, _ =>
        {
            const int row = ShowdownCatalog.IconWidth * Pixel;
            var raw = new byte[(row + 1) * ShowdownCatalog.IconHeight];
            for (var line = 0; line < ShowdownCatalog.IconHeight; line++)
                pixels.AsSpan(((y + line) * width + x) * Pixel, row).CopyTo(raw.AsSpan(line * (row + 1) + 1));
            return Encode(raw, ShowdownCatalog.IconWidth, ShowdownCatalog.IconHeight);
        });
    }

    private static (byte[], int, int) Decode(byte[] png)
    {
        using var data = new MemoryStream();
        int width = 0, height = 0;
        for (var at = 8; at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            var type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            var body = png.AsSpan(at + 8, length);
            if (type == "IHDR")
            {
                (width, height) = (BinaryPrimitives.ReadInt32BigEndian(body), BinaryPrimitives.ReadInt32BigEndian(body[4..]));
                if (body is not [_, _, _, _, _, _, _, _, 8, 6, 0, 0, 0]) throw new InvalidDataException("A folha de ícones mudou de formato.");
            }
            else if (type == "IDAT") data.Write(body);
            at += length + 12;
        }
        data.Position = 0;
        using var zlib = new ZLibStream(data, CompressionMode.Decompress);
        var row = width * Pixel;
        var pixels = new byte[row * height];
        for (var line = 0; line < height; line++)
        {
            var filter = zlib.ReadByte();
            var now = pixels.AsSpan(line * row, row);
            zlib.ReadExactly(now);
            ReadOnlySpan<byte> up = line == 0 ? new byte[row] : pixels.AsSpan((line - 1) * row, row);
            for (var i = 0; i < row; i++)
            {
                int a = i < Pixel ? 0 : now[i - Pixel], b = up[i], c = i < Pixel ? 0 : up[i - Pixel];
                now[i] += (byte)(filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c), _ => throw new InvalidDataException("Folha de ícones ilegível.") });
            }
        }
        return (pixels, width, height);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static byte[] Encode(byte[] raw, int width, int height)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, true)) zlib.Write(raw);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 6);
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        Chunk("IHDR", header);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return png.ToArray();

        void Chunk(string type, byte[] body)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, body.Length);
            png.Write(number);
            byte[] named = [.. System.Text.Encoding.ASCII.GetBytes(type), .. body];
            png.Write(named);
            var crc = uint.MaxValue;
            foreach (var each in named)
            {
                crc ^= each;
                for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            png.Write(number);
        }
    }
}
