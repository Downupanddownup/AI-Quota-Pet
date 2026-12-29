using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;

namespace AiQuotaPet.Windows
{
    public sealed class PetWindow : Form
    {
        private readonly LayeredWindowRenderer _layerRenderer = new LayeredWindowRenderer();
        private Bitmap _bitmap;
        private DrawSurface _surface;
        private byte[] _alphaMap = new byte[0];
        private string _dockMode = "right";

        private bool _dragging;
        private Point _dragCursorOffset;
        private Point _dragStartCursor;

        public event Action<int, int> FreePositionCommitted;
        public event Action<string> DockModeCommitted;
        public event Action<Point> MenuRequested;
        public event Action DisplayConfigurationChanged;

        public PetWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            Text = "AI Quota Pet";
            Width = 454;
            Height = 454;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Win32Native.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)Win32Native.MA_NOACTIVATE;
                return;
            }
            if (m.Msg == Win32Native.WM_NCHITTEST)
            {
                Point screenPt = new Point((int)(m.LParam.ToInt64() & 0xFFFF), (int)((m.LParam.ToInt64() >> 16) & 0xFFFF));
                if (screenPt.X > 32767) screenPt.X -= 65536;
                if (screenPt.Y > 32767) screenPt.Y -= 65536;
                Point local = PointToClient(screenPt);
                if (IsHitSolid(local)) { m.Result = (IntPtr)Win32Native.HTCLIENT; return; }
                m.Result = (IntPtr)Win32Native.HTTRANSPARENT;
                return;
            }
            if (m.Msg == Win32Native.WM_DISPLAYCHANGE)
            {
                base.WndProc(ref m);
                var h = DisplayConfigurationChanged;
                if (h != null) h();
                return;
            }
            base.WndProc(ref m);
        }

        private bool IsHitSolid(Point local)
        {
            if (_bitmap == null || local.X < 0 || local.Y < 0 || local.X >= Width || local.Y >= Height) return false;
            int w = _bitmap.Width;
            int idx = local.Y * w + local.X;
            if (idx < 0 || idx >= _alphaMap.Length) return false;
            return _alphaMap[idx] > 18;
        }

        public void RenderFrame(Action<IDrawSurface> drawAction)
        {
            if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
            EnsureBuffers(Width, Height);
            _surface.Clear();
            drawAction(_surface);
            _layerRenderer.Push(_bitmap, Handle);
            RebuildAlphaMap();
        }

        private void EnsureBuffers(int w, int h)
        {
            if (_bitmap != null && _bitmap.Width == w && _bitmap.Height == h) return;
            if (_surface != null) _surface.DisposeGraphics();
            if (_bitmap != null) _bitmap.Dispose();
            _bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            _surface = new DrawSurface(_bitmap);
            _alphaMap = new byte[w * h];
        }

        private unsafe void RebuildAlphaMap()
        {
            if (_bitmap == null) return;
            int w = _bitmap.Width, h = _bitmap.Height;
            if (_alphaMap.Length != w * h) _alphaMap = new byte[w * h];
            BitmapData bd = _bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte* basePtr = (byte*)bd.Scan0;
                for (int y = 0; y < h; y++)
                {
                    byte* row = basePtr + y * bd.Stride;
                    int rowBase = y * w;
                    for (int x = 0; x < w; x++) _alphaMap[rowBase + x] = row[x * 4 + 3];
                }
            }
            finally { _bitmap.UnlockBits(bd); }
        }

        public void ApplyDesktopLayout(int sizePx, int logicalWidth, int logicalHeight, string dockMode, int? freeX, int? freeY)
        {
            _dockMode = dockMode;
            int h = sizePx < 240 ? 240 : sizePx;
            int w = (int)Math.Round(h * (double)logicalWidth / Math.Max(1, logicalHeight));

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x, y;
            if (dockMode == "left")
            {
                x = wa.Left + 8;
                y = wa.Bottom - h - 4;
            }
            else if (dockMode == "none")
            {
                x = freeX.HasValue ? freeX.Value : wa.Right - w - 8;
                y = freeY.HasValue ? freeY.Value : wa.Bottom - h - 4;
                Rectangle curWa = Screen.FromRectangle(new Rectangle(x, y, w, h)).WorkingArea;
                x = Clamp(x, curWa.Left, curWa.Right - w);
                y = Clamp(y, curWa.Top, curWa.Bottom - h);
            }
            else
            {
                x = wa.Right - w - 8;
                y = wa.Bottom - h - 4;
            }

            SetBounds(x, y, w, h);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _dragStartCursor = Cursor.Position;
                _dragCursorOffset = new Point(e.X, e.Y);
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Point cur = Cursor.Position;
                Location = new Point(cur.X - _dragCursorOffset.X, cur.Y - _dragCursorOffset.Y);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _dragging)
            {
                _dragging = false;
                Capture = false;
                if (_dockMode == "none")
                {
                    Rectangle curWa = Screen.FromRectangle(Bounds).WorkingArea;
                    int nx = Clamp(Left, curWa.Left, curWa.Right - Width);
                    int ny = Clamp(Top, curWa.Top, curWa.Bottom - Height);
                    Location = new Point(nx, ny);
                    var fh = FreePositionCommitted;
                    if (fh != null) fh(Left, Top);
                }
                else
                {
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    Point center = new Point(Left + Width / 2, Top + Height / 2);
                    string target = center.X < wa.Left + wa.Width / 2 ? "left" : "right";
                    var dh = DockModeCommitted;
                    if (dh != null) dh(target);
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                var mh = MenuRequested;
                if (mh != null) mh(PointToScreen(e.Location));
            }
        }

        private static int Clamp(int v, int min, int max)
        {
            if (max < min) return min;
            return v < min ? min : (v > max ? max : v);
        }

        public bool IsDragging { get { return _dragging; } }

        public void CaptureToFile(string path, Color background)
        {
            using (var outBmp = new Bitmap(_bitmap.Width, _bitmap.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(outBmp))
                {
                    if (background.A < 255) g.Clear(Color.FromArgb(255, 24, 30, 46));
                    else g.Clear(background);
                    g.DrawImage(_bitmap, 0, 0, _bitmap.Width, _bitmap.Height);
                }
                outBmp.Save(path, ImageFormat.Png);
            }
        }

        public Bitmap CopyLastRenderedBitmap()
        {
            return _bitmap != null ? (Bitmap)_bitmap.Clone() : null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_surface != null) { _surface.DisposeGraphics(); _surface = null; }
                if (_bitmap != null) { _bitmap.Dispose(); _bitmap = null; }
                _layerRenderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
