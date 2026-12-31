using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;

namespace AiQuotaPet.Storage
{
    public sealed class SkinCatalog
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, List<SkinDescriptor>> _byAgent = new Dictionary<string, List<SkinDescriptor>>(StringComparer.Ordinal);
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        public static bool IsSafeSkinId(string skinId)
        {
            if (string.IsNullOrEmpty(skinId) || skinId.Length > 64) return false;
            if (skinId == "." || skinId == "..") return false;
            if (skinId.Trim().Length == 0 || !string.Equals(skinId, skinId.Trim(), StringComparison.Ordinal)) return false;
            if (skinId.IndexOf('/') >= 0 || skinId.IndexOf('\\') >= 0 || skinId.IndexOf(':') >= 0) return false;
            if (skinId.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            return Path.GetFileName(skinId) == skinId;
        }

        public List<SkinDescriptor> GetSkins(IAssetSource assets, IAgentModule module, bool rescan)
        {
            if (module == null) return new List<SkinDescriptor>();
            string agentId = module.Describe().Id;
            lock (_gate)
            {
                List<SkinDescriptor> cached;
                if (!rescan && _byAgent.TryGetValue(agentId, out cached))
                    return CloneList(cached);
            }
            List<SkinDescriptor> scanned = ScanDirectory(assets, module);
            lock (_gate)
            {
                _byAgent[agentId] = scanned;
                return CloneList(scanned);
            }
        }

        public void Invalidate(string agentId)
        {
            lock (_gate) { if (agentId != null) _byAgent.Remove(agentId); }
        }

        public void MarkUnavailable(string agentId, string skinId, string reason)
        {
            lock (_gate)
            {
                List<SkinDescriptor> list;
                if (!_byAgent.TryGetValue(agentId, out list)) return;
                foreach (var s in list)
                {
                    if (!string.Equals(s.SkinId, skinId, StringComparison.Ordinal)) continue;
                    s.IsAvailable = false;
                    s.UnavailableReason = string.IsNullOrEmpty(reason) ? "runtime_preflight_failed" : reason;
                }
            }
        }

        private List<SkinDescriptor> ScanDirectory(IAssetSource assets, IAgentModule module)
        {
            string agentId = module.Describe().Id;
            var sm = module as ISkinModule;
            var result = new List<SkinDescriptor>();
            var assetSource = assets as AssetSource;
            if (sm == null || assetSource == null)
            {
                result.Add(CreateVirtualDefault(agentId, module));
                return result;
            }

            string agentDir;
            try { agentDir = assets.ResolvePath(agentId); }
            catch { result.Add(CreateVirtualDefault(agentId, module)); return result; }

            string[] dirs;
            try { dirs = Directory.Exists(agentDir) ? Directory.GetDirectories(agentDir) : new string[0]; }
            catch { dirs = new string[0]; }

            Array.Sort(dirs, delegate(string a, string b)
            {
                return string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.Ordinal);
            });

            foreach (string dir in dirs)
            {
                string skinId = Path.GetFileName(dir);
                var desc = new SkinDescriptor { AgentId = agentId, SkinId = skinId, AssetDir = agentId + "/" + skinId };
                result.Add(ValidateSkinEntry(assets, sm, desc));
            }
            return result;
        }

