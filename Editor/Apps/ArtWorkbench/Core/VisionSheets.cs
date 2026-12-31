using System;
using System.Collections.Generic;
using UnityEngine;

namespace Framework.XYEditor.ArtWorkbench
{
    public static class VisionSheets
    {
        public const int PerPage = 12;
        const int Columns = 3, CardWidth = 512, CardHeight = 256, Padding = 8, Header = 40;
        const int CellWidth = CardWidth + 2 * Padding, CellHeight = CardHeight + Header + 2 * Padding;

        static readonly Color32 Background = new Color32(15, 21, 28, 255);
        static readonly Color32 Outline = new Color32(65, 84, 99, 255);
        static readonly Color32 Bar = new Color32(35, 49, 62, 255);
        static readonly Color32 Ink = new Color32(166, 255, 226, 255);

        static readonly byte[,] Digits =
        {
            {14,17,17,17,17,17,14}, {4,12,4,4,4,4,14},
            {14,17,1,2,4,8,31},     {30,1,1,14,1,1,30},
            {2,6,10,18,31,2,2},     {31,16,16,30,1,1,30},
            {14,16,16,30,17,17,14}, {31,1,2,4,8,8,8},
            {14,17,17,14,17,17,14}, {14,17,17,15,1,1,14}
        };

        public static byte[][] Build(IList<Texture2D> cards, byte[] sceneScreenshot = null)
        {
            if (cards == null) throw new ArgumentNullException(nameof(cards));
            if (cards.Count < 1 || cards.Count > 120)
                throw new ArgumentOutOfRangeException(nameof(cards), "需要 1 至 120 张素材缩略图。");
            for (int i = 0; i < cards.Count; ++i)
            {
                var card = cards[i];
                if (!card || !card.isReadable || card.width != CardWidth || card.height != CardHeight)
                    throw new ArgumentException($"第 {i + 1} 张缩略图必须是可读的 512×256 纹理。", nameof(cards));
            }

            int sheetCount = (cards.Count + PerPage - 1) / PerPage;
            bool hasScene = sceneScreenshot != null && sceneScreenshot.Length > 64;
            int maxSheets = hasScene ? 9 : 10;
            if (sheetCount > maxSheets) sheetCount = maxSheets;

            var pages = new List<byte[]>(sheetCount + (hasScene ? 1 : 0));
            if (hasScene) pages.Add(sceneScreenshot);

            Texture2D sheet = null;
            Color32[] pixels = null;
            try
            {
                for (int p = 0; p < sheetCount; ++p)
                {
                    int first = p * PerPage, count = Math.Min(cards.Count - first, PerPage);
                    int rows = (count + Columns - 1) / Columns;
                    int width = Math.Min(count, Columns) * CellWidth, height = rows * CellHeight;
                    if (!sheet || sheet.width != width || sheet.height != height)
                    {
                        if (sheet) UnityEngine.Object.DestroyImmediate(sheet);
                        sheet = new Texture2D(width, height, TextureFormat.RGBA32, false, false)
                        { hideFlags = HideFlags.HideAndDontSave };
                        pixels = new Color32[width * height];
                    }
                    Fill(pixels, width, 0, 0, width, height, Background);
                    for (int i = 0; i < count; ++i)
                    {
                        int x = (i % Columns) * CellWidth + Padding;
                        int y = (rows - 1 - i / Columns) * CellHeight + Padding;
                        Fill(pixels, width, x - 1, y - 1, CardWidth + 2, CardHeight + Header + 2, Outline);
                        Fill(pixels, width, x, y + CardHeight, CardWidth, Header, Bar);
                        int id = first + i + 1;
                        int baseline = y + CardHeight + 6;
                        DrawDigit(pixels, width, x + 14, baseline, id / 100);
                        DrawDigit(pixels, width, x + 40, baseline, id / 10 % 10);
                        DrawDigit(pixels, width, x + 66, baseline, id % 10);

                        Color32[] src = cards[first + i].GetPixels32(0);
                        for (int line = 0; line < CardHeight; ++line)
                            Array.Copy(src, line * CardWidth, pixels, (y + line) * width + x, CardWidth);
                    }
                    sheet.SetPixels32(pixels);
                    var png = sheet.EncodeToPNG();
                    if (png == null || png.Length == 0)
                        throw new InvalidOperationException($"第 {p + 1} 页图版编码失败。");
                    pages.Add(png);
                }
                return pages.ToArray();
            }
            finally
            {
                if (sheet) UnityEngine.Object.DestroyImmediate(sheet);
            }
        }

        static void DrawDigit(Color32[] pixels, int width, int x, int y, int digit)
        {
            for (int row = 0; row < 7; ++row)
                for (int col = 0; col < 5; ++col)
                    if ((Digits[digit, row] & (16 >> col)) != 0)
                        Fill(pixels, width, x + col * 4, y + (6 - row) * 4, 4, 4, Ink);
        }

        static void Fill(Color32[] pixels, int width, int x, int y, int w, int h, Color32 color)
        {
            for (int j = y; j < y + h; ++j)
            {
                int start = j * width + x;
                for (int i = start; i < start + w; ++i) pixels[i] = color;
            }
        }
    }
}
