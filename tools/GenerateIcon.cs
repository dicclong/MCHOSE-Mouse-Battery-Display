using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class IconArt
{
    private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

    private static Bitmap Resize(Image source, int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var attributes = new ImageAttributes())
        {
            graphics.Clear(Color.Transparent);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(source, new Rectangle(0, 0, size, size),
                0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
        }
        // Suppress stray translucent pixels beyond the approved tile's rounded boundary.
        // Use distance in a 256-unit reference canvas so the mask scales with every ICO entry.
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double px = (x + 0.5) * 256.0 / size;
                double py = (y + 0.5) * 256.0 / size;
                double dx = Math.Max(Math.Abs(px - 128) - 48, 0);
                double dy = Math.Max(Math.Abs(py - 128) - 48, 0);
                double distance = Math.Sqrt(dx * dx + dy * dy) - 72;
                double opacity = Math.Max(0, Math.Min(1, 0.5 - distance * size / 256.0));
                Color pixel = bitmap.GetPixel(x, y);
                int alpha = (int)Math.Round(pixel.A * opacity);
                if (alpha != pixel.A)
                    bitmap.SetPixel(x, y, Color.FromArgb(alpha, pixel.R, pixel.G, pixel.B));
            }
        }

        return bitmap;
    }

    private static int Main(string[] args)
    {
        if (args.Length < 2 || args.Length > 3)
        {
            Console.Error.WriteLine("Usage: GenerateIcon.exe source.png output.ico [preview.png]");
            return 1;
        }

        var images = new List<byte[]>();
        using (var source = Image.FromFile(args[0]))
        {
            if (source.Width != source.Height)
                throw new ArgumentException("The approved icon image must be square.");

            foreach (int size in Sizes)
            {
                using (var bitmap = Resize(source, size))
                using (var memory = new MemoryStream())
                {
                    bitmap.Save(memory, ImageFormat.Png);
                    images.Add(memory.ToArray());
                    if (size == 256 && args.Length == 3)
                        bitmap.Save(args[2], ImageFormat.Png);
                }
            }
        }

        using (var writer = new BinaryWriter(File.Create(args[1])))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)Sizes.Length);
            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                byte size = (byte)(Sizes[i] % 256);
                writer.Write(size);
                writer.Write(size);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(images[i].Length);
                writer.Write(offset);
                offset += images[i].Length;
            }

            foreach (byte[] image in images)
                writer.Write(image);
        }

        return 0;
    }
}
