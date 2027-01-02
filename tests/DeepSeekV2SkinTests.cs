using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AiQuotaPet.Agents.DeepSeek;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Agents.DeepSeek.View;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Tests
{
    internal static class DeepSeekV2SkinTests
    {
        public static void RunAll(Action<bool, string> c, string tempRoot, string assetsDir)
        {
            var module = new DeepSeekModule(20.0, Path.Combine(tempRoot, "ds-v2-data"));
            var assets = new AssetSource(assetsDir);

            c(module.ResolveRenderer(null) == "deepseek-balance", "DeepSeek default renderer resolves to deepseek-balance");
            c(module.ResolveRenderer("deepseek-aurora") == "deepseek-aurora", "deepseek-aurora renderer is registered");
            c(module.ResolveRenderer("unknown-aurora") == null, "unknown renderer is still rejected");

            var catalog = new SkinCatalog();
            var skins = catalog.GetSkins(assets, module, true);
            SkinDescriptor def = skins.Find(delegate(SkinDescriptor s) { return s.SkinId == "default"; });
            SkinDescriptor v2 = skins.Find(delegate(SkinDescriptor s) { return s.SkinId == "v2"; });
            c(def != null && def.IsAvailable && def.Renderer == "deepseek-balance", "DeepSeek default skin available with classic renderer");
            c(v2 != null && v2.IsAvailable && string.IsNullOrEmpty(v2.UnavailableReason),
                "DeepSeek v2 skin passes catalog availability (including handheld Ring geometry)");
            if (v2 == null || def == null) return;
            c(v2.Renderer == "deepseek-aurora" && v2.DisplayName == "DeepSeek 鲸鱼娘 · 蓝汐" && Math.Abs(v2.BodyCenterX - 805f) < 0.01f && !v2.UseBodyHeightScale,
                "DeepSeek v2 skin metadata and BodyCenterX=805 applied");
            c(Math.Abs(new DeepSeekCharacterView(assets, "deepseek/default").GetVisibleBottomAnchorY() - 1311f) < 0.01f,
                "legacy DeepSeek bottom anchor remains 1311");

            var v2View = module.CreateView(assets, v2) as DeepSeekCharacterView;
            c(v2View != null, "module CreateView returns DeepSeekCharacterView for v2");
            if (v2View != null)
            {
                c(Math.Abs(v2View.GetVisibleBottomAnchorY() - 1461f) < 0.01f, "v2 VisibleBodyBottomY=1461 drives bottom anchor");
                Bitmap classicAt454 = RenderFrame(v2View, v2, 454, false, "normal", ShortActionKind.None, false, false);
                for (int i = 0; i < 3; i++)
                {
                    foreach (int h in new[] { 340, 454, 624 })
                    {
                        foreach (bool mirror in new[] { false, true })
                        {
                            foreach (string st in new[] { "normal", "low", "offline" })
                            {
                                using (Bitmap b = RenderFrame(v2View, v2, h, mirror, st, ShortActionKind.None, false, false))
                                {
                                    int bright = CountBrightPanelPixels(b, 1614, 1461, v2View.Layout.Quads["panel"], mirror);
                                    c(v2View.HasUsableSkinFrame && bright > 30, "aurora v2 renders panel text at h=" + h + " mirror=" + mirror + " state=" + st);
                                }
                            }
                        }
                    }
                    using (Bitmap a1 = RenderFrame(v2View, v2, 454, false, "normal", ShortActionKind.None, false, false))
                    using (Bitmap a2 = RenderFrame(v2View, v2, 454, true, "consume", ShortActionKind.Consume, false, false))
                    using (Bitmap a3 = RenderFrame(v2View, v2, 454, false, "enter", ShortActionKind.Enter, false, true))
                    {
                        c(CountBrightPanelPixels(a1, 1614, 1461, v2View.Layout.Quads["panel"], false) > 30
                          && CountBrightPanelPixels(a2, 1614, 1461, v2View.Layout.Quads["panel"], true) > 30
                          && v2View.HasUsableSkinFrame, "aurora v2 handles consume/enter actions and missing amount values");
                    }
                }
                using (var classicOnV2View = new DeepSeekCharacterView(assets, "deepseek/v2", "deepseek-balance"))
                using (Bitmap classicFromV2 = RenderFrame(classicOnV2View, v2, 454, false, "normal", ShortActionKind.None, false, false))
                using (Bitmap auroraA = RenderFrame(v2View, v2, 454, false, "normal", ShortActionKind.None, false, false))
                {
                    c(CountDifferentPixels(classicAt454, auroraA) == 0, "repeated aurora renders remain deterministic");
                    c(CountDifferentPixels(classicFromV2, auroraA) > 200, "deepseek-aurora panel differs from classic panel renderer on same v2 sprite");
                    ((IResourceReleasable)classicOnV2View).ReleaseHeavyResources();
                }
                ((IResourceReleasable)v2View).ReleaseHeavyResources();
                using (Bitmap afterRelease = RenderFrame(v2View, v2, 340, false, "normal", ShortActionKind.None, false, false))
                {
                    c(CountBrightPanelPixels(afterRelease, 1614, 1461, v2View.Layout.Quads["panel"], false) > 30,
                        "aurora cache rebuilds cleanly after ReleaseHeavyResources");
                }
                classicAt454.Dispose();
                v2View.Dispose();
            }

            // Isolated copy to verify unknown renderer rejection and classic override via skin.json.
            string isoRoot = Path.Combine(tempRoot, "ds-v2-iso-assets");
            string isoAgent = Path.Combine(isoRoot, "deepseek");
            CopyDir(Path.Combine(assetsDir, "deepseek", "default"), Path.Combine(isoAgent, "default"));
            CopyDir(Path.Combine(assetsDir, "deepseek", "v2"), Path.Combine(isoAgent, "v2"));
            string skinJsonPath = Path.Combine(isoAgent, "v2", "skin.json");
            string orig = File.ReadAllText(skinJsonPath);
            File.WriteAllText(skinJsonPath, orig.Replace("deepseek-aurora", "bogus-renderer"));
            SkinDescriptor bad = new SkinCatalog().GetSkins(new AssetSource(isoRoot), module, true).Find(delegate(SkinDescriptor s) { return s.SkinId == "v2"; });
            c(bad != null && !bad.IsAvailable && bad.UnavailableReason == "unsupported_renderer", "v2 rejects unregistered renderer via catalog");

            File.WriteAllText(skinJsonPath, orig.Replace("deepseek-aurora", "deepseek-balance"));
            SkinDescriptor classicOverride = new SkinCatalog().GetSkins(new AssetSource(isoRoot), module, true).Find(delegate(SkinDescriptor s) { return s.SkinId == "v2"; });
            c(classicOverride != null && classicOverride.IsAvailable && classicOverride.Renderer == "deepseek-balance",
                "v2 can also opt into classic deepseek-balance renderer without code changes");
        }

        private static Bitmap RenderFrame(ICharacterView view, SkinDescriptor skin, int h, bool mirror, string group, ShortActionKind action, bool freeze, bool omitBalance)
        {
            int w = Math.Max(1, (int)Math.Round(h * (double)skin.CanvasWidth / Math.Max(1, skin.CanvasHeight)));
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var ds = new DrawSurface(bmp))
            {
                ds.Clear();
                var f = new CharacterFrame
                {
                    AgentId = "deepseek",
                    SkinId = skin.SkinId,
                    State = group == "low" ? SustainedState.Low : (group == "offline" ? SustainedState.Offline : SustainedState.Normal),
                    ShortAction = action,
                    ActionProgress = 0.35f,
                    Mirror = mirror,
                    CanvasWidth = skin.CanvasWidth,
                    CanvasHeight = skin.CanvasHeight,
                    BodyCenterX = skin.BodyCenterX,
                    Snapshot = MakeSnapshot(omitBalance)
                };
                view.Draw(ds, f);
            }
            return bmp;
        }

        private static QuotaSnapshot MakeSnapshot(bool omitBalance)
        {
            var metrics = new List<MetricValue>();
            if (!omitBalance)
                metrics.Add(new MetricValue { Key = DeepSeekProtocol.MetricBalance, Label = "余额", Unit = "¥", Value = 199.99, RawValue = "199.99", Status = MetricStatus.Ok });
            metrics.Add(new MetricValue { Key = DeepSeekProtocol.MetricTodayRecorded, Label = "今日已记", Unit = "¥", Value = 12.35, RawValue = "12.35", Status = MetricStatus.Ok });
            return new QuotaSnapshot { AgentId = "deepseek", Status = SnapshotStatus.Ok, ObservedAtUtc = DateTime.UtcNow, Metrics = metrics };
        }

        private static int CountBrightPanelPixels(Bitmap bmp, int cw, int ch, List<Vec2> quad, bool mirror)
        {
            float cx = 0f, cy = 0f;
            for (int i = 0; i < 4; i++) { cx += quad[i].X; cy += quad[i].Y; }
            cx *= 0.25f; cy *= 0.25f;
            float sx = bmp.Width / (float)cw, sy = bmp.Height / (float)ch;
            float px = (mirror ? (cw - cx) : cx) * sx;
            float py = cy * sy;
            int halfW = Math.Max(4, (int)Math.Round(100f * sx));
            int halfH = Math.Max(4, (int)Math.Round(65f * sy));
            int x0 = Math.Max(0, (int)px - halfW), x1 = Math.Min(bmp.Width, (int)px + halfW);
            int y0 = Math.Max(0, (int)py - halfH), y1 = Math.Min(bmp.Height, (int)py + halfH);
            int count = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    Color p = bmp.GetPixel(x, y);
                    if (p.G > 170 && p.B > 185) count++;
                }
            return count;
        }

        private static int CountDifferentPixels(Bitmap a, Bitmap b)
        {
            if (a.Width != b.Width || a.Height != b.Height) return -1;
            int diff = 0;
            for (int y = 0; y < a.Height; y += 2)
                for (int x = 0; x < a.Width; x += 2)
                    if (Math.Abs(a.GetPixel(x, y).R - b.GetPixel(x, y).R) > 8) diff++;
            return diff;
        }

        private static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }
    }
}
