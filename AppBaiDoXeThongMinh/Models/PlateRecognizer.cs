using System.Drawing;
using System.Drawing.Imaging;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace AppBaiDoXeThongMinh.Models;

public static class PlateRecognizer
{
    public static async Task<string?> RecognizeAsync(string imagePath)
    {
        OcrEngine? engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"))
                            ?? OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null)
            throw new InvalidOperationException("Máy chưa cài gói ngôn ngữ OCR (en-US).");

        // Lần 1: Thêm viền trắng xung quanh ảnh (khắc phục lỗi chữ quá to so với khung hình)
        string? plate = await RecognizeWithPaddingAsync(engine, imagePath, addPadding: true);
        if (plate != null) return plate;

        // Lần 2: Thử đọc trực tiếp ảnh gốc nếu lần 1 chưa ra
        return await RecognizeWithPaddingAsync(engine, imagePath, addPadding: false);
    }

    private static async Task<string?> RecognizeWithPaddingAsync(OcrEngine engine, string imagePath, bool addPadding)
    {
        using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var srcImage = Image.FromStream(fs);

        int pad = addPadding ? Math.Max(srcImage.Width, srcImage.Height) / 2 : 0;
        int targetW = srcImage.Width + pad * 2;
        int targetH = srcImage.Height + pad * 2;

        // Giới hạn kích thước theo chuẩn của OcrEngine
        double scale = Math.Min(1.0, (double)OcrEngine.MaxImageDimension / Math.Max(targetW, targetH));
        int finalW = Math.Max(1, (int)(targetW * scale));
        int finalH = Math.Max(1, (int)(targetH * scale));
        int drawPadX = (int)(pad * scale);
        int drawPadY = (int)(pad * scale);

        using var canvas = new Bitmap(finalW, finalH, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.White);
            g.DrawImage(srcImage, drawPadX, drawPadY, finalW - drawPadX * 2, finalH - drawPadY * 2);
        }

        using var ms = new MemoryStream();
        canvas.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;

        using IRandomAccessStream randomAccessStream = ms.AsRandomAccessStream();
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(randomAccessStream);
        using SoftwareBitmap bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

        OcrResult result = await engine.RecognizeAsync(bitmap);
        return ExtractPlate(result);
    }

    private static readonly Regex PlatePattern = new(@"(\d{2})([A-Z]{1,2})(\d{4,6})", RegexOptions.Compiled);

    private static string? ExtractPlate(OcrResult result)
    {
        var lines = result.Lines.Select(l => Clean(l.Text)).Where(s => s.Length > 0).ToList();

        var candidates = new List<string> { string.Concat(lines) };
        for (int i = 0; i + 1 < lines.Count; i++)
        {
            candidates.Add(lines[i] + lines[i + 1]);
            candidates.Add(lines[i + 1] + lines[i]);
        }
        candidates.AddRange(lines);

        foreach (string raw in candidates)
        {
            // Thử cả chuỗi gốc lẫn chuỗi đã sửa lỗi nhầm chữ/số (VD: 128116888 -> 12B116888)
            foreach (string text in new[] { raw, NormalizeCandidate(raw) })
            {
                foreach (Match m in PlatePattern.Matches(text))
                {
                    int province = int.Parse(m.Groups[1].Value);
                    if (province < 11 || province > 99) continue;

                    string? plate = Format(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
                    if (plate != null) return plate;
                }
            }
        }
        return null;
    }

    private static string Clean(string text) =>
        Regex.Replace(text.ToUpperInvariant(), @"[^A-Z0-9]", "");

    private static string NormalizeCandidate(string text)
    {
        if (text.Length < 7) return text;
        char[] c = text.ToCharArray();

        // 2 ký tự đầu là mã tỉnh (số)
        c[0] = ToDigit(c[0]);
        c[1] = ToDigit(c[1]);

        // Ký tự thứ 3 là seri (chữ cái: B, D, X, H...)
        c[2] = ToLetter(c[2]);

        // Các ký tự từ vị trí thứ 4 trở đi (nếu là biển 8-9 ký tự) là số
        for (int i = 4; i < c.Length; i++)
            c[i] = ToDigit(c[i]);

        return new string(c);
    }

    private static char ToDigit(char ch) => ch switch
    {
        'O' or 'D' or 'Q' => '0',
        'I' or 'L' => '1',
        'Z' => '2',
        'S' => '5',
        'G' => '6',
        'B' => '8',
        _ => ch
    };

    private static char ToLetter(char ch) => ch switch
    {
        '0' => 'D',
        '1' => 'I',
        '2' => 'Z',
        '5' => 'S',
        '6' => 'G',
        '8' => 'B',
        _ => ch
    };

    private static string? Format(string province, string letters, string digits) => digits.Length switch
    {
        6 => $"{province}{letters}{digits[0]}-{digits.Substring(1, 3)}.{digits.Substring(4, 2)}",
        5 => $"{province}{letters}-{digits.Substring(0, 3)}.{digits.Substring(3, 2)}",
        4 => $"{province}{letters}-{digits}",
        _ => null
    };
}
