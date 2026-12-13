using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace NetPulse
{
    internal sealed class AnimationClockScope : IDisposable
    {
        private static readonly object Gate = new object();
        private static int users;
        private static bool periodSet;
        private bool active;

        internal void SetActive(bool value)
        {
            lock (Gate)
            {
                if (active == value) return;
                active = value;
                if (active)
                {
                    if (users++ == 0) periodSet = timeBeginPeriod(1) == 0;
                }
                else if (--users == 0 && periodSet)
                {
                    timeEndPeriod(1);
                    periodSet = false;
                }
            }
        }

        public void Dispose() { SetActive(false); }

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint period);
    }

    internal sealed class FrameClock
    {
        private long last;

        internal void Reset() { last = Stopwatch.GetTimestamp(); }

        internal double Tick()
        {
            long now = Stopwatch.GetTimestamp();
            double dt = Math.Max(0, Math.Min(0.05, (now - last) / (double)Stopwatch.Frequency));
            last = now;
            return dt;
        }
    }

    internal sealed class MotionValue
    {
        private double from, target, duration, elapsed;
        internal double Value { get; private set; }
        internal double Target { get { return target; } }
        internal bool Running { get { return elapsed < duration; } }

        internal void Snap(double value)
        {
            from = target = Value = value;
            duration = elapsed = 0;
        }

        internal void To(double value, double seconds)
        {
            if (seconds <= 0) { Snap(value); return; }
            if (target == value) return;
            from = Value;
            target = value;
            elapsed = 0;
            double distance = Math.Abs(from - target);
            // Keep a quick reversal proportional to the distance still to travel.
            duration = distance < 0.0001 ? 0 : seconds * Math.Min(1, 0.35 + 0.65 * distance);
            if (duration == 0) Snap(value);
        }

        internal void Advance(double dt)
        {
            if (!Running) return;
            elapsed = Math.Min(duration, elapsed + dt);
            double ease = 1 - Math.Pow(1 - elapsed / duration, 3);
            Value = from + (target - from) * ease;
        }
    }

    internal sealed class TextCrossfade
    {
        private readonly MotionValue progress = new MotionValue();
        private string previous = "";
        private string current = "";
        private float prevStartAlpha = 1f;
        private float prevStartShift = 0f;
        private bool initialized;

        internal string Text { get { return current; } }
        internal string Previous { get { return previous; } }
        internal bool IsCrossfading { get { return progress.Running && !string.Equals(previous, current, StringComparison.Ordinal); } }
        internal bool Running { get { return progress.Running; } }

        internal void Set(string next, bool still, double seconds = 0.18)
        {
            string value = next ?? "";
            if (!initialized)
            {
                initialized = true;
                previous = value;
                current = value;
                progress.Snap(1);
                return;
            }
            if (string.Equals(current, value, StringComparison.Ordinal))
            {
                if (still && progress.Running) progress.Snap(1);
                return;
            }
            float p = (float)progress.Value;
            if (progress.Running && progress.Value < 0.35)
            {
                prevStartAlpha *= 1f - p;
                prevStartShift += (1f - prevStartShift) * p;
            }
            else
            {
                previous = current;
                prevStartAlpha = progress.Running ? p : 1f;
                prevStartShift = 0f;
            }
            current = value;
            if (still || seconds <= 0)
            {
                progress.Snap(1);
            }
            else
            {
                progress.Snap(0);
                progress.To(1, seconds);
            }
        }

        internal void Advance(double dt)
        {
            progress.Advance(dt);
        }

        internal void Draw(Graphics g, Font font, Color color, RectangleF rect, StringFormat format, float shiftDip = 2.2f)
        {
            if (color.A == 0) return;
            if (!IsCrossfading)
            {
                if (string.IsNullOrEmpty(current)) return;
                using (var brush = new SolidBrush(color))
                    g.DrawString(current, font, brush, rect, format);
                return;
            }

            float p = (float)progress.Value;
            GraphicsState state = g.Save();
            g.SetClip(rect, CombineMode.Intersect);
            if (!string.IsNullOrEmpty(previous))
            {
                int prevAlpha = (int)Math.Round(color.A * prevStartAlpha * Math.Max(0f, 1f - p));
                if (prevAlpha > 1)
                {
                    float shift = prevStartShift + (1f - prevStartShift) * p;
                    var prevRect = new RectangleF(rect.X, rect.Y - shiftDip * shift, rect.Width, rect.Height);
                    using (var prevBrush = new SolidBrush(Color.FromArgb(prevAlpha, color.R, color.G, color.B)))
                        g.DrawString(previous, font, prevBrush, prevRect, format);
                }
            }
            if (!string.IsNullOrEmpty(current))
            {
                int curAlpha = (int)Math.Round(color.A * Math.Max(0f, Math.Min(1f, p)));
                if (curAlpha > 1)
                {
                    var curRect = new RectangleF(rect.X, rect.Y + shiftDip * (1f - p), rect.Width, rect.Height);
                    using (var curBrush = new SolidBrush(Color.FromArgb(curAlpha, color.R, color.G, color.B)))
                        g.DrawString(current, font, curBrush, curRect, format);
                }
            }
            g.Restore(state);
        }
    }

    internal sealed class ColorMotion
    {
        private readonly MotionValue fade = new MotionValue();
        private Color fromColor;
        private Color toColor;
        private bool initialized;

        internal bool Running { get { return fade.Running; } }
        internal Color Value { get { return Running ? DesktopUi.Blend(fromColor, toColor, fade.Value) : toColor; } }
        internal void SnapToTarget() { fade.Snap(1); }

        internal void Set(Color next, bool still, double seconds = 0.22)
        {
            if (!initialized)
            {
                initialized = true;
                fromColor = next;
                toColor = next;
                fade.Snap(1);
                return;
            }
            if (toColor.ToArgb() == next.ToArgb())
            {
                if (still && fade.Running) fade.Snap(1);
                return;
            }
            fromColor = Value;
            toColor = next;
            fade.Snap(0);
            fade.To(1, still ? 0 : seconds);
        }

        internal void Advance(double dt)
        {
            fade.Advance(dt);
        }
    }

    internal sealed class Odometer
    {
        private sealed class Glyph
        {
            internal string Text;
            internal readonly MotionValue Offset = new MotionValue();
        }

        private const int Columns = 10;
        private readonly List<Glyph>[] wheels = new List<Glyph>[Columns];
        private readonly MotionValue swap = new MotionValue();
        private readonly MotionValue unitAlpha = new MotionValue();
        private readonly MotionValue visualCols = new MotionValue();
        private int? value;
        private string digits = "";
        private string placeholder = "—";
        private string prevSwapText = "";
        private bool prevSwapNumeric;
        private int swapDirection = 1;
        private bool initialized;

        internal bool Running { get; private set; }
        internal float UnitAlpha { get { return (float)unitAlpha.Value; } }

        internal void Set(int? next, bool still, string emptyLabel = "—")
        {
            string label = string.IsNullOrEmpty(emptyLabel) ? "—" : emptyLabel;
            string text = next.HasValue ? Math.Max(0, next.Value).ToString(CultureInfo.InvariantCulture) : "";
            if (!initialized)
            {
                value = next;
                digits = text;
                placeholder = label;
                prevSwapText = "";
                swap.Snap(1);
                unitAlpha.Snap(next.HasValue ? 1 : 0);
                visualCols.Snap(Math.Max(1, text.Length));
                Array.Clear(wheels, 0, wheels.Length);
                Running = false;
                initialized = true;
                return;
            }
            if (!still && value == next && (next.HasValue || string.Equals(placeholder, label, StringComparison.Ordinal)))
                return;
            if (still)
            {
                Array.Clear(wheels, 0, wheels.Length);
                swap.Snap(1);
                unitAlpha.Snap(next.HasValue ? 1 : 0);
                visualCols.Snap(Math.Max(1, text.Length));
                value = next;
                digits = text;
                placeholder = label;
                Running = false;
                return;
            }

            bool wheelsMoving = false;
            if (value.HasValue && next.HasValue)
            {
                swap.Snap(1);
                int direction = next.Value >= value.Value ? 1 : -1;
                for (int i = 0; i < Math.Max(digits.Length, text.Length); i++)
                {
                    string before = DigitAt(digits, i);
                    string after = DigitAt(text, i);
                    if (before == after) continue;
                    if (wheels[i] == null) wheels[i] = new List<Glyph>(3);
                    List<Glyph> wheel = wheels[i];
                    if (wheel.Count == 0 && before != null) wheel.Add(new Glyph { Text = before });
                    Glyph incoming = null;
                    foreach (Glyph glyph in wheel)
                    {
                        if (glyph.Text == after) incoming = glyph;
                        else
                        {
                            int exitDir = glyph.Offset.Target != 0 ? Math.Sign(glyph.Offset.Target) : -direction;
                            glyph.Offset.To(exitDir, 0.22);
                        }
                    }
                    if (after != null && incoming == null)
                    {
                        incoming = new Glyph { Text = after };
                        incoming.Offset.Snap(direction);
                        wheel.Add(incoming);
                    }
                    if (incoming != null) incoming.Offset.To(0, 0.22);
                    wheelsMoving = true;
                }
                visualCols.To(Math.Max(1, text.Length), 0.22);
                unitAlpha.To(1, 0.20);
            }
            else
            {
                Array.Clear(wheels, 0, wheels.Length);
                prevSwapNumeric = value.HasValue;
                prevSwapText = value.HasValue ? digits : placeholder;
                swapDirection = next.HasValue ? -1 : 1;
                swap.Snap(0);
                swap.To(1, 0.20);
                unitAlpha.To(next.HasValue ? 1 : 0, 0.20);
                if (next.HasValue) visualCols.Snap(Math.Max(1, text.Length));
            }
            value = next;
            digits = text;
            placeholder = label;
            Running = wheelsMoving || swap.Running || unitAlpha.Running || visualCols.Running;
        }

        private static string DigitAt(string text, int index)
        {
            return index < text.Length ? text.Substring(text.Length - 1 - index, 1) : null;
        }

        internal void Advance(double dt)
        {
            bool wheelsMoving = false;
            for (int column = 0; column < wheels.Length; column++)
            {
                List<Glyph> wheel = wheels[column];
                if (wheel == null) continue;
                bool moving = false;
                for (int i = wheel.Count - 1; i >= 0; i--)
                {
                    MotionValue offset = wheel[i].Offset;
                    offset.Advance(dt);
                    if (!offset.Running && Math.Abs(offset.Value) >= 1) wheel.RemoveAt(i);
                    moving |= offset.Running;
                }
                if (!moving) wheels[column] = null;
                wheelsMoving |= moving;
            }
            swap.Advance(dt);
            unitAlpha.Advance(dt);
            visualCols.Advance(dt);
            Running = wheelsMoving || swap.Running || unitAlpha.Running || visualCols.Running;
        }

        private static float CellWidth(Graphics g, Font font, StringFormat format)
        {
            return g.MeasureString("0", font, int.MaxValue, format).Width + 0.8f;
        }

        internal float Width(Graphics g, Font font, StringFormat format)
        {
            float cell = CellWidth(g, font, format);
            float curW = value.HasValue
                ? (float)Math.Max(1.0, visualCols.Value) * cell
                : g.MeasureString(placeholder, font, int.MaxValue, format).Width + 1f;
            if (swap.Running)
            {
                float prevW = prevSwapNumeric
                    ? Math.Max(1, prevSwapText.Length) * cell
                    : g.MeasureString(prevSwapText, font, int.MaxValue, format).Width + 1f;
                return prevW + (curW - prevW) * (float)swap.Value;
            }
            return curW;
        }

        internal void Draw(Graphics g, Font font, Color inkColor, RectangleF box, StringFormat format)
        {
            if (inkColor.A == 0) return;
            GraphicsState state = g.Save();
            g.SetClip(box, CombineMode.Intersect);
            float top = box.Y + (box.Height - font.GetHeight(g)) * 0.5f;
            if (swap.Running)
            {
                float p = (float)swap.Value;
                float travel = box.Height * 0.42f;
                int prevAlpha = (int)Math.Round(inkColor.A * Math.Max(0f, 1f - p));
                if (prevAlpha > 1 && !string.IsNullOrEmpty(prevSwapText))
                {
                    DrawValue(g, font, Color.FromArgb(prevAlpha, inkColor), box, format,
                        top - swapDirection * travel * p, prevSwapText, prevSwapNumeric);
                }
                string curText = value.HasValue ? digits : placeholder;
                int curAlpha = (int)Math.Round(inkColor.A * Math.Max(0f, Math.Min(1f, p)));
                if (curAlpha > 1 && !string.IsNullOrEmpty(curText))
                {
                    DrawValue(g, font, Color.FromArgb(curAlpha, inkColor), box, format,
                        top + swapDirection * travel * (1f - p), curText, value.HasValue);
                }
            }
            else
                DrawValue(g, font, inkColor, box, format, top, value.HasValue ? digits : placeholder, value.HasValue);
            g.Restore(state);
        }

        private void DrawValue(Graphics g, Font font, Color inkColor, RectangleF box, StringFormat format,
            float top, string text, bool numeric)
        {
            if (!numeric)
            {
                float x = box.Right - (g.MeasureString(text, font, int.MaxValue, format).Width + 1f);
                using (var ink = new SolidBrush(inkColor))
                    g.DrawString(text, font, ink, new PointF(x, top), format);
            }
            else
            {
                float cell = CellWidth(g, font, format);
                using (var ink = new SolidBrush(inkColor))
                {
                    for (int i = 0; i < Columns; i++)
                    {
                        float x = box.Right - (i + 1) * cell;
                        if (wheels[i] != null)
                        {
                            foreach (Glyph glyph in wheels[i])
                            {
                                float off = (float)glyph.Offset.Value;
                                float a = Math.Max(0f, Math.Min(1f, 1f - Math.Abs(off) * 1.05f));
                                int alpha = (int)Math.Round(inkColor.A * a);
                                if (alpha <= 1) continue;
                                if (alpha == inkColor.A)
                                    g.DrawString(glyph.Text, font, ink, new PointF(x, top + box.Height * 0.68f * off), format);
                                else
                                {
                                    using (var gb = new SolidBrush(Color.FromArgb(alpha, inkColor.R, inkColor.G, inkColor.B)))
                                        g.DrawString(glyph.Text, font, gb, new PointF(x, top + box.Height * 0.68f * off), format);
                                }
                            }
                        }
                        else if (i < text.Length)
                        {
                            g.DrawString(DigitAt(text, i), font, ink, new PointF(x, top), format);
                        }
                    }
                }
            }
        }
    }
}