        private SkinDescriptor ValidateSkinEntry(IAssetSource assets, ISkinModule sm, SkinDescriptor desc)
        {
            string agentId = desc.AgentId;
            if (!IsSafeSkinId(desc.SkinId))
            {
                desc.DisplayName = desc.SkinId;
                desc.IsAvailable = false;
                desc.UnavailableReason = "unsafe_skin_directory_name";
                return desc;
            }

            string relLayout = desc.AssetDir + "/layout.json";
            CharacterLayout layout;
            try
            {
                layout = LayoutLoader.LoadFromFile(assets.ResolvePath(relLayout));
            }
            catch (Exception ex)
            {
                desc.DisplayName = desc.SkinId;
                desc.IsAvailable = false;
                desc.UnavailableReason = "layout_load_failed:" + ex.GetType().Name;
                return desc;
            }

            SkinManifest manifest = null;
            string manifestRel = desc.AssetDir + "/skin.json";
            try
            {
                string manifestPath = assets.ResolvePath(manifestRel);
                if (File.Exists(manifestPath))
                {
                    manifest = _json.Deserialize<SkinManifest>(File.ReadAllText(manifestPath));
                    if (manifest == null) throw new InvalidDataException("empty skin.json");
                }
            }
            catch (Exception ex)
            {
                desc.DisplayName = desc.SkinId;
                desc.IsAvailable = false;
                desc.UnavailableReason = "skin_manifest_invalid:" + ex.GetType().Name;
                return desc;
            }

            if (manifest != null && (manifest.BodyTopY.HasValue != manifest.BodyBottomY.HasValue))
            {
                desc.DisplayName = desc.SkinId;
                desc.IsAvailable = false;
                desc.UnavailableReason = "body_metrics_incomplete";
                return desc;
            }

            string renderer = sm.ResolveRenderer(manifest != null ? manifest.Renderer : null);
            desc.Renderer = renderer == null ? "" : renderer;
            try { sm.ApplySkinDefaults(desc, layout, manifest); }
            catch (Exception ex)
            {
                desc.IsAvailable = false;
                desc.UnavailableReason = "skin_defaults_failed:" + ex.GetType().Name;
                return desc;
            }
            if (string.IsNullOrEmpty(desc.DisplayName)) desc.DisplayName = desc.SkinId;
            if (string.IsNullOrEmpty(renderer))
            {
                desc.IsAvailable = false;
                desc.UnavailableReason = "unsupported_renderer";
                return desc;
            }

            var errors = LayoutLoader.Validate(layout, agentId, null);
            if (errors.Count > 0)
            {
                desc.IsAvailable = false;
                desc.UnavailableReason = "layout_invalid:" + string.Join(",", new List<string>(errors).ToArray());
                return desc;
            }
            if (!HasHandheldGeometry(layout))
            {
                desc.IsAvailable = false;
                desc.UnavailableReason = "handheld_geometry_missing";
                return desc;
            }
            if (desc.BodyCenterX < -2 || desc.BodyCenterX > layout.CanvasWidth + 2 ||
                desc.BodyBottomY <= desc.BodyTopY || desc.BodyTopY < 0 || desc.BodyBottomY > layout.CanvasHeight + 2 ||
                float.IsNaN(desc.BodyCenterX) || float.IsInfinity(desc.BodyCenterX) ||
                float.IsNaN(desc.BodyTopY) || float.IsInfinity(desc.BodyTopY) ||
                float.IsNaN(desc.BodyBottomY) || float.IsInfinity(desc.BodyBottomY))
            {
                desc.IsAvailable = false;
                desc.UnavailableReason = "body_metrics_out_of_range";
                return desc;
            }

            // Check all declared relative image paths resolve inside this skin directory.
            try
            {
                foreach (var kv in layout.Images)
                    CheckInsideSkin(assets, desc.AssetDir, kv.Value);
                if (!string.IsNullOrEmpty(layout.FallbackImage)) CheckInsideSkin(assets, desc.AssetDir, layout.FallbackImage);
            }
            catch (Exception ex)
            {
                desc.IsAvailable = false;
                desc.UnavailableReason = "asset_path_escape:" + ex.GetType().Name;
                return desc;
            }

            desc.IsAvailable = true;
            desc.UnavailableReason = "";
            return desc;
        }

        private static void CheckInsideSkin(IAssetSource assets, string skinAssetDir, string rel)
        {
            if (string.IsNullOrEmpty(rel)) throw new InvalidDataException("empty image path");
            string baseDir = assets.ResolvePath(skinAssetDir);
            string full = assets.ResolvePath(skinAssetDir + "/" + rel);
            string rootSep = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("image escapes skin directory");
        }

        private static bool HasHandheldGeometry(CharacterLayout layout)
        {
            List<Vec2> quad;
            return layout.Quads != null && layout.Quads.TryGetValue("panel", out quad) && quad != null && quad.Count == 4 && layout.Ring != null;
        }

        private static SkinDescriptor CreateVirtualDefault(string agentId, IAgentModule module)
        {
            return new SkinDescriptor
            {
                AgentId = agentId,
                SkinId = module.Describe().DefaultSkin ?? "default",
                DisplayName = module.Describe().DisplayName,
                Renderer = "legacy",
                AssetDir = agentId + "/default",
                CanvasWidth = agentId == "kimi" ? 1304 : 1717,
                CanvasHeight = agentId == "kimi" ? 1024 : 1373,
                BodyCenterX = agentId == "kimi" ? 677f : 858.5f,
                BodyTopY = agentId == "kimi" ? 60f : 0f,
                BodyBottomY = agentId == "kimi" ? 1020f : 1373f,
                UseBodyHeightScale = false,
                IsAvailable = true
            };
        }

        private static List<SkinDescriptor> CloneList(List<SkinDescriptor> list)
        {
            var copy = new List<SkinDescriptor>();
            foreach (var s in list) copy.Add(s.Clone());
            return copy;
        }
    }
}
