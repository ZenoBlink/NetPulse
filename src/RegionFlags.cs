using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace NetPulse
{
    internal static class RegionFlags
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "JP", "日本" }, { "US", "美国" }, { "SG", "新加坡" }, { "HK", "香港" },
            { "TW", "台湾" }, { "KR", "韩国" }, { "CN", "中国大陆" }, { "MO", "澳门" },
            { "GB", "英国" }, { "DE", "德国" }, { "FR", "法国" }, { "NL", "荷兰" },
            { "CA", "加拿大" }, { "AU", "澳大利亚" }, { "NZ", "新西兰" }, { "CH", "瑞士" },
            { "SE", "瑞典" }, { "FI", "芬兰" }, { "NO", "挪威" }, { "DK", "丹麦" },
            { "IE", "爱尔兰" }, { "IT", "意大利" }, { "ES", "西班牙" }, { "PT", "葡萄牙" },
            { "PL", "波兰" }, { "AT", "奥地利" }, { "BE", "比利时" }, { "CZ", "捷克" },
            { "RU", "俄罗斯" }, { "UA", "乌克兰" }, { "TR", "土耳其" }, { "LU", "卢森堡" },
            { "RO", "罗马尼亚" }, { "HU", "匈牙利" }, { "GR", "希腊" }, { "BG", "保加利亚" },
            { "IS", "冰岛" }, { "EE", "爱沙尼亚" }, { "LV", "拉脱维亚" }, { "LT", "立陶宛" },
            { "SK", "斯洛伐克" }, { "IN", "印度" }, { "TH", "泰国" }, { "VN", "越南" },
            { "MY", "马来西亚" }, { "ID", "印度尼西亚" }, { "PH", "菲律宾" }, { "PK", "巴基斯坦" },
            { "BD", "孟加拉" }, { "KH", "柬埔寨" }, { "AE", "阿联酋" }, { "IL", "以色列" },
            { "SA", "沙特" }, { "BR", "巴西" }, { "AR", "阿根廷" }, { "MX", "墨西哥" },
            { "CL", "智利" }, { "CO", "哥伦比亚" }, { "ZA", "南非" }, { "EG", "埃及" },
            { "NG", "尼日利亚" }, { "T1", "Tor 出口" }
        };

        internal static string NormalizeCode(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string code = value.Trim().ToUpperInvariant();
            if (code.Length != 2) return "";
            if (code == "XX") return "";
            if (code == "T1") return code;
            char a = code[0], b = code[1];
            if (a < 'A' || a > 'Z' || b < 'A' || b > 'Z') return "";
            return code;
        }

        internal static string CountryName(string code)
        {
            string norm = NormalizeCode(code);
            if (norm.Length == 0) return "";
            string name;
            return Names.TryGetValue(norm, out name) ? name : norm;
        }

        internal static void Draw(Graphics g, RectangleF rect, string code, bool dark)
        {
            string norm = NormalizeCode(code);
            if (norm.Length == 0) return;

            GraphicsState saved = g.Save();
            using (GraphicsPath clip = DesktopUi.Round(rect, 2f))
            {
                g.SetClip(clip, CombineMode.Intersect);
                if (!DrawKnownFlag(g, rect, norm))
                    DrawCodeBadge(g, rect, norm);
            }
            g.Restore(saved);

            using (GraphicsPath rimPath = DesktopUi.Round(rect, 2f))
            using (var rim = new Pen(Color.FromArgb(dark ? 78 : 62, dark ? 255 : 15, dark ? 255 : 23, dark ? 255 : 42), 0.65f))
                g.DrawPath(rim, rimPath);
        }

        private static bool DrawKnownFlag(Graphics g, RectangleF r, string code)
        {
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            switch (code)
            {
                case "JP":
                    FillRect(g, r, Color.White);
                    FillCircle(g, x + w * 0.5f, y + h * 0.5f, h * 0.30f, Color.FromArgb(188, 0, 45));
                    return true;
                case "US":
                    FillRect(g, r, Color.White);
                    Color usRed = Color.FromArgb(178, 34, 52);
                    for (int i = 0; i < 7; i += 2)
                        FillRect(g, new RectangleF(x, y + h * i / 7f, w, h / 7f + 0.25f), usRed);
                    FillRect(g, new RectangleF(x, y, w * 0.44f, h * 4f / 7f), Color.FromArgb(60, 59, 110));
                    for (int row = 0; row < 3; row++)
                    {
                        for (int col = 0; col < 3; col++)
                            FillCircle(g, x + w * (0.09f + col * 0.13f), y + h * (0.12f + row * 0.16f), h * 0.045f, Color.White);
                    }
                    return true;
                case "SG":
                    FillHorizontal(g, r, Color.FromArgb(239, 51, 64), Color.White);
                    DrawCrescent(g, x + w * 0.21f, y + h * 0.25f, h * 0.16f, Color.White, Color.FromArgb(239, 51, 64));
                    FillCircle(g, x + w * 0.31f, y + h * 0.18f, h * 0.045f, Color.White);
                    FillCircle(g, x + w * 0.35f, y + h * 0.25f, h * 0.045f, Color.White);
                    FillCircle(g, x + w * 0.31f, y + h * 0.33f, h * 0.045f, Color.White);
                    return true;
                case "HK":
                    FillRect(g, r, Color.FromArgb(222, 41, 16));
                    for (int i = 0; i < 5; i++)
                    {
                        double a = -Math.PI / 2.0 + i * (2.0 * Math.PI / 5.0);
                        float px = x + w * 0.5f + (float)Math.Cos(a) * h * 0.19f;
                        float py = y + h * 0.5f + (float)Math.Sin(a) * h * 0.19f;
                        FillCircle(g, px, py, h * 0.115f, Color.White);
                    }
                    FillCircle(g, x + w * 0.5f, y + h * 0.5f, h * 0.07f, Color.FromArgb(222, 41, 16));
                    return true;
                case "TW":
                    FillRect(g, r, Color.FromArgb(254, 0, 0));
                    FillRect(g, new RectangleF(x, y, w * 0.5f, h * 0.52f), Color.FromArgb(0, 0, 149));
                    DrawStar(g, x + w * 0.25f, y + h * 0.26f, h * 0.16f, h * 0.09f, 8, Color.White);
                    return true;
                case "KR":
                    FillRect(g, r, Color.White);
                    float krCx = x + w * 0.5f, krCy = y + h * 0.5f, krR = h * 0.23f;
                    using (var topRed = new SolidBrush(Color.FromArgb(205, 46, 58)))
                    using (var botBlue = new SolidBrush(Color.FromArgb(0, 71, 160)))
                    {
                        var box = new RectangleF(krCx - krR, krCy - krR, krR * 2f, krR * 2f);
                        g.FillPie(topRed, box.X, box.Y, box.Width, box.Height, 180f, 180f);
                        g.FillPie(botBlue, box.X, box.Y, box.Width, box.Height, 0f, 180f);
                    }
                    using (var bar = new Pen(Color.FromArgb(25, 25, 28), 0.9f))
                    {
                        g.DrawLine(bar, x + w * 0.14f, y + h * 0.28f, x + w * 0.26f, y + h * 0.14f);
                        g.DrawLine(bar, x + w * 0.74f, y + h * 0.14f, x + w * 0.86f, y + h * 0.28f);
                        g.DrawLine(bar, x + w * 0.14f, y + h * 0.72f, x + w * 0.26f, y + h * 0.86f);
                        g.DrawLine(bar, x + w * 0.74f, y + h * 0.86f, x + w * 0.86f, y + h * 0.72f);
                    }
                    return true;
                case "CN":
                    FillRect(g, r, Color.FromArgb(222, 41, 16));
                    Color cnGold = Color.FromArgb(255, 222, 0);
                    DrawStar(g, x + w * 0.20f, y + h * 0.28f, h * 0.15f, h * 0.06f, 5, cnGold);
                    FillCircle(g, x + w * 0.35f, y + h * 0.14f, h * 0.045f, cnGold);
                    FillCircle(g, x + w * 0.40f, y + h * 0.24f, h * 0.045f, cnGold);
                    FillCircle(g, x + w * 0.39f, y + h * 0.37f, h * 0.045f, cnGold);
                    FillCircle(g, x + w * 0.34f, y + h * 0.46f, h * 0.045f, cnGold);
                    return true;
                case "MO":
                    FillRect(g, r, Color.FromArgb(0, 120, 94));
                    FillCircle(g, x + w * 0.5f, y + h * 0.58f, h * 0.16f, Color.White);
                    FillCircle(g, x + w * 0.37f, y + h * 0.60f, h * 0.10f, Color.White);
                    FillCircle(g, x + w * 0.63f, y + h * 0.60f, h * 0.10f, Color.White);
                    Color moGold = Color.FromArgb(255, 215, 0);
                    FillCircle(g, x + w * 0.5f, y + h * 0.26f, h * 0.065f, moGold);
                    FillCircle(g, x + w * 0.38f, y + h * 0.33f, h * 0.045f, moGold);
                    FillCircle(g, x + w * 0.62f, y + h * 0.33f, h * 0.045f, moGold);
                    return true;
                case "GB":
                    DrawUnionJack(g, r);
                    return true;
                case "AU":
                    FillRect(g, r, Color.FromArgb(0, 0, 139));
                    DrawUnionJack(g, new RectangleF(x, y, w * 0.5f, h * 0.5f));
                    FillCircle(g, x + w * 0.25f, y + h * 0.74f, h * 0.10f, Color.White);
                    FillCircle(g, x + w * 0.74f, y + h * 0.24f, h * 0.055f, Color.White);
                    FillCircle(g, x + w * 0.84f, y + h * 0.42f, h * 0.055f, Color.White);
                    FillCircle(g, x + w * 0.66f, y + h * 0.48f, h * 0.055f, Color.White);
                    FillCircle(g, x + w * 0.74f, y + h * 0.76f, h * 0.065f, Color.White);
                    return true;
                case "NZ":
                    FillRect(g, r, Color.FromArgb(0, 36, 125));
                    DrawUnionJack(g, new RectangleF(x, y, w * 0.5f, h * 0.5f));
                    Color nzRed = Color.FromArgb(204, 20, 43);
                    FillCircle(g, x + w * 0.75f, y + h * 0.24f, h * 0.065f, nzRed);
                    FillCircle(g, x + w * 0.85f, y + h * 0.45f, h * 0.065f, nzRed);
                    FillCircle(g, x + w * 0.66f, y + h * 0.48f, h * 0.065f, nzRed);
                    FillCircle(g, x + w * 0.75f, y + h * 0.76f, h * 0.075f, nzRed);
                    return true;
                case "DE":
                    FillHorizontal(g, r, Color.FromArgb(20, 20, 22), Color.FromArgb(221, 0, 0), Color.FromArgb(255, 206, 0));
                    return true;
                case "FR":
                    FillVertical(g, r, Color.FromArgb(0, 35, 149), Color.White, Color.FromArgb(237, 41, 57));
                    return true;
                case "NL":
                    FillHorizontal(g, r, Color.FromArgb(174, 28, 40), Color.White, Color.FromArgb(33, 70, 139));
                    return true;
                case "LU":
                    FillHorizontal(g, r, Color.FromArgb(234, 20, 29), Color.White, Color.FromArgb(81, 173, 218));
                    return true;
                case "CA":
                    Color caRed = Color.FromArgb(216, 6, 33);
                    FillRect(g, r, Color.White);
                    FillRect(g, new RectangleF(x, y, w * 0.26f, h), caRed);
                    FillRect(g, new RectangleF(x + w * 0.74f, y, w * 0.26f, h), caRed);
                    DrawStar(g, x + w * 0.5f, y + h * 0.48f, h * 0.24f, h * 0.11f, 5, caRed);
                    return true;
                case "CH":
                    FillRect(g, r, Color.FromArgb(213, 43, 30));
                    FillRect(g, new RectangleF(x + w * 0.42f, y + h * 0.20f, w * 0.16f, h * 0.60f), Color.White);
                    FillRect(g, new RectangleF(x + w * 0.29f, y + h * 0.39f, w * 0.42f, h * 0.22f), Color.White);
                    return true;
                case "SE":
                    DrawNordicCross(g, r, Color.FromArgb(0, 106, 167), Color.FromArgb(254, 204, 2), Color.Empty);
                    return true;
                case "FI":
                    DrawNordicCross(g, r, Color.White, Color.FromArgb(0, 53, 128), Color.Empty);
                    return true;
                case "NO":
                    DrawNordicCross(g, r, Color.FromArgb(186, 12, 47), Color.FromArgb(0, 32, 91), Color.White);
                    return true;
                case "DK":
                    DrawNordicCross(g, r, Color.FromArgb(200, 16, 46), Color.White, Color.Empty);
                    return true;
                case "IS":
                    DrawNordicCross(g, r, Color.FromArgb(2, 82, 156), Color.FromArgb(220, 30, 53), Color.White);
                    return true;
                case "IE":
                    FillVertical(g, r, Color.FromArgb(22, 155, 98), Color.White, Color.FromArgb(255, 136, 62));
                    return true;
                case "IT":
                    FillVertical(g, r, Color.FromArgb(0, 146, 70), Color.White, Color.FromArgb(206, 43, 55));
                    return true;
                case "ES":
                    FillRect(g, r, Color.FromArgb(170, 21, 27));
                    FillRect(g, new RectangleF(x, y + h * 0.25f, w, h * 0.50f), Color.FromArgb(241, 191, 0));
                    return true;
                case "PT":
                    FillRect(g, r, Color.FromArgb(255, 0, 0));
                    FillRect(g, new RectangleF(x, y, w * 0.40f, h), Color.FromArgb(0, 102, 0));
                    FillCircle(g, x + w * 0.40f, y + h * 0.5f, h * 0.17f, Color.FromArgb(255, 215, 0));
                    return true;
                case "PL":
                    FillHorizontal(g, r, Color.White, Color.FromArgb(220, 20, 60));
                    return true;
                case "AT":
                    FillHorizontal(g, r, Color.FromArgb(237, 41, 57), Color.White, Color.FromArgb(237, 41, 57));
                    return true;
                case "BE":
                    FillVertical(g, r, Color.FromArgb(20, 20, 22), Color.FromArgb(253, 218, 36), Color.FromArgb(239, 51, 64));
                    return true;
                case "RU":
                    FillHorizontal(g, r, Color.White, Color.FromArgb(0, 57, 166), Color.FromArgb(213, 43, 30));
                    return true;
                case "UA":
                    FillHorizontal(g, r, Color.FromArgb(0, 87, 183), Color.FromArgb(255, 215, 0));
                    return true;
                case "TR":
                    FillRect(g, r, Color.FromArgb(227, 10, 23));
                    DrawCrescent(g, x + w * 0.39f, y + h * 0.5f, h * 0.23f, Color.White, Color.FromArgb(227, 10, 23));
                    DrawStar(g, x + w * 0.62f, y + h * 0.5f, h * 0.13f, h * 0.055f, 5, Color.White);
                    return true;
                case "IN":
                    FillHorizontal(g, r, Color.FromArgb(255, 153, 51), Color.White, Color.FromArgb(19, 136, 8));
                    FillCircle(g, x + w * 0.5f, y + h * 0.5f, h * 0.11f, Color.FromArgb(0, 0, 128));
                    return true;
                case "TH":
                    FillRect(g, r, Color.FromArgb(165, 25, 49));
                    FillRect(g, new RectangleF(x, y + h * 0.17f, w, h * 0.66f), Color.White);
                    FillRect(g, new RectangleF(x, y + h * 0.33f, w, h * 0.34f), Color.FromArgb(45, 42, 74));
                    return true;
                case "VN":
                    FillRect(g, r, Color.FromArgb(218, 37, 29));
                    DrawStar(g, x + w * 0.5f, y + h * 0.5f, h * 0.26f, h * 0.105f, 5, Color.FromArgb(255, 205, 0));
                    return true;
                case "MY":
                    FillRect(g, r, Color.White);
                    Color myRed = Color.FromArgb(204, 0, 1);
                    for (int i = 0; i < 7; i += 2)
                        FillRect(g, new RectangleF(x, y + h * i / 7f, w, h / 7f + 0.25f), myRed);
                    FillRect(g, new RectangleF(x, y, w * 0.48f, h * 4f / 7f), Color.FromArgb(1, 0, 102));
                    DrawCrescent(g, x + w * 0.19f, y + h * 0.28f, h * 0.16f, Color.FromArgb(255, 204, 0), Color.FromArgb(1, 0, 102));
                    FillCircle(g, x + w * 0.33f, y + h * 0.28f, h * 0.085f, Color.FromArgb(255, 204, 0));
                    return true;
                case "ID":
                    FillHorizontal(g, r, Color.FromArgb(206, 17, 38), Color.White);
                    return true;
                case "PH":
                    FillHorizontal(g, r, Color.FromArgb(0, 56, 168), Color.FromArgb(206, 17, 38));
                    using (var white = new SolidBrush(Color.White))
                        g.FillPolygon(white, new[] { new PointF(x, y), new PointF(x + w * 0.44f, y + h * 0.5f), new PointF(x, y + h) });
                    FillCircle(g, x + w * 0.16f, y + h * 0.5f, h * 0.12f, Color.FromArgb(252, 209, 22));
                    return true;
                case "BR":
                    FillRect(g, r, Color.FromArgb(0, 155, 58));
                    using (var gold = new SolidBrush(Color.FromArgb(255, 223, 0)))
                        g.FillPolygon(gold, new[]
                        {
                            new PointF(x + w * 0.5f, y + h * 0.12f),
                            new PointF(x + w * 0.88f, y + h * 0.5f),
                            new PointF(x + w * 0.5f, y + h * 0.88f),
                            new PointF(x + w * 0.12f, y + h * 0.5f)
                        });
                    FillCircle(g, x + w * 0.5f, y + h * 0.5f, h * 0.18f, Color.FromArgb(0, 39, 118));
                    return true;
                case "AR":
                    FillHorizontal(g, r, Color.FromArgb(116, 172, 223), Color.White, Color.FromArgb(116, 172, 223));
                    FillCircle(g, x + w * 0.5f, y + h * 0.5f, h * 0.11f, Color.FromArgb(246, 180, 14));
                    return true;
                case "MX":
                    FillVertical(g, r, Color.FromArgb(0, 104, 71), Color.White, Color.FromArgb(206, 17, 38));
                    FillCircle(g, x + w * 0.5f, y + h * 0.5f, h * 0.11f, Color.FromArgb(139, 90, 43));
                    return true;
                case "CZ":
                    FillHorizontal(g, r, Color.White, Color.FromArgb(215, 20, 26));
                    using (var blue = new SolidBrush(Color.FromArgb(17, 69, 126)))
                        g.FillPolygon(blue, new[] { new PointF(x, y), new PointF(x + w * 0.48f, y + h * 0.5f), new PointF(x, y + h) });
                    return true;
                case "RO":
                    FillVertical(g, r, Color.FromArgb(0, 43, 127), Color.FromArgb(252, 209, 22), Color.FromArgb(206, 17, 38));
                    return true;
                case "HU":
                    FillHorizontal(g, r, Color.FromArgb(205, 42, 62), Color.White, Color.FromArgb(67, 111, 77));
                    return true;
                case "AE":
                    FillHorizontal(g, r, Color.FromArgb(0, 115, 47), Color.White, Color.FromArgb(20, 20, 22));
                    FillRect(g, new RectangleF(x, y, w * 0.27f, h), Color.FromArgb(255, 0, 0));
                    return true;
                case "IL":
                    FillRect(g, r, Color.White);
                    Color ilBlue = Color.FromArgb(0, 56, 184);
                    FillRect(g, new RectangleF(x, y + h * 0.12f, w, h * 0.14f), ilBlue);
                    FillRect(g, new RectangleF(x, y + h * 0.74f, w, h * 0.14f), ilBlue);
                    DrawStar(g, x + w * 0.5f, y + h * 0.5f, h * 0.17f, h * 0.09f, 6, ilBlue);
                    return true;
                default:
                    return false;
            }
        }

        private static void DrawCodeBadge(Graphics g, RectangleF r, string code)
        {
            int hash = (code[0] * 31 + code[1]) & 0x7FFFFFFF;
            Color[] colors =
            {
                Color.FromArgb(46, 110, 214), Color.FromArgb(22, 148, 114), Color.FromArgb(118, 86, 212),
                Color.FromArgb(204, 118, 30), Color.FromArgb(26, 142, 174), Color.FromArgb(196, 62, 102)
            };
            Color bg = code == "T1" ? Color.FromArgb(125, 70, 152) : colors[hash % colors.Length];
            FillRect(g, r, bg);
            float fontSize = Math.Max(6f, r.Height * 0.62f);
            using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            using (var ink = new SolidBrush(Color.White))
                g.DrawString(code, font, ink, r, fmt);
        }

        private static void FillRect(Graphics g, RectangleF r, Color color)
        {
            using (var b = new SolidBrush(color))
                g.FillRectangle(b, r);
        }

        private static void FillCircle(Graphics g, float cx, float cy, float radius, Color color)
        {
            using (var b = new SolidBrush(color))
                g.FillEllipse(b, cx - radius, cy - radius, radius * 2f, radius * 2f);
        }

        private static void FillHorizontal(Graphics g, RectangleF r, params Color[] bands)
        {
            float bh = r.Height / bands.Length;
            for (int i = 0; i < bands.Length; i++)
                FillRect(g, new RectangleF(r.X, r.Y + i * bh, r.Width, bh + 0.35f), bands[i]);
        }

        private static void FillVertical(Graphics g, RectangleF r, params Color[] bands)
        {
            float bw = r.Width / bands.Length;
            for (int i = 0; i < bands.Length; i++)
                FillRect(g, new RectangleF(r.X + i * bw, r.Y, bw + 0.35f, r.Height), bands[i]);
        }

        private static void DrawNordicCross(Graphics g, RectangleF r, Color bg, Color cross, Color border)
        {
            FillRect(g, r, bg);
            float vx = r.X + r.Width * 0.34f;
            float hy = r.Y + r.Height * 0.5f;
            if (!border.IsEmpty)
            {
                float bw = r.Height * 0.28f;
                FillRect(g, new RectangleF(vx - bw * 0.5f, r.Y, bw, r.Height), border);
                FillRect(g, new RectangleF(r.X, hy - bw * 0.5f, r.Width, bw), border);
            }
            float cw = border.IsEmpty ? r.Height * 0.22f : r.Height * 0.16f;
            FillRect(g, new RectangleF(vx - cw * 0.5f, r.Y, cw, r.Height), cross);
            FillRect(g, new RectangleF(r.X, hy - cw * 0.5f, r.Width, cw), cross);
        }

        private static void DrawUnionJack(Graphics g, RectangleF r)
        {
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            FillRect(g, r, Color.FromArgb(1, 33, 105));
            using (var whiteDiag = new Pen(Color.White, Math.Max(1.3f, h * 0.20f)))
            using (var redDiag = new Pen(Color.FromArgb(200, 16, 46), Math.Max(0.7f, h * 0.09f)))
            {
                g.DrawLine(whiteDiag, x, y, x + w, y + h);
                g.DrawLine(whiteDiag, x + w, y, x, y + h);
                g.DrawLine(redDiag, x, y, x + w, y + h);
                g.DrawLine(redDiag, x + w, y, x, y + h);
            }
            float wb = h * 0.28f;
            float rb = h * 0.16f;
            FillRect(g, new RectangleF(x + (w - wb) * 0.5f, y, wb, h), Color.White);
            FillRect(g, new RectangleF(x, y + (h - wb) * 0.5f, w, wb), Color.White);
            FillRect(g, new RectangleF(x + (w - rb) * 0.5f, y, rb, h), Color.FromArgb(200, 16, 46));
            FillRect(g, new RectangleF(x, y + (h - rb) * 0.5f, w, rb), Color.FromArgb(200, 16, 46));
        }

        private static void DrawCrescent(Graphics g, float cx, float cy, float radius, Color fg, Color cutout)
        {
            FillCircle(g, cx, cy, radius, fg);
            FillCircle(g, cx + radius * 0.36f, cy, radius * 0.84f, cutout);
        }

        private static void DrawStar(Graphics g, float cx, float cy, float rOut, float rIn, int points, Color color)
        {
            var pts = new PointF[points * 2];
            for (int i = 0; i < pts.Length; i++)
            {
                double a = -Math.PI / 2.0 + i * Math.PI / points;
                float rr = (i % 2 == 0) ? rOut : rIn;
                pts[i] = new PointF(cx + (float)Math.Cos(a) * rr, cy + (float)Math.Sin(a) * rr);
            }
            using (var b = new SolidBrush(color))
                g.FillPolygon(b, pts);
        }
    }
}
