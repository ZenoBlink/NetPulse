using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NetPulse
{
    internal struct ThemePalette
    {
        internal Color Bed, A, Lead, B, Bridge, C, Glow, Bloom, Ink, Hot, Muted;

        internal Color At(double position)
        {
            double t = Math.Max(0, Math.Min(1, position)) * 4;
            if (t < 1) return DesktopUi.Blend(A, Lead, t);
            if (t < 2) return DesktopUi.Blend(Lead, B, t - 1);
            if (t < 3) return DesktopUi.Blend(B, Bridge, t - 2);
            return DesktopUi.Blend(Bridge, C, t - 3);
        }

        internal static ThemePalette Blend(ThemePalette from, ThemePalette to, double t)
        {
            return new ThemePalette
            {
                Bed = DesktopUi.Blend(from.Bed, to.Bed, t),
                A = DesktopUi.Blend(from.A, to.A, t),
                Lead = DesktopUi.Blend(from.Lead, to.Lead, t),
                B = DesktopUi.Blend(from.B, to.B, t),
                Bridge = DesktopUi.Blend(from.Bridge, to.Bridge, t),
                C = DesktopUi.Blend(from.C, to.C, t),
                Glow = DesktopUi.Blend(from.Glow, to.Glow, t),
                Bloom = DesktopUi.Blend(from.Bloom, to.Bloom, t),
                Ink = DesktopUi.Blend(from.Ink, to.Ink, t),
                Hot = DesktopUi.Blend(from.Hot, to.Hot, t),
                Muted = DesktopUi.Blend(from.Muted, to.Muted, t)
            };
        }
    }

    internal sealed class BarFxNative : IDisposable
    {
        private const double Tau = Math.PI * 2;
        private static readonly float[] SnowKernel = { 0.13f, 0.55f, 1, 0.55f, 0.13f };
        private static readonly double[] Lattice = BuildLattice();
        private static readonly int[] Aurora = { 0x10b981, 0x16c8b0, 0x22d3ee, 0x4d9cf8, 0x8b5cf6, 0x94ddff };
        private static readonly int[] Liquid = { 0x0daa95, 0x12bda4, 0x24cdb2, 0x40ddc1, 0x64ead2, 0x9bf5dd };
        private static readonly int[] Cyber = { 0x22d3ee, 0x389af9, 0x6366f1, 0x9855f7, 0xd946ef, 0x68eaff };
        private static readonly int[] Snow = { 0xc8d4fa, 0xb3c2f3, 0x9daeed, 0x8293e6, 0x6474d9, 0xc3d3ff };
        private static readonly int[] Warn = { 0xf59e0b, 0xffad16, 0xffba26, 0xffc538, 0xfcd34d, 0xffe390 };
        private static readonly int[] Danger = { 0xe11d48, 0xf02d53, 0xf94360, 0xfb5b72, 0xfb7185, 0xffa5b4 };
        private static readonly int[] SnowWarn = { 0xf3a228, 0xf7ad38, 0xfab74a, 0xfdc157, 0xffcf68, 0xffe390 };
        private static readonly int[] SnowDanger = { 0xe93255, 0xed4162, 0xf14e6c, 0xf85e78, 0xff738c, 0xffa5b4 };
        private static readonly int[] LiquidDanger = { 0xdf1840, 0xea2349, 0xf53153, 0xfb4966, 0xff6577, 0xffa5b4 };

        private sealed class Sprites : IDisposable
        {
            internal Bitmap Light, Powder, Flake, Puff, Crystal, Bubble, Burst, Spark;

            public void Dispose()
            {
                foreach (Bitmap bitmap in new[] { Light, Powder, Flake, Puff, Crystal, Bubble, Burst, Spark })
                    if (bitmap != null) bitmap.Dispose();
            }
        }

        internal sealed class StatusMotion
        {
            private readonly MotionValue fade = new MotionValue();
            private Color fromTone, toTone;
            private ThemePalette fromPalette, toPalette;
            private string theme, accent, level, fromLevel;
            private bool dark;

            internal bool Running { get { return fade.Running; } }
            internal string FromLevel { get { return fromLevel ?? level ?? "normal"; } }
            internal string ToLevel { get { return level ?? "normal"; } }
            internal float Progress { get { return Running ? (float)fade.Value : 1f; } }
            internal Color ToneColor { get { return Running ? DesktopUi.Blend(fromTone, toTone, fade.Value) : toTone; } }
            internal ThemePalette Pigment { get { return Running ? ThemePalette.Blend(fromPalette, toPalette, fade.Value) : toPalette; } }

            internal void Set(AppConfig config, bool useDark, string nextLevel, bool still)
            {
                bool materialChanged = theme != config.Theme || accent != config.Accent || dark != useDark;
                if (materialChanged || level != nextLevel)
                {
                    fromTone = ToneColor;
                    fromPalette = Pigment;
                    fromLevel = materialChanged ? nextLevel : (level ?? nextLevel);
                    toTone = DesktopUi.Tone(nextLevel);
                    toPalette = Palette(config.Theme, config.Accent, useDark, nextLevel);
                    theme = config.Theme;
                    accent = config.Accent;
                    dark = useDark;
                    level = nextLevel;
                    fade.Snap(0);
                    fade.To(1, still || materialChanged ? 0 : 0.24);
                }
                if (still) fade.Snap(1);
            }

            internal void Advance(double dt) { fade.Advance(dt); }
        }

        internal sealed class SnowField
        {
            internal readonly Random Random = new Random(83);
            internal readonly Particle[] Flakes = new Particle[34];
            internal readonly Particle[] Puffs = new Particle[9];
            internal float[] Bed, Relief;
            internal PointF[] Ridge;
            internal double LastTime = -1;
            internal float LastFill;
            internal bool Boosted;
            internal int NextPuff;
        }

        internal struct Particle
        {
            internal float X, Y, Vx, Vy, Size, Age, Life;
        }

        private const int AuroraW = 64;
        private const int AuroraH = 24;
        private static readonly float[] HaloBloomLutSq = BuildHaloLutSq(2f / 16f);
        private static readonly float[] HaloVeilLutSq = BuildHaloLutSq(3f / 16f);

        private readonly Dictionary<Tuple<string, string, bool>, Sprites> sprites =
            new Dictionary<Tuple<string, string, bool>, Sprites>();
        private readonly Dictionary<Tuple<int, int, int, string, bool>, Bitmap> frostSkins =
            new Dictionary<Tuple<int, int, int, string, bool>, Bitmap>();
        private readonly ImageAttributes[] opacity = new ImageAttributes[33];
        private readonly PointF[] stampPoints = new PointF[3];
        private readonly MotionValue boost = new MotionValue();
        private Bitmap auroraCanvas;
        private int[] auroraPixels;
        private ImageAttributes tileFlipAttrs;
        private double clock;

        internal double Time { get { return clock; } }
        internal float Boost { get { return (float)boost.Value; } }

        internal void Advance(double dt, bool probing)
        {
            clock += dt;
            boost.To(probing ? 1 : 0, 0.6);
            boost.Advance(dt);
        }

        internal static Color Rgb(int hex)
        {
            return Color.FromArgb(255, (hex >> 16) & 255, (hex >> 8) & 255, hex & 255);
        }

        internal static Color Surface(AppConfig config, bool dark)
        {
            // The native shell uses the same panel and subtle-surface relationship as tokens.css.
            Color panel = Rgb(dark ? 0x20252f : 0xffffff);
            ThemePalette theme = Palette(config.Theme, config.Accent, dark);
            return DesktopUi.Blend(panel, theme.Bed, config.Theme == "minimal" ? 0 : dark ? 0.38 : 0.36);
        }

        internal static ThemePalette Palette(string theme, string accent, bool dark, string level = "normal")
        {
            Color accentColor = DesktopUi.Accent(accent);
            int[] ramp = Aurora;
            int bed = dark ? 0x202a44 : 0xeef2f7;
            int ink = dark ? 0x76eac0 : 0x09634d;
            int hot = dark ? 0xd7b4ff : 0x68359a;
            switch (theme)
            {
                case "liquid": ramp = Liquid; bed = dark ? 0x0d3936 : 0xe4f7f2; ink = dark ? 0x67e8f9 : 0x006576; hot = dark ? 0x99f6e4 : 0x005e57; break;
                case "cyber": ramp = Cyber; bed = 0x0b1020; ink = dark ? 0x9bbcff : 0x3d46a7; hot = dark ? 0xf5a5fa : 0x922778; break;
                case "snow": ramp = Snow; bed = dark ? 0x29304a : 0xedf0fa; ink = dark ? 0x93caff : 0x1757a4; hot = dark ? 0xc4b5fd : 0x56349c; break;
                case "minimal": bed = dark ? 0x313946 : 0xe9edf3; break;
            }
            string tone = Tone(level);
            if (tone == "warn") ramp = theme == "snow" ? SnowWarn : Warn;
            if (tone == "danger") ramp = theme == "snow" ? SnowDanger : theme == "liquid" ? LiquidDanger : Danger;
            bool minimal = theme == "minimal" && tone == "normal";
            var palette = new ThemePalette
            {
                Bed = Rgb(bed), A = Rgb(ramp[0]), Lead = Rgb(ramp[1]), B = Rgb(ramp[2]), Bridge = Rgb(ramp[3]),
                C = Rgb(ramp[4]), Glow = Rgb(ramp[5]), Ink = Rgb(ink), Hot = Rgb(hot),
                Muted = Rgb(dark ? 0xabb8ce : 0x526174)
            };
            if (minimal) palette.A = palette.Lead = palette.B = palette.Bridge = palette.C = palette.Glow =
                palette.Ink = palette.Hot = accentColor;
            if (tone != "normal")
            {
                palette.Ink = dark ? palette.Glow : DesktopUi.Blend(palette.A, Rgb(0x241631), 0.50);
                palette.Hot = palette.Ink;
            }
            palette.Bloom = theme == "aurora" && tone == "normal" ? Rgb(0x70ebbd) : palette.Glow;
            return palette;
        }

        private static string Tone(string level)
        {
            if (level == "error" || level == "danger") return "danger";
            return level == "warning" || level == "warn" ? "warn" : "normal";
        }

        private static double[] BuildLattice()
        {
            var values = new double[256];
            for (int i = 0; i < values.Length; i++)
            {
                double n = Math.Sin(i * 127.1 + 311.7) * 43758.5453;
                values[i] = n - Math.Floor(n);
            }
            return values;
        }

        private static double Noise(double x)
        {
            int i = (int)Math.Floor(x);
            double f = x - i;
            return Lattice[i & 255] + (Lattice[(i + 1) & 255] - Lattice[i & 255]) * f * f * (3 - 2 * f);
        }

        internal static double BarFxWind(double time, double boost)
        {
            return (Noise(time * 0.17) - 0.42) * 13 + 19 * boost +
                Math.Max(0, Noise(time * 0.39 + 21) - 0.68) * 36;
        }

        private Sprites GetSprites(string theme, string level, bool dark, ThemePalette p)
        {
            var key = Tuple.Create(theme, Tone(level), dark);
            Sprites material;
            if (sprites.TryGetValue(key, out material)) return material;
            material = new Sprites();
            sprites.Add(key, material);
            material.Light = MakeLight(p.Glow, 0);
            if (theme == "snow") BakeSnowSprites(material, dark);
            else if (theme == "liquid") BakeLiquidSprites(material);
            else if (theme == "cyber")
            {
                material.Spark = NewSprite();
                using (Bitmap light = MakeLight(p.C, 1))
                using (Graphics g = Graphics.FromImage(material.Spark))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.TranslateTransform(16, 16);
                    g.RotateTransform(-26);
                    g.DrawImage(light, -15, -5, 30, 10);
                }
            }
            return material;
        }

        private static Bitmap NewSprite() { return new Bitmap(32, 32, PixelFormat.Format32bppPArgb); }

        private static uint Premultiply(Color color, float alpha)
        {
            uint a = (uint)Math.Round(255 * Math.Max(0, Math.Min(1, alpha)));
            return (a << 24) | (((uint)color.R * a + 127) / 255 << 16) |
                (((uint)color.G * a + 127) / 255 << 8) | ((uint)color.B * a + 127) / 255;
        }

        // The little-endian uint holds premultiplied BGRA, including on transparent pixels.
        internal static uint BlendLight(uint destination, uint source, bool additive)
        {
            uint result = 0;
            for (int shift = 0; shift <= 24; shift += 8)
            {
                uint d = (destination >> shift) & 255, s = (source >> shift) & 255;
                uint channel = additive ? Math.Min(255u, d + s) : d + s - (d * s + 127) / 255;
                result |= channel << shift;
            }
            return result;
        }

        private static float LightFalloff(float x, float y, float core, float radius)
        {
            return Math.Max(0, Math.Min(1, (radius - (float)Math.Sqrt(x * x + y * y)) / (radius - core)));
        }

        private static Bitmap BakePixels(Func<float, float, uint> sample)
        {
            Bitmap bitmap = NewSprite();
            BitmapData bits = bitmap.LockBits(new Rectangle(0, 0, 32, 32), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                for (int y = 0; y < 32; y++)
                    for (int x = 0; x < 32; x++)
                        Marshal.WriteInt32(bits.Scan0, y * bits.Stride + x * 4, unchecked((int)sample(x + 0.5f, y + 0.5f)));
            }
            finally { bitmap.UnlockBits(bits); }
            return bitmap;
        }

        private static Bitmap MakeLight(Color color, float core)
        {
            return BakePixels(delegate(float x, float y)
            {
                float halo = LightFalloff(x - 16, y - 16, core, 16);
                return BlendLight(Premultiply(color, halo * halo * 0.82f),
                    Premultiply(Color.White, halo * halo * halo * 0.22f), false);
            });
        }

        private static void BakeSnowSprites(Sprites material, bool dark)
        {
            Color shade = Rgb(dark ? 0x92afde : 0x496184);
            float shadow = dark ? 0.20f : 0.36f;
            material.Powder = MakeLight(Color.White, 5);
            material.Flake = BakeSnowGrain(shade, shadow, Color.White, 5);
            material.Puff = BakeSnowGrain(shade, shadow, Rgb(dark ? 0xedf5ff : 0xf7fbff), 2);
            material.Crystal = NewSprite();
            using (Graphics g = Graphics.FromImage(material.Crystal))
            using (var crystal = new GraphicsPath(FillMode.Winding))
            using (var white = new SolidBrush(Color.White))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float[] arm = { -2.4f,-2, -1.8f,-6.1f, -4.8f,-8.8f, -4.4f,-9.5f, -1.4f,-8, 0,-13.4f,
                    1.4f,-8, 4.4f,-9.5f, 4.8f,-8.8f, 1.8f,-6.1f, 2.4f,-2, 0,1 };
                var points = new PointF[arm.Length / 2];
                for (int i = 0; i < 6; i++)
                {
                    double a = i * Tau / 6, sin = Math.Sin(a), cos = Math.Cos(a);
                    for (int j = 0; j < points.Length; j++)
                        points[j] = new PointF(14 + (float)(arm[j * 2] * cos - arm[j * 2 + 1] * sin),
                            14 + (float)(arm[j * 2] * sin + arm[j * 2 + 1] * cos));
                    crystal.AddPolygon(points);
                }
                // Several translucent, displaced silhouettes feather the contact shadow.
                g.TranslateTransform(2.6f, 3.4f);
                for (int i = 3; i >= 1; i--)
                    using (var pen = new Pen(DesktopUi.WithAlpha(shade, (int)(75 * shadow)), i * 1.8f) { LineJoin = LineJoin.Round })
                        g.DrawPath(pen, crystal);
                g.ResetTransform();
                g.FillPath(white, crystal);
            }
        }

        private static Bitmap BakeSnowGrain(Color shadow, float strength, Color flake, float core)
        {
            return BakePixels(delegate(float x, float y)
            {
                float a = LightFalloff(x - 13.5f, y - 13.5f, core, 13.5f);
                float b = LightFalloff(x - 19.5f, y - 20.5f, 4, 11.5f) * strength;
                return BlendLight(Premultiply(shadow, b), Premultiply(flake, a), false);
            });
        }

        private static void BakeLiquidSprites(Sprites material)
        {
            material.Bubble = BakePixels(delegate(float x, float y)
            {
                float lens = LightFalloff(x - 16, y - 16, 10.62f, 12.8f) * 0.43f;
                float glint = LightFalloff(x - 12, y - 11.5f, 2, 2.7f) * 0.86f;
                return BlendLight(Premultiply(Color.White, lens), Premultiply(Color.White, glint), true);
            });
            material.Burst = NewSprite();
            using (Bitmap glint = MakeLight(Color.White, 3.5f))
            using (Graphics g = Graphics.FromImage(material.Burst))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(glint, 9, 9, 14, 14);
                for (int i = 0; i < 5; i++)
                {
                    double angle = i * Tau / 5 - Math.PI / 2;
                    g.DrawImage(glint, 12.5f + 10 * (float)Math.Cos(angle), 12.5f + 10 * (float)Math.Sin(angle), 7, 7);
                }
            }
        }

        private Bitmap FrostSkin(RectangleF rect, float radius, float scale, string theme, bool dark)
        {
            int w = Math.Max(1, (int)Math.Round(rect.Width * scale)), h = Math.Max(1, (int)Math.Round(rect.Height * scale));
            var key = Tuple.Create(w, h, (int)Math.Round(radius * scale * 4), theme, dark);
            Bitmap bitmap;
            if (frostSkins.TryGetValue(key, out bitmap)) return bitmap;
            if (frostSkins.Count >= 24)
            {
                foreach (Bitmap old in frostSkins.Values) old.Dispose();
                frostSkins.Clear();
            }
            bitmap = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            frostSkins.Add(key, bitmap);
            RectangleF box = new RectangleF(0, 0, w / scale, h / scale);
            var random = new Random(unchecked(w * 73856093 ^ h * 19349663 ^ 83492791));
            using (Graphics g = Graphics.FromImage(bitmap))
            using (GraphicsPath clip = DesktopUi.Round(box, radius))
            using (var speck = new SolidBrush(Color.FromArgb(dark ? 115 : 140, Rgb(dark ? 0xe7f2ff : 0xffffff))))
            using (var rim = new Pen(Color.FromArgb(dark ? 87 : 176, Rgb(dark ? 0xedf6ff : 0xf9fcff)), 0.65f))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(scale, scale);
                g.SetClip(clip);
                using (var hazeShape = new GraphicsPath())
                {
                    hazeShape.AddEllipse(RectangleF.Inflate(box, box.Width * 0.11f, box.Height * 0.11f));
                    using (var haze = new PathGradientBrush(hazeShape))
                    {
                        haze.CenterColor = Color.FromArgb(dark ? 2 : 3, Rgb(dark ? 0xe7f1ff : 0xf4f7ff));
                        haze.SurroundColors = new[] { Color.FromArgb(dark ? 49 : 61, Rgb(dark ? 0xe7f1ff : 0xeff5ff)) };
                        g.FillRectangle(haze, box);
                    }
                }
                int grains = Math.Min(1200, (int)Math.Ceiling(box.Width * box.Height / 13));
                for (int i = 0; i < grains; i++)
                {
                    float x = (float)random.NextDouble() * box.Width, inset = (float)random.NextDouble();
                    float y = box.Height * inset * inset * 0.5f, r = 0.17f + 0.25f * (float)random.NextDouble();
                    g.FillEllipse(speck, x, i % 2 == 0 ? y : box.Height - y, 2 * r, 2 * r);
                }
                for (int edge = 0; edge < 2; edge++)
                {
                    float y = edge * box.Height, inward = edge == 0 ? 1 : -1;
                    Color fern = Rgb(dark ? 0xd9e9ff : 0xeff6ff);
                    FrostFern(g, Math.Min(4, box.Width * 0.08f), y, Math.Min(box.Width * 0.30f, 31),
                        inward * Math.Min(box.Height * 0.52f, 6), Color.FromArgb(dark ? 83 : 110, fern), random);
                    FrostFern(g, box.Right - Math.Min(5, box.Width * 0.08f), y, -Math.Min(box.Width * 0.30f, 21),
                        inward * Math.Min(box.Height * 0.38f, 4), Color.FromArgb(dark ? 60 : 90, fern), random);
                    for (float x = 25 + (float)random.NextDouble() * 30; x < box.Width - 16; x += 43 + (float)random.NextDouble() * 46)
                        FrostFern(g, x, y, (random.Next(2) == 0 ? -1 : 1) * (9 + 12 * (float)random.NextDouble()),
                            inward * Math.Min(3.6f, box.Height * 0.32f), Color.FromArgb(dark ? 48 : 76, fern), random);
                }
                g.DrawPath(rim, clip);
            }
            return bitmap;
        }

        private static void FrostFern(Graphics g, float x, float y, float run, float rise, Color color, Random random)
        {
            int nodes = 5 + random.Next(4);
            float bend = rise * (0.22f + 0.35f * (float)random.NextDouble());
            using (var spine = new Pen(color, 0.65f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var leaf = new Pen(color, 0.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawBezier(spine, x, y, x + run * 0.28f, y + (rise * 0.5f + bend) * 2 / 3,
                    x + run * 0.6133f, y + rise * 2 / 3 + bend * 2 / 3, x + run, y + rise);
                for (int j = 1; j < nodes; j++)
                {
                    float t = j / (float)nodes, u = 1 - t;
                    float jointX = x + run * (0.84f * u * t + t * t), jointY = y + rise * t + 2 * u * t * bend;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float dx = run * u * (0.12f + 0.16f * (float)random.NextDouble());
                        float dy = rise * u * (side < 0 ? -0.62f : 0.88f);
                        g.DrawLine(leaf, jointX, jointY, jointX + dx, jointY + dy);
                        if (u > 0.48f)
                            g.DrawLine(leaf, jointX + dx * 0.65f, jointY + dy * 0.65f, jointX + dx * 1.07f, jointY + dy * 0.77f);
                    }
                }
            }
        }

        internal void DrawBackdrop(Graphics g, RectangleF rect, float radius, AppConfig config, bool dark, string level,
            float intensity, bool still, float scale, SnowField snow, ThemePalette? pigment = null, StatusMotion motion = null)
        {
            if (config.Theme == "minimal") return;
            ThemePalette p = Palette(config.Theme, config.Accent, dark, level);
            Sprites material = config.Theme == "aurora" ? null : GetSprites(config.Theme, level, dark, p);
            Sprites prevMaterial = null;
            float mix = 1f;
            if ((config.Theme == "liquid" || config.Theme == "cyber") && motion != null && motion.Running &&
                Tone(motion.FromLevel) != Tone(motion.ToLevel))
            {
                ThemePalette fromP = Palette(config.Theme, config.Accent, dark, motion.FromLevel);
                prevMaterial = GetSprites(config.Theme, motion.FromLevel, dark, fromP);
                mix = motion.Progress;
            }
            GraphicsState saved = g.Save();
            using (GraphicsPath shape = DesktopUi.Round(rect, radius)) g.SetClip(shape, CombineMode.Intersect);
            DrawMaterial(g, rect, radius, config.Theme, pigment ?? p, material, dark, still, intensity, scale, snow, 1, prevMaterial, mix);
            g.Restore(saved);
        }

        internal void DrawBar(Graphics g, RectangleF rect, float ratio, string level, AppConfig config, bool dark,
            bool still, bool row, float scale, SnowField snow, ThemePalette? pigment = null, StatusMotion motion = null)
        {
            string theme = config.Theme;
            ThemePalette tokens = Palette(theme, config.Accent, dark, level);
            ThemePalette p = pigment ?? tokens;
            float radius = theme == "snow" ? (row ? 0.65f : 2f) : rect.Height * 0.5f;
            using (GraphicsPath shape = DesktopUi.Round(rect, radius))
            using (var bed = new SolidBrush(p.Bed))
            using (var rim = new Pen(DesktopUi.WithAlpha(p.B, 46), 0.8f))
            {
                g.FillPath(bed, shape);
                g.DrawPath(rim, shape);
            }
            float fill = Math.Min(1, Math.Max(0, ratio));
            if (fill > 0)
            {
                var filled = new RectangleF(rect.X, rect.Y, Math.Min(rect.Width, Math.Max(1f, rect.Width * fill)), rect.Height);
                using (GraphicsPath shape = DesktopUi.Round(filled, radius))
                using (var ramp = new LinearGradientBrush(filled, p.A, p.C, 0f))
                {
                    ramp.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { p.A, p.Lead, p.B, p.Bridge, p.C },
                        Positions = new[] { 0f, 0.25f, 0.50f, 0.75f, 1f }
                    };
                    g.FillPath(ramp, shape);
                    if (!row && theme != "minimal" && theme != "snow")
                    {
                        Sprites prevMaterial = null;
                        float mix = 1f;
                        if ((theme == "liquid" || theme == "cyber") && motion != null && motion.Running &&
                            Tone(motion.FromLevel) != Tone(motion.ToLevel))
                        {
                            ThemePalette fromP = Palette(theme, config.Accent, dark, motion.FromLevel);
                            prevMaterial = GetSprites(theme, motion.FromLevel, dark, fromP);
                            mix = motion.Progress;
                        }
                        GraphicsState saved = g.Save();
                        g.SetClip(shape, CombineMode.Intersect);
                        Sprites material = theme == "aurora" ? null : GetSprites(theme, level, dark, tokens);
                        DrawMaterial(g, filled, radius, theme, p, material, dark,
                            still, 0.85f, scale, null, 1, prevMaterial, mix);
                        g.Restore(saved);
                    }
                    else if (theme == "liquid")
                        using (var gloss = new Pen(Color.FromArgb(78, Color.White), 0.55f))
                            g.DrawLine(gloss, filled.Left + radius, filled.Top + 0.8f, Math.Max(filled.Left + radius, filled.Right - radius), filled.Top + 0.8f);
                }
            }
            if (!row && !still && boost.Value > 0.01)
            {
                float b = (float)boost.Value;
                float phase = (float)(Fraction(clock * 0.72) * 1.44 - 0.22);
                float bw = Math.Max(28f, rect.Width * 0.30f);
                float bx = rect.X + phase * rect.Width - bw * 0.5f;
                var sweepRect = new RectangleF(bx, rect.Y, bw, rect.Height);
                GraphicsState saved = g.Save();
                using (GraphicsPath shape = DesktopUi.Round(rect, radius))
                {
                    g.SetClip(shape, CombineMode.Intersect);
                    using (var sheen = new LinearGradientBrush(sweepRect, Color.Transparent, Color.Transparent, 0f))
                    {
                        sheen.InterpolationColors = new ColorBlend
                        {
                            Colors = new[] { Color.Transparent, Color.FromArgb((int)(96 * b), 255, 255, 255), Color.Transparent },
                            Positions = new[] { 0f, 0.5f, 1f }
                        };
                        g.FillRectangle(sheen, sweepRect);
                    }
                }
                g.Restore(saved);
            }
            if (!row && theme == "snow")
                DrawSnow(g, rect, radius, dark, still, scale, GetSprites(theme, level, dark, tokens), snow, fill, 0.84f, false);
        }

        internal static void DrawRing(Graphics g, RectangleF rect, float sweep, float start, ThemePalette p, Color status)
        {
            using (var bed = new Pen(DesktopUi.WithAlpha(p.B, 60), 2.1f))
                g.DrawEllipse(bed, rect);
            for (int i = 0; i < 16; i++)
            {
                Color c = DesktopUi.Blend(p.At(i / 15.0), status, 0.24);
                using (var pen = new Pen(c, 2.2f))
                {
                    pen.StartCap = i == 0 ? LineCap.Round : LineCap.Flat;
                    pen.EndCap = i == 15 ? LineCap.Round : LineCap.Flat;
                    g.DrawArc(pen, rect, start + sweep / 16 * i, sweep / 16 + (i == 15 ? 0 : 0.6f));
                }
            }
        }

        private void DrawMaterial(Graphics g, RectangleF rect, float radius, string theme, ThemePalette p, Sprites m,
            bool dark, bool still, float strength, float scale, SnowField snow, float fill, Sprites prevSprites = null, float mix = 1f)
        {
            double t = still ? 0 : clock;
            float energy = still ? 0 : (float)boost.Value;
            float w = rect.Width, h = rect.Height;
            float x = rect.Left, y = rect.Top;
            bool blending = prevSprites != null && mix < 0.999f;
            switch (theme)
            {
                case "snow":
                    using (var haze = new LinearGradientBrush(rect, DesktopUi.WithAlpha(p.A, (int)(36 * strength)),
                        DesktopUi.WithAlpha(p.B, (int)(57 * strength)), 90f))
                        g.FillRectangle(haze, rect);
                    DrawSnow(g, rect, radius, dark, still, scale, m, snow, fill, strength, true);
                    break;
                case "liquid":
                    using (var wave = new GraphicsPath())
                    {
                        float water = rect.Top + h * 0.48f;
                        var points = new PointF[18];
                        for (int i = 0; i <= 15; i++)
                        {
                            float f = i / 15f;
                            points[i] = new PointF(x + w * f, water + h * (float)(0.11 * Math.Sin(f * 9 - t * 2.25) +
                                0.05 * Math.Sin(f * 15 - t * 3.1)));
                        }
                        points[16] = new PointF(rect.Right, rect.Bottom);
                        points[17] = new PointF(x, rect.Bottom);
                        wave.AddPolygon(points);
                        using (var fluid = new LinearGradientBrush(rect, DesktopUi.WithAlpha(p.C, (int)(54 * strength)),
                            DesktopUi.WithAlpha(p.A, (int)(102 * strength)), 90f))
                            g.FillPath(fluid, wave);
                    }
                    if (blending)
                    {
                        Stamp(g, prevSprites.Light, x + w * 0.33f, y + h * 0.38f, w * 0.8f, h * 0.46f, 0.42f * strength * (1f - mix));
                        Stamp(g, m.Light, x + w * 0.33f, y + h * 0.38f, w * 0.8f, h * 0.46f, 0.42f * strength * mix);
                    }
                    else
                        Stamp(g, m.Light, x + w * 0.33f, y + h * 0.38f, w * 0.8f, h * 0.46f, 0.42f * strength);
                    for (int i = 0; i < 6 + 4 * energy; i++)
                    {
                        float rise = (float)Fraction(t * (0.45 + i * 0.047) + i * 0.618);
                        bool pop = rise > 0.84f;
                        float bx = x + w * (float)(0.07 + 0.86 * Fraction(i * 0.382 + Math.Sin(t + i) * 0.06));
                        float diameter = Math.Min(h * 0.5f, 2f + (i % 3) * 1.45f);
                        Stamp(g, pop ? m.Burst : m.Bubble, bx, y + h * (0.93f - rise * 0.66f),
                            diameter, diameter, strength * (pop ? (1 - rise) * 2.6f : 0.62f));
                    }
                    break;
                case "cyber":
                    using (var scan = new Pen(DesktopUi.WithAlpha(p.A, (int)(40 * strength)), 0.66f))
                        for (float line = y + 1; line < rect.Bottom; line += 3.4f)
                            g.DrawLine(scan, x, line, rect.Right, line);
                    float head = x + w * (float)(Fraction(t * 0.31) * 1.35 - 0.14);
                    if (blending)
                    {
                        Stamp(g, prevSprites.Light, head, y + h * 0.48f, w * 0.42f, h * 1.9f, strength * 0.65f * (1f - mix));
                        Stamp(g, m.Light, head, y + h * 0.48f, w * 0.42f, h * 1.9f, strength * 0.65f * mix);
                    }
                    else
                        Stamp(g, m.Light, head, y + h * 0.48f, w * 0.42f, h * 1.9f, strength * 0.65f);
                    for (int i = 0; i < 7 + energy * 4; i++)
                    {
                        float run = (float)Fraction(t * (0.41 + i * 0.05) + i * 0.719);
                        float sx = x + w * run, sy = y + h * (0.32f + (i % 4) * 0.16f);
                        float sd = 5 + i % 3 * 3;
                        float sa = strength * (0.32f + 0.42f * energy);
                        if (blending)
                        {
                            Stamp(g, prevSprites.Spark, sx, sy, sd, sd, sa * (1f - mix));
                            Stamp(g, m.Spark, sx, sy, sd, sd, sa * mix);
                        }
                        else
                            Stamp(g, m.Spark, sx, sy, sd, sd, sa);
                    }
                    if (!still && Fraction(t * 0.42) > 0.942)
                    {
                        using (var red = new Pen(Color.FromArgb(92, Rgb(0xff5378)), 0.85f))
                        using (var blue = new Pen(Color.FromArgb(123, Rgb(0x58e3fc)), 0.85f))
                        {
                            g.DrawLine(red, x + w * 0.15f, y + h * 0.40f, x + w * 0.83f, y + h * 0.40f);
                            g.DrawLine(blue, x + w * 0.22f, y + h * 0.51f, x + w * 0.91f, y + h * 0.51f);
                        }
                    }
                    break;
                case "aurora":
                    DrawAuroraFast(g, rect, p, dark, t, energy, strength);
                    break;
            }
        }

        private static float[] BuildHaloLutSq(float coreRatio)
        {
            var lut = new float[257];
            float denom = Math.Max(0.001f, 1f - coreRatio);
            for (int i = 0; i < lut.Length; i++)
            {
                float r = (float)Math.Sqrt(i / 256.0);
                lut[i] = Math.Max(0f, Math.Min(1f, (1f - r) / denom));
            }
            return lut;
        }

        private ImageAttributes TileFlipAttrs()
        {
            if (tileFlipAttrs == null)
            {
                tileFlipAttrs = new ImageAttributes();
                tileFlipAttrs.SetWrapMode(WrapMode.TileFlipXY);
            }
            return tileFlipAttrs;
        }

        private void DrawAuroraFast(Graphics g, RectangleF rect, ThemePalette p, bool dark, double t, float energy, float strength)
        {
            if (auroraCanvas == null)
            {
                auroraCanvas = new Bitmap(AuroraW, AuroraH, PixelFormat.Format32bppPArgb);
                auroraPixels = new int[AuroraW * AuroraH];
            }
            Array.Clear(auroraPixels, 0, auroraPixels.Length);
            float bloomStrength = strength * (0.22f + energy * 0.08f);
            float veilStrength = strength * (dark ? 0.41f : 0.52f);
            double sinT = Math.Sin(t);
            for (int i = 0; i < 7; i++)
            {
                float f = i / 6f;
                double band = Math.Sin(f * 5.4 + t * 1.6);
                float cx = f * AuroraW;
                float cy = (0.58f + 0.23f * (float)band) * AuroraH;
                Color veilCol = p.At(Fraction(f * 0.86 + 0.08 + 0.08 * sinT));
                BlendCloud(auroraPixels, cx, cy, AuroraW * 0.24f, AuroraH * 0.68f, p.Bloom, HaloBloomLutSq, bloomStrength);
                BlendCloud(auroraPixels, cx, cy, AuroraW * 0.22f, AuroraH * 0.455f, veilCol, HaloVeilLutSq, veilStrength);
            }

            BitmapData bits = auroraCanvas.LockBits(new Rectangle(0, 0, AuroraW, AuroraH), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                Marshal.Copy(auroraPixels, 0, bits.Scan0, auroraPixels.Length);
            }
            finally
            {
                auroraCanvas.UnlockBits(bits);
            }

            InterpolationMode prevInterp = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.Bilinear;
            stampPoints[0] = new PointF(rect.Left, rect.Top);
            stampPoints[1] = new PointF(rect.Right, rect.Top);
            stampPoints[2] = new PointF(rect.Left, rect.Bottom);
            g.DrawImage(auroraCanvas, stampPoints, new RectangleF(0, 0, AuroraW, AuroraH), GraphicsUnit.Pixel, TileFlipAttrs());
            g.InterpolationMode = prevInterp;

            float sparkStrength = Math.Max(0f, Math.Min(1f, strength * (0.60f + energy * 0.26f)));
            int outerAlpha = (int)Math.Round(130 * sparkStrength);
            int coreAlpha = (int)Math.Round(195 * sparkStrength);
            if (outerAlpha > 1)
            {
                using (var glowBrush = new SolidBrush(Color.FromArgb(outerAlpha, p.Glow.R, p.Glow.G, p.Glow.B)))
                using (var coreBrush = new SolidBrush(Color.FromArgb(coreAlpha, 255, 255, 255)))
                {
                    float w = rect.Width, h = rect.Height, x = rect.Left, y = rect.Top;
                    for (int i = 0; i < 7; i++)
                    {
                        float f = i / 6f;
                        float sx = x + w * (float)Fraction(f + t * 0.12);
                        float sy = y + h * (0.24f + f * 0.40f);
                        float d = 4f + (i % 3) * 2f;
                        float r = d * 0.5f;
                        g.FillEllipse(glowBrush, sx - r, sy - r, d, d);
                        float cd = d * 0.36f;
                        g.FillEllipse(coreBrush, sx - cd * 0.5f, sy - cd * 0.5f, cd, cd);
                    }
                }
            }
        }

        private static void BlendCloud(int[] pixels, float cx, float cy, float rx, float ry, Color col, float[] lut, float layerStrength)
        {
            if (layerStrength <= 0.002f || rx <= 0.5f || ry <= 0.5f) return;
            int x0 = Math.Max(0, (int)Math.Floor(cx - rx));
            int x1 = Math.Min(AuroraW - 1, (int)Math.Ceiling(cx + rx));
            int y0 = Math.Max(0, (int)Math.Floor(cy - ry));
            int y1 = Math.Min(AuroraH - 1, (int)Math.Ceiling(cy + ry));
            float invRx2 = 1f / (rx * rx);
            float invRy2 = 1f / (ry * ry);
            float cr = col.R / 255f, cg = col.G / 255f, cb = col.B / 255f;
            float ls = Math.Min(1f, layerStrength);
            for (int y = y0; y <= y1; y++)
            {
                float dy = y + 0.5f - cy;
                float dy2 = dy * dy * invRy2;
                int row = y * AuroraW;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x + 0.5f - cx;
                    float d2 = dx * dx * invRx2 + dy2;
                    if (d2 >= 1f) continue;
                    int idx = Math.Max(0, Math.Min(256, (int)(d2 * 256f)));
                    float halo = lut[idx];
                    if (halo <= 0.002f) continue;
                    float h2 = halo * halo;
                    float a1 = h2 * 0.82f;
                    float a2 = h2 * halo * 0.22f;
                    float sr = cr * a1;
                    float sg = cg * a1;
                    float sb = cb * a1;
                    float sa = (a1 + a2 - a1 * a2) * ls;
                    sr = (sr + a2 - sr * a2) * ls;
                    sg = (sg + a2 - sg * a2) * ls;
                    sb = (sb + a2 - sb * a2) * ls;

                    int dst = pixels[row + x];
                    float invSa = 1f - sa;
                    float da = ((dst >> 24) & 255) / 255f;
                    float dr = ((dst >> 16) & 255) / 255f;
                    float dg = ((dst >> 8) & 255) / 255f;
                    float db = (dst & 255) / 255f;

                    int oa = Math.Min(255, Math.Max(0, (int)Math.Round((sa + da * invSa) * 255f)));
                    int or_ = Math.Min(oa, Math.Max(0, (int)Math.Round((sr + dr * invSa) * 255f)));
                    int og = Math.Min(oa, Math.Max(0, (int)Math.Round((sg + dg * invSa) * 255f)));
                    int ob = Math.Min(oa, Math.Max(0, (int)Math.Round((sb + db * invSa) * 255f)));
                    pixels[row + x] = (oa << 24) | (or_ << 16) | (og << 8) | ob;
                }
            }
        }

        private static double Fraction(double value) { return value - Math.Floor(value); }

        private void Stamp(Graphics g, Bitmap image, float x, float y, float w, float h, float strength)
        {
            int alpha = Math.Max(0, Math.Min(32, (int)Math.Round(strength * 32)));
            if (alpha == 0) return;
            if (opacity[alpha] == null)
            {
                opacity[alpha] = new ImageAttributes();
                opacity[alpha].SetColorMatrix(new ColorMatrix { Matrix33 = alpha / 32f });
            }
            // The PointF overload keeps particles at subpixel coordinates under the DPI transform.
            stampPoints[0] = new PointF(x - w / 2, y - h / 2);
            stampPoints[1] = new PointF(x + w / 2, y - h / 2);
            stampPoints[2] = new PointF(x - w / 2, y + h / 2);
            g.DrawImage(image, stampPoints, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, opacity[alpha]);
        }

        private void DrawSnow(Graphics g, RectangleF rect, float radius, bool dark, bool still, float scale,
            Sprites m, SnowField s, float fill, float strength, bool backdrop)
        {
            g.DrawImage(FrostSkin(rect, radius, scale, "snow", dark), rect);
            if (s == null) return;
            int cells = Math.Max(3, (int)Math.Ceiling(rect.Width / 3f) + 1);
            if (s.Bed == null || cells != s.Bed.Length)
            {
                s.Bed = new float[cells];
                s.Ridge = new PointF[2 * cells];
                s.Relief = new float[cells];
                for (int i = 0; i < cells; i++)
                {
                    s.Relief[i] = 0.65f + (float)Noise(i * 0.37) * 0.57f;
                    s.Bed[i] = 0.37f + 0.67f * (float)Noise(i * 0.26 + 10);
                }
                Array.Clear(s.Flakes, 0, s.Flakes.Length);
                Array.Clear(s.Puffs, 0, s.Puffs.Length);
                s.LastTime = clock;
            }

            float dt = still ? 0 : (float)Math.Min(0.05, clock - s.LastTime);
            s.LastTime = clock;
            float spacing = rect.Width / (cells - 1);
            int cut = fill > 0 ? (int)(fill * (cells - 1)) : -1;
            float wind = (float)BarFxWind(clock, boost.Value);
            float floor = backdrop ? rect.Height * 0.92f : 0;
            bool boosted = !still && boost.Value > 0.48;
            if (dt > 0)
            {
                if (boosted && !s.Boosted)
                    for (int i = 0; i < 5; i++) EmitPuff(s, rect.Width * (0.14f + 0.16f * i), floor);
                if (s.LastFill - fill > 0.03f) EmitPuff(s, rect.Width * fill, floor);
                SettleSnow(s.Bed, dt, cut);
            }
            s.Boosted = boosted;
            s.LastFill = fill;

            radius = Math.Min(radius, rect.Height / 2);
            for (int i = 0; i < cells; i++)
            {
                float x = i * spacing;
                float arc = RimAt(x, rect.Width, radius);
                float lip = backdrop ? floor - arc : arc;
                float depth = Math.Min(i <= cut ? 3.8f : 0.95f, s.Bed[i]) * s.Relief[i];
                s.Ridge[i] = new PointF(rect.X + x, rect.Y + lip - depth);
                s.Ridge[s.Ridge.Length - 1 - i] = new PointF(rect.X + x, rect.Y + lip + Math.Min(rect.Height * 0.28f, 0.92f * depth));
            }
            using (var drift = new GraphicsPath())
            using (var ice = new LinearGradientBrush(new RectangleF(rect.X, rect.Y + floor - 4 - (backdrop ? radius : 0), rect.Width, 6 + radius),
                Color.White, Color.FromArgb(dark ? 188 : 209, Rgb(dark ? 0xccdcf1 : 0xcfdef3)), 90f))
            using (var rim = new Pen(Color.FromArgb(dark ? 58 : 79, Rgb(dark ? 0xc3dbf8 : 0x718cad)), 0.55f))
            {
                drift.AddCurve(s.Ridge, 0, cells - 1, 0.55f);
                drift.AddCurve(s.Ridge, cells, cells - 1, 0.55f);
                drift.CloseFigure();
                g.FillPath(ice, drift);
                g.DrawPath(rim, drift);
            }
            if (still)
            {
                if (backdrop)
                    for (int i = 0; i < 8; i++)
                        Stamp(g, i % 3 == 0 ? m.Crystal : m.Flake, rect.Left + rect.Width * (float)Noise(i * 11.25 + 2),
                            rect.Top + rect.Height * (float)Noise(i * 5.36 + 7), 4, 4, strength * 0.62f);
                return;
            }
            if (!dark)
                Stamp(g, m.Powder, rect.X + rect.Width / 2, rect.Top - 2, rect.Width, 11f, 0.16f * strength);
            int count = Math.Min(s.Flakes.Length, (int)((6 + rect.Width / 26) * (dark ? 1 : 2.08) + boost.Value * 7));
            for (int i = 0; i < count; i++)
            {
                Particle a = s.Flakes[i];
                if (a.Life == 0 || a.Age >= a.Life || a.X < -3 || a.X > rect.Width + 3)
                {
                    a = new Particle { X = (float)s.Random.NextDouble() * rect.Width,
                        Y = -3 + (float)s.Random.NextDouble() * (backdrop ? floor * 0.82f : -12),
                        Vy = 10 + (float)s.Random.NextDouble() * 12, Vx = (float)s.Random.NextDouble() * 8 - 4,
                        Life = backdrop ? 3.5f : 1.5f, Size = (i % 4 == 0 ? 5.5f : 2.7f) * (dark ? 1 : 1.05f) };
                }
                a.Age += dt;
                a.X += dt * (a.Vx + wind * 0.23f);
                a.Y += dt * a.Vy;
                float arc = RimAt(a.X, rect.Width, radius);
                float lip = backdrop ? floor - arc : arc;
                if (dt > 0 && a.Y >= lip)
                {
                    int j = Math.Max(0, Math.Min(cells - 1, (int)Math.Round(a.X / spacing)));
                    DepositSnow(s.Bed, j, 0.21f, cut);
                    if (i % 4 == 0) EmitPuff(s, a.X, lip);
                    a.Age = a.Life;
                }
                else Stamp(g, i % 4 == 0 ? m.Crystal : m.Flake, rect.X + a.X, rect.Y + a.Y,
                    a.Size, a.Size, strength * Math.Min(0.92f, a.Age * 3 + 0.2f));
                s.Flakes[i] = a;
            }
            for (int i = 0; i < s.Puffs.Length; i++)
            {
                Particle a = s.Puffs[i];
                if (a.Age >= a.Life) continue;
                a.Age += dt;
                a.X += a.Vx * dt;
                a.Y += a.Vy * dt;
                a.Vy += 25 * dt;
                float fraction = a.Age / a.Life;
                float size = a.Size * (1 + 0.35f * fraction);
                Stamp(g, m.Puff, rect.X + a.X, rect.Y + a.Y, size, size,
                    strength * Math.Min(1, fraction * 12) * (1 - fraction));
                s.Puffs[i] = a;
            }
        }

        private static float RimAt(float x, float width, float radius)
        {
            float edge = Math.Max(0, radius - Math.Min(x, width - x));
            return radius - (float)Math.Sqrt(Math.Max(0, radius * radius - edge * edge));
        }

        private static void EmitPuff(SnowField s, float x, float y)
        {
            s.Puffs[s.NextPuff++ % s.Puffs.Length] = new Particle { X = x, Y = y - 1,
                Vx = (float)s.Random.NextDouble() * 28 - 14, Vy = -10 - (float)s.Random.NextDouble() * 9,
                Size = 3 + (float)s.Random.NextDouble() * 3, Life = 0.38f + (float)s.Random.NextDouble() * 0.29f };
        }

        internal static void DepositSnow(float[] bed, int index, float amount, int filledIndex)
        {
            for (int k = 0; k < SnowKernel.Length; k++)
            {
                int j = index + k - 2;
                if (j >= 0 && j < bed.Length)
                    bed[j] = Math.Max(0, Math.Min(j <= filledIndex ? 3.8f : 0.95f, bed[j] + amount * SnowKernel[k]));
            }
        }

        internal static void SettleSnow(float[] bed, float dt, int filledIndex)
        {
            float previous = bed[0];
            for (int i = 0; i < bed.Length; i++)
            {
                float height = bed[i], next = i + 1 < bed.Length ? bed[i + 1] : height;
                bed[i] = Math.Max(0, Math.Min(i <= filledIndex ? 3.8f : 0.95f,
                    height + dt * (1.65f * (previous + next - 2 * height) - 0.024f * height)));
                previous = height;
            }
        }

        public void Dispose()
        {
            foreach (Sprites value in sprites.Values) value.Dispose();
            sprites.Clear();
            foreach (Bitmap value in frostSkins.Values) value.Dispose();
            frostSkins.Clear();
            foreach (ImageAttributes value in opacity)
                if (value != null) value.Dispose();
            Array.Clear(opacity, 0, opacity.Length);
            if (auroraCanvas != null) { auroraCanvas.Dispose(); auroraCanvas = null; }
            auroraPixels = null;
            if (tileFlipAttrs != null) { tileFlipAttrs.Dispose(); tileFlipAttrs = null; }
        }
    }
}
