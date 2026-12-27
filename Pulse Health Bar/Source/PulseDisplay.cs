using System;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PulseHealthBar
{
    internal sealed class PulseDisplay : IDisposable
    {
        private static readonly Color Healthy = new(115, 230, 194);
        private static readonly Color Caution = new(251, 195, 99);
        private static readonly Color Critical = new(255, 103, 94);
        private static readonly Color Panel = Color.Black * 0.5f;
        private static readonly Color CriticalEdge = new(146, 5, 10);
        private static readonly Color CriticalGlow = new(255, 48, 35);
        private static readonly Color Guide = new(39, 61, 64);
        private static readonly Vector2[] Wave =
        {
            new(0f, 0f), new(0.08f, 0f), new(0.13f, 0.13f), new(0.18f, 0f),
            new(0.24f, 0f), new(0.28f, -0.17f), new(PulseRhythm.PeakPhase, 1f),
            new(0.36f, -0.43f), new(0.405f, 0f), new(0.49f, 0f),
            new(0.59f, 0.24f), new(0.65f, 0.14f), new(0.71f, 0f), new(1f, 0f)
        };

        private int lastHp = int.MinValue, lastBpm = -1;
        private string hpLabel, bpmLabel, lastStatus;
        private ScalableFont lastFace;
        private uint lastFontSize;
        private LanguageIdentifier lastLanguage;
        private Vector2 hpSize, bpmSize, statusSize;
        private Texture2D criticalPanel;

        internal static bool CanDraw(Rectangle area) => area.Width >= 20 && area.Height >= 12;

        public void Dispose()
        {
            criticalPanel?.Dispose();
            criticalPanel = null;
        }

        private LocalizedString criticalLabel, arrestLabel, fibrillationLabel;

        internal void Draw(SpriteBatch sb, Rectangle area, CharacterHealth health, PulseRhythm rhythm, bool hovered)
        {
            if (!CanDraw(area)) { return; }
            float fraction = Math.Clamp(health.Vitality / Math.Max(1f, health.MaxVitality), 0f, 1f);
            bool critical = !health.Character.IsDead && health.Vitality <= 0f;
            float reserve = critical ? PulseRhythm.CriticalReserve(health.Vitality, health.MinVitality) : fraction;
            Color tint = rhythm.Bpm == 0 || fraction <= PulseRhythm.LowHealth ? Critical :
                fraction < 0.55f ? Color.Lerp(Critical, Caution, (fraction - PulseRhythm.LowHealth) / (0.55f - PulseRhythm.LowHealth)) :
                Color.Lerp(Caution, Healthy, (fraction - 0.55f) / 0.45f);

            int hp = (int)Math.Round(health.Vitality, MidpointRounding.AwayFromZero);
            int bpm = rhythm.Bpm;
            var font = GUIStyle.SmallFont;
            var face = font.Value;
            var language = GameSettings.CurrentConfig.Language;
            bool fontChanged = lastFace != face || lastFontSize != font.Size || lastLanguage != language;
            if (fontChanged || hp != lastHp)
            {
                hpLabel = hp + " HP";
                hpSize = font.MeasureString(hpLabel);
                lastHp = hp;
            }
            if (fontChanged || bpm != lastBpm)
            {
                bpmLabel = bpm + " BPM";
                bpmSize = font.MeasureString(bpmLabel);
                lastBpm = bpm;
            }

            int pad = Math.Max(2, (int)Math.Round(area.Height * 0.09f));
            int header = (int)(area.Height * 0.36f);
            int rail = Math.Max(1, area.Height / 22);
            int left = area.Left + pad, right = area.Right - pad;
            DrawPanel(sb, area, critical, hovered, tint);

            string status = rhythm.Arrest ? (arrestLabel ??= TextManager.Get("PulseHUD.Arrest")).Value :
                rhythm.Fibrillating ? (fibrillationLabel ??= TextManager.Get("PulseHUD.Fibrillation")).Value :
                critical ? (criticalLabel ??= TextManager.Get("PulseHUD.Critical")).Value : string.Empty;
            if (fontChanged || status != lastStatus)
            {
                statusSize = status.Length > 0 ? font.MeasureString(status) : Vector2.Zero;
                lastStatus = status;
            }
            lastFace = face;
            lastFontSize = font.Size;
            lastLanguage = language;
            // Reserve a centered slot even during the off phase of the blink.
            float statusScale = Math.Min((header - 1f) / Math.Max(1f, statusSize.Y),
                (right - left) * 0.3f / Math.Max(1f, statusSize.X));
            float statusWidth = statusSize.X * statusScale;
            float sideWidth = (right - left - statusWidth) * 0.5f - pad;
            float scale = Math.Min((header - 1f) / Math.Max(1f, Math.Max(hpSize.Y, bpmSize.Y)),
                sideWidth / Math.Max(1f, Math.Max(hpSize.X, bpmSize.X)));
            int labelY = area.Top + Math.Max(1, pad / 2);
            font.DrawString(sb, hpLabel, new Vector2(left, labelY), Color.White,
                0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            font.DrawString(sb, bpmLabel, new Vector2(right - (float)Math.Ceiling(bpmSize.X * scale), labelY),
                tint, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
            bool hideCritical = critical && !rhythm.Arrest && !rhythm.Fibrillating && rhythm.Time % 1.0 >= 0.5;
            if (status.Length > 0 && !hideCritical)
            {
                float statusX = (left + right - statusWidth) * 0.5f;
                font.DrawString(sb, status, new Vector2((float)Math.Round(statusX), labelY), tint,
                    0f, Vector2.Zero, statusScale, SpriteEffects.None, 0f);
            }

            int railY = area.Bottom - rail - Math.Max(1, pad / 2);
            var track = new Rectangle(left, railY, right - left, rail);
            GUI.DrawRectangle(sb, track, Guide, isFilled: true);
            track.Width = health.Character.IsDead ? 0 : (int)Math.Round(track.Width * reserve);
            if (track.Width > 0) { GUI.DrawRectangle(sb, track, tint, isFilled: true); }

            int top = labelY + header;
            DrawTrace(sb, new Rectangle(left, top, right - left, Math.Max(2, railY - top - 1)), rhythm, tint,
                critical ? MathHelper.Lerp(0.35f, 1f, reserve) : 1f);
        }

        private Texture2D GetCriticalPanel(GraphicsDevice device, int width, int height)
        {
            if (criticalPanel is { IsDisposed: false } && criticalPanel.GraphicsDevice == device &&
                criticalPanel.Width == width && criticalPanel.Height == height) { return criticalPanel; }

            // Bake the original one-pixel rings only when the HUD size or graphics device changes.
            int depth = Math.Min(width, height) / 2;
            var shades = new Color[depth + 1];
            shades[depth] = Panel;
            for (int i = 1; i < depth; i++)
            {
                float intensity = 1f - (float)i / depth;
                Color shade = Color.Lerp(Color.Black, CriticalEdge, intensity * intensity);
                float glow = Math.Max(0f, 1f - 4f * i / depth);
                shades[i] = Color.Lerp(shade, CriticalGlow, glow * glow) * 0.5f;
            }
            var pixels = new Color[width * height];
            for (int y = 0; y < height; y++)
            {
                int row = Math.Min(y, height - 1 - y);
                for (int x = 0; x < width; x++)
                {
                    pixels[y * width + x] = shades[Math.Min(row, Math.Min(x, width - 1 - x))];
                }
            }
            var texture = new Texture2D(device, width, height);
            try { texture.SetData(pixels); }
            catch { texture.Dispose(); throw; }
            criticalPanel?.Dispose();
            return criticalPanel = texture;
        }

        private void DrawPanel(SpriteBatch sb, Rectangle area, bool critical, bool hovered, Color tint)
        {
            if (critical)
            {
                sb.Draw(GetCriticalPanel(sb.GraphicsDevice, area.Width, area.Height), area, Color.White);
            }
            else { GUI.DrawRectangle(sb, area, Panel, isFilled: true); }
            Color border = Color.Lerp(Guide, tint, critical ? 0.58f : 0.22f);
            GUI.DrawRectangle(sb, area, hovered ? tint : border);
        }

        private static void DrawTrace(SpriteBatch sb, Rectangle plot, PulseRhythm rhythm, Color tint, float strength)
        {
            float baseline = plot.Top + 0.61f * plot.Height;
            float amplitude = plot.Height * 0.55f * strength;
            float stroke = Math.Max(1f, plot.Height * 0.067f);
            double start = rhythm.Time - PulseRhythm.Window;
            GUI.DrawRectangle(sb, new Rectangle(plot.Left, (int)baseline, plot.Width, 1), Guide, isFilled: true);
            for (int i = 1; i < 6; i++)
            {
                int x = plot.Left + plot.Width * i / 6;
                GUI.DrawRectangle(sb, new Rectangle(x, plot.Top + 1, 1, plot.Height - 1), Guide * 0.55f, isFilled: true);
            }

            if (rhythm.Fibrillating)
            {
                Vector2 previous = new Vector2(plot.Left, baseline);
                for (int i = 1; i <= 96; i++)
                {
                    double t = start + i * PulseRhythm.Window / 96;
                    float noise = (float)(0.26 * Math.Sin(31 * t + Math.Sin(8 * t))
                        + 0.18 * Math.Sin(44 * t) + 0.13 * Math.Sin(69 * t));
                    Vector2 next = new Vector2(plot.Left + (plot.Width - 1) * i / 96f, baseline - noise * amplitude);
                    Line(sb, previous, next, tint, stroke);
                    previous = next;
                }
                return;
            }
            if (rhythm.Beats.Count == 0)
            {
                Line(sb, new Vector2(plot.Left, baseline), new Vector2(plot.Right - 1, baseline), tint, stroke);
                return;
            }

            double first = rhythm.Beats.Peek().Start;
            if (first > start)
            {
                float x = plot.Left + (plot.Width - 1) * (float)((first - start) / PulseRhythm.Window);
                Line(sb, new Vector2(plot.Left, baseline), new Vector2(x, baseline), tint, stroke);
            }
            foreach (var beat in rhythm.Beats)
            {
                for (int i = 1; i < Wave.Length; i++)
                {
                    Vector2 a = Wave[i - 1], b = Wave[i];
                    double t0 = beat.At(a.X), t1 = i == Wave.Length - 1 ? beat.End : beat.At(b.X);
                    if (t0 >= rhythm.Time) { return; }
                    if (t1 <= start) { continue; }
                    double from = Math.Max(t0, start), to = Math.Min(t1, rhythm.Time);
                    Vector2 PointAt(double t)
                    {
                        float x = plot.Left + (plot.Width - 1) * (float)((t - start) / PulseRhythm.Window);
                        float value = MathHelper.Lerp(a.Y, b.Y, (float)((t - t0) / (t1 - t0)));
                        return new Vector2(x, baseline - value * amplitude);
                    }
                    Line(sb, PointAt(from), PointAt(to), tint, stroke);
                }
            }
        }

        private static void Line(SpriteBatch sb, Vector2 from, Vector2 to, Color color, float width)
        {
            Vector2 delta = to - from;
            sb.Draw(GUI.WhiteTexture, from, null, color, (float)Math.Atan2(delta.Y, delta.X),
                new Vector2(0f, 0.5f), new Vector2(delta.Length() + 0.5f, width), SpriteEffects.None, 0f);
        }
    }
}
