using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MarkWrite.Services;

/// <summary>
/// 导出用的图片压缩：把大图缩到「看图够用」的尺寸，再按 JPEG 质量逐档往下降，
/// 直到塞进目标体积。有透明通道的图保持 PNG（JPEG 会把透明变成黑底）。
/// 只用于导出，不动磁盘上的原图。
/// </summary>
public static class ImageCompress
{
    public sealed record Result(byte[] Bytes, string Ext, int Width, int Height)
    {
        public string Mime => Ext switch
        {
            ".jpg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream",
        };
    }

    /// <summary>读一张图的尺寸（用于 UI 展示，不解码整张）</summary>
    public static (int W, int H) SizeOf(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var frame = BitmapFrame.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch { return (0, 0); }
    }

    /// <summary>
    /// 压缩：先把长边限制到 maxEdge，再用 quality 编码；仍然超 maxBytes 就一步步降质量，
    /// 最低 40；还超就继续缩边长。返回 null 表示压不动（保持原图）。
    /// </summary>
    public static Result? Compress(string path, long maxBytes = 1_500_000, int quality = 85, int maxEdge = 2200)
    {
        try
        {
            var src = Load(path);
            if (src == null) return null;

            var alpha = HasAlpha(src);
            var ext = alpha ? ".png" : ".jpg";

            var scale = 1.0;
            var q = Math.Clamp(quality, 40, 95);

            for (var attempt = 0; attempt < 12; attempt++)
            {
                var bmp = Scale(src, scale, maxEdge);
                var bytes = Encode(bmp, ext, q);
                if (bytes == null) return null;

                if (bytes.Length <= maxBytes)
                    return new Result(bytes, ext, bmp.PixelWidth, bmp.PixelHeight);

                if (!alpha && q > 40) { q -= 8; continue; }   // PNG 没有质量档，只能缩尺寸
                scale *= 0.82;
                if (scale < 0.12) break;
            }

            // 最后一搏：小尺寸 + 低质量
            var last = Scale(src, Math.Max(scale, 0.12), maxEdge);
            var final = Encode(last, ext, alpha ? 90 : 45);
            return final == null ? null : new Result(final, ext, last.PixelWidth, last.PixelHeight);
        }
        catch { return null; }
    }

    /// <summary>
    /// 指定像素尺寸编码一张图（宽高可不等比，就是拉伸；0 表示按原尺寸）。
    /// 「整理图片」的预览和压缩都走这里 —— 用户在界面上直接填宽高。
    /// </summary>
    public static Result? Encode(string path, int targetW, int targetH, int quality = 82)
    {
        try
        {
            var src = Load(path);
            if (src == null) return null;
            var alpha = HasAlpha(src);
            var ext = alpha ? ".png" : ".jpg";
            var w = targetW > 0 ? targetW : src.PixelWidth;
            var h = targetH > 0 ? targetH : src.PixelHeight;
            if (w < 1 || h < 1) return null;

            BitmapSource bmp = src;
            if (w != src.PixelWidth || h != src.PixelHeight)
            {
                var tb = new TransformedBitmap(src,
                    new ScaleTransform((double)w / src.PixelWidth, (double)h / src.PixelHeight));
                tb.Freeze();
                bmp = tb;
            }

            var bytes = Encode(bmp, ext, quality);
            return bytes == null ? null : new Result(bytes, ext, w, h);
        }
        catch { return null; }
    }

    private static BitmapSource? Load(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return BitmapFrame.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }
        catch { return null; }
    }

    private static bool HasAlpha(BitmapSource src)
    {
        try
        {
            if (src.Format == PixelFormats.Bgr24 || src.Format == PixelFormats.Bgr32 ||
                src.Format == PixelFormats.Bgr565 || src.Format == PixelFormats.Gray8)
                return false;
            var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var w = Math.Min(conv.PixelWidth, 240);
            var h = Math.Min(conv.PixelHeight, 240);
            var stepX = Math.Max(1, conv.PixelWidth / w);
            var stepY = Math.Max(1, conv.PixelHeight / h);
            var stride = conv.PixelWidth * 4;
            var buf = new byte[stride];
            for (var y = 0; y < conv.PixelHeight; y += stepY)
            {
                conv.CopyPixels(new System.Windows.Int32Rect(0, y, conv.PixelWidth, 1), buf, stride, 0);
                for (var x = 3; x < buf.Length; x += 4 * stepX)
                    if (buf[x] < 250) return true;
            }
            return false;
        }
        catch { return false; }
    }

    private static BitmapSource Scale(BitmapSource src, double scale, int maxEdge)
    {
        var targetW = Math.Max(1, (int)Math.Round(src.PixelWidth * scale));
        var targetH = Math.Max(1, (int)Math.Round(src.PixelHeight * scale));
        var longest = Math.Max(targetW, targetH);
        if (longest > maxEdge)
        {
            var k = (double)maxEdge / longest;
            targetW = Math.Max(1, (int)Math.Round(targetW * k));
            targetH = Math.Max(1, (int)Math.Round(targetH * k));
        }
        if (targetW == src.PixelWidth && targetH == src.PixelHeight) return src;

        var tb = new TransformedBitmap(src, new ScaleTransform((double)targetW / src.PixelWidth, (double)targetH / src.PixelHeight));
        tb.Freeze();
        return tb;
    }

    private static byte[]? Encode(BitmapSource bmp, string ext, int quality)
    {
        try
        {
            BitmapEncoder enc = ext == ".png"
                ? new PngBitmapEncoder()
                : new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }
}
