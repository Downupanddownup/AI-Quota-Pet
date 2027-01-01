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

        private bool _snapActive;
        private Point _snapFrom;
        private Point _snapTo;
        private string _snapTargetCorner = "right";
        private DateTime _snapStartedUtc;
        private readonly Timer _snapTimer;

        public event Action<int, int> FreePositionCommitted;
        public event Action<string> DockModeCommitted;
        public event Action<Point> MenuRequested;
        public event Action DisplayConfigurationChanged;
        public event Action SnapFinished;

        public Func<string, Point> DockTargetResolver { get; set; }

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
            _snapTimer = new Timer { Interval = 15 };
            _snapTimer.Tick += OnSnapTimerTick;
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
            if (_bitmap == null || local.X < 0 || local.Y < 0 || local.X >= _bitmap.Width || local.Y >= _bitmap.Height) return false;
            int w = _bitmap.Width;
            int idx = local.Y * w + local.X;
            if (idx < 0 || idx >= _alphaMap.Length) return false;
            return _alphaMap[idx] > 18;
        }

        public int RenderCount { get; private set; }

        /// <summary>The live HWND rectangle. WinForms caches Bounds/Width/Height and does not update them
        /// after UpdateLayeredWindow, so geometry-sensitive code must use this value.</summary>
        public Rectangle ActualScreenBounds
        {
            get
            {
                if (IsDisposed || !IsHandleCreated) return Bounds;
                Win32Native.RECT rc;
                if (Win32Native.GetWindowRect(Handle, out rc))
                    return Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom);
                return Bounds;
            }
        }

        public void RenderFrame(Action<IDrawSurface> drawAction)
        {
            if (IsDisposed || !IsHandleCreated || Width <= 0 || Height <= 0) return;
            Rectangle actual = ActualScreenBounds;
            if (actual.Width <= 0 || actual.Height <= 0) return;
            EnsureBuffers(actual.Width, actual.Height);
            _surface.Clear();
            drawAction(_surface);
            _layerRenderer.PushAt(_bitmap, Handle, actual);
            RebuildAlphaMap();
            RenderCount++;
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

        public void ReassertTopmost()
        {
            if (IsHandleCreated && !IsDisposed) TopmostGuard.ReassertTopmostNoActivate(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ReassertTopmost();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) ReassertTopmost();
        }

        public void ApplyDesktopLayout(int sizePx, int logicalWidth, int logicalHeight, string dockMode, int? freeX, int? freeY)
        {
            int h = sizePx < 240 ? 240 : sizePx;
            int w = (int)Math.Round(h * (double)logicalWidth / Math.Max(1, logicalHeight));

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x, y;
            if (dockMode == "left")
            {
                var p = DockSnap.GetDockCornerPosition("left", w, h, wa);
                x = p.X; y = p.Y;
            }
            else if (dockMode == "none")
            {
                x = freeX.HasValue ? freeX.Value : wa.Right - w - 8;
                y = freeY.HasValue ? freeY.Value : wa.Bottom - h - 4;
                Rectangle curWa = Screen.FromRectangle(new Rectangle(x, y, w, h)).WorkingArea;
                var p = DockSnap.ResolveFreeDropPosition(x, y, w, h, curWa);
                x = p.X; y = p.Y;
            }
            else
            {
                var p = DockSnap.GetDockCornerPosition("right", w, h, wa);
                x = p.X; y = p.Y;
            }

            ApplyDesktopBounds(w, h, x, y, dockMode);
        }

        public void ApplyDesktopBounds(int w, int h, int x, int y, string dockMode)
        {
            CancelSnap();
            _dockMode = dockMode;
            SetBounds(x, y, w, h);
            ReassertTopmost();
        }

        public void RenderFrameAt(System.Drawing.Rectangle targetScreenRect, string dockMode, Action<IDrawSurface> drawAction)
        {
            TryRenderFrameAt(targetScreenRect, dockMode, drawAction, null);
        }

        // Draw the complete replacement off screen first. Keep the transparent interval
        // independent of image loading, provider latency and the application's visibility.
        internal bool TryRenderFrameAt(Rectangle targetScreenRect, string dockMode,
            Action<IDrawSurface> drawAction, Func<bool> stillCurrent)
        {
            if (IsDisposed || !IsHandleCreated || targetScreenRect.Width <= 0 || targetScreenRect.Height <= 0) return false;
            _dockMode = dockMode;
            EnsureBuffers(targetScreenRect.Width, targetScreenRect.Height);
            _surface.Clear();
            drawAction(_surface);
            if (stillCurrent != null)
            {
                if (!stillCurrent()) return false;
                if (!_layerRenderer.ClearAt(Handle, ActualScreenBounds))
                    throw new InvalidOperationException("Failed to clear the previous role");
            }
            // SetBounds must run while the HWND still has a different rectangle: WinForms updates
            // its managed bounds from the resulting WM_WINDOWPOSCHANGED. Calling it after
            // UpdateLayeredWindow is a no-op because the native rect is already the target.
            if (Bounds != targetScreenRect)
                SetBounds(targetScreenRect.X, targetScreenRect.Y, targetScreenRect.Width, targetScreenRect.Height, BoundsSpecified.All);
            if (!_layerRenderer.PushAt(_bitmap, Handle, targetScreenRect))
                throw new InvalidOperationException("Failed to present the target role");
            RebuildAlphaMap();
            return true;
        }

        public bool IsSnapping { get { return _snapActive; } }

        private void CancelSnap()
        {
            _snapActive = false;
            if (_snapTimer != null) _snapTimer.Stop();
        }

        private void MovePositionOnly(int x, int y)
        {
            if (IsHandleCreated && !IsDisposed)
                Win32Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, Win32Native.SWP_NOSIZE | Win32Native.SWP_NOZORDER | Win32Native.SWP_NOACTIVATE);
            else
                Location = new Point(x, y);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                CancelSnap();
                _dragging = true;
                _dragCursorOffset = new Point(e.X, e.Y);
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging)
            {
                Point screenCursor = PointToScreen(new Point(e.X, e.Y));
                MovePositionOnly(screenCursor.X - _dragCursorOffset.X, screenCursor.Y - _dragCursorOffset.Y);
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
                    var p = DockSnap.ResolveFreeDropPosition(Left, Top, Width, Height, curWa);
                    MovePositionOnly(p.X, p.Y);
                    var fh = FreePositionCommitted;
                    if (fh != null) fh(Left, Top);
                    ReassertTopmost();
                }
                else
                {
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    string target = DockSnap.ResolveDropTarget(_dockMode, Left, Top, Width, Height, wa);
                    _dockMode = target;
                    var resolver = DockTargetResolver;
                    Point targetPos = resolver != null ? resolver(target) : DockSnap.GetDockCornerPosition(target, Width, Height, wa);
                    BeginSmoothSnap(target, targetPos);
                }
            }
            else if (e.Button == MouseButtons.Right)
            {
                var mh = MenuRequested;
                if (mh != null) mh(PointToScreen(e.Location));
            }
        }

        private void BeginSmoothSnap(string targetCorner, Point targetPos)
        {
            _snapTargetCorner = targetCorner;
            _snapFrom = new Point(Left, Top);
            _snapTo = targetPos;
            _snapStartedUtc = DateTime.UtcNow;
            _snapActive = true;

            // Notify Core first while IsSnapping is already true so reentrant layout callbacks skip mid-snap jumps.
            var dh = DockModeCommitted;
            if (dh != null) dh(targetCorner);

            if (Math.Abs(_snapFrom.X - _snapTo.X) < 1 && Math.Abs(_snapFrom.Y - _snapTo.Y) < 1)
            {
                CompleteSnap();
                return;
            }
            _snapTimer.Stop();
            _snapTimer.Start();
        }

        private void OnSnapTimerTick(object sender, EventArgs e)
        {
            if (!_snapActive) { _snapTimer.Stop(); return; }
            double elapsedMs = (DateTime.UtcNow - _snapStartedUtc).TotalMilliseconds;
            double t = elapsedMs / 160.0;
            if (t >= 1.0)
            {
                CompleteSnap();
                return;
            }
            var p = DockSnap.InterpolateCubicEaseOut(_snapFrom, _snapTo, t);
            MovePositionOnly(p.X, p.Y);
        }

        private void CompleteSnap()
        {
            _snapTimer.Stop();
            MovePositionOnly(_snapTo.X, _snapTo.Y);
            _snapActive = false;
            ReassertTopmost();
            var sh = SnapFinished;
            if (sh != null) sh();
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
                if (_snapTimer != null) { _snapTimer.Stop(); _snapTimer.Dispose(); }
                if (_surface != null) { _surface.DisposeGraphics(); _surface = null; }
                if (_bitmap != null) { _bitmap.Dispose(); _bitmap = null; }
                _layerRenderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
