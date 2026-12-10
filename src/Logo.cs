using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace EngelAsici
{
    /// <summary>
    /// Uygulama logosu: kalkan + kırık çizgi. Hem pencere ikonu hem arayüz logosu
    /// buradan üretilir (harici görsel dosyası gerekmez).
    /// </summary>
    public static class Logo
    {
        public static Bitmap Render(int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                Rectangle rect = new Rectangle(0, 0, size, size);
                int radius = Math.Max(2, (int)(size * 0.22f));

                using (GraphicsPath bg = RoundedRect(rect, radius))
                using (LinearGradientBrush brush = new LinearGradientBrush(
                           new Rectangle(0, 0, size, size + 1),
                           Color.FromArgb(72, 141, 255),
                           Color.FromArgb(23, 68, 190),
                           60f))
                {
                    g.FillPath(brush, bg);
                }

                float w = size;
                float padX = w * 0.235f;
                float topY = w * 0.185f;
                float midY = w * 0.565f;
                float bottomY = w * 0.855f;

                PointF[] shield = new PointF[]
                {
                    new PointF(w * 0.5f, topY),
                    new PointF(w - padX, topY + w * 0.105f),
                    new PointF(w - padX, midY),
                    new PointF(w * 0.5f, bottomY),
                    new PointF(padX, midY),
                    new PointF(padX, topY + w * 0.105f)
                };

                using (SolidBrush white = new SolidBrush(Color.White))
                    g.FillPolygon(white, shield);

                float penWidth = Math.Max(1.4f, w * 0.085f);
                using (Pen pen = new Pen(Color.FromArgb(37, 99, 235), penWidth))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, w * 0.315f, w * 0.615f, w * 0.545f, w * 0.405f);
                    g.DrawLine(pen, w * 0.455f, w * 0.595f, w * 0.690f, w * 0.375f);
                }
            }

            return bmp;
        }

        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;

            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d - 1, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d - 1, r.Bottom - d - 1, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d - 1, d, d, 90, 90);
            path.CloseFigure();

            return path;
        }
    }
}
