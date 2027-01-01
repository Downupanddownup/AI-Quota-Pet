using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Windows.Forms;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.App
{
    public sealed class PetApplicationContext : ApplicationContext
    {
        private readonly PetCore _core;
        private readonly PetWindow _window;
        private readonly ForegroundMonitor _monitor;
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _menu;
        private readonly ToolTip _hoverTip;
        private readonly Timer _uiTimer;
        private readonly SafeLog _log;
        private IntPtr _lastAppForegroundHwnd = IntPtr.Zero;
        private bool _exiting;
        private DateTime _nextTopmostCheckUtc = DateTime.MinValue;
        private string _displayedAgentId;
        private bool _transitionActive;
        private string _transitionTargetAgentId;
        private readonly Stopwatch _transitionClock = new Stopwatch();
        private Bitmap _transOldBitmap;
        private Rectangle _transOldScreenRect;
        private Rectangle _transTargetRect;
        private Bitmap _transTargetBitmap;
        private DrawSurface _transTargetSurface;
        private Timer _transitionTimer;
        private int _transFrameCount;
        private double _transPrepMs;
        private DateTime _transStartedUtc;
        private double _transFinalDurationMs;
        private bool _transLastCompletedNaturally;
        private string _lastHoverText = "";

        public PetApplicationContext(string settingsDir, bool codexPersistentSession) : this(settingsDir, codexPersistentSession, null, null, true)
        {
        }

        public PetApplicationContext(string settingsDir, bool codexPersistentSession, string assetsDirOverride, IEnumerable<IAgentModule> modulesOverride, bool startForegroundMonitor)
        {
            string dir = !string.IsNullOrEmpty(settingsDir)
                ? settingsDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet");
            _log = new SafeLog(Path.Combine(dir, "logs"));
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            var loadInfo = store.LoadWithInfo();
            var settings = loadInfo.Settings;
            var assets = new AssetSource(!string.IsNullOrEmpty(assetsDirOverride) ? assetsDirOverride : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets"));
            var matcher = new ExactProcessMatcher();
            var modules = modulesOverride != null ? new List<IAgentModule>(modulesOverride)
                : AgentCatalog.CreateModules(settings.LowRemainingPercent, codexPersistentSession, settings.DeepSeekLowBalanceCny, dir);

            _core = new PetCore(modules, matcher, assets, store, loadInfo);
            _core.SafeLogMessage += msg => _log.Write(msg);
            _core.StateChanged += OnCoreStateChanged;
            _core.NoticeRequested += OnCoreNotice;

            _window = new PetWindow();
            _window.MenuRequested += pt => ShowMenu(pt);
            _window.FreePositionCommitted += (x, y) => _core.SaveFreePosition(x, y);
            _window.DockModeCommitted += mode => _core.SetDockMode(mode);
            _window.SnapFinished += delegate { if (!_exiting) ReapplyDesktopLayout(); };
            _window.DockTargetResolver = mode =>
            {
                var r = _core.GetWindowLayout(mode, Screen.PrimaryScreen.WorkingArea);
                return new Point(r.X, r.Y);
            };
            _window.DisplayConfigurationChanged += () => { InterruptRoleTransitionForLayoutChange(); ReapplyDesktopLayout(); };
            _window.FormClosed += (s, e) => { if (!_exiting) ExitApp(); };

            _menu = new ContextMenuStrip();
            _menu.Opening += (s, e) => RebuildMenu();

            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "kimi", "default", "pet.ico");
            Icon icon = SystemIcons.Application;
            try { if (File.Exists(iconPath)) icon = new Icon(iconPath); } catch { }
            _tray = new NotifyIcon { Text = "AI Quota Pet", Icon = icon, Visible = true, ContextMenuStrip = _menu };
            _tray.DoubleClick += (s, e) => _core.RefreshCurrentNow();
            _hoverTip = new ToolTip { AutoPopDelay = 15000, InitialDelay = 500, ReshowDelay = 200, ShowAlways = true, IsBalloon = false };

            _monitor = new ForegroundMonitor(90);
            _monitor.ForegroundSettled += OnForegroundSettled;
            if (startForegroundMonitor)
            {
                _monitor.Start();
                WindowFacts fg = _monitor.ReadCurrentForeground();
                TrackAppForeground(fg);
                var m = matcher.Match(fg, _core.GetEnabledDescriptors());
                _core.StartupSelect(m.Kind == MatchKind.Hit ? m.AgentId : null);
            }
            else
            {
                _core.StartupSelect(null);
            }

            _transitionTimer = new Timer { Interval = 16 };
            _transitionTimer.Tick += (s, e) => { if (_transitionActive) RenderTransitionFrame(); };

            ReapplyDesktopLayout();
            if (_core.ShouldShowWindow) _window.Show();
            SyncWindowVisibility();
            _core.RefreshCurrentNow();

            _uiTimer = new Timer { Interval = 40 };
            _uiTimer.Tick += (s, e) =>
            {
                _core.Tick();
                DateTime nowUtc = DateTime.UtcNow;
                if (nowUtc >= _nextTopmostCheckUtc)
                {
                    _nextTopmostCheckUtc = nowUtc.AddSeconds(1);
                    try
                    {
                        if (_core.ShouldShowWindow && _window.Visible && !_window.IsDragging && !_window.IsSnapping)
                            TopmostGuard.MaintainIfCoveredByNonTopmost(_window.Handle);
                    }
                    catch (Exception ex) { _log.Write("topmost check failed: " + ex.GetType().Name); }
                }
                bool stableOwner = _core.IsPreviewActive || string.Equals(_core.CurrentAgentId, _displayedAgentId, StringComparison.Ordinal);
                if (!_transitionActive && stableOwner && _core.HasActiveAnimation) RenderWindow();
            };
            _uiTimer.Start();
            _log.Write("Pet started. Current=" + (_core.CurrentAgentId ?? "none"));
        }

        public bool IsRoleTransitionActive { get { return _transitionActive; } }
        public string DisplayedRoleForTransition { get { return _transitionActive ? _transitionTargetAgentId : _displayedAgentId; } }
        public double LastTransitionPrepMs { get { return _transPrepMs; } }
        public int LastTransitionFrameCount { get { return _transFrameCount; } }
        public double LastTransitionElapsedMs { get { return _transitionActive ? _transitionClock.Elapsed.TotalMilliseconds : _transFinalDurationMs; } }
        public bool LastTransitionCompletedNaturally { get { return _transLastCompletedNaturally; } }

        public void InterruptRoleTransitionForLayoutChange()
        {
            if (_transitionActive) HandOffInterruptedTransition();
        }

        private void StartOrRetargetTransition(string targetAgent)
        {
            var sw = Stopwatch.StartNew();
            Bitmap nextOld = _window.CopyLastRenderedBitmap();
            Rectangle nextOldRect = _window.ActualScreenBounds;
            if (nextOld == null)
            {
                if (_transitionActive) HandOffInterruptedTransition();
                else { ReapplyDesktopLayout(); RenderWindow(); }
                return;
            }

            // Close the playback gate before the first fade frame. Intents accepted while the
            // cross-fade runs are retained and timed from zero only after CommitRoleTransition.
            _core.HoldShortActionsForHandoff();
            if (_transitionActive) CleanupTransitionBitmapsOnly();
            _transOldBitmap = nextOld;
            _transOldScreenRect = nextOldRect;
            _transitionTargetAgentId = targetAgent;
            _transTargetRect = _core.GetWindowLayout(_core.DockMode, WorkAreaForMode(_core.DockMode));
            EnsureTransTargetBuffers(_transTargetRect.Width, _transTargetRect.Height);

            _transitionClock.Restart();
            _transFrameCount = 0;
            _transitionActive = true;
            _transStartedUtc = DateTime.UtcNow;
            _transFinalDurationMs = 0;
            _transLastCompletedNaturally = false;
            _transitionTimer.Start();
            sw.Stop();
            _transPrepMs = sw.Elapsed.TotalMilliseconds;
            RenderTransitionFrame();
        }

        private void EnsureTransTargetBuffers(int w, int h)
        {
            if (_transTargetBitmap != null && _transTargetBitmap.Width == w && _transTargetBitmap.Height == h) return;
            if (_transTargetSurface != null) { _transTargetSurface.Dispose(); _transTargetSurface = null; }
            if (_transTargetBitmap != null) { _transTargetBitmap.Dispose(); _transTargetBitmap = null; }
            _transTargetBitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            _transTargetSurface = new DrawSurface(_transTargetBitmap);
        }

        private void RenderTransitionFrame()
        {
            if (!_transitionActive) return;
            if (_exiting || _core.IsPreviewActive || !_core.ShouldShowWindow || !_window.Visible || _window.IsDragging || _window.IsSnapping)
            {
                AbortTransitionWithoutPlayback();
                return;
            }
            Rectangle targetRect = _core.GetWindowLayout(_core.DockMode, WorkAreaForMode(_core.DockMode));
            if (targetRect != _transTargetRect)
            {
                HandOffInterruptedTransition();
                return;
            }

            double elapsed = _transitionClock.Elapsed.TotalMilliseconds;
            float oldA, newA;
            bool finished;
            RoleCrossFade.Evaluate(elapsed, out oldA, out newA, out finished);

            Rectangle union = RoleCrossFade.ComputeUnion(_transOldScreenRect, targetRect);

            if (newA > 0.001f)
            {
                _transTargetSurface.Clear();
                _core.DrawCurrent(_transTargetSurface);
            }

            Rectangle destOld = RoleCrossFade.LocalDestination(_transOldScreenRect, union);
            Rectangle destNew = RoleCrossFade.LocalDestination(targetRect, union);
            float aOld = oldA, aNew = newA;
            Bitmap oldBmp = _transOldBitmap, newBmp = _transTargetBitmap;

            Action<IDrawSurface> drawComposite = delegate(IDrawSurface ds)
            {
                var g = ds.Graphics;
                var prevMode = g.CompositingMode;
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                if (aOld > 0.001f && oldBmp != null)
                    DrawWithAlpha(g, oldBmp, destOld, aOld);
                if (aNew > 0.001f && newBmp != null)
                    DrawWithAlpha(g, newBmp, destNew, aNew);
                g.CompositingMode = prevMode;
            };
            _window.RenderFrameAt(union, _core.DockMode, drawComposite);
            _transFrameCount++;

            if (finished)
            {
                _transFinalDurationMs = _transitionClock.Elapsed.TotalMilliseconds;
                CommitRoleTransition(targetRect, true);
            }
        }

        private static void DrawWithAlpha(Graphics g, Bitmap bmp, Rectangle dest, float alpha)
        {
            if (alpha <= 0) return;
            using (var ia = new ImageAttributes())
            {
                var cm = new ColorMatrix();
                cm.Matrix33 = alpha;
                ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                g.DrawImage(bmp, dest, 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
            }
        }

        /// <summary>Commit the final role + rectangle, then release queued short actions from 0ms.</summary>
        private void CommitRoleTransition(Rectangle targetRect, bool natural)
        {
            if (!_transitionActive) return;
            _transitionActive = false;
            _transLastCompletedNaturally = natural;
            _window.RenderFrameAt(targetRect, _core.DockMode, delegate(IDrawSurface ds) { _core.DrawCurrent(ds); });
            DisposeTransitionResources();
            _displayedAgentId = _transitionTargetAgentId ?? _core.CurrentAgentId;
            _core.ReleaseShortActionsForHandoff();
            if (_core.HasActiveAnimation && !_exiting && !_core.IsPreviewActive && _core.ShouldShowWindow && _window.Visible &&
                !_window.IsDragging && !_window.IsSnapping)
                RenderWindow();
        }

        /// <summary>A layout conflict cuts the fade short, but still commits the newest role and geometry.</summary>
        private void HandOffInterruptedTransition()
        {
            if (!_transitionActive) return;
            _transitionActive = false;
            DisposeTransitionResources();
            if (!_window.IsDragging && !_window.IsSnapping) ReapplyDesktopLayout();
            else RenderWindow();
            _displayedAgentId = _core.IsPreviewActive ? null : _core.CurrentAgentId;
            _core.ReleaseShortActionsForHandoff();
            if (_core.HasActiveAnimation && !_exiting && !_core.IsPreviewActive && _core.ShouldShowWindow && _window.Visible)
                RenderWindow();
        }

        /// <summary>Hide/preview/drag interruption cancels queued playback; it must not start later.</summary>
        private void AbortTransitionWithoutPlayback()
        {
            if (!_transitionActive) return;
            _transitionActive = false;
            DisposeTransitionResources();
            _core.CancelShortActionsForHandoff();
            if (!_window.IsDragging && !_window.IsSnapping) ReapplyDesktopLayout();
            RenderWindow();
        }

        private void CleanupTransitionBitmapsOnly()
        {
            if (_transTargetSurface != null) { try { _transTargetSurface.Dispose(); } catch { } _transTargetSurface = null; }
            if (_transTargetBitmap != null) { try { _transTargetBitmap.Dispose(); } catch { } _transTargetBitmap = null; }
            if (_transOldBitmap != null) { try { _transOldBitmap.Dispose(); } catch { } _transOldBitmap = null; }
        }

        private void DisposeTransitionResources()
        {
            if (_transitionTimer != null) { try { _transitionTimer.Stop(); } catch { } }
            _transitionClock.Stop();
            CleanupTransitionBitmapsOnly();
        }

        private void OnForegroundSettled(WindowFacts facts)
        {
            TrackAppForeground(facts);
            _core.OnWindowFacts(facts);
            NotifyUi(delegate { SyncWindowVisibility(); });
        }

        private void TrackAppForeground(WindowFacts facts)
        {
            if (facts == null || facts.IsOwnWindow) return;
            string p = (facts.ProcessName ?? "").ToLowerInvariant();
            if (p == "explorer" || p == "searchhost" || p == "startmenuexperiencehost" || p == "shellhost" || p == "shellexperiencehost") return;
            _lastAppForegroundHwnd = facts.Handle;
        }

        private void OnCoreStateChanged()
        {
            NotifyUi(OnStateChangedUi);
        }

        private void NotifyUi(Action action)
        {
            if (_exiting) return;
            try
            {
                if (_window.IsHandleCreated && _window.InvokeRequired) _window.BeginInvoke(action);
                else action();
            }
            catch { }
        }

        private void OnStateChangedUi()
        {
            if (_exiting) return;
                        SyncWindowVisibility();
            string targetRole = (_core.IsPreviewActive || !_core.ShouldShowWindow) ? null : _core.CurrentAgentId;
            if (targetRole == null || _core.IsPreviewActive || _window.IsDragging || _window.IsSnapping || !_window.Visible)
            {
                if (_transitionActive) AbortTransitionWithoutPlayback();
                else { ReapplyDesktopLayoutIfNeeded(); RenderWindow(); }
                return;
            }

            if (_transitionActive)
            {
                if (targetRole != _transitionTargetAgentId) StartOrRetargetTransition(targetRole);
                return;
            }

            if (_displayedAgentId != null && _displayedAgentId != targetRole && _window.Visible)
            {
                StartOrRetargetTransition(targetRole);
                return;
            }

            ReapplyDesktopLayoutIfNeeded();
            RenderWindow();
        }

        private void SyncWindowVisibility()
        {
            bool want = _core.ShouldShowWindow;
            if (want && !_window.Visible) _window.Show();
            else if (!want && _window.Visible) _window.Hide();
            _core.SetWindowVisible(_window.Visible);
        }

        private Rectangle WorkAreaForMode(string dockMode)
        {
            if (dockMode == "none") return Screen.FromRectangle(_window.ActualScreenBounds).WorkingArea;
            return Screen.PrimaryScreen.WorkingArea;
        }

        private void ReapplyDesktopLayoutIfNeeded()
        {
            if (_window.IsDragging || _window.IsSnapping) return;
            var target = _core.GetWindowLayout(_core.DockMode, WorkAreaForMode(_core.DockMode));
            if (_window.ActualScreenBounds != target) ApplyWindowBounds(target);
        }

        private void ReapplyDesktopLayout()
        {
            var target = _core.GetWindowLayout(_core.DockMode, WorkAreaForMode(_core.DockMode));
            ApplyWindowBounds(target);
        }

        private void ApplyWindowBounds(Rectangle target)
        {
            _window.ApplyDesktopBounds(target.Width, target.Height, target.X, target.Y, _core.DockMode);
            RenderWindow();
        }

        private void OnCoreNotice(string message)
        {
            _log.Write("notice: " + message);
            NotifyUi(delegate
            {
                try
                {
                    if (_tray != null)
                    {
                        string text = message.Length > 230 ? message.Substring(0, 230) : message;
                        _tray.ShowBalloonTip(5000, "AI Quota Pet", text, ToolTipIcon.Warning);
                    }
                }
                catch { }
            });
        }

        private void RenderWindow()
        {
            try
            {
                _window.RenderFrame(delegate(IDrawSurface surface) { _core.DrawCurrent(surface); });
                _displayedAgentId = _core.IsPreviewActive ? null : _core.CurrentAgentId;
            }
            catch (Exception ex)
            {
                _log.Write("render failed: " + ex.GetType().Name);
                try
                {
                    _window.RenderFrame(delegate(IDrawSurface surface)
                    {
                        using (var b = new SolidBrush(Color.FromArgb(235, 28, 36, 56)))
                            surface.Graphics.FillRectangle(b, 8, 8, 190, 44);
                        using (var f = new Font("Microsoft YaHei UI", 14, FontStyle.Bold))
                            DrawUtil.TextCenter(surface.Graphics, "显示异常·右键可用", f, Color.White, new RectangleF(8, 8, 190, 44));
                    });
                }
                catch { }
            }
            UpdateHoverTooltip();
        }

        private void UpdateHoverTooltip()
        {
            string text = "";
            try { text = _core.GetAgentUiHoverText() ?? ""; } catch { text = ""; }
            if (string.Equals(text, _lastHoverText, StringComparison.Ordinal)) return;
            _lastHoverText = text;
            try { _hoverTip.SetToolTip(_window, text); } catch { }
        }

        private void ShowMenu(Point screenPt)
        {
            RebuildMenu();
            _menu.Show(screenPt);
        }

        private void RebuildMenu()
        {
            _menu.Items.Clear();
            string current = _core.CurrentAgentId;
            string summary = BuildSummaryText();
            var header = new ToolStripMenuItem(summary) { Enabled = false };
            _menu.Items.Add(header);

            var refresh = new ToolStripMenuItem("立即刷新");
            refresh.Click += (s, e) => _core.RefreshCurrentNow();
            _menu.Items.Add(refresh);
            _menu.Items.Add(new ToolStripSeparator());

            var switchMenu = new ToolStripMenuItem("切换角色");
            foreach (var d in _core.GetAllDescriptors())
            {
                string id = d.Id;
                bool enabled = _core.IsAgentEnabled(id);
                var item = new ToolStripMenuItem(d.DisplayName + (enabled ? "" : "（已关闭）"))
                {
                    Checked = current == id && !string.IsNullOrEmpty(current),
                    Enabled = enabled
                };
                item.Click += (s, e) => _core.SelectManual(id, _lastAppForegroundHwnd);
                switchMenu.DropDownItems.Add(item);
            }
            _menu.Items.Add(switchMenu);

            var skinMenu = new ToolStripMenuItem("当前角色的皮肤");
            bool canSwitchSkin = !string.IsNullOrEmpty(current) && !_core.IsPreviewActive;
            skinMenu.Enabled = canSwitchSkin;
            if (!string.IsNullOrEmpty(current))
            {
                string roleAtOpen = current;
                foreach (var sk in _core.GetSkinMenuItems(roleAtOpen, true))
                {
                    string sid = sk.SkinId;
                    string label = sk.DisplayName + (!sk.IsAvailable ? "（异常，点击重试）" : "");
                    var item = new ToolStripMenuItem(label) { Checked = sk.IsActive, Enabled = canSwitchSkin };
                    item.Click += (s, e) =>
                    {
                        if (_core.CurrentAgentId != roleAtOpen || _core.IsPreviewActive) { RebuildMenu(); return; }
                        _core.SelectSkin(roleAtOpen, sid);
                    };
                    skinMenu.DropDownItems.Add(item);
                }
            }
            if (skinMenu.DropDownItems.Count == 0)
                skinMenu.DropDownItems.Add(new ToolStripMenuItem("无可用皮肤") { Enabled = false });
            _menu.Items.Add(skinMenu);

            var enableMenu = new ToolStripMenuItem("启用 / 关闭角色");
            foreach (var d in _core.GetAllDescriptors())
            {
                string id = d.Id;
                bool tempErr = _core.GetAgentRuntimeDisabledReason(id).Length > 0;
                var item = new ToolStripMenuItem(d.DisplayName + (tempErr ? "（资源异常，点击重试）" : "")) { Checked = _core.IsAgentEnabled(id), Enabled = true };
                item.Click += (s, e) =>
                {
                    bool errNow = _core.GetAgentRuntimeDisabledReason(id).Length > 0;
                    _core.EnableAgent(id, errNow ? true : !_core.IsAgentUserEnabled(id), _monitor.ReadCurrentForeground());
                };
                enableMenu.DropDownItems.Add(item);
            }
            _menu.Items.Add(enableMenu);

            var sizeMenu = new ToolStripMenuItem("尺寸");
            int[] sizes = { 340, 454, 624 };
            foreach (int sz in sizes)
            {
                int val = sz;
                sizeMenu.DropDownItems.Add(new ToolStripMenuItem(sz + " px", null, (s, e) => _core.SetSizePx(val)) { Checked = _core.SizePx == sz });
            }
            if (SizeDialogLogic.IsPreset(_core.SizePx) == false)
            {
                sizeMenu.DropDownItems.Add(new ToolStripMenuItem(SizeDialogLogic.FormatMenuCustomLabel(_core.SizePx), null, (s, e) => OpenCustomSizeDialogFromMenu()) { Checked = true });
            }
            sizeMenu.DropDownItems.Add(new ToolStripSeparator());
            sizeMenu.DropDownItems.Add(new ToolStripMenuItem("自定义…", null, (s, e) => OpenCustomSizeDialogFromMenu()));
            _menu.Items.Add(sizeMenu);

            var posMenu = new ToolStripMenuItem("位置与吸附");
            string dock = _core.DockMode;
            posMenu.DropDownItems.Add(new ToolStripMenuItem("左下角停靠", null, (s, e) => ApplyDockFromMenu("left")) { Checked = dock == "left" });
            posMenu.DropDownItems.Add(new ToolStripMenuItem("右下角停靠", null, (s, e) => ApplyDockFromMenu("right")) { Checked = dock == "right" });
            posMenu.DropDownItems.Add(new ToolStripMenuItem("不吸附（自由位置）", null, (s, e) => ApplyDockFromMenu("none")) { Checked = dock == "none" });
            posMenu.DropDownItems.Add(new ToolStripSeparator());
            var alignMenu = new ToolStripMenuItem("停靠对齐方式");
            string alignMode = _core.DockAlignMode;
            alignMenu.DropDownItems.Add(new ToolStripMenuItem("中心线对齐", null, (s, e) => ApplyDockAlignFromMenu("center")) { Checked = alignMode == "center" });
            alignMenu.DropDownItems.Add(new ToolStripMenuItem("屏幕边缘对齐", null, (s, e) => ApplyDockAlignFromMenu("edge")) { Checked = alignMode == "edge" });
            posMenu.DropDownItems.Add(alignMenu);
            posMenu.DropDownItems.Add(new ToolStripMenuItem("翻转立绘（文字保持正向）", null, (s, e) => _core.SetFlip(!_core.Flip)) { Checked = _core.Flip });
            _menu.Items.Add(posMenu);

            var testMenu = new ToolStripMenuItem(_core.IsPreviewActive ? "演出测试（测试中）" : "演出测试");
            foreach (PreviewMenuItem item in _core.GetPreviewMenuItems())
            {
                if (item == null || string.IsNullOrEmpty(item.ScenarioId)) continue;
                if (item.SeparatorBefore) testMenu.DropDownItems.Add(new ToolStripSeparator());
                string sid = item.ScenarioId;
                testMenu.DropDownItems.Add(new ToolStripMenuItem(item.Label, null, (s, e) => _core.PreviewScenario(sid)));
            }
            testMenu.DropDownItems.Add(new ToolStripSeparator());
            var exitTest = new ToolStripMenuItem("退出测试，恢复真实状态");
            exitTest.Click += (s, e) => _core.ExitPreview();
            testMenu.DropDownItems.Add(exitTest);
            _menu.Items.Add(testMenu);

            _menu.Items.Add(new ToolStripSeparator());
            var quit = new ToolStripMenuItem("退出");
            quit.Click += (s, e) => ExitApp();
            _menu.Items.Add(quit);
        }

        public void OpenCustomSizeDialogFromMenu()
        {
            InterruptRoleTransitionForLayoutChange();
            CustomSizeDialog dlg = CreateCustomSizeDialog();
            try
            {
                using (dlg)
                {
                    dlg.StartPosition = FormStartPosition.Manual;
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    int dx = _window.Left - dlg.Width - 24;
                    if (dx < wa.Left) dx = Math.Min(wa.Right - dlg.Width, _window.Right + 24);
                    int dy = Math.Max(wa.Top, Math.Min(wa.Bottom - dlg.Height, _window.Top));
                    dlg.Location = new Point(dx, dy);
                    DialogResult r = dlg.ShowDialog(_window);
                    if (r == DialogResult.OK)
                        _core.SetSizePx(dlg.CommittedValue);
                    else
                        _core.SetSizePreview(null);
                }
            }
            finally
            {
                _core.SetSizePreview(null);
            }
        }

        public CustomSizeDialog CreateCustomSizeDialog()
        {
            int initial = _core.SizePx;
            return new CustomSizeDialog(initial, delegate
            {
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                return _core.GetMaxAllowedSizePx(wa);
            }, delegate(int basePx) { return _core.GetCurrentWindowHeightForBase(basePx); },
            delegate(int? preview) { _core.SetSizePreview(preview); });
        }

        private void ApplyDockAlignFromMenu(string mode)
        {
            _core.SetDockAlignMode(mode);
            if (!_window.IsSnapping && !_window.IsDragging) ReapplyDesktopLayout();
        }

        private void ApplyDockFromMenu(string mode)
        {
            InterruptRoleTransitionForLayoutChange();
            _core.SetDockMode(mode);
            if (!_window.IsSnapping && !_window.IsDragging) ReapplyDesktopLayout();
        }

        private string BuildSummaryText()
        {
            if (_core.IsPreviewActive) return "当前：测试预览（不影响真实额度）";
            var f = _core.GetFrameSnapshot();
            if (f == null || string.IsNullOrEmpty(f.AgentId)) return "当前：全部角色已关闭（从托盘启用）";
            string moduleSummary = _core.GetAgentUiSummary(f);
            if (!string.IsNullOrEmpty(moduleSummary)) return moduleSummary;
            var l = f.Snapshot.GetMetric("long_used");
            var s = f.Snapshot.GetMetric("short_used");
            string lv = l != null && l.Value.HasValue ? Math.Round(l.Value.Value).ToString() + "%" : "--";
            string sv = s != null && s.Value.HasValue ? Math.Round(s.Value.Value).ToString() + "%" : "--";
            string prefix = f.AgentId == "kimi" ? "Kimi 娘 · 月用 " : "Codex 龙娘 · 周用 ";
            return prefix + lv + " / 5h " + sv + (f.IsStale ? "（旧值）" : "");
        }

        private void ExitApp()
        {
            if (_exiting) return;
            _exiting = true;
            DisposeTransitionResources();
            try { _uiTimer.Stop(); } catch { }
            try { _hoverTip.RemoveAll(); _hoverTip.Dispose(); } catch { }
            _tray.Visible = false;
            _tray.Dispose();
            _monitor.Dispose();
            _core.Dispose();
            _window.Close();
            _window.Dispose();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { DisposeTransitionResources(); } catch { }
                try { _hoverTip.RemoveAll(); _hoverTip.Dispose(); } catch { }
                try { _tray.Visible = false; _tray.Dispose(); } catch { }
                try { _monitor.Dispose(); } catch { }
                try { _core.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
