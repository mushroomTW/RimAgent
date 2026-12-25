using System;
using System.Globalization;
using System.Linq;

namespace RimAgent.Game;

public sealed class MapShotLayout
{
    /// <summary>圖片長邊上限，與送模型前的縮圖上限一致。</summary>
    public const int MaxEdge = 1280;

    /// <summary>每格像素上限：小範圍放到這麼大已足夠看清，再大只是浪費 token。</summary>
    public const int MaxPixelsPerCell = 32;

    /// <summary>格線間距至少要有這麼多像素，標籤才放得下、線也不會密到蓋住地圖。</summary>
    private const int MinGridSpacingPixels = 36;

    private static readonly int[] GridSteps = [5, 10, 25, 50, 100];

    /// <summary>逐格標籤之間至少留這麼多像素，數字才不會連在一起。</summary>
    private const int MinLabelGapPixels = 4;

    private MapShotLayout(CellRectSpec rect, int pixelsPerCell, int gridStep, int leftMargin, int rightMargin, int bottomMargin, int topMargin)
    {
        Rect = rect;
        PixelsPerCell = pixelsPerCell;
        GridStep = gridStep;
        LeftMargin = leftMargin;
        RightMargin = rightMargin;
        BottomMargin = bottomMargin;
        TopMargin = topMargin;
    }

    public CellRectSpec Rect { get; }
    public int CellsWide => Rect.MaxX - Rect.MinX + 1;
    public int CellsHigh => Rect.MaxZ - Rect.MinZ + 1;
    public int PixelsPerCell { get; }
    public int GridStep { get; }
    /// <summary>放得下時逐格標座標：只有每 5 格一條線時，模型讀圖常差一格。</summary>
    public int LabelStep => PixelsPerCell >= LabelWidth + MinLabelGapPixels ? 1 : GridStep;
    private int LabelWidth => DigitFont.TextWidth(Math.Max(Rect.MaxX, 0).ToString(CultureInfo.InvariantCulture));
    public int LeftMargin { get; }
    public int RightMargin { get; }
    public int BottomMargin { get; }
    public int TopMargin { get; }
    public int MapWidthPx => CellsWide * PixelsPerCell;
    public int MapHeightPx => CellsHigh * PixelsPerCell;
    public int ImageWidth => LeftMargin + MapWidthPx + RightMargin;
    public int ImageHeight => BottomMargin + MapHeightPx + TopMargin;

    /// <summary>逐格標籤時線框住格子；否則線穿過標示的那一格正中央，畫在格緣時模型常把座標少讀一格。</summary>
    internal int LineOffset => LabelStep == 1 ? 0 : PixelsPerCell / 2;

    public static MapShotLayout For(CellRectSpec rect)
    {
        int left = DigitFont.TextWidth(Math.Max(rect.MaxZ, 0).ToString(CultureInfo.InvariantCulture)) + 2 * DigitFont.Padding;
        int bottom = DigitFont.GlyphHeight + 2 * DigitFont.Padding;

        int cellsWide = rect.MaxX - rect.MinX + 1;
        int cellsHigh = rect.MaxZ - rect.MinZ + 1;
        int byWidth = (MaxEdge - 2 * left) / cellsWide;
        int byHeight = (MaxEdge - 2 * bottom) / cellsHigh;
        int ppc = Math.Clamp(Math.Min(byWidth, byHeight), 1, MaxPixelsPerCell);

        int step = GridSteps.FirstOrDefault(candidate => candidate * ppc >= MinGridSpacingPixels, GridSteps[GridSteps.Length - 1]);
        return new MapShotLayout(rect, ppc, step, left, left, bottom, bottom);
    }
}

/// <summary>
/// 把渲染好的地圖像素加上座標格線與邊緣數字標籤。像素為 RGBA32、第 0 列在最下面（Unity 貼圖慣例），
/// 所以圖上 z 越大越靠上，正好是北方朝上。
/// </summary>
public static class MapShotOverlay
{
    private static readonly byte[] Background = [28, 28, 28];
    private static readonly byte[] LineColor = [255, 225, 0];
    private static readonly byte[] LabelColor = [255, 255, 255];

    /// <summary>格線與地圖混色的比例（0-255）；太實會蓋住格子內容，太淡在雪地上看不到。</summary>
    private const int LineAlpha = 150;
    private const int CellLineAlpha = 50;

    private const int TickLength = 3;

