using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NetPulse
{
    internal sealed class LayeredSurface : IDisposable
    {
        private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOREDRAW = 0x0008, SWP_NOACTIVATE = 0x0010;
        private IntPtr memoryDc, dib, original;
        internal Bitmap Bitmap { get; private set; }
        internal int AllocationCount { get; private set; }
        internal int PixelSubmitCount { get; private set; }
        internal int MoveOnlyCount { get; private set; }

        internal void Ensure(Size size)
        {
            if (Bitmap != null && Bitmap.Size == size) return;
            Dispose();
            var header = new BitmapInfoHeader { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 };
            try
            {
                memoryDc = CreateCompatibleDC(IntPtr.Zero);
                if (memoryDc == IntPtr.Zero) throw new Win32Exception();
                IntPtr pixels;
                dib = CreateDIBSection(memoryDc, ref header, 0, out pixels, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || pixels == IntPtr.Zero) throw new Win32Exception();
                original = SelectObject(memoryDc, dib);
                if (original == IntPtr.Zero || original == new IntPtr(-1))
                {
                    original = IntPtr.Zero;
                    throw new Win32Exception();
                }
                Bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels);
                AllocationCount++;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal bool Present(IntPtr window, Point position, byte opacity)
        {
            Size size = Bitmap.Size;
            Point source = Point.Empty;
            var blend = new AlphaBlend { Opacity = opacity, AlphaFormat = 1 };
            if (UpdateLayeredWindow(window, IntPtr.Zero, ref position, ref size, memoryDc, ref source, 0, ref blend, 2))
            {
                PixelSubmitCount++;
                return true;
            }
            return false;
        }

        internal void MoveOnly(IntPtr window, Point position)
        {
            if (SetWindowPos(window, IntPtr.Zero, position.X, position.Y, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOREDRAW))
                MoveOnlyCount++;
        }

        public void Dispose()
        {
            if (Bitmap != null) Bitmap.Dispose();
            if (original != IntPtr.Zero) SelectObject(memoryDc, original);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (memoryDc != IntPtr.Zero) DeleteDC(memoryDc);
            original = dib = memoryDc = IntPtr.Zero;
            Bitmap = null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            internal uint Size;
            internal int Width, Height;
            internal ushort Planes, BitCount;
            internal uint Compression, ImageSize;
            internal int XResolution, YResolution;
            internal uint ColorsUsed, ImportantColors;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct AlphaBlend
        {
            internal byte Operation, Flags, Opacity, AlphaFormat;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader header, uint usage, out IntPtr bits,
            IntPtr section, uint offset);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr item);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr targetDc, ref Point target, ref Size size,
            IntPtr sourceDc, ref Point source, uint key, ref AlphaBlend blend, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
