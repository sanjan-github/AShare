using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AShare.Windows;

/// <summary>
/// Minimal ISO/IEC 18004 Byte-mode QR code generator (Versions 1-10, ECC Level M).
/// </summary>
internal static class QrCodeGenerator
{
    private static readonly int[] DataCodewordsM = [0, 16, 28, 44, 64, 86, 108, 124, 154, 182, 216];
    private static readonly int[] EcPerBlockM = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26];
    private static readonly int[] BlocksM = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5];
    private static readonly int[][] AlignmentCenters =
    [
        [], [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34],
        [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]
    ];

    public static BitmapSource Render(string text, int pixelsPerModule = 4)
    {
        var modules = Encode(text);
        var size = modules.GetLength(0);
        var quiet = 2;
        var imgSize = (size + quiet * 2) * pixelsPerModule;
        var pixels = new byte[imgSize * imgSize];

        for (var y = 0; y < imgSize; y++)
        {
            var my = y / pixelsPerModule - quiet;
            for (var x = 0; x < imgSize; x++)
            {
                var mx = x / pixelsPerModule - quiet;
                var dark = mx >= 0 && mx < size && my >= 0 && my < size && modules[my, mx];
                pixels[y * imgSize + x] = dark ? (byte)0x12 : (byte)0xFF;
            }
        }

        var bitmap = BitmapSource.Create(
            imgSize,
            imgSize,
            96,
            96,
            PixelFormats.Gray8,
            null,
            pixels,
            imgSize);
        bitmap.Freeze();
        return bitmap;
    }

    private static bool[,] Encode(string text)
    {
        var utf8 = Encoding.UTF8.GetBytes(text);
        var version = 0;
        for (var v = 1; v <= 10; v++)
        {
            var headerBits = v <= 9 ? 12 : 20;
            if (headerBits + utf8.Length * 8 <= DataCodewordsM[v] * 8)
            {
                version = v;
                break;
            }
        }

        if (version == 0)
        {
            throw new ArgumentException("Pairing payload is too long for QR version 1-10.");
        }

        var dataBytes = BuildDataCodewords(utf8, version);
        var allCodewords = InterleaveWithEcc(dataBytes, version);
        var size = version * 4 + 17;
        var grid = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(grid, isFunction, version, size);
        PlaceDataBits(grid, isFunction, allCodewords, size);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])grid.Clone();
            ApplyMask(candidate, isFunction, mask, size);
            DrawFormatBits(candidate, mask, size);
            var penalty = ScorePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }

        ApplyMask(grid, isFunction, bestMask, size);
        DrawFormatBits(grid, bestMask, size);
        return grid;
    }

    private static byte[] BuildDataCodewords(byte[] utf8, int version)
    {
        var capacity = DataCodewordsM[version];
        var bits = new List<int>(capacity * 8);
        void AddBits(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                bits.Add((value >> i) & 1);
            }
        }

        AddBits(0b0100, 4); // Byte mode
        AddBits(utf8.Length, version <= 9 ? 8 : 16);
        foreach (var b in utf8)
        {
            AddBits(b, 8);
        }

        var remaining = capacity * 8 - bits.Count;
        AddBits(0, Math.Min(4, remaining));
        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        var bytes = new byte[capacity];
        for (var i = 0; i < bits.Count / 8; i++)
        {
            byte val = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                val = (byte)((val << 1) | bits[i * 8 + bit]);
            }
            bytes[i] = val;
        }

        var pad = new byte[] { 0xEC, 0x11 };
        for (int i = bits.Count / 8, p = 0; i < capacity; i++, p++)
        {
            bytes[i] = pad[p & 1];
        }

        return bytes;
    }

    private static byte[] InterleaveWithEcc(byte[] data, int version)
    {
        var numBlocks = BlocksM[version];
        var ecLen = EcPerBlockM[version];
        var shortLen = data.Length / numBlocks;
        var numLong = data.Length % numBlocks;
        var numShort = numBlocks - numLong;

        var dataBlocks = new byte[numBlocks][];
        var ecBlocks = new byte[numBlocks][];
        var divisor = ReedSolomonDivisor(ecLen);

        var offset = 0;
        for (var i = 0; i < numBlocks; i++)
        {
            var len = shortLen + (i >= numShort ? 1 : 0);
            dataBlocks[i] = new byte[len];
            Array.Copy(data, offset, dataBlocks[i], 0, len);
            offset += len;
            ecBlocks[i] = ReedSolomonRemainder(dataBlocks[i], divisor);
        }

        var result = new List<byte>(data.Length + numBlocks * ecLen);
        var maxDataLen = shortLen + (numLong > 0 ? 1 : 0);
        for (var i = 0; i < maxDataLen; i++)
        {
            for (var b = 0; b < numBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                {
                    result.Add(dataBlocks[b][i]);
                }
            }
        }

        for (var i = 0; i < ecLen; i++)
        {
            for (var b = 0; b < numBlocks; b++)
            {
                result.Add(ecBlocks[b][i]);
            }
        }

        return result.ToArray();
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = MultiplyGf(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }
            root = MultiplyGf(root, 0x02);
        }
        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < divisor.Length; i++)
            {
                result[i] ^= MultiplyGf(divisor[i], factor);
            }
        }
        return result;
    }

    private static byte MultiplyGf(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    private static void DrawFunctionPatterns(bool[,] grid, bool[,] isFn, int version, int size)
    {
        for (var i = 0; i < size; i++)
        {
            SetFn(grid, isFn, 6, i, i % 2 == 0);
            SetFn(grid, isFn, i, 6, i % 2 == 0);
        }

        DrawFinder(grid, isFn, 0, 0, size);
        DrawFinder(grid, isFn, size - 7, 0, size);
        DrawFinder(grid, isFn, 0, size - 7, size);

        var centers = AlignmentCenters[version];
        foreach (var cy in centers)
        {
            foreach (var cx in centers)
            {
                if ((cx <= 8 && cy <= 8) || (cx <= 8 && cy >= size - 9) || (cx >= size - 9 && cy <= 8))
                {
                    continue;
                }

                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        var dark = Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1;
                        SetFn(grid, isFn, cx + dx, cy + dy, dark);
                    }
                }
            }
        }

        for (var i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                SetFn(grid, isFn, 8, i, false);
                SetFn(grid, isFn, i, 8, false);
            }
        }
        for (var i = 0; i < 8; i++)
        {
            SetFn(grid, isFn, size - 1 - i, 8, false);
            SetFn(grid, isFn, 8, size - 1 - i, i == 7);
        }

        if (version >= 7)
        {
            var rem = version;
            for (var i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            }
            var bits = (version << 12) | rem;
            for (var i = 0; i < 18; i++)
            {
                var dark = ((bits >> i) & 1) != 0;
                var a = size - 11 + i % 3;
                var b = i / 3;
                SetFn(grid, isFn, a, b, dark);
                SetFn(grid, isFn, b, a, dark);
            }
        }
    }

    private static void DrawFinder(bool[,] grid, bool[,] isFn, int x, int y, int size)
    {
        for (var dy = -1; dy <= 7; dy++)
        {
            for (var dx = -1; dx <= 7; dx++)
            {
                var px = x + dx;
                var py = y + dy;
                if (px < 0 || px >= size || py < 0 || py >= size) continue;
                var dist = Math.Max(Math.Abs(dx - 3), Math.Abs(dy - 3));
                SetFn(grid, isFn, px, py, dist != 2 && dist <= 3);
            }
        }
    }

    private static void SetFn(bool[,] grid, bool[,] isFn, int x, int y, bool dark)
    {
        grid[y, x] = dark;
        isFn[y, x] = true;
    }

    private static void PlaceDataBits(bool[,] grid, bool[,] isFn, byte[] data, int size)
    {
        var bitIndex = 0;
        var totalBits = data.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (!isFn[y, x] && bitIndex < totalBits)
                    {
                        grid[y, x] = ((data[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        bitIndex++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] grid, bool[,] isFn, int mask, int size)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (isFn[y, x]) continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                };
                if (invert) grid[y, x] = !grid[y, x];
            }
        }
    }

    private static void DrawFormatBits(bool[,] grid, int mask, int size)
    {
        // ECC Level M = 00
        var data = (0 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }
        var bits = ((data << 10) | rem) ^ 0x5412;

        for (var i = 0; i <= 5; i++) grid[i, 8] = ((bits >> i) & 1) != 0;
        grid[7, 8] = ((bits >> 6) & 1) != 0;
        grid[8, 8] = ((bits >> 7) & 1) != 0;
        grid[8, 7] = ((bits >> 8) & 1) != 0;
        for (var i = 9; i < 15; i++) grid[8, 14 - i] = ((bits >> i) & 1) != 0;

        for (var i = 0; i < 8; i++) grid[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        for (var i = 8; i < 15; i++) grid[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
    }

    private static int ScorePenalty(bool[,] grid, int size)
    {
        var penalty = 0;
        for (var y = 0; y < size; y++)
        {
            var run = 1;
            for (var x = 1; x < size; x++)
            {
                if (grid[y, x] == grid[y, x - 1])
                {
                    run++;
                    if (run == 5) penalty += 3;
                    else if (run > 5) penalty++;
                }
                else run = 1;
            }
        }

        for (var x = 0; x < size; x++)
        {
            var run = 1;
            for (var y = 1; y < size; y++)
            {
                if (grid[y, x] == grid[y - 1, x])
                {
                    run++;
                    if (run == 5) penalty += 3;
                    else if (run > 5) penalty++;
                }
                else run = 1;
            }
        }

        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = grid[y, x];
                if (c == grid[y, x + 1] && c == grid[y + 1, x] && c == grid[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        return penalty;
    }
}
