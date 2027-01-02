using System.Collections.Generic;

namespace AiQuotaPet.Contracts
{
    public sealed class Vec2
    {
        public float X { get; set; }
        public float Y { get; set; }
        public Vec2() { }
        public Vec2(float x, float y) { X = x; Y = y; }
    }

    public sealed class RingSpec
    {
        public float Cx { get; set; }
        public float Cy { get; set; }
        public float Radius { get; set; }
        public float StrokeWidth { get; set; }
        public RingSpec() { StrokeWidth = 28f; }
    }

    public sealed class ActionSpec
    {
        public int DurationMs { get; set; }
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float ScaleDelta { get; set; }
        public ActionSpec() { DurationMs = 700; }
    }

    public sealed class PanelStyleSpec
    {
        public float? MarginX { get; set; }
        public float? Row1YFrac { get; set; }
        public float? Row2YFrac { get; set; }
        public float? LabelFontSize { get; set; }
        public float? ValueFontSize { get; set; }
        public string LabelColorHex { get; set; }
        public string ValueTopHex { get; set; }
        public string ValueBottomHex { get; set; }
        public string AccentColorHex { get; set; }
    }

    public sealed class CharacterLayout
    {
        public int FormatVersion { get; set; }
        public string AgentId { get; set; }
        public int CanvasWidth { get; set; }
        public int CanvasHeight { get; set; }
        public float PivotX { get; set; }
        public float PivotY { get; set; }
        public bool MirrorCharacters { get; set; }
        public string FallbackImage { get; set; }
        public Dictionary<string, string> Images { get; set; }
        public Dictionary<string, LayoutRect> Regions { get; set; }
        public Dictionary<string, List<Vec2>> Quads { get; set; }
        public RingSpec Ring { get; set; }
        public Dictionary<string, ActionSpec> Actions { get; set; }
        public float? VisibleBodyBottomY { get; set; }
        public PanelStyleSpec PanelStyle { get; set; }

        public CharacterLayout()
        {
            FormatVersion = 1;
            CanvasWidth = 1000;
            CanvasHeight = 1000;
            MirrorCharacters = true;
            Images = new Dictionary<string, string>();
            Regions = new Dictionary<string, LayoutRect>();
            Quads = new Dictionary<string, List<Vec2>>();
            Actions = new Dictionary<string, ActionSpec>();
            FallbackImage = "";
        }

        public string ImageForGroup(SustainedState state, ShortActionKind action)
        {
            string key = "normal";
            if (state == SustainedState.Low || state == SustainedState.Exhausted) key = "low";
            else if (state == SustainedState.Offline) key = "offline";
            if (action == ShortActionKind.Enter) key = "enter";
            else if (action == ShortActionKind.Consume) key = "consume";
            string path;
            if (Images != null && Images.TryGetValue(key, out path) && !string.IsNullOrEmpty(path)) return path;
            if (!string.IsNullOrEmpty(FallbackImage)) return FallbackImage;
            if (Images != null && Images.TryGetValue("normal", out path)) return path;
            return null;
        }
    }
}
