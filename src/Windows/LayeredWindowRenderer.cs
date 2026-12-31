using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AiQuotaPet.Windows
{
    internal sealed unsafe class LayeredWindowRenderer : IDisposable
    {
        private IntPtr _screenDc;
        private IntPtr _memDc;
        private IntPtr _dib;
        private IntPtr _oldObj;
        private IntPtr _dibBits;
        private int _dibW, _dibH;

        public bool Push(Bitmap bitmap, IntPtr hwnd) { return PushInternal(bitmap, hwnd, null); }
        public bool PushAt(Bitmap bitmap, IntPtr hwnd, System.Drawing.Rectangle dst) { return PushInternal(bitmap, hwnd, dst); }

        private bool PushInternal(Bitmap bitmap, IntPtr hwnd, System.Drawing.Rectangle? dstOverride)
        {
            if (bitmap == null || hwnd == IntPtr.Zero) return false;
            int w = bitmap.Width, h = bitmap.Height;
            EnsureDib(w, h);
            if (_memDc == IntPtr.Zero || _dib == IntPtr.Zero || _dibBits == IntPtr.Zero) return false;

            byte* dstBase = (byte*)_dibBits;
            BitmapData bd = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int srcStride = bd.Stride;
                int dstStride = w * 4;
                byte* srcBase = (byte*)bd.Scan0;
                for (int y = 0; y < h; y++)
                {
                    byte* src = srcBase + y * srcStride;
                    byte* dst = dstBase + y * dstStride;
                    for (int x = 0; x < w; x++)
                    {
                        byte a = src[x * 4 + 3];
                        if (a == 0)
                        {
                            dst[x * 4] = 0; dst[x * 4 + 1] = 0; dst[x * 4 + 2] = 0; dst[x * 4 + 3] = 0;
                        }
                        else if (a == 255)
                        {
                            dst[x * 4] = src[x * 4];
                            dst[x * 4 + 1] = src[x * 4 + 1];
                            dst[x * 4 + 2] = src[x * 4 + 2];
                            dst[x * 4 + 3] = 255;
                        }
                        else
                        {
                            dst[x * 4] = (byte)((src[x * 4] * a + 127) / 255);
                            dst[x * 4 + 1] = (byte)((src[x * 4 + 1] * a + 127) / 255);
                            dst[x * 4 + 2] = (byte)((src[x * 4 + 2] * a + 127) / 255);
                            dst[x * 4 + 3] = a;
                        }
                    }
                }
            }
            finally { bitmap.UnlockBits(bd); }

            var dstPt = new Win32Native.POINT(0, 0);
            Win32Native.RECT rc;
            Win32Native.GetWindowRect(hwnd, out rc);
            if (dstOverride.HasValue) { dstPt.x = dstOverride.Value.X; dstPt.y = dstOverride.Value.Y; }
            else { dstPt.x = rc.left; dstPt.y = rc.top; }
            var size = new Win32Native.SIZE(w, h);
            var srcPt = new Win32Native.POINT(0, 0);
            var bf = new Win32Native.BLENDFUNCTION { BlendOp = Win32Native.AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = Win32Native.AC_SRC_ALPHA };

            bool ok = Win32Native.UpdateLayeredWindow(hwnd, _screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref bf, Win32Native.ULW_ALPHA);
            return ok;
        }

        private static string WinRectText(IntPtr hwnd)
        {
            Win32Native.RECT r; Win32Native.GetWindowRect(hwnd, out r);
            return r.left + "," + r.top + "," + (r.right - r.left) + "," + (r.bottom - r.top);
        }

        private void EnsureDib(int w, int h)
        {
            if (_dib != IntPtr.Zero && _dibW == w && _dibH == h) return;
            ReleaseDib();

            if (_screenDc == IntPtr.Zero) _screenDc = Win32Native.GetDC(IntPtr.Zero);
            if (_memDc == IntPtr.Zero) _memDc = Win32Native.CreateCompatibleDC(_screenDc);
            if (_memDc == IntPtr.Zero) return;

            var bmi = new Win32Native.BITMAPINFO();
            bmi.bmiHeader.biSize = Marshal.SizeOf(typeof(Win32Native.BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = w;
            bmi.bmiHeader.biHeight = -h; // top-down
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0; // BI_RGB

            IntPtr bits;
            _dib = Win32Native.CreateDIBSection(_memDc, ref bmi, 0, out bits, IntPtr.Zero, 0);
            _dibBits = bits;
            _dibW = w; _dibH = h;
            if (_dib != IntPtr.Zero) _oldObj = Win32Native.SelectObject(_memDc, _dib);
        }

        private void ReleaseDib()
        {
            if (_memDc != IntPtr.Zero && _oldObj != IntPtr.Zero)
            {
                Win32Native.SelectObject(_memDc, _oldObj);
                _oldObj = IntPtr.Zero;
            }
            if (_dib != IntPtr.Zero) { Win32Native.DeleteObject(_dib); _dib = IntPtr.Zero; }
            _dibBits = IntPtr.Zero;
        }

        public void Dispose()
        {
            ReleaseDib();
            if (_memDc != IntPtr.Zero) { Win32Native.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
            if (_screenDc != IntPtr.Zero) { Win32Native.ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
        }
    }
}