    public static byte[] Compose(byte[] mapPixels, MapShotLayout layout)
    {
        ArgumentNullException.ThrowIfNull(mapPixels);
        ArgumentNullException.ThrowIfNull(layout);
        int mapW = layout.MapWidthPx;
        int mapH = layout.MapHeightPx;
        if (mapPixels.Length != mapW * mapH * 4) throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"expected {mapW}x{mapH} RGBA pixels"), nameof(mapPixels));

        int width = layout.ImageWidth;
        int height = layout.ImageHeight;
        var image = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++) Set(image, i * 4, Background, 255);

        for (int y = 0; y < mapH; y++)
        {
            int src = y * mapW * 4;
            int dst = ((layout.BottomMargin + y) * width + layout.LeftMargin) * 4;
            Buffer.BlockCopy(mapPixels, src, image, dst, mapW * 4);
            for (int x = 0; x < mapW; x++) image[dst + x * 4 + 3] = 255;
        }

        DrawVerticalGridLines(image, layout);
        DrawHorizontalGridLines(image, layout);
        return image;
    }

    private static void DrawVerticalGridLines(byte[] image, MapShotLayout layout)
    {
        int width = layout.ImageWidth;
        int height = layout.ImageHeight;
        int mapH = layout.MapHeightPx;
        CellRectSpec rect = layout.Rect;
        int ppc = layout.PixelsPerCell;
        int step = layout.LabelStep;

        for (int cx = FirstMultiple(rect.MinX, step); cx <= rect.MaxX; cx += step)
        {
            int cellX = layout.LeftMargin + (cx - rect.MinX) * ppc;
            int px = cellX + layout.LineOffset;
            for (int y = 0; y < mapH; y++) Blend(image, width, px, layout.BottomMargin + y, LineColor, cx % layout.GridStep == 0 ? LineAlpha : CellLineAlpha);
            for (int t = 1; t <= TickLength; t++)
            {
                Blend(image, width, px, layout.BottomMargin - t, LineColor, 255);
                Blend(image, width, px, layout.BottomMargin + mapH - 1 + t, LineColor, 255);
            }
            string label = cx.ToString(CultureInfo.InvariantCulture);
            int labelX = cellX + (ppc - DigitFont.TextWidth(label)) / 2;
            DigitFont.Draw(image, width, height, label, labelX, layout.BottomMargin - DigitFont.Padding - DigitFont.GlyphHeight, LabelColor);
            DigitFont.Draw(image, width, height, label, labelX, layout.BottomMargin + mapH + DigitFont.Padding, LabelColor);
        }
    }

    private static void DrawHorizontalGridLines(byte[] image, MapShotLayout layout)
    {
        int width = layout.ImageWidth;
        int height = layout.ImageHeight;
        int mapW = layout.MapWidthPx;
        CellRectSpec rect = layout.Rect;
        int ppc = layout.PixelsPerCell;
        int step = layout.LabelStep;

        for (int cz = FirstMultiple(rect.MinZ, step); cz <= rect.MaxZ; cz += step)
        {
            int cellY = layout.BottomMargin + (cz - rect.MinZ) * ppc;
            int py = cellY + layout.LineOffset;
            for (int x = 0; x < mapW; x++) Blend(image, width, layout.LeftMargin + x, py, LineColor, cz % layout.GridStep == 0 ? LineAlpha : CellLineAlpha);
            for (int t = 1; t <= TickLength; t++)
            {
                Blend(image, width, layout.LeftMargin - t, py, LineColor, 255);
                Blend(image, width, layout.LeftMargin + mapW - 1 + t, py, LineColor, 255);
            }
            string label = cz.ToString(CultureInfo.InvariantCulture);
            int labelY = cellY + (ppc - DigitFont.GlyphHeight) / 2;
            DigitFont.Draw(image, width, height, label, layout.LeftMargin - DigitFont.Padding - DigitFont.TextWidth(label), labelY, LabelColor);
            DigitFont.Draw(image, width, height, label, layout.LeftMargin + mapW + DigitFont.Padding, labelY, LabelColor);
        }
    }

    private static int FirstMultiple(int min, int step)
    {
        int r = min % step;
        return r == 0 ? min : min + (step - r);
    }

    private static void Blend(byte[] image, int width, int x, int y, byte[] color, int alpha)
    {
        if (x < 0 || y < 0 || x >= width) return;
        int i = (y * width + x) * 4;
        if (i + 3 >= image.Length) return;
        for (int c = 0; c < 3; c++) image[i + c] = (byte)((color[c] * alpha + image[i + c] * (255 - alpha)) / 255);
        image[i + 3] = 255;
    }

    internal static void Set(byte[] image, int i, byte[] color, byte alpha)
    {
        image[i] = color[0];
        image[i + 1] = color[1];
        image[i + 2] = color[2];
        image[i + 3] = alpha;
    }
}

internal static class DigitFont
{
    public const int Scale = 2;
    public const int GlyphWidth = 3 * Scale;
    public const int GlyphHeight = 5 * Scale;
    public const int Gap = Scale;
    public const int Padding = 3;

    // 每個數字 5 列（由上而下），每列 3 位元（最高位在左）。
    private static readonly int[][] Glyphs =
    [
        [7, 5, 5, 5, 7], [2, 6, 2, 2, 7], [7, 1, 7, 4, 7], [7, 1, 7, 1, 7], [5, 5, 7, 1, 1],
        [7, 4, 7, 1, 7], [7, 4, 7, 5, 7], [7, 1, 1, 1, 1], [7, 5, 7, 5, 7], [7, 5, 7, 1, 7]
    ];

    public static int TextWidth(string text) => text.Length * GlyphWidth + Math.Max(0, text.Length - 1) * Gap;

    public static void Draw(byte[] image, int width, int height, string text, int x, int y, byte[] color)
    {
        for (int n = 0; n < text.Length; n++)
        {
            int digit = text[n] - '0';
            if (digit < 0 || digit > 9) continue;
            int gx = x + n * (GlyphWidth + Gap);
            DrawDigit(image, width, height, digit, gx, y, color);
        }
    }

    private static void DrawDigit(byte[] image, int width, int height, int digit, int gx, int y, byte[] color)
    {
        for (int row = 0; row < 5; row++)
        {
            int bits = Glyphs[digit][row];
            for (int col = 0; col < 3; col++)
            {
                if ((bits & (4 >> col)) == 0) continue;
                for (int sy = 0; sy < Scale; sy++)
                {
                    for (int sx = 0; sx < Scale; sx++)
                    {
                        DrawPixel(image, width, height, gx + col * Scale + sx, y + (4 - row) * Scale + sy, color);
                    }
                }
            }
        }
    }

    private static void DrawPixel(byte[] image, int width, int height, int px, int py, byte[] color)
    {
        if (px < 0 || py < 0 || px >= width || py >= height) return;
        MapShotOverlay.Set(image, (py * width + px) * 4, color, 255);
    }
}
