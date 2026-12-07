using System;
using System.Windows;
using System.Windows.Media;

namespace HelperBar;

public sealed partial class IslandSurface
{
    internal AudioLanePair AudioLanes { get; set; } = AudioLanePair.Empty;
    internal LaneMeter VoiceMeter { get; } = new();
    internal LaneMeter MediaMeter { get; } = new();
    private bool ScopedAudio => !Expanded && ShowCompactMusic && AudioLanes.Any;
    internal double EyeAudioLevel => !settings.AudioReactive || settings.ReducedMotion ? 0 : ScopedAudio ? (AudioLanes.Voice != null ? VoiceMeter.Level : MediaMeter.Level) : Audio?.Level ?? 0;
    internal double EyeAudioBass => ScopedAudio ? EyeAudioLevel : !settings.AudioReactive || settings.ReducedMotion ? 0 : Audio?.Bass ?? 0;
    private Geometry? voiceAudioGeometry, mediaAudioGeometry;
    private readonly Spring audioSplit = new(0);
    private Rect CompactBounds => new((StageWidth - IslandWidth.Value) / 2, 16, IslandWidth.Value, IslandHeight.Value);
    internal Rect VoiceBounds
    {
        get { var bounds = CompactBounds; if (AudioLanes.Split) bounds.Width = bounds.Width * .38 - 4 * Math.Clamp(audioSplit.Value, 0, 1); return bounds; }
    }
    internal Rect MediaBounds
    {
        get { var bounds = CompactBounds; var split = Math.Clamp(audioSplit.Value, 0, 1); var offset = (bounds.Width * .38 + 4) * split; bounds.X += offset; bounds.Width -= offset; return bounds; }
    }
    private Geometry AudioBody(Rect bounds, double radius, double liquid)
    {
        var split = Math.Clamp(audioSplit.Value, 0, 1) * (1 - Open);
        var musicMode = ScopedAudio;
        voiceAudioGeometry = mediaAudioGeometry = null;
        double Motion(LaneMeter meter) => settings.Liquid ? (.35 + meter.Level * 1.3 * settings.EdgeIntensity) * Decoration : 0;
        if (split < .008)
        {
            var shape = Shape(bounds, radius, musicMode ? Motion(AudioLanes.Media != null ? MediaMeter : VoiceMeter) : liquid);
            if (musicMode) { if (AudioLanes.Media != null) mediaAudioGeometry = shape; else voiceAudioGeometry = shape; }
            return shape;
        }
        var middle = bounds.X + bounds.Width * .38; var gap = 4 * split;
        var left = new Rect(bounds.X, bounds.Y, middle - bounds.X - gap, bounds.Height);
        var right = new Rect(middle + gap, bounds.Y, bounds.Right - middle - gap, bounds.Height);
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        voiceAudioGeometry = Shape(left, radius, musicMode ? Motion(VoiceMeter) : liquid * .3);
        mediaAudioGeometry = Shape(right, radius, musicMode ? Motion(MediaMeter) : liquid * .3);
        group.Children.Add(voiceAudioGeometry); group.Children.Add(mediaAudioGeometry);
        return group;
    }
    private void DrawLaneGlow(DrawingContext dc)
    {
        if (!ScopedAudio || !settings.AudioReactive || settings.ReducedMotion) return;
        Draw(voiceAudioGeometry, VoiceMeter, Color.FromRgb(145, 219, 208));
        Draw(mediaAudioGeometry, MediaMeter, AccentColor);
        void Draw(Geometry? geometry, LaneMeter meter, Color color)
        {
            if (geometry == null || meter.Level < .02) return;
            for (var i = 3; i >= 1; i--)
                dc.DrawGeometry(null, new Pen(Brush(Color.FromArgb((byte)Math.Clamp(meter.Level * 22 * settings.GlowIntensity / i, 0, 40), color.R, color.G, color.B)), i * 3), geometry);
        }
    }
    private void DrawAppAudio(DrawingContext dc)
    {
        if (BodyGeometry != null) dc.PushClip(BodyGeometry);
        if (AudioLanes.Voice is { } voice)
        {
            dc.PushOpacity(AudioLanes.Split ? Math.Clamp(audioSplit.Value * 2 - .5, 0, 1) : 1);
            DrawVoiceLane(dc, voice, VoiceBounds); dc.Pop();
        }
        if (AudioLanes.Media is { } media) DrawMediaLane(dc, media, MediaBounds);
        if (BodyGeometry != null) dc.Pop();
    }
    private void DrawVoiceLane(DrawingContext dc, AppAudio app, Rect bounds)
    {
        dc.PushClip(new RectangleGeometry(bounds));
        DrawText(dc, app.Name == "Microsoft Teams" ? "Teams" : app.Name, new Point(bounds.X + 58, bounds.Y + 8), 11.5, Brush("#F1EFF9"), true, Math.Max(1, bounds.Width - 132));
        DrawText(dc, app.Active ? "Голос" : "На паузі", new Point(bounds.X + 58, bounds.Y + 27), 9, Brush("#9CC0BA"), false, Math.Max(1, bounds.Width - 132));
        DrawLaneMeter(dc, VoiceMeter, new Point(bounds.Right - 66, bounds.Y + 25), Color.FromRgb(145, 219, 208));
        dc.Pop();
    }
    private void DrawMediaLane(DrawingContext dc, AppAudio app, Rect bounds)
    {
        var hasMetadata = AudioLaneSelection.Matches(app, Media);
        var cover = new Rect(bounds.X + 59 - 47 * Math.Clamp(audioSplit.Value, 0, 1), bounds.Y + 10, 30, 30);
        dc.PushClip(new RectangleGeometry(cover, 8, 8));
        dc.DrawRectangle(Brush("#2D273A"), null, cover);
        if (hasMetadata && Media.Artwork != null)
        {
            var ratio = Media.Artwork.PixelWidth / (double)Media.Artwork.PixelHeight;
            var width = ratio > 1 ? 30 * ratio : 30; var height = ratio < 1 ? 30 / ratio : 30;
            dc.DrawImage(Media.Artwork, new Rect(cover.X + (30 - width) / 2, cover.Y + (30 - height) / 2, width, height));
        }
        else DrawText(dc, "♫", new Point(cover.X + 7, cover.Y + 4), 17, Accent);
        dc.Pop();
        var textX = cover.Right + 10;
        DrawText(dc, hasMetadata ? Media.Title : app.Name, new Point(textX, bounds.Y + 8), 11.5, Brush("#F4EFFB"), true, Math.Max(1, bounds.Right - textX - 78));
        DrawText(dc, hasMetadata && !Media.Playing ? "На паузі · " + app.Name : app.Name, new Point(textX, bounds.Y + 27), 9, Brush("#A498BA"), false, Math.Max(1, bounds.Right - textX - 78));
        DrawLaneMeter(dc, MediaMeter, new Point(bounds.Right - 66, bounds.Y + 25), AccentColor);
    }
    private void DrawLaneMeter(DrawingContext dc, LaneMeter meter, Point origin, Color color)
    {
        for (var i = 0; i < meter.Values.Length; i++)
        {
            var value = settings.ReducedMotion || !settings.AudioReactive ? 0 : Math.Clamp(meter.Values[i] * settings.SpectrumIntensity, 0, 1);
            // A tapered, bounded activity glyph: every changing value still comes from
            // this application's measured peak history, with no synthetic oscillation.
            var taper = 1 - Math.Abs(i - 2) * .2;
            var height = 2.5 + value * 13 * taper;
            dc.DrawRoundedRectangle(Brush(Color.FromArgb((byte)(85 + value * 150), color.R, color.G, color.B)), null, new Rect(origin.X + i * 4.5, origin.Y - height / 2, 2.5, height), 1.25, 1.25);
        }
    }
}
