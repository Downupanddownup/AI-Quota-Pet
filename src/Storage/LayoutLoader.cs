using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Storage
{
    public sealed class LayoutLoader
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static CharacterLayout LoadFromFile(string path)
        {
            string text = File.ReadAllText(path);
            var layout = Json.Deserialize<CharacterLayout>(text);
            if (layout == null) throw new InvalidDataException("layout.json is empty");
            return layout;
        }

        public static IList<string> Validate(CharacterLayout layout, string expectedAgentId, Func<string, bool> assetExists)
        {
            var errors = new List<string>();
            if (layout == null) { errors.Add("layout is null"); return errors; }
            if (layout.FormatVersion < 1) errors.Add("formatVersion must be >= 1");
            if (!string.IsNullOrEmpty(expectedAgentId) && layout.AgentId != expectedAgentId)
                errors.Add("agentId mismatch: " + layout.AgentId + " != " + expectedAgentId);
            if (layout.CanvasWidth <= 0 || layout.CanvasHeight <= 0 || layout.CanvasWidth > 8192 || layout.CanvasHeight > 8192)
                errors.Add("invalid canvas size");

            if (layout.Images == null || !layout.Images.ContainsKey("normal"))
                errors.Add("images.normal is required");
            string[] groups = { "normal", "low", "offline", "enter", "consume" };
            foreach (string g in groups)
            {
                string rel;
                if (layout.Images == null || !layout.Images.TryGetValue(g, out rel) || string.IsNullOrEmpty(rel))
                    errors.Add("missing image mapping: " + g);
                else CheckAssetRel("images." + g, rel, layout, assetExists, errors);
            }
            if (!string.IsNullOrEmpty(layout.FallbackImage))
                CheckAssetRel("fallbackImage", layout.FallbackImage, layout, assetExists, errors);

            if (layout.Regions != null)
            {
                foreach (var kv in layout.Regions)
                {
                    var r = kv.Value;
                    if (r == null) { errors.Add("null region: " + kv.Key); continue; }
                    if (r.W <= 0 || r.H <= 0 || r.X < -2 || r.Y < -2 || r.X + r.W > layout.CanvasWidth + 2 || r.Y + r.H > layout.CanvasHeight + 2)
                        errors.Add("region out of canvas: " + kv.Key);
                }
            }

            if (layout.Quads != null)
            {
                foreach (var kv in layout.Quads)
                {
                    var q = kv.Value;
                    if (q == null || q.Count != 4) { errors.Add("quad must have 4 points: " + kv.Key); continue; }
                    foreach (var p in q)
                    {
                        if (p == null || p.X < -2 || p.Y < -2 || p.X > layout.CanvasWidth + 2 || p.Y > layout.CanvasHeight + 2)
                            errors.Add("quad point out of canvas: " + kv.Key);
                    }
                }
            }

            if (layout.Ring != null)
            {
                if (layout.Ring.Radius <= 0 || layout.Ring.Cx - layout.Ring.Radius < -2 || layout.Ring.Cy - layout.Ring.Radius < -2 ||
                    layout.Ring.Cx + layout.Ring.Radius > layout.CanvasWidth + 2 || layout.Ring.Cy + layout.Ring.Radius > layout.CanvasHeight + 2)
                    errors.Add("ring out of canvas");
            }
            return errors;
        }

        private static void CheckAssetRel(string label, string rel, CharacterLayout layout, Func<string, bool> assetExists, List<string> errors)
        {
            if (rel.Contains("..") || Path.IsPathRooted(rel) || rel.IndexOf(':') >= 0)
            {
                errors.Add("unsafe asset path in " + label + ": " + rel);
                return;
            }
            if (assetExists != null && !assetExists(rel))
                errors.Add("missing asset file for " + label + ": " + rel);
        }

        public static string Serialize(CharacterLayout layout)
        {
            return Json.Serialize(layout);
        }
    }
}
