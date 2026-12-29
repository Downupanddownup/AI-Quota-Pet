using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace AiQuotaPet.Tools.AssetGenerator
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            bool force = args.Length > 0 && Array.IndexOf(args, "--force") >= 0;
            string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".."));
            string placeholder = Path.Combine(root, "assets", "codex", "default", "images", "placeholder.png");
            if (!File.Exists(placeholder) || force)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(placeholder));
                using (Bitmap bmp = DrawPlaceholder()) bmp.Save(placeholder, ImageFormat.Png);
                Console.WriteLine("generated placeholder: " + placeholder);
            }
            else Console.WriteLine("placeholder exists, kept unchanged (pass --force to regenerate placeholder only)");
            return 0;
        }

        private static Bitmap DrawPlaceholder()
        {
            int W = 1200, H = 1100;
            var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

                // Soft ambient halo behind placeholder (non-screenshot, purely vector-drawn original placeholder).
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(210, 40, 780, 700);
                    using (var pgb = new PathGradientBrush(path))
                    {
                        pgb.CenterColor = Color.FromArgb(95, 90, 150, 230);
                        pgb.SurroundColors = new[] { Color.FromArgb(0, 90, 150, 230) };
                        g.FillPath(pgb, path);
                    }
                }

                // Tail arc hint.
                using (var pen = new Pen(Color.FromArgb(170, 196, 212, 242), 34f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawCurve(pen, new[] { new Point(640, 660), new Point(870, 640), new Point(1000, 500), new Point(940, 420), new Point(890, 445) });

                // Twin dragon horns.
                DrawHorn(g, 440, 155, -1);
                DrawHorn(g, 740, 155, 1);

                // Pointed ears.
                using (var earB = new SolidBrush(Color.FromArgb(240, 236, 242, 250)))
                using (var earEdge = new Pen(Color.FromArgb(220, 155, 172, 210), 4f))
                {
                    g.FillPolygon(earB, new[] { new Point(370, 250), new Point(280, 220), new Point(355, 330) });
                    g.DrawPolygon(earEdge, new[] { new Point(370, 250), new Point(280, 220), new Point(355, 330) });
                    g.FillPolygon(earB, new[] { new Point(810, 250), new Point(900, 220), new Point(825, 330) });
                    g.DrawPolygon(earEdge, new[] { new Point(810, 250), new Point(900, 220), new Point(825, 330) });
                }

                // Hair / head silhouette.
                using (var hair = new SolidBrush(Color.FromArgb(238, 232, 238, 248)))
                using (var outline = new Pen(Color.FromArgb(220, 120, 136, 176), 5f))
                {
                    g.FillEllipse(hair, 380, 130, 420, 410);
                    g.DrawEllipse(outline, 380, 130, 420, 410);
                    // Shoulders / body.
                    g.FillPolygon(hair, new[] { new Point(470, 480), new Point(710, 480), new Point(900, 720), new Point(280, 720) });
                    g.DrawPolygon(outline, new[] { new Point(470, 480), new Point(710, 480), new Point(900, 720), new Point(280, 720) });
                }

                // Face features (simple friendly placeholder).
                using (var eyeB = new SolidBrush(Color.FromArgb(255, 125, 112, 170)))
                {
                    g.FillEllipse(eyeB, 485, 305, 34, 44);
                    g.FillEllipse(eyeB, 660, 305, 34, 44);
                }
                using (var mouth = new Pen(Color.FromArgb(255, 135, 120, 150), 4f))
                    g.DrawArc(mouth, 568, 365, 42, 26, 15, 150);

                using (var badge = new SolidBrush(Color.FromArgb(220, 26, 34, 58)))
                using (var badgePen = new Pen(Color.FromArgb(220, 126, 200, 255), 3f))
                {
                    var r = new RectangleF(365, 565, 450, 120);
                    g.FillRectangle(badge, r);
                    using (var gp = new GraphicsPath())
                    {
                        gp.AddRectangle(r);
                        g.ResetClip();
                        using (var f = new Font("Arial", 56, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (var tb = new SolidBrush(Color.FromArgb(245, 235, 245, 255)))
                        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString("Codex", f, tb, new RectangleF(365, 555, 450, 80), sf);
                    }
                    using (var f2 = new Font("Microsoft YaHei UI", 24, FontStyle.Regular, GraphicsUnit.Pixel))
                    using (var tb2 = new SolidBrush(Color.FromArgb(235, 180, 205, 240)))
                    using (var sf2 = new StringFormat { Alignment = StringAlignment.Center })
                        g.DrawString("龙娘占位形象 · 后续由 GPT 替换正式立绘", f2, tb2, new RectangleF(365, 635, 450, 40), sf2);
                }
            }
            return bmp;
        }

        private static void DrawHorn(Graphics g, int x, int y, int dir)
        {
            var pts = dir < 0
                ? new[] { new Point(x, y + 40), new Point(x - 85, y - 85), new Point(x - 15, y - 20), new Point(x + 25, y + 55) }
                : new[] { new Point(x, y + 40), new Point(x + 85, y - 85), new Point(x + 15, y - 20), new Point(x - 25, y + 55) };
            using (var b = new SolidBrush(Color.FromArgb(248, 240, 244, 255)))
            using (var p = new Pen(Color.FromArgb(230, 130, 145, 185), 4f))
            {
                g.FillPolygon(b, pts);
                g.DrawPolygon(p, pts);
            }
        }
    }
}
