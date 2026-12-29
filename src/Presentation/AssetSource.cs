using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Presentation
{
    public sealed class AssetSource : IAssetSource
    {
        private readonly string _root;

        public AssetSource(string assetsRoot)
        {
            _root = Path.GetFullPath(assetsRoot);
        }

        public string Root { get { return _root; } }

        public string ResolvePath(string relativePath)
        {
            if (string.IsNullOrEmpty(relativePath)) throw new ArgumentNullException("relativePath");
            if (Path.IsPathRooted(relativePath)) throw new UnauthorizedAccessException("Absolute asset path is not allowed");
            string full = Path.GetFullPath(Path.Combine(_root, relativePath));
            string rootWithSep = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) && !string.Equals(full, _root, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Asset path escapes assets root");
            return full;
        }

        public Image LoadImage(string relativePath)
        {
            string path = ResolvePath(relativePath);
            byte[] bytes = File.ReadAllBytes(path);
            using (var ms = new MemoryStream(bytes))
            using (var tmp = Image.FromStream(ms, true))
            {
                var bmp = new Bitmap(tmp.Width, tmp.Height, PixelFormat.Format32bppArgb);
                bmp.SetResolution(tmp.HorizontalResolution > 0 ? tmp.HorizontalResolution : 96, tmp.VerticalResolution > 0 ? tmp.VerticalResolution : 96);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(tmp, 0, 0);
                }
                return bmp;
            }
        }

        public string ReadText(string relativePath)
        {
            return File.ReadAllText(ResolvePath(relativePath), Encoding.UTF8);
        }
    }
}
