using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace EngelAsici
{
    /// <summary>Koyu tema paleti ve ortak görsel yardımcılar.</summary>
    internal static class Theme
    {
        public static readonly Color Background = Color.FromArgb(20, 21, 24);
        public static readonly Color Surface = Color.FromArgb(30, 32, 36);
        public static readonly Color SurfaceAlt = Color.FromArgb(41, 44, 49);
        public static readonly Color SurfaceHover = Color.FromArgb(53, 57, 63);
        public static readonly Color Input = Color.FromArgb(24, 26, 29);
        public static readonly Color Border = Color.FromArgb(58, 62, 69);
        public static readonly Color Text = Color.FromArgb(235, 237, 240);
        public static readonly Color Muted = Color.FromArgb(152, 159, 168);
        public static readonly Color Accent = Color.FromArgb(59, 130, 246);
        public static readonly Color AccentDark = Color.FromArgb(37, 99, 235);
        public static readonly Color Good = Color.FromArgb(52, 211, 153);
        public static readonly Color Warn = Color.FromArgb(251, 191, 36);
        public static readonly Color Danger = Color.FromArgb(220, 38, 38);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Pencerenin başlık çubuğunu koyu yapar (Windows 10 1809+ / Windows 11).</summary>
        public static void ApplyDarkTitleBar(Form form)
        {
            try
            {
                int enabled = 1;
                if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, 4) != 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref enabled, 4);
            }
            catch { }
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;

            if (radius <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }

            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Yuvarlatılmış, ince çerçeveli kart paneli.</summary>
        public static Panel MakeCard(int x, int y, int w, int h)
        {
            Panel panel = new Panel();
            panel.Location = new Point(x, y);
            panel.Size = new Size(w, h);
            panel.BackColor = Surface;
            panel.Region = new Region(RoundedRect(new Rectangle(0, 0, w, h), 10));

            panel.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen pen = new Pen(Border))
                using (GraphicsPath path = RoundedRect(new Rectangle(0, 0, w - 1, h - 1), 10))
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    e.Graphics.DrawPath(pen, path);
                }
            };

            return panel;
        }

        public static Button MakeButton(string text, int x, int y, int w, int h, bool primary)
        {
            Button button = new Button();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = primary ? AccentDark : SurfaceHover;
            button.FlatAppearance.MouseDownBackColor = primary ? AccentDark : SurfaceAlt;
            button.BackColor = primary ? Accent : SurfaceAlt;
            button.ForeColor = primary ? Color.White : Text;
            button.Cursor = Cursors.Hand;
            button.UseVisualStyleBackColor = false;
            button.Region = new Region(RoundedRect(new Rectangle(0, 0, w, h), 8));
            button.Font = primary
                ? new Font("Segoe UI", 11f, FontStyle.Bold)
                : new Font("Segoe UI", 9.5f);
            return button;
        }

        public static Label MakeLabel(string text, int x, int y, int w, int h, Font font, Color color)
        {
            Label label = new Label();
            label.Text = text;
            label.Location = new Point(x, y);
            label.Size = new Size(w, h);
            label.Font = font;
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            return label;
        }

        public static void StyleInput(Control control)
        {
            control.BackColor = Input;
            control.ForeColor = Text;
        }
    }
}
