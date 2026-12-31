using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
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
        private readonly Timer _uiTimer;
        private readonly SafeLog _log;
        private IntPtr _lastAppForegroundHwnd = IntPtr.Zero;
        private bool _exiting;
        private DateTime _nextTopmostCheckUtc = DateTime.MinValue;

        public PetApplicationContext(string settingsDir, bool codexPersistentSession)
        {
            string dir = !string.IsNullOrEmpty(settingsDir)
                ? settingsDir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet");
            _log = new SafeLog(Path.Combine(dir, "logs"));
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            var loadInfo = store.LoadWithInfo();
            var settings = loadInfo.Settings;
            var assets = new AssetSource(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets"));
            var matcher = new ExactProcessMatcher();
            var modules = AgentCatalog.CreateModules(settings.LowRemainingPercent, codexPersistentSession);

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
            _window.DisplayConfigurationChanged += () => ReapplyDesktopLayout();
            _window.FormClosed += (s, e) => { if (!_exiting) ExitApp(); };

            _menu = new ContextMenuStrip();
            _menu.Opening += (s, e) => RebuildMenu();

            string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "kimi", "default", "pet.ico");
            Icon icon = SystemIcons.Application;
            try { if (File.Exists(iconPath)) icon = new Icon(iconPath); } catch { }
            _tray = new NotifyIcon { Text = "AI Quota Pet", Icon = icon, Visible = true, ContextMenuStrip = _menu };
            _tray.DoubleClick += (s, e) => _core.RefreshCurrentNow();

            _monitor = new ForegroundMonitor(90);
            _monitor.ForegroundSettled += OnForegroundSettled;
            _monitor.Start();

            WindowFacts fg = _monitor.ReadCurrentForeground();
            TrackAppForeground(fg);
            var m = matcher.Match(fg, _core.GetEnabledDescriptors());
            _core.StartupSelect(m.Kind == MatchKind.Hit ? m.AgentId : null);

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
                if (_core.HasActiveAnimation) RenderWindow();
            };
            _uiTimer.Start();
            _log.Write("Pet started. Current=" + (_core.CurrentAgentId ?? "none"));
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
            ReapplyDesktopLayoutIfNeeded();
            RenderWindow();
        }

        private void SyncWindowVisibility()
        {
            bool want = _core.ShouldShowWindow;
            if (want && !_window.Visible) _window.Show();
            else if (!want && _window.Visible) _window.Hide();
        }

        private Rectangle WorkAreaForMode(string dockMode)
        {
            if (dockMode == "none") return Screen.FromRectangle(_window.Bounds).WorkingArea;
            return Screen.PrimaryScreen.WorkingArea;
        }

        private void ReapplyDesktopLayoutIfNeeded()
        {
            if (_window.IsDragging || _window.IsSnapping) return;
            var target = _core.GetWindowLayout(_core.DockMode, WorkAreaForMode(_core.DockMode));
            if (_window.Bounds != target) ApplyWindowBounds(target);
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
            AddPreviewItem(testMenu, "预览：常态（停留）", "normal");
            AddPreviewItem(testMenu, "预览：见底（停留，周剩余57%/5h已用98%）", "low");
            AddPreviewItem(testMenu, "预览：耗尽（停留）", "exhausted");
            AddPreviewItem(testMenu, "预览：离线（停留）", "offline");
            AddPreviewItem(testMenu, "预览：入场定格", "enter_freeze");
            AddPreviewItem(testMenu, "播放一次：入场", "enter_play");
            AddPreviewItem(testMenu, "预览：消耗定格（数字先更新）", "consume_freeze");
            AddPreviewItem(testMenu, "播放一次：消耗", "consume_play");
            testMenu.DropDownItems.Add(new ToolStripSeparator());
            AddPreviewItem(testMenu, "场景：入场时已见底", "enter_low");
            AddPreviewItem(testMenu, "场景：连续消耗后耗尽", "consume_to_exhausted");
            AddPreviewItem(testMenu, "场景：离线后恢复", "offline_recover");
            AddPreviewItem(testMenu, "场景：动作打断与收敛（模拟）", "switch_interrupt");
            AddPreviewItem(testMenu, "对照：Kimi 额外钱包面板", "wallet");
            AddPreviewItem(testMenu, "对照：部分读数缺失", "partial_missing");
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

        private void ApplyDockAlignFromMenu(string mode)
        {
            _core.SetDockAlignMode(mode);
            if (!_window.IsSnapping && !_window.IsDragging) ReapplyDesktopLayout();
        }

        private void ApplyDockFromMenu(string mode)
        {
            _core.SetDockMode(mode);
            if (!_window.IsSnapping && !_window.IsDragging) ReapplyDesktopLayout();
        }

        private void AddPreviewItem(ToolStripMenuItem parent, string text, string scenario)
        {
            string id = scenario;
            parent.DropDownItems.Add(new ToolStripMenuItem(text, null, (s, e) => _core.PreviewScenario(id)));
        }

        private string BuildSummaryText()
        {
            if (_core.IsPreviewActive) return "当前：测试预览（不影响真实额度）";
            var f = _core.GetFrameSnapshot();
            if (f == null || string.IsNullOrEmpty(f.AgentId)) return "当前：全部角色已关闭（从托盘启用）";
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
            try { _uiTimer.Stop(); } catch { }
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
                try { _tray.Visible = false; _tray.Dispose(); } catch { }
                try { _monitor.Dispose(); } catch { }
                try { _core.Dispose(); } catch { }
            }
            base.Dispose(disposing);
        }
    }
}
