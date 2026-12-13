using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace NetPulse
{
    internal sealed class HistoryScopeOption
    {
        internal string Id;
        internal string Label;
        internal string Tag;
        internal string Level;
    }

    internal sealed class HistoryPageLayout
    {
        internal RectangleF PlotRect;
        internal RectangleF HeatmapRect;
        internal RectangleF ScopeMenuRect;
        internal int ScopeMaxScroll;
    }

    internal static class HistoryPageRenderer
    {
        internal static HistoryPageLayout Draw(
            Graphics g,
            RectangleF viewport,
            AppConfig config,
            HistoryViewModel vm,
            IList<HistoryScopeOption> scopeOptions,
            bool scopeMenuOpen,
            int scopeScroll,
            bool dark,
            PointF? pointerDip,
            string hoverKey,
            string pressKey,
            Font titleFont,
            Font kpiFont,
            Font smallFont,
            Font smallBoldFont,
            Font microFont,
            StringFormat leftCenter,
            StringFormat rightCenter,
            StringFormat center,
            Action<string, RectangleF, bool> addHit)
        {
            var layout = new HistoryPageLayout();
            if (vm == null || config == null) return layout;

            PointF? activePointer = scopeMenuOpen ? (PointF?)null : pointerDip;
            Color accent = DesktopUi.Accent(config.Accent);
            Color panel = BarFxNative.Surface(config, dark);
            Color text = BarFxNative.Rgb(dark ? 0xebeff5 : 0x1e2631);
            Color muted = BarFxNative.Rgb(dark ? 0xabb8ce : 0x526174);
            Color cardBg = DesktopUi.Blend(panel, text, dark ? 0.042 : 0.025);
            Color cardRim = DesktopUi.Blend(panel, text, dark ? 0.14 : 0.15);
            Color okCol = DesktopUi.Tone("healthy");
            Color warnCol = DesktopUi.Tone("warning");
            Color errCol = DesktopUi.Tone("error");

            float left = viewport.X + 12f;
            float right = viewport.Right - 14f;
            float contentW = right - left;
            float curY = viewport.Y + 4f;

            // Row 1: Title (+ day stepper on Day view) + 4-range segmented selector
            float segW = 158f;
            var segRect = new RectangleF(right - segW, curY + 1f, segW, 22f);
            using (GraphicsPath sp = DesktopUi.Round(segRect, 7f))
            using (var sb = new SolidBrush(cardBg))
            using (var sr = new Pen(cardRim, 0.8f))
            {
                g.FillPath(sb, sp);
                g.DrawPath(sr, sp);
            }

            string[] rangeLabels = { "今天", "7天", "14天", "30天" };
            HistoryRange[] rangeValues = { HistoryRange.Day, HistoryRange.Days7, HistoryRange.Days14, HistoryRange.Days30 };
            float tabW = (segW - 4f) / 4f;
            for (int i = 0; i < 4; i++)
            {
                string key = "hist:range:" + i.ToString(CultureInfo.InvariantCulture);
                bool active = vm.Range == rangeValues[i];
                bool hovered = !scopeMenuOpen && hoverKey == key;
                var tr = new RectangleF(segRect.X + 2f + i * tabW, segRect.Y + 2f, tabW, segRect.Height - 4f);
                if (active || hovered)
                {
                    Color fill = active
                        ? DesktopUi.WithAlpha(accent, dark ? 195 : 225)
                        : DesktopUi.WithAlpha(accent, dark ? 34 : 22);
                    using (GraphicsPath tp = DesktopUi.Round(tr, 5f))
                    using (var tb = new SolidBrush(fill))
                        g.FillPath(tb, tp);
                }
                Color fg = active ? Color.White : DesktopUi.Blend(muted, text, hovered ? 0.85 : 0.25);
                using (var br = new SolidBrush(fg))
                    g.DrawString(rangeLabels[i], microFont, br, tr, center);
                addHit(key, tr, true);
            }

            float titleX = left;
            if (vm.Range == HistoryRange.Day)
            {
                var prevRect = new RectangleF(titleX, curY + 2f, 20f, 20f);
                bool canPrev = vm.DayOffset > -(HistoryStore.RetentionDays - 1);
                DrawMiniChevron(g, prevRect, true, canPrev, !scopeMenuOpen && hoverKey == "hist:prev", !scopeMenuOpen && pressKey == "hist:prev", dark, accent, text, muted);
                addHit("hist:prev", prevRect, canPrev);

                var nextRect = new RectangleF(titleX + 22f, curY + 2f, 20f, 20f);
                bool canNext = vm.DayOffset < 0;
                DrawMiniChevron(g, nextRect, false, canNext, !scopeMenuOpen && hoverKey == "hist:next", !scopeMenuOpen && pressKey == "hist:next", dark, accent, text, muted);
                addHit("hist:next", nextRect, canNext);

                titleX += 46f;
            }
            using (var ink = new SolidBrush(text))
                g.DrawString(vm.TitleText ?? "今日趋势", titleFont, ink, new RectangleF(titleX, curY + 1f, Math.Max(40f, segRect.Left - 6f - titleX), 22f), leftCenter);

            curY += 26f;

            // Row 1b: Scope Dropdown Selector + Contextual Date/Channel Subtitle
            var scopeBtnRect = new RectangleF(left + 28f, curY + 1f, 148f, 21f);
            bool scopeHover = hoverKey == "hist:scope";
            bool scopePress = pressKey == "hist:scope";
            using (var mBr = new SolidBrush(muted))
                g.DrawString("视角", microFont, mBr, new RectangleF(left, curY + 1f, 28f, 21f), leftCenter);
            Color scopeDotCol = ScopeDotColor(vm.ScopeId, scopeOptions, accent, okCol, warnCol, errCol, muted);
            DrawScopeTrigger(g, scopeBtnRect, vm.ScopeLabel ?? "整体概览", scopeDotCol, scopeMenuOpen, scopeHover, scopePress,
                dark, accent, cardBg, cardRim, text, muted, microFont, leftCenter);
            addHit("hist:scope", scopeBtnRect, true);

            string scopeSub = vm.IsSingleTarget
                ? ((vm.ScopeChannel == "direct" ? "直连基线 · " : "代理通道 · ") + (vm.DateSubtitle ?? ""))
                : (vm.DateSubtitle ?? "");
            using (var mBr = new SolidBrush(DesktopUi.WithAlpha(muted, 215)))
                g.DrawString(scopeSub, microFont, mBr,
                    new RectangleF(scopeBtnRect.Right + 6f, curY + 1f, Math.Max(40f, right - scopeBtnRect.Right - 6f), 21f), rightCenter);

            curY += 26f;

            // Row 2: 3 KPI Cards
            float bottomLimit = viewport.Bottom - 10f;
            bool ultraCompact = (bottomLimit - (curY + 60f)) < 200f;
            float kpiH = ultraCompact ? 48f : 52f;
            float kpiGap = 6f;
            float kpiW = (contentW - kpiGap * 2f) / 3f;

            string uptimeVal = vm.TotalSamples > 0 ? vm.UptimePct.ToString(vm.UptimePct >= 99.95 ? "0" : "0.0", CultureInfo.InvariantCulture) + "%" : "—";
            string uptimeSub = vm.TotalSamples > 0
                ? (ultraCompact ? (vm.TotalSamples.ToString(CultureInfo.InvariantCulture) + "次 · 约" + FormatBytes(vm.TotalBytes))
                    : ("共 " + vm.TotalSamples.ToString(CultureInfo.InvariantCulture) + " 次检测"))
                : "等待采集";
            Color uptimeCol = vm.TotalSamples == 0 ? muted : vm.UptimePct >= 99.0 ? okCol : vm.UptimePct >= 95.0 ? warnCol : errCol;
            DrawKpiCard(g, new RectangleF(left, curY, kpiW, kpiH), "可用率", uptimeVal, uptimeSub,
                uptimeCol, cardBg, cardRim, text, muted, kpiFont, microFont, leftCenter);

            string latVal = vm.AvgMs > 0 ? (vm.AvgMs.ToString(CultureInfo.InvariantCulture) + " ms") : "—";
            string latSub = vm.AvgMs > 0
                ? ("低 " + vm.MinMs.ToString(CultureInfo.InvariantCulture) + " · 高 " + vm.MaxMs.ToString(CultureInfo.InvariantCulture))
                : "暂无延迟";
            string latTitle = vm.IsSingleTarget ? "平均延迟" : (vm.DirectOnly ? "直连均延迟" : "代理均延迟");
            Color latCol = vm.AvgMs == 0 ? muted : vm.AvgMs >= config.SlowLatencyMs ? warnCol : text;
            DrawKpiCard(g, new RectangleF(left + kpiW + kpiGap, curY, kpiW, kpiH), latTitle, latVal, latSub,
                latCol, cardBg, cardRim, text, muted, kpiFont, microFont, leftCenter);

            int issues = vm.OutageEvents > 0 ? vm.OutageEvents : vm.ErrCount;
            string errTitle = vm.IsSingleTarget ? "失败 / 慢连" : "异常 / 波动";
            string errVal = vm.TotalSamples == 0 ? "—" : (issues.ToString(CultureInfo.InvariantCulture) + " 次");
            string errSub;
            if (vm.TotalSamples == 0) errSub = "等待采集";
            else if (vm.IsSingleTarget)
                errSub = vm.WarnCount > 0 ? ("慢连 " + vm.WarnCount.ToString(CultureInfo.InvariantCulture) + " 次")
                    : vm.ErrCount > 0 ? "探测失败" : "全程稳定";
            else
                errSub = vm.OutageSeconds > 0 ? ("断连 " + FormatDuration(vm.OutageSeconds))
                    : vm.WarnCount > 0 ? ("波动 " + vm.WarnCount.ToString(CultureInfo.InvariantCulture) + " 次")
                    : "全程稳定";
            Color errCardCol = vm.TotalSamples == 0 ? muted : issues > 0 ? errCol : vm.WarnCount > 0 ? warnCol : okCol;
            DrawKpiCard(g, new RectangleF(left + (kpiW + kpiGap) * 2f, curY, kpiW, kpiH), errTitle, errVal, errSub,
                errCardCol, cardBg, cardRim, text, muted, kpiFont, microFont, leftCenter);

            curY += kpiH + (ultraCompact ? 6f : 7f);

            // Row 2b: Estimated Traffic Strip (24 DIP on normal popups; folded into KPI subtitle on 1-site ultraCompact)
            if (!ultraCompact)
            {
                var trafficRect = new RectangleF(left, curY, contentW, 24f);
                DrawTrafficStrip(g, trafficRect, vm, accent, cardBg, cardRim, text, muted, smallBoldFont, microFont, leftCenter, rightCenter);
                curY += 24f + 7f;
            }

            // Adaptive vertical budget for Chart (Row 3), Heatmap (Row 4), Events (Row 5)
            float remain = bottomLimit - curY;
            bool compact = remain < 255f;
            bool tight = remain < 205f;
            float rowGap = compact ? 5f : 8f;
            float heatH = tight ? 42f : compact ? 50f : 58f;
            float minEventsH = tight ? 46f : compact ? 64f : remain < 330f ? 90f : 110f;
            float chartH = Math.Max(74f, Math.Min(232f, remain - heatH - minEventsH - rowGap * 2f));

            // Row 3: Latency Trend Chart Card
            var chartCard = new RectangleF(left, curY, contentW, chartH);
            DrawCardShell(g, chartCard, 9f, cardBg, cardRim);

            // Granularity + Smooth toggle pills
            bool tightChart = chartH < 110f;
            float chY = chartCard.Y + (tightChart ? 4f : 6f);
            var smoothRect = new RectangleF(chartCard.Right - 42f, chY + 0.5f, 34f, 17f);
            DrawMiniPill(g, smoothRect, "平滑", vm.Smooth, !scopeMenuOpen && hoverKey == "hist:smooth", dark, accent, text, muted, microFont, center);
            addHit("hist:smooth", smoothRect, true);

            var granRect = new RectangleF(smoothRect.Left - 42f, chY + 0.5f, 38f, 17f);
            DrawMiniPill(g, granRect, vm.GranularityLabel ?? "5分", vm.FineGranularity, !scopeMenuOpen && hoverKey == "hist:gran", dark, accent, text, muted, microFont, center);
            addHit("hist:gran", granRect, true);

            // Chart Header
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                g.DrawString("延迟趋势", smallBoldFont, ink, new RectangleF(chartCard.X + 10f, chY, 56f, 18f), leftCenter);
                using (var pDot = new SolidBrush(okCol))
                    g.FillEllipse(pDot, chartCard.X + 68f, chY + 6.5f, 5f, 5f);
                string seriesLabel = vm.IsSingleTarget ? (vm.ScopeLabel ?? "站点") : (vm.DirectOnly ? "直连" : "代理");
                bool showDirectLegend = !vm.IsSingleTarget && !vm.DirectOnly && vm.HasDirect;
                float seriesMaxW = showDirectLegend ? 28f : Math.Max(28f, granRect.Left - 6f - (chartCard.X + 75f));
                g.DrawString(seriesLabel, microFont, mute, new RectangleF(chartCard.X + 75f, chY, seriesMaxW, 18f), leftCenter);
                if (showDirectLegend)
                {
                    using (var dPen = new Pen(Color.FromArgb(dark ? 165 : 155, 96, 178, 214), 1.3f) { DashStyle = DashStyle.Dash })
                        g.DrawLine(dPen, chartCard.X + 104f, chY + 9f, chartCard.X + 114f, chY + 9f);
                    g.DrawString("直连", microFont, mute, new RectangleF(chartCard.X + 117f, chY, 26f, 18f), leftCenter);
                }
            }

            // Plot rectangle
            float plotTopOffset = tightChart ? 23f : 29f;
            float plotTrimH = tightChart ? 38f : 47f;
            var plot = new RectangleF(chartCard.X + 34f, chartCard.Y + plotTopOffset, chartCard.Width - 44f, Math.Max(30f, chartCard.Height - plotTrimH));
            layout.PlotRect = plot;
            DrawTrendChart(g, plot, chartCard, vm, config.SlowLatencyMs, dark, activePointer, accent, text, muted, panel, okCol, warnCol, errCol, microFont, leftCenter, rightCenter, center);

            curY += chartH + rowGap;

            // Row 4: Health Heatmap Strip Card
            var heatCard = new RectangleF(left, curY, contentW, heatH);
            DrawCardShell(g, heatCard, 9f, cardBg, cardRim);
            float heatBarTop = heatH < 45f ? 18f : heatH < 54f ? 22f : 25f;
            float heatBarH = heatH < 45f ? 10.5f : heatH < 54f ? 13f : 16f;
            var heatBar = new RectangleF(heatCard.X + 10f, heatCard.Y + heatBarTop, heatCard.Width - 20f, heatBarH);
            layout.HeatmapRect = heatBar;
            DrawHeatmapCard(g, heatCard, heatBar, vm, dark, activePointer, accent, text, muted, okCol, warnCol, errCol, smallBoldFont, microFont, leftCenter, rightCenter);

            curY += heatH + rowGap;

            // Row 5: Notable Events Card
            float eventsH = Math.Max(44f, bottomLimit - curY);
            var evCard = new RectangleF(left, curY, contentW, eventsH);
            DrawCardShell(g, evCard, 9f, cardBg, cardRim);
            DrawEventsCard(g, evCard, vm, dark, !scopeMenuOpen && hoverKey == "hist:logs", accent, text, muted, okCol, warnCol, errCol,
                smallBoldFont, smallFont, microFont, leftCenter, rightCenter, center, addHit);

            // Overlay: Scope Dropdown Menu (painted last so it floats cleanly above cards)
            if (scopeMenuOpen && scopeOptions != null && scopeOptions.Count > 0)
            {
                addHit("hist:scope:close", viewport, true);
                addHit("hist:scope", scopeBtnRect, true);
                DrawScopeMenuOverlay(g, viewport, scopeBtnRect, scopeOptions, vm.ScopeId ?? "", scopeScroll,
                    hoverKey, dark, panel, accent, text, muted, okCol, warnCol, errCol, smallFont, microFont,
                    leftCenter, rightCenter, addHit, layout);
            }

            return layout;
        }

        private static void DrawCardShell(Graphics g, RectangleF rect, float radius, Color bg, Color rim)
        {
            using (GraphicsPath p = DesktopUi.Round(rect, radius))
            using (var b = new SolidBrush(bg))
            using (var pen = new Pen(rim, 0.8f))
            {
                g.FillPath(b, p);
                g.DrawPath(pen, p);
            }
        }

        private static void DrawKpiCard(Graphics g, RectangleF rect, string label, string value, string sub,
            Color valueColor, Color bg, Color rim, Color text, Color muted, Font kpiFont, Font microFont, StringFormat leftCenter)
        {
            DrawCardShell(g, rect, 9f, bg, rim);
            bool tight = rect.Height < 50f;
            using (var mBr = new SolidBrush(muted))
            using (var vBr = new SolidBrush(valueColor))
            {
                g.DrawString(label, microFont, mBr, new RectangleF(rect.X + 8f, rect.Y + (tight ? 3f : 4f), rect.Width - 14f, 13f), leftCenter);
                g.DrawString(value, kpiFont, vBr, new RectangleF(rect.X + 8f, rect.Y + (tight ? 15f : 16.5f), rect.Width - 12f, 20f), leftCenter);
                g.DrawString(sub, microFont, mBr, new RectangleF(rect.X + 8f, rect.Y + (tight ? 33f : 35.5f), rect.Width - 12f, 13f), leftCenter);
            }
        }

        private static Color ScopeDotColor(string scopeId, IList<HistoryScopeOption> options,
            Color accent, Color okCol, Color warnCol, Color errCol, Color muted)
        {
            if (string.IsNullOrEmpty(scopeId)) return accent;
            if (options != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (string.Equals(options[i].Id, scopeId, StringComparison.Ordinal))
                        return LevelDotColor(options[i].Level, okCol, warnCol, errCol, muted);
                }
            }
            return accent;
        }

        private static Color LevelDotColor(string level, Color okCol, Color warnCol, Color errCol, Color muted)
        {
            if (level == "healthy") return okCol;
            if (level == "warning") return warnCol;
            if (level == "error") return errCol;
            return muted;
        }

        private static void DrawScopeTrigger(Graphics g, RectangleF rect, string label, Color dotCol, bool open, bool hovered, bool pressed,
            bool dark, Color accent, Color cardBg, Color cardRim, Color text, Color muted, Font font, StringFormat leftCenter)
        {
            Color fill = open || hovered || pressed
                ? DesktopUi.Blend(cardBg, accent, (open ? (dark ? 0.16 : 0.10) : (dark ? 0.10 : 0.06)) + (pressed ? 0.08 : 0.0))
                : cardBg;
            Color rim = open
                ? DesktopUi.WithAlpha(accent, dark ? 165 : 145)
                : hovered ? DesktopUi.Blend(cardRim, accent, 0.45) : cardRim;
            using (GraphicsPath p = DesktopUi.Round(rect, 6.5f))
            using (var bg = new SolidBrush(fill))
            using (var pen = new Pen(rim, open ? 1.0f : 0.8f))
            using (var dot = new SolidBrush(dotCol))
            using (var ink = new SolidBrush(text))
            {
                g.FillPath(bg, p);
                g.DrawPath(pen, p);
                g.FillEllipse(dot, rect.X + 7.5f, rect.Y + (rect.Height - 5.5f) * 0.5f, 5.5f, 5.5f);
                g.DrawString(label, font, ink, new RectangleF(rect.X + 17f, rect.Y, Math.Max(20f, rect.Width - 33f), rect.Height), leftCenter);
            }
            // Down / up chevron
            float cx = rect.Right - 10.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float dy = open ? -1.8f : 1.8f;
            using (var pen = new Pen(open ? accent : muted, 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 3.2f, cy - dy),
                    new PointF(cx, cy + dy),
                    new PointF(cx + 3.2f, cy - dy)
                });
            }
        }

        private static void DrawScopeMenuOverlay(
            Graphics g,
            RectangleF viewport,
            RectangleF trigger,
            IList<HistoryScopeOption> options,
            string selectedId,
            int scrollPx,
            string hoverKey,
            bool dark,
            Color panel,
            Color accent,
            Color text,
            Color muted,
            Color okCol,
            Color warnCol,
            Color errCol,
            Font itemFont,
            Font microFont,
            StringFormat leftCenter,
            StringFormat rightCenter,
            Action<string, RectangleF, bool> addHit,
            HistoryPageLayout layout)
        {
            const float rowH = 25f;
            const float padY = 4f;
            const float divGap = 5f;
            int count = options.Count;
            float totalH = padY * 2f + count * rowH + (count > 1 ? divGap : 0f);
            float menuW = Math.Min(viewport.Width - 26f, Math.Max(trigger.Width + 42f, 192f));
            float menuX = Math.Max(viewport.X + 12f, Math.Min(viewport.Right - 14f - menuW, trigger.X));
            float menuY = trigger.Bottom + 4f;
            float maxH = Math.Max(76f, Math.Min(215f, viewport.Bottom - menuY - 8f));
            float menuH = Math.Min(totalH, maxH);
            var menuRect = new RectangleF(menuX, menuY, menuW, menuH);
            layout.ScopeMenuRect = menuRect;
            layout.ScopeMaxScroll = Math.Max(0, (int)Math.Ceiling(totalH - menuH));
            int clampedScroll = Math.Max(0, Math.Min(layout.ScopeMaxScroll, scrollPx));

            DesktopUi.DrawSoftShadow(g, menuRect, 8f, 4, 6f, 3f, dark ? 150 : 95);
            Color menuBg = DesktopUi.Blend(panel, dark ? Color.Black : Color.White, dark ? 0.24 : 0.72);
            Color menuRim = DesktopUi.Blend(DesktopUi.WithAlpha(text, dark ? 52 : 45), accent, 0.35);
            using (GraphicsPath mp = DesktopUi.Round(menuRect, 8f))
            using (var mb = new SolidBrush(DesktopUi.WithAlpha(menuBg, 250)))
            using (var mr = new Pen(menuRim, 0.9f))
            {
                g.FillPath(mb, mp);
                g.DrawPath(mr, mp);
            }

            GraphicsState saved = g.Save();
            using (GraphicsPath clipPath = DesktopUi.Round(RectangleF.Inflate(menuRect, -0.5f, -0.5f), 7.5f))
                g.SetClip(clipPath, CombineMode.Intersect);

            float y = menuRect.Y + padY - clampedScroll;
            float scrollBarSpace = layout.ScopeMaxScroll > 0 ? 7f : 0f;
            for (int i = 0; i < count; i++)
            {
                HistoryScopeOption opt = options[i];
                string itemId = opt.Id ?? "";
                string key = "hist:scope:item:" + itemId;
                bool selected = string.Equals(selectedId ?? "", itemId, StringComparison.Ordinal);
                bool hovered = hoverKey == key;
                var rowRect = new RectangleF(menuRect.X + 4f, y, menuRect.Width - 8f - scrollBarSpace, rowH);
                RectangleF visibleHit = RectangleF.Intersect(rowRect, RectangleF.Inflate(menuRect, -1f, -2f));

                if (visibleHit.Height > 2f)
                {
                    if (selected || hovered)
                    {
                        Color rowFill = selected
                            ? DesktopUi.WithAlpha(accent, dark ? 64 : 42)
                            : DesktopUi.WithAlpha(text, dark ? 20 : 14);
                        using (GraphicsPath rp = DesktopUi.Round(rowRect, 5.5f))
                        using (var rb = new SolidBrush(rowFill))
                            g.FillPath(rb, rp);
                    }

                    Color dotCol = string.IsNullOrEmpty(itemId)
                        ? accent
                        : LevelDotColor(opt.Level, okCol, warnCol, errCol, muted);
                    using (var db = new SolidBrush(dotCol))
                        g.FillEllipse(db, rowRect.X + 7f, rowRect.Y + (rowH - 5.5f) * 0.5f, 5.5f, 5.5f);

                    float rightUsed = 8f;
                    if (selected)
                    {
                        float cx = rowRect.Right - 11f;
                        float cy = rowRect.Y + rowH * 0.5f;
                        using (var ck = new Pen(accent, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        {
                            g.DrawLines(ck, new[]
                            {
                                new PointF(cx - 3.5f, cy + 0.2f),
                                new PointF(cx - 1.0f, cy + 2.8f),
                                new PointF(cx + 3.8f, cy - 2.6f)
                            });
                        }
                        rightUsed += 14f;
                    }
                    if (!string.IsNullOrEmpty(opt.Tag))
                    {
                        using (var tb = new SolidBrush(DesktopUi.WithAlpha(muted, 195)))
                            g.DrawString(opt.Tag, microFont, tb, new RectangleF(rowRect.Right - rightUsed - 28f, rowRect.Y, 28f, rowH), rightCenter);
                        rightUsed += 30f;
                    }

                    Color labelCol = selected ? DesktopUi.Blend(text, accent, dark ? 0.22 : 0.35) : text;
                    using (var lb = new SolidBrush(labelCol))
                        g.DrawString(opt.Label ?? "", itemFont, lb,
                            new RectangleF(rowRect.X + 18f, rowRect.Y, Math.Max(30f, rowRect.Width - 20f - rightUsed), rowH), leftCenter);

                    addHit(key, visibleHit, true);
                }

                y += rowH;
                if (i == 0 && count > 1)
                {
                    float divY = y + divGap * 0.5f;
                    using (var dp = new Pen(Color.FromArgb(dark ? 36 : 38, text), 0.75f))
                        g.DrawLine(dp, menuRect.X + 8f, divY, menuRect.Right - 8f - scrollBarSpace, divY);
                    y += divGap;
                }
            }

            if (layout.ScopeMaxScroll > 0)
            {
                float trackH = menuRect.Height - 10f;
                float thumbH = Math.Max(18f, trackH * (menuH / totalH));
                float thumbY = menuRect.Y + 5f + (trackH - thumbH) * (clampedScroll / (float)layout.ScopeMaxScroll);
                using (GraphicsPath tp = DesktopUi.Round(new RectangleF(menuRect.Right - 5.5f, thumbY, 2.8f, thumbH), 1.4f))
                using (var tb = new SolidBrush(Color.FromArgb(dark ? 95 : 85, muted)))
                    g.FillPath(tb, tp);
            }

            g.Restore(saved);
        }

        private static void DrawMiniChevron(Graphics g, RectangleF rect, bool leftDir, bool enabled, bool hovered, bool pressed,
            bool dark, Color accent, Color text, Color muted)
        {
            if (enabled && (hovered || pressed))
            {
                using (GraphicsPath p = DesktopUi.Round(rect, 5f))
                using (var b = new SolidBrush(DesktopUi.WithAlpha(accent, (dark ? 45 : 30) + (pressed ? 24 : 0))))
                    g.FillPath(b, p);
            }
            Color col = !enabled ? DesktopUi.WithAlpha(muted, 95) : DesktopUi.Blend(text, accent, hovered ? 0.45 : 0.0);
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float dx = leftDir ? 2.2f : -2.2f;
            using (var pen = new Pen(col, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(cx + dx, cy - 3.6f),
                    new PointF(cx - dx, cy),
                    new PointF(cx + dx, cy + 3.6f)
                });
            }
        }

        private static void DrawMiniPill(Graphics g, RectangleF rect, string label, bool active, bool hovered,
            bool dark, Color accent, Color text, Color muted, Font font, StringFormat center)
        {
            Color bg = active
                ? DesktopUi.WithAlpha(accent, dark ? 52 : 34)
                : DesktopUi.WithAlpha(text, hovered ? (dark ? 28 : 20) : (dark ? 14 : 10));
            Color rim = active
                ? DesktopUi.WithAlpha(accent, dark ? 115 : 95)
                : DesktopUi.WithAlpha(text, dark ? 32 : 28);
            Color fg = active ? DesktopUi.Blend(accent, text, dark ? 0.48 : 0.35) : DesktopUi.Blend(muted, text, hovered ? 0.75 : 0.15);
            using (GraphicsPath p = DesktopUi.Round(rect, 5f))
            using (var b = new SolidBrush(bg))
            using (var r = new Pen(rim, 0.75f))
            using (var t = new SolidBrush(fg))
            {
                g.FillPath(b, p);
                g.DrawPath(r, p);
                g.DrawString(label, font, t, rect, center);
            }
        }

        private static void DrawTrendChart(
            Graphics g,
            RectangleF plot,
            RectangleF card,
            HistoryViewModel vm,
            int slowMs,
            bool dark,
            PointF? pointerDip,
            Color accent,
            Color text,
            Color muted,
            Color panel,
            Color okCol,
            Color warnCol,
            Color errCol,
            Font microFont,
            StringFormat leftCenter,
            StringFormat rightCenter,
            StringFormat center)
        {
            double maxY = Math.Max(100.0, vm.ChartMaxMs);

            // Gridlines + Y-axis labels
            using (var gridPen = new Pen(Color.FromArgb(dark ? 26 : 30, muted), 0.7f) { DashStyle = DashStyle.Dot })
            using (var axisPen = new Pen(Color.FromArgb(dark ? 42 : 44, muted), 0.75f))
            using (var mBr = new SolidBrush(DesktopUi.WithAlpha(muted, 195)))
            {
                for (int step = 0; step <= 2; step++)
                {
                    float frac = step * 0.5f;
                    float y = plot.Bottom - frac * plot.Height;
                    g.DrawLine(step == 0 ? axisPen : gridPen, plot.Left, y, plot.Right, y);
                    int val = (int)Math.Round(maxY * frac);
                    g.DrawString(val.ToString(CultureInfo.InvariantCulture), microFont, mBr,
                        new RectangleF(card.X + 2f, y - 6f, 28f, 12f), rightCenter);
                }
            }

            // X-axis labels
            using (var mBr = new SolidBrush(DesktopUi.WithAlpha(muted, 195)))
            {
                if (vm.Range == HistoryRange.Day)
                {
                    string[] ticks = { "00:00", "06:00", "12:00", "18:00", "24:00" };
                    for (int i = 0; i < ticks.Length; i++)
                    {
                        float tx = plot.Left + plot.Width * (i / 4f);
                        StringFormat fmt = i == 0 ? leftCenter : i == ticks.Length - 1 ? rightCenter : center;
                        float boxX = i == 0 ? tx : i == ticks.Length - 1 ? tx - 36f : tx - 18f;
                        g.DrawString(ticks[i], microFont, mBr, new RectangleF(boxX, plot.Bottom + 3f, 36f, 12f), fmt);
                    }
                }
                else if (vm.Heatmap.Count > 0)
                {
                    int last = vm.Heatmap.Count - 1;
                    int mid = last / 2;
                    g.DrawString(vm.Heatmap[0].Tick, microFont, mBr, new RectangleF(plot.Left, plot.Bottom + 3f, 40f, 12f), leftCenter);
                    g.DrawString(vm.Heatmap[mid].Tick, microFont, mBr, new RectangleF(plot.Left + plot.Width * 0.5f - 20f, plot.Bottom + 3f, 40f, 12f), center);
                    g.DrawString(vm.Heatmap[last].Tick, microFont, mBr, new RectangleF(plot.Right - 40f, plot.Bottom + 3f, 40f, 12f), rightCenter);
                }
            }

            List<TrendPoint> pts = vm.Points;
            int n = pts.Count;
            if (n == 0 || vm.TotalSamples == 0)
            {
                string emptyMsg = vm.IsSingleTarget
                    ? "该站点尚无历史分桶记录，继续监测后将自动生成曲线"
                    : "持续监测中，记录累积后将展示高低峰趋势曲线";
                using (var mBr = new SolidBrush(DesktopUi.WithAlpha(muted, 185)))
                    g.DrawString(emptyMsg, microFont, mBr, plot, center);
                return;
            }

            // Clip chart interior
            GraphicsState saved = g.Save();
            g.SetClip(RectangleF.Inflate(plot, 2f, 4f), CombineMode.Intersect);

            // 1. Direct baseline dashed line
            if (!vm.IsSingleTarget && !vm.DirectOnly && vm.HasDirect)
            {
                var dSeg = new List<PointF>();
                using (var dPen = new Pen(Color.FromArgb(dark ? 135 : 145, 96, 178, 214), 1.15f)
                {
                    DashStyle = DashStyle.Dash, StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
                })
                {
                    for (int i = 0; i < n; i++)
                    {
                        TrendPoint p = pts[i];
                        if (p.HasData && p.DirectAvgMs.HasValue && p.DirectAvgMs.Value > 0)
                            dSeg.Add(new PointF(PointX(plot, i, n), PointY(plot, p.DirectAvgMs.Value, maxY)));
                        else
                        {
                            DrawLineSegment(g, dPen, dSeg, vm.Smooth);
                            dSeg.Clear();
                        }
                    }
                    DrawLineSegment(g, dPen, dSeg, vm.Smooth);
                }
            }

            // 2. Proxy latency area + colored curve
            var segPts = new List<PointF>();
            var segSrc = new List<TrendPoint>();
            for (int i = 0; i < n; i++)
            {
                TrendPoint p = pts[i];
                if (p.HasData && p.PlotMs > 0)
                {
                    segPts.Add(new PointF(PointX(plot, i, n), PointY(plot, p.PlotMs, maxY)));
                    segSrc.Add(p);
                }
                else
                {
                    FlushProxySegment(g, plot, segPts, segSrc, slowMs, vm.Smooth, dark, accent, okCol, warnCol, errCol);
                    segPts.Clear();
                    segSrc.Clear();
                }
                if (p.HasData && p.Err > 0)
                {
                    float ex = PointX(plot, i, n);
                    using (var eb = new SolidBrush(errCol))
                        g.FillEllipse(eb, ex - 2f, plot.Bottom - 4f, 4f, 4f);
                }
            }
            FlushProxySegment(g, plot, segPts, segSrc, slowMs, vm.Smooth, dark, accent, okCol, warnCol, errCol);

            // 3. Peak & Trough callouts (only when not hovered so hover tooltip stays super clean)
            int hoveredIdx = FindHoveredPoint(plot, pts, pointerDip);
            if (hoveredIdx < 0)
            {
                RectangleF? peakTagRect = null;
                if (vm.PeakIndex >= 0 && vm.PeakIndex < n)
                {
                    TrendPoint pk = pts[vm.PeakIndex];
                    float px = PointX(plot, vm.PeakIndex, n);
                    float py = PointY(plot, pk.PlotMs, maxY);
                    Color pkCol = pk.RawAvgMs >= slowMs ? errCol : warnCol;
                    DrawAnchorDot(g, px, py, pkCol);
                    peakTagRect = DrawExtremaTag(g, plot, px, py, "峰 " + ((int)Math.Round(pk.RawAvgMs)).ToString(CultureInfo.InvariantCulture) + "ms",
                        true, pkCol, dark, panel, text, microFont, center);
                }
                if (vm.TroughIndex >= 0 && vm.TroughIndex < n)
                {
                    TrendPoint tr = pts[vm.TroughIndex];
                    float tx = PointX(plot, vm.TroughIndex, n);
                    float ty = PointY(plot, tr.PlotMs, maxY);
                    DrawAnchorDot(g, tx, ty, okCol);
                    RectangleF probe = MeasureExtremaRect(plot, tx, ty, "谷 " + ((int)Math.Round(tr.RawAvgMs)).ToString(CultureInfo.InvariantCulture) + "ms", false, g, microFont);
                    if (!peakTagRect.HasValue || !peakTagRect.Value.IntersectsWith(probe))
                    {
                        DrawExtremaTag(g, plot, tx, ty, "谷 " + ((int)Math.Round(tr.RawAvgMs)).ToString(CultureInfo.InvariantCulture) + "ms",
                            false, okCol, dark, panel, text, microFont, center);
                    }
                }
            }

            g.Restore(saved);

            // 4. Hover crosshair & tooltip (drawn unclipped relative to plot, clamped inside card)
            if (hoveredIdx >= 0 && hoveredIdx < n)
            {
                TrendPoint hp = pts[hoveredIdx];
                float hx = PointX(plot, hoveredIdx, n);
                float hy = hp.PlotMs > 0 ? PointY(plot, hp.PlotMs, maxY) : plot.Bottom - 2f;
                using (var guide = new Pen(DesktopUi.WithAlpha(accent, dark ? 120 : 105), 1f) { DashStyle = DashStyle.Dash })
                    g.DrawLine(guide, hx, plot.Top, hx, plot.Bottom);
                Color hCol = hp.Level == "error" ? errCol : hp.Level == "warning" ? warnCol : okCol;
                DrawAnchorDot(g, hx, hy, hCol);
                string tipPrimary = vm.IsSingleTarget ? (vm.ScopeLabel ?? "站点") : (vm.DirectOnly ? "直连" : "代理");
                DrawChartTooltip(g, card, plot, hx, hy, hp, tipPrimary, !vm.IsSingleTarget && !vm.DirectOnly, dark, panel, text, muted, accent, microFont, leftCenter);
            }
        }

        private static float PointX(RectangleF plot, int index, int count)
        {
            if (count <= 1) return plot.Left + plot.Width * 0.5f;
            return plot.Left + (index / (float)(count - 1)) * plot.Width;
        }

        private static float PointY(RectangleF plot, double ms, double maxY)
        {
            float norm = (float)Math.Max(0.0, Math.Min(1.0, ms / maxY));
            return plot.Bottom - 2f - norm * (plot.Height - 6f);
        }

        private static void DrawLineSegment(Graphics g, Pen pen, List<PointF> pts, bool smooth)
        {
            if (pts.Count < 2) return;
            PointF[] arr = pts.ToArray();
            if (smooth && arr.Length >= 3) g.DrawCurve(pen, arr, 0.30f);
            else g.DrawLines(pen, arr);
        }

        private static void FlushProxySegment(Graphics g, RectangleF plot, List<PointF> pts, List<TrendPoint> src,
            int slowMs, bool smooth, bool dark, Color accent, Color okCol, Color warnCol, Color errCol)
        {
            if (pts.Count == 0) return;
            if (pts.Count == 1)
            {
                Color dotCol = PointTone(src[0], slowMs, okCol, warnCol, errCol);
                DrawAnchorDot(g, pts[0].X, pts[0].Y, dotCol);
                return;
            }
            PointF[] arr = pts.ToArray();
            // Soft area fill
            using (var area = new GraphicsPath())
            {
                area.AddLine(arr[0].X, plot.Bottom, arr[0].X, arr[0].Y);
                if (smooth && arr.Length >= 3) area.AddCurve(arr, 0.30f);
                else area.AddLines(arr);
                area.AddLine(arr[arr.Length - 1].X, arr[arr.Length - 1].Y, arr[arr.Length - 1].X, plot.Bottom);
                area.CloseFigure();
                RectangleF bounds = area.GetBounds();
                if (bounds.Height > 0.5f)
                {
                    Color fillBase = DesktopUi.Blend(okCol, accent, 0.35);
                    using (var fill = new LinearGradientBrush(bounds,
                        DesktopUi.WithAlpha(fillBase, dark ? 68 : 54),
                        DesktopUi.WithAlpha(fillBase, 2), 90f))
                        g.FillPath(fill, area);
                }
            }

            // Stroke: smooth vertical-gradient curve or piecewise color-graded segments
            if (smooth && arr.Length >= 3)
            {
                double peak = 0;
                for (int i = 0; i < src.Count; i++) if (src[i].RawAvgMs > peak) peak = src[i].RawAvgMs;
                Color topTone = peak >= slowMs ? errCol : peak >= slowMs * 0.45 ? warnCol : okCol;
                using (var strokeBrush = new LinearGradientBrush(plot, topTone, okCol, 90f))
                using (var pen = new Pen(strokeBrush, 1.85f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawCurve(pen, arr, 0.30f);
            }
            else
            {
                for (int i = 0; i < arr.Length - 1; i++)
                {
                    Color segCol = PointTone(src[i].RawAvgMs >= src[i + 1].RawAvgMs ? src[i] : src[i + 1], slowMs, okCol, warnCol, errCol);
                    using (var pen = new Pen(segCol, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        g.DrawLine(pen, arr[i], arr[i + 1]);
                }
            }
        }

        private static Color PointTone(TrendPoint p, int slowMs, Color okCol, Color warnCol, Color errCol)
        {
            if (p.Level == "error" || p.RawAvgMs >= slowMs) return errCol;
            if (p.Level == "warning" || p.RawAvgMs >= slowMs * 0.68) return warnCol;
            return okCol;
        }

        private static void DrawAnchorDot(Graphics g, float x, float y, Color color)
        {
            using (var halo = new SolidBrush(DesktopUi.WithAlpha(color, 72)))
            using (var core = new SolidBrush(color))
            {
                g.FillEllipse(halo, x - 4.5f, y - 4.5f, 9f, 9f);
                g.FillEllipse(core, x - 2.3f, y - 2.3f, 4.6f, 4.6f);
            }
        }

        private static RectangleF MeasureExtremaRect(RectangleF plot, float x, float y, string label, bool above, Graphics g, Font font)
        {
            float w = Math.Max(38f, g.MeasureString(label, font).Width + 8f);
            float h = 14f;
            float rx = Math.Max(plot.Left + 1f, Math.Min(plot.Right - w - 1f, x - w * 0.5f));
            float ry = above ? (y - h - 5f) : (y + 6f);
            if (ry < plot.Top + 1f) ry = y + 6f;
            if (ry + h > plot.Bottom - 2f) ry = y - h - 5f;
            ry = Math.Max(plot.Top + 1f, Math.Min(plot.Bottom - h - 1f, ry));
            return new RectangleF(rx, ry, w, h);
        }

        private static RectangleF DrawExtremaTag(Graphics g, RectangleF plot, float x, float y, string label, bool above,
            Color tone, bool dark, Color panel, Color text, Font font, StringFormat center)
        {
            RectangleF rect = MeasureExtremaRect(plot, x, y, label, above, g, font);
            Color bg = DesktopUi.Blend(panel, tone, dark ? 0.24 : 0.16);
            Color fg = DesktopUi.Blend(tone, text, dark ? 0.45 : 0.30);
            using (GraphicsPath p = DesktopUi.Round(rect, 4f))
            using (var b = new SolidBrush(DesktopUi.WithAlpha(bg, dark ? 235 : 242)))
            using (var r = new Pen(DesktopUi.WithAlpha(tone, dark ? 110 : 95), 0.75f))
            using (var t = new SolidBrush(fg))
            {
                g.FillPath(b, p);
                g.DrawPath(r, p);
                g.DrawString(label, font, t, rect, center);
            }
            return rect;
        }

        private static int FindHoveredPoint(RectangleF plot, List<TrendPoint> pts, PointF? pointer)
        {
            if (!pointer.HasValue || !RectangleF.Inflate(plot, 4f, 6f).Contains(pointer.Value)) return -1;
            int n = pts.Count;
            if (n == 0) return -1;
            float mx = pointer.Value.X;
            int best = -1;
            float bestDist = 22f;
            for (int i = 0; i < n; i++)
            {
                if (!pts[i].HasData) continue;
                float px = PointX(plot, i, n);
                float d = Math.Abs(px - mx);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            return best;
        }

        private static void DrawChartTooltip(Graphics g, RectangleF card, RectangleF plot, float hx, float hy, TrendPoint hp,
            string primaryLabel, bool showDirectBaseline, bool dark, Color panel, Color text, Color muted, Color accent, Font font, StringFormat leftCenter)
        {
            string line1 = hp.Label + (!string.IsNullOrEmpty(hp.Region) ? (" · " + RegionFlags.CountryName(hp.Region)) : "");
            string line2 = hp.RawAvgMs > 0
                ? (primaryLabel + " " + ((int)Math.Round(hp.RawAvgMs)).ToString(CultureInfo.InvariantCulture) + " ms (" +
                    hp.MinMs.ToString(CultureInfo.InvariantCulture) + "–" + hp.MaxMs.ToString(CultureInfo.InvariantCulture) + ")")
                : (primaryLabel + "无响应");
            if (showDirectBaseline && hp.DirectAvgMs.HasValue)
                line2 += " · 直连 " + ((int)Math.Round(hp.DirectAvgMs.Value)).ToString(CultureInfo.InvariantCulture) + " ms";
            double up = hp.Total > 0 ? (hp.Total - hp.Err) * 100.0 / hp.Total : 0;
            string line3 = "可达 " + up.ToString(up >= 99.95 ? "0" : "0.0", CultureInfo.InvariantCulture) + "% · " +
                hp.Total.ToString(CultureInfo.InvariantCulture) + " 次" +
                (hp.Err > 0 ? (" · 异常 " + hp.Err.ToString(CultureInfo.InvariantCulture)) : "");

            float w1 = g.MeasureString(line1, font).Width;
            float w2 = g.MeasureString(line2, font).Width;
            float w3 = g.MeasureString(line3, font).Width;
            float tw = Math.Min(card.Width - 16f, Math.Max(118f, Math.Max(w1, Math.Max(w2, w3)) + 16f));
            float th = 46f;
            float tx = hx + 10f + tw <= card.Right - 6f ? hx + 10f : hx - tw - 10f;
            tx = Math.Max(card.Left + 6f, Math.Min(card.Right - tw - 6f, tx));
            float ty = Math.Max(plot.Top, Math.Min(plot.Bottom - th, hy - th * 0.5f));
            var box = new RectangleF(tx, ty, tw, th);

            Color bg = DesktopUi.Blend(panel, dark ? Color.Black : Color.White, dark ? 0.35 : 0.65);
            using (GraphicsPath bp = DesktopUi.Round(box, 7f))
            using (var bb = new SolidBrush(DesktopUi.WithAlpha(bg, 244)))
            using (var br = new Pen(DesktopUi.WithAlpha(accent, dark ? 115 : 95), 0.9f))
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                g.FillPath(bb, bp);
                g.DrawPath(br, bp);
                g.DrawString(line1, font, ink, new RectangleF(box.X + 7f, box.Y + 4f, box.Width - 12f, 13f), leftCenter);
                g.DrawString(line2, font, ink, new RectangleF(box.X + 7f, box.Y + 17f, box.Width - 12f, 13f), leftCenter);
                g.DrawString(line3, font, mute, new RectangleF(box.X + 7f, box.Y + 30f, box.Width - 12f, 13f), leftCenter);
            }
        }

        private static void DrawHeatmapCard(Graphics g, RectangleF card, RectangleF bar, HistoryViewModel vm, bool dark, PointF? pointer,
            Color accent, Color text, Color muted, Color okCol, Color warnCol, Color errCol,
            Font titleFont, Font microFont, StringFormat leftCenter, StringFormat rightCenter)
        {
            int count = vm.Heatmap.Count;
            int hovered = -1;
            float gap = count > 20 ? 2f : 3f;
            float cellW = count > 0 ? Math.Max(4f, (bar.Width - gap * (count - 1)) / count) : 0f;

            if (pointer.HasValue && RectangleF.Inflate(bar, 2f, 4f).Contains(pointer.Value) && count > 0)
            {
                int idx = (int)Math.Floor((pointer.Value.X - bar.Left) / (cellW + gap));
                if (idx >= 0 && idx < count) hovered = idx;
            }

            bool tightHeat = card.Height < 50f;
            float heatHeadY = tightHeat ? card.Y + 3f : card.Y + 5f;
            float heatLegendY = tightHeat ? card.Y + 10.5f : card.Y + 13f;
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                g.DrawString(vm.HeatmapTitle ?? "状态分布", titleFont, ink, new RectangleF(card.X + 10f, heatHeadY, 128f, 15f), leftCenter);
                if (hovered >= 0)
                {
                    HeatmapCell hc = vm.Heatmap[hovered];
                    string summary = hc.Total > 0
                        ? (hc.Label + " · " + (hc.AvgMs > 0 ? hc.AvgMs.ToString(CultureInfo.InvariantCulture) + "ms · " : "") +
                            hc.UptimePct.ToString(hc.UptimePct >= 99.95 ? "0" : "0.0", CultureInfo.InvariantCulture) + "%")
                        : (hc.Label + (hc.IsFuture ? " · 未到时段" : " · 无记录"));
                    g.DrawString(summary, microFont, ink, new RectangleF(card.X + 128f, heatHeadY, card.Width - 138f, 15f), rightCenter);
                }
                else
                {
                    // Compact color legend on right
                    float lx = card.Right - 10f;
                    DrawLegendItem(g, ref lx, heatLegendY, "异常", errCol, mute, microFont);
                    DrawLegendItem(g, ref lx, heatLegendY, "波动", warnCol, mute, microFont);
                    DrawLegendItem(g, ref lx, heatLegendY, "正常", okCol, mute, microFont);
                }
            }

            for (int i = 0; i < count; i++)
            {
                HeatmapCell cell = vm.Heatmap[i];
                var r = new RectangleF(bar.Left + i * (cellW + gap), bar.Top, cellW, bar.Height);
                Color fill;
                if (cell.Total <= 0)
                    fill = Color.FromArgb(dark ? (cell.IsFuture ? 18 : 30) : (cell.IsFuture ? 22 : 36), muted);
                else if (cell.Level == "error")
                    fill = DesktopUi.WithAlpha(errCol, dark ? 215 : 225);
                else if (cell.Level == "warning")
                    fill = DesktopUi.WithAlpha(warnCol, dark ? 215 : 225);
                else
                    fill = DesktopUi.WithAlpha(okCol, dark ? 195 : 210);

                float rad = Math.Min(3f, cellW * 0.35f);
                using (GraphicsPath cp = DesktopUi.Round(r, rad))
                using (var cb = new SolidBrush(fill))
                {
                    g.FillPath(cb, cp);
                    if (i == hovered)
                    {
                        using (var hr = new Pen(DesktopUi.Blend(text, accent, 0.35), 1.15f))
                            g.DrawPath(hr, cp);
                    }
                }
            }

            // Bottom micro ticks
            if (count > 0)
            {
                float tickY = bar.Bottom + (tightHeat ? 1f : 2f);
                using (var mBr = new SolidBrush(DesktopUi.WithAlpha(muted, 185)))
                {
                    if (vm.Range == HistoryRange.Day)
                    {
                        g.DrawString("00", microFont, mBr, new RectangleF(bar.Left, tickY, 22f, 12f), leftCenter);
                        g.DrawString("06", microFont, mBr, new RectangleF(bar.Left + bar.Width * 0.25f - 10f, tickY, 22f, 12f), leftCenter);
                        g.DrawString("12", microFont, mBr, new RectangleF(bar.Left + bar.Width * 0.50f - 10f, tickY, 22f, 12f), leftCenter);
                        g.DrawString("18", microFont, mBr, new RectangleF(bar.Left + bar.Width * 0.75f - 10f, tickY, 22f, 12f), leftCenter);
                        g.DrawString("23", microFont, mBr, new RectangleF(bar.Right - 22f, tickY, 22f, 12f), rightCenter);
                    }
                    else
                    {
                        g.DrawString(vm.Heatmap[0].Tick, microFont, mBr, new RectangleF(bar.Left, tickY, 40f, 12f), leftCenter);
                        g.DrawString(vm.Heatmap[count - 1].Tick, microFont, mBr, new RectangleF(bar.Right - 40f, tickY, 40f, 12f), rightCenter);
                    }
                }
            }
        }

        private static void DrawLegendItem(Graphics g, ref float rightX, float cy, string label, Color color, Brush textBrush, Font font)
        {
            float tw = g.MeasureString(label, font).Width + 2f;
            rightX -= tw;
            g.DrawString(label, font, textBrush, new PointF(rightX, cy - 6.5f));
            rightX -= 7f;
            using (var b = new SolidBrush(color))
                g.FillEllipse(b, rightX, cy - 2.5f, 5f, 5f);
            rightX -= 7f;
        }

        private static void DrawEventsCard(Graphics g, RectangleF card, HistoryViewModel vm, bool dark, bool hoverLogs,
            Color accent, Color text, Color muted, Color okCol, Color warnCol, Color errCol,
            Font titleFont, Font smallFont, Font microFont, StringFormat leftCenter, StringFormat rightCenter, StringFormat center,
            Action<string, RectangleF, bool> addHit)
        {
            bool compactEv = card.Height < 60f;
            float headY = compactEv ? card.Y + 4f : card.Y + 6f;
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                string baseHeading = vm.IsSingleTarget ? "全局异常记录" : "异常与波动记录";
                string heading = vm.TotalEventCount > 0
                    ? (baseHeading + " (" + vm.TotalEventCount.ToString(CultureInfo.InvariantCulture) + ")")
                    : baseHeading;
                g.DrawString(heading, titleFont, ink, new RectangleF(card.X + 10f, headY, 180f, 16f), leftCenter);

                var logsRect = new RectangleF(card.Right - 72f, headY - 1f, 64f, 18f);
                Color linkCol = DesktopUi.Blend(accent, text, hoverLogs ? 0.15 : 0.38);
                using (var lb = new SolidBrush(linkCol))
                    g.DrawString("完整日志 →", microFont, lb, logsRect, rightCenter);
                addHit("hist:logs", logsRect, true);
            }

            float bodyTop = compactEv ? card.Y + 21f : card.Y + 26f;
            float bodyH = Math.Max(16f, card.Bottom - bodyTop - (compactEv ? 4f : 6f));
            if (vm.Events.Count == 0)
            {
                using (var b = new SolidBrush(DesktopUi.WithAlpha(okCol, dark ? 44 : 28)))
                using (var okBr = new SolidBrush(okCol))
                using (var mute = new SolidBrush(muted))
                {
                    float cy = bodyTop + bodyH * 0.5f;
                    g.FillEllipse(b, card.X + 12f, cy - 7f, 14f, 14f);
                    g.FillEllipse(okBr, card.X + 16f, cy - 3f, 6f, 6f);
                    string msg = vm.TotalSamples > 0 ? "该时段全程稳定，无异常记录" : "尚无历史记录，保持后台运行即可自动统计";
                    g.DrawString(msg, smallFont, mute, new RectangleF(card.X + 32f, cy - 8f, card.Width - 44f, 16f), leftCenter);
                }
                return;
            }

            int maxRows = Math.Max(1, Math.Min(vm.Events.Count, (int)Math.Floor(bodyH / 20f)));
            float rowH = Math.Min(23f, bodyH / maxRows);
            using (var ink = new SolidBrush(text))
            using (var mute = new SolidBrush(muted))
            {
                for (int i = 0; i < maxRows; i++)
                {
                    TrendEventView ev = vm.Events[i];
                    float ry = bodyTop + i * rowH;
                    Color dotCol = ev.Level == "error" ? errCol : ev.Level == "warning" ? warnCol : okCol;
                    using (var db = new SolidBrush(dotCol))
                        g.FillEllipse(db, card.X + 12f, ry + rowH * 0.5f - 2.5f, 5f, 5f);

                    float timeW = ev.TimeLabel.Length > 6 ? 68f : 36f;
                    g.DrawString(ev.TimeLabel, microFont, mute, new RectangleF(card.X + 22f, ry, timeW, rowH), leftCenter);

                    string dur = ev.DurationSec > 0 ? FormatDuration(ev.DurationSec) : "";
                    float durW = dur.Length > 0 ? 56f : 0f;
                    float titleX = card.X + 24f + timeW;
                    g.DrawString(ev.Title, microFont, ink, new RectangleF(titleX, ry, Math.Max(40f, card.Right - 10f - durW - titleX), rowH), leftCenter);
                    if (durW > 0)
                        g.DrawString(dur, microFont, mute, new RectangleF(card.Right - 10f - durW, ry, durW, rowH), rightCenter);
                }
            }
        }

        private static void DrawTrafficStrip(Graphics g, RectangleF rect, HistoryViewModel vm,
            Color accent, Color bg, Color rim, Color text, Color muted,
            Font valFont, Font microFont, StringFormat leftCenter, StringFormat rightCenter)
        {
            DrawCardShell(g, rect, 7.5f, bg, rim);

            // Subtle up/down traffic arrows glyph
            float ix = rect.X + 9f;
            float cy = rect.Y + rect.Height * 0.5f;
            using (var pen = new Pen(accent, 1.25f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                // Up arrow
                g.DrawLine(pen, ix + 2.2f, cy + 3.5f, ix + 2.2f, cy - 3.5f);
                g.DrawLines(pen, new[] { new PointF(ix + 0.3f, cy - 1.4f), new PointF(ix + 2.2f, cy - 3.5f), new PointF(ix + 4.1f, cy - 1.4f) });
                // Down arrow
                g.DrawLine(pen, ix + 7.2f, cy - 3.5f, ix + 7.2f, cy + 3.5f);
                g.DrawLines(pen, new[] { new PointF(ix + 5.3f, cy + 1.4f), new PointF(ix + 7.2f, cy + 3.5f), new PointF(ix + 9.1f, cy + 1.4f) });
            }

            string valText = vm.TotalSamples > 0 ? ("约 " + FormatBytes(vm.TotalBytes)) : "—";
            string detailText;
            if (vm.TotalSamples == 0)
            {
                detailText = "等待采集";
            }
            else if (!vm.IsSingleTarget)
            {
                if (vm.ProxyBytes > 0 && vm.DirectBytes > 0)
                    detailText = "代理 " + FormatBytes(vm.ProxyBytes) + " · 直连 " + FormatBytes(vm.DirectBytes);
                else if (vm.DirectBytes > 0)
                    detailText = vm.Range != HistoryRange.Day && vm.ActiveDays > 1
                        ? ("全部直连 · 日均 " + FormatBytes(vm.TotalBytes / vm.ActiveDays))
                        : "全部直连";
                else
                    detailText = vm.Range != HistoryRange.Day && vm.ActiveDays > 1
                        ? ("全部代理 · 日均 " + FormatBytes(vm.TotalBytes / vm.ActiveDays))
                        : "全部代理";
            }
            else
            {
                long perProbe = Math.Max(1L, vm.TotalBytes / Math.Max(1, vm.TotalSamples));
                detailText = vm.Range != HistoryRange.Day && vm.ActiveDays > 1
                    ? ("日均 " + FormatBytes(vm.TotalBytes / vm.ActiveDays) + " · " + FormatBytes(perProbe) + "/次")
                    : ("单次约 " + FormatBytes(perProbe));
            }

            using (var mBr = new SolidBrush(muted))
            using (var vBr = new SolidBrush(vm.TotalSamples > 0 ? text : muted))
            {
                g.DrawString("估算流量", microFont, mBr, new RectangleF(rect.X + 23f, rect.Y, 46f, rect.Height), leftCenter);
                float valW = Math.Min(92f, g.MeasureString(valText, valFont).Width + 6f);
                g.DrawString(valText, valFont, vBr, new RectangleF(rect.X + 70f, rect.Y, valW, rect.Height), leftCenter);
                float detailLeft = rect.X + 70f + valW + 4f;
                g.DrawString(detailText, microFont, mBr,
                    new RectangleF(detailLeft, rect.Y, Math.Max(40f, rect.Right - 9f - detailLeft), rect.Height), rightCenter);
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes < 1024L) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            if (bytes < 1024L * 1024L)
            {
                double kb = bytes / 1024.0;
                return kb.ToString(kb >= 100.0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " KB";
            }
            if (bytes < 1024L * 1024L * 1024L)
            {
                double mb = bytes / (1024.0 * 1024.0);
                return mb.ToString(mb >= 100.0 ? "0" : mb >= 10.0 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + " MB";
            }
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return gb.ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        private static string FormatDuration(int seconds)
        {
            if (seconds < 60) return seconds.ToString(CultureInfo.InvariantCulture) + " 秒";
            int mins = seconds / 60;
            int rem = seconds % 60;
            if (mins < 60) return rem > 0 ? (mins + "分" + rem + "秒") : (mins + " 分钟");
            int hrs = mins / 60;
            int remM = mins % 60;
            return remM > 0 ? (hrs + "时" + remM + "分") : (hrs + " 小时");
        }
    }
}
