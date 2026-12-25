// SPDX-License-Identifier: AGPL-3.0-only
// M7.0 offline fixture. Input is a trusted, local test PNG, never a network response.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

static class Preview {
    // Leave room for base64, two copies of result metadata and the history envelope.
    internal const int MaxBytes = 36 * 1024;
    static byte[] Fit(Image source) {
        int longest = Math.Max(source.Width, source.Height);
        for (int edge = Math.Min(longest, 512); edge > 0; edge = edge * 3 / 4) {
            int w = Math.Max(1, (int)Math.Round((double)source.Width * edge / longest));
            int h = Math.Max(1, (int)Math.Round((double)source.Height * edge / longest));
            using (var image = new Bitmap(w, h, PixelFormat.Format32bppArgb))
            using (var output = new MemoryStream()) {
                using (var graphics = Graphics.FromImage(image))
                using (var attributes = new ImageAttributes()) {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.DrawImage(source, new Rectangle(0, 0, w, h),
                        0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                }
                image.Save(output, ImageFormat.Png);
                if (output.Length <= MaxBytes) return output.ToArray();
            }
        }
        throw new InvalidDataException("Preview exceeds budget");
    }

    static void Main(string[] args) {
        foreach (var file in args) {
            using (var source = Image.FromFile(file))
            using (var output = new FileStream(file + ".preview", FileMode.CreateNew, FileAccess.Write)) {
                byte[] png = Fit(source);
                output.Write(png, 0, png.Length);
            }
        }
    }
}
