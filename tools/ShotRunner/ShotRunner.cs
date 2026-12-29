using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using AiQuotaPet.App;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tools.ShotRunner
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try { Win32NativeSafe.EnableDpi(); } catch { }
            string outDir = ArgValue(args, "--out", Path.Combine(Directory.GetCurrentDirectory(), "docs", "art-handoff", "screenshots"));
            string assetsDir = ArgValue(args, "--assets", Path.Combine(Directory.GetCurrentDirectory(), "out", "release", "assets"));
            bool live = Array.IndexOf(args, "--live") >= 0;
            Directory.CreateDirectory(outDir);

            string tempSettings = Path.Combine(Path.GetTempPath(), "aiqp-shot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempSettings);
            try
            {
                var store = new SettingsStore(Path.Combine(tempSettings, "settings.json"));
                var assets = new AssetSource(assetsDir);
                var modules = AgentCatalog.CreateModules(10.0, true);
                var core = new PetCore(modules, new ExactProcessMatcher(), assets, store) { AutoRefreshEnabled = false };
                var report = new Dictionary<string, object>();
                var metricsSummary = new List<object>();
                var files = new List<string>();

                foreach (string role in new[] { "kimi", "codex" })
                {
                    string roleDir = Path.Combine(outDir, role);
                    Directory.CreateDirectory(roleDir);

                    // 1. Real live read (when --live): let PetCore run its real pipeline and pump UI messages.
                    if (live)
                    {
                        core.SelectManual(role, IntPtr.Zero);
                        DateTime deadline = DateTime.UtcNow.AddSeconds(35);
                        while (DateTime.UtcNow < deadline)
                        {
                            Application.DoEvents();
                            core.Tick();
                            var f0 = core.GetFrameSnapshot();
                            if (f0 != null && !f0.IsUpdating && (f0.Snapshot.HasUsableMetrics || f0.IsStale)) break;
                            Thread.Sleep(40);
                        }
                        // Wait out entry action so steady state is captured cleanly.
                        DateTime actionEnd = DateTime.UtcNow.AddSeconds(3);
                        while (DateTime.UtcNow < actionEnd && core.HasActiveAnimation)
                        {
                            Application.DoEvents();
                            core.Tick();
                            Thread.Sleep(30);
                        }

                        CharacterFrame lf = core.GetFrameSnapshot();
                        string liveName = "live_" + role + "_454_right.png";
                        string lp = Path.Combine(roleDir, liveName);
                        SaveFrame(core, lp, 454, 1024, true, "right");
                        files.Add(lp);

                        var entry = new Dictionary<string, object>();
                        entry["role"] = role;
                        entry["status"] = lf != null ? lf.Snapshot.Status.ToString() : "null";
                        entry["state"] = lf != null ? lf.State.ToString() : "null";
                        entry["modeKey"] = lf != null ? lf.Snapshot.ModeKey : "";
                        entry["isStale"] = lf != null && lf.IsStale;
                        var list = new List<object>();
                        if (lf != null) foreach (var m in lf.Snapshot.Metrics)
                            list.Add(new Dictionary<string, object> { { "key", m.Key }, { "label", m.Label }, { "value", m.Value }, { "status", m.Status.ToString() } });
                        entry["metrics"] = list;
                        metricsSummary.Add(entry);

                        // Left dock with mirror on for Kimi to verify ring/triangle mapping on both sides.
                        if (role == "kimi")
                        {
                            core.SetDockMode("left");
                            string leftP = Path.Combine(roleDir, "live_kimi_454_left_mirror.png");
                            SaveFrame(core, leftP, 454, 1024, true, "left");
                            files.Add(leftP);
                            core.SetDockMode("right");
                        }
                    }

                    // 2. Five-group representative scenarios (simulated, marked Test).
                    string[][] scenarios =
                    {
                        new[] { "normal", "常态" },
                        new[] { "low", "见底(短周期57/98)" },
                        new[] { "exhausted", "耗尽" },
                        new[] { "offline", "离线" },
                        new[] { "enter_freeze", "入场定格" },
                        new[] { "consume_freeze", "消耗定格" }
                    };
                    var sheetFrames = new List<KeyValuePair<string, Bitmap>>();
                    foreach (var sc in scenarios)
                    {
                        core.PreviewScenario(sc[0]);
                        string fname = "preview_" + sc[0] + "_454_right.png";
                        string full = Path.Combine(roleDir, fname);
                        SaveFrame(core, full, 454, 1024, true, "right");
                        files.Add(full);
                        sheetFrames.Add(new KeyValuePair<string, Bitmap>(sc[1], RenderBitmap(core, 454, true)));
                    }
                    WriteSheet(Path.Combine(outDir, role + "_sheet_5groups_dark_454.png"), "五组表现 454px（深色桌面背景）", sheetFrames, Color.FromArgb(255, 28, 34, 52), 3);
                    WriteSheet(Path.Combine(outDir, role + "_sheet_5groups_light_454.png"), "五组表现 454px（浅色桌面背景）", sheetFrames, Color.FromArgb(255, 236, 239, 244), 3);

                    // 3. Size / dock / mirror / partial / wallet coverage.
                    core.PreviewScenario("stress_57_98");
                    string stressName = "preview_stress_57_98_454_right.png";
                    string stressPath = Path.Combine(roleDir, stressName);
                    SaveFrame(core, stressPath, 454, 1024, true, "right");
                    files.Add(stressPath);

                    var sizeDockShots = new List<KeyValuePair<string, Bitmap>>();
                    foreach (int size in new[] { 340, 454, 624 })
                    {
                        foreach (string dock in new[] { "left", "right" })
                        {
                            core.SetDockMode(dock);
                            string sp = Path.Combine(roleDir, "size_" + size + "_dock_" + dock + ".png");
                            SaveFrame(core, sp, size, 1024, true, dock);
                            files.Add(sp);
                            sizeDockShots.Add(new KeyValuePair<string, Bitmap>(size + "px " + (dock == "left" ? "左下" : "右下"), RenderBitmap(core, size, true)));
                        }
                    }
                    WriteSheet(Path.Combine(outDir, role + "_sheet_sizes_docks.png"), "多尺寸与左右停靠（周剩余57% / 5小时已用98% 对照）", sizeDockShots, Color.FromArgb(255, 32, 38, 56), 2);

                    core.PreviewScenario("partial_missing");
                    string pm = Path.Combine(roleDir, "preview_partial_missing_454_right.png");
                    SaveFrame(core, pm, 454, 1024, true, "right");
                    files.Add(pm);

                    if (role == "kimi")
                    {
                        core.PreviewScenario("wallet");
                        string wp = Path.Combine(roleDir, "preview_wallet_454_right.png");
                        SaveFrame(core, wp, 454, 1024, true, "right");
                        files.Add(wp);
                    }

                    // Free placement & flip check.
                    core.SetDockMode("none");
                    core.PreviewScenario("normal");
                    core.SetFlip(true);
                    string fp = Path.Combine(roleDir, "preview_normal_454_free_flip.png");
                    SaveFrame(core, fp, 454, 1024, true, "none");
                    files.Add(fp);
                    core.SetFlip(false);
                    core.SetDockMode("right");

                    core.ExitPreview();
                    foreach (var kv in sheetFrames) kv.Value.Dispose();
                    foreach (var kv in sizeDockShots) kv.Value.Dispose();
                }

                report["generatedAt"] = DateTime.Now.ToString("o");
                report["assetsDir"] = assetsDir;
                report["live"] = live;
                report["liveMetrics"] = metricsSummary;
                report["fileCount"] = files.Count;
                report["files"] = files;
                File.WriteAllText(Path.Combine(outDir, "shot_report.json"), new JavaScriptSerializer().Serialize(report));

                core.Dispose();
                Console.WriteLine("shot ok: files=" + files.Count + " out=" + outDir);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("shot FAILED: " + ex.GetType().Name + " " + ex.Message);
                return 1;
            }
            finally
            {
                try { Directory.Delete(tempSettings, true); } catch { }
            }
        }

        private static void SaveFrame(PetCore core, string path, int sizePx, int logicalH, bool mirrorPolicyDefault, string dock)
        {
            using (Bitmap bmp = RenderBitmap(core, sizePx, mirrorPolicyDefault))
            {
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private static Bitmap RenderBitmap(PetCore core, int sizePx, bool mirrorPolicyDefault)
        {
            CharacterFrame f = core.GetFrameSnapshot();
            int cw = f != null ? f.CanvasWidth : 1200;
            int ch = f != null ? f.CanvasHeight : 1100;
            int h = sizePx;
            int w = (int)Math.Round(h * (double)cw / ch);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var ds = new DrawSurface(bmp))
            {
                ds.Clear();
                core.DrawCurrent(ds);
                ds.DisposeGraphics();
            }
            return bmp;
        }

        private static void WriteSheet(string path, string title, List<KeyValuePair<string, Bitmap>> tiles, Color bg, int cols)
        {
            if (tiles.Count == 0) return;
            int cellW = 560, cellH = 620, headerH = 64, labelH = 40;
            int rows = (tiles.Count + cols - 1) / cols;
            using (var sheet = new Bitmap(cols * cellW + 24, headerH + rows * cellH + 24, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(sheet))
            {
                g.Clear(bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var tf = new Font("Microsoft YaHei UI", 22, FontStyle.Bold))
                using (var tb = new SolidBrush(bg.GetBrightness() < 0.5 ? Color.White : Color.FromArgb(30, 38, 60)))
                    g.DrawString(title, tf, tb, 18, 14);

                for (int i = 0; i < tiles.Count; i++)
                {
                    int col = i % cols, row = i / cols;
                    int cx = 12 + col * cellW, cy = headerH + row * cellH;
                    using (var cellPath = DrawUtil.RoundRect(cx + 8, cy + 6, cellW - 16, cellH - 12, 14))
                    using (var cardBg = new SolidBrush(bg.GetBrightness() < 0.5 ? Color.FromArgb(255, 43, 50, 72) : Color.FromArgb(255, 248, 250, 253)))
                        g.FillPath(cardBg, cellPath);

                    Bitmap bmp = tiles[i].Value;
                    float scale = Math.Min((cellW - 40) / (float)bmp.Width, (cellH - labelH - 30) / (float)bmp.Height);
                    int dw = (int)Math.Round(bmp.Width * scale), dh = (int)Math.Round(bmp.Height * scale);
                    int dx = cx + (cellW - dw) / 2, dy = cy + labelH + (cellH - labelH - dh) / 2;
                    g.DrawImage(bmp, new Rectangle(dx, dy, dw, dh), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);

                    using (var lf = new Font("Microsoft YaHei UI", 15, FontStyle.Bold))
                    using (var lb = new SolidBrush(bg.GetBrightness() < 0.5 ? Color.FromArgb(240, 220, 230, 248) : Color.FromArgb(255, 40, 48, 68)))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                        g.DrawString(tiles[i].Key, lf, lb, new RectangleF(cx + 8, cy + 8, cellW - 16, labelH - 4), sf);
                }
                sheet.Save(path, ImageFormat.Png);
            }
        }

        private static string ArgValue(string[] args, string key, string fallback)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return fallback;
        }

        private static class Win32NativeSafe
        {
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern bool SetProcessDPIAware();
            public static void EnableDpi()
            {
                try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { try { SetProcessDPIAware(); } catch { } }
            }
        }
    }
}
