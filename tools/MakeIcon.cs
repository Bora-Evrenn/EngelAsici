using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

/// <summary>
/// EngelAsici simgesini üretir (harici araç gerekmez).
/// Kullanım: makeicon.exe <app.ico> [onizleme.png]
/// Çizim kodu src\Logo.cs ile ortaktır.
/// </summary>
internal static class MakeIcon
{
    private static readonly int[] Sizes = new int[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    private static void Main(string[] args)
    {
        string outPath = args.Length > 0 ? args[0] : "app.ico";

        List<byte[]> pngs = new List<byte[]>();
        foreach (int size in Sizes)
        {
            using (Bitmap bmp = EngelAsici.Logo.Render(size))
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                pngs.Add(ms.ToArray());
            }
        }

        using (FileStream fs = File.Create(outPath))
        using (BinaryWriter w = new BinaryWriter(fs))
        {
            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)Sizes.Length);

            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                w.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                w.Write((byte)0);
                w.Write((byte)0);
                w.Write((ushort)1);
                w.Write((ushort)32);
                w.Write(pngs[i].Length);
                w.Write(offset);
                offset += pngs[i].Length;
            }

            foreach (byte[] png in pngs) w.Write(png);
        }

        if (args.Length > 1)
        {
            using (Bitmap preview = EngelAsici.Logo.Render(256))
                preview.Save(args[1], ImageFormat.Png);
        }

        Console.WriteLine("Simge yazildi: " + outPath);
    }
}
