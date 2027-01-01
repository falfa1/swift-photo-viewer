using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace SwiftPhoto
{
    /// <summary>
    /// Draws a photo at any zoom, pan and 90-degree rotation, using every CPU core. It is plain
    /// software rendering on purpose: graphics-driver faults are a common cause of crashes in
    /// photo viewers, and this never touches the driver's 3D stack.
    /// </summary>
    internal sealed unsafe class Renderer
    {
        public enum Quality { Nearest, Smooth, Best }

        int[] ax0 = new int[0], ax1 = new int[0], axw = new int[0];
        int[] ay0 = new int[0], ay1 = new int[0], ayw = new int[0];

        /// <param name="dst">32-bit target, dstStride pixels per row</param>
        /// <param name="clip">area of the target to fill completely</param>
        /// <param name="ox">left edge of the photo on the target, may be far outside it</param>
        /// <param name="dispW">drawn width of the (rotated) photo</param>
        public void Draw(uint* dst, int dstStride, Rectangle clip, double ox, double oy, double dispW, double dispH,
                         uint* src, int sw, int sh, bool alpha, int rot, bool flip, Quality quality, uint background, int checker)
        {
            if (clip.Width <= 0 || clip.Height <= 0) return;
            if (!(dispW > 0) || !(dispH > 0) || double.IsInfinity(dispW) || double.IsInfinity(dispH) || double.IsNaN(ox) || double.IsNaN(oy))
            {
                Fill(dst, dstStride, clip, background);
                return;
            }

            int x0 = (int)Math.Max(clip.Left, Math.Min(clip.Right, Math.Floor(ox + 0.5)));
            int x1 = (int)Math.Max(x0, Math.Min(clip.Right, Math.Floor(ox + dispW + 0.5)));
            int y0 = (int)Math.Max(clip.Top, Math.Min(clip.Bottom, Math.Floor(oy + 0.5)));
            int y1 = (int)Math.Max(y0, Math.Min(clip.Bottom, Math.Floor(oy + dispH + 0.5)));

            Fill(dst, dstStride, Rectangle.FromLTRB(clip.Left, clip.Top, clip.Right, y0), background);
            Fill(dst, dstStride, Rectangle.FromLTRB(clip.Left, y1, clip.Right, clip.Bottom), background);
            Fill(dst, dstStride, Rectangle.FromLTRB(clip.Left, y0, x0, y1), background);
            Fill(dst, dstStride, Rectangle.FromLTRB(x1, y0, clip.Right, y1), background);
            int n = x1 - x0, rows = y1 - y0;
            if (n <= 0 || rows <= 0) return;

            int ss = quality == Quality.Best ? 2 : 1;
            bool smooth = quality != Quality.Nearest;
            bool xIsU = (rot & 1) == 0;
            bool revX = (rot == 1 || rot == 2) ^ flip;
            bool revY = rot == 2 || rot == 3;
            BuildAxis(ref ax0, ref ax1, ref axw, x0, n, ss, ox, dispW, xIsU ? sw : sh, xIsU ? 1 : sw, revX, smooth);
            BuildAxis(ref ay0, ref ay1, ref ayw, y0, rows, ss, oy, dispH, xIsU ? sh : sw, xIsU ? sw : 1, revY, smooth);

            // Unscaled and unrotated: rows can be copied straight across.
            bool copy = !smooth && xIsU && !revX && ax0[n - 1] - ax0[0] == n - 1;
            if (copy) for (int i = 1; i < n; i++) if (ax0[i] - ax0[i - 1] != 1) { copy = false; break; }

            IntPtr d0 = (IntPtr)dst, s0 = (IntPtr)src;
            int bands = (long)n * rows < 40000 ? 1 : Math.Min(rows, Environment.ProcessorCount * 2);
            Action<int> band = delegate(int b)
            {
                int from = (int)((long)rows * b / bands), to = (int)((long)rows * (b + 1) / bands);
                uint* s = (uint*)s0;
                fixed (int* px0 = ax0) fixed (int* px1 = ax1) fixed (int* pxw = axw)
                {
                    for (int r = from; r < to; r++)
                    {
                        uint* d = (uint*)d0 + (long)(y0 + r) * dstStride + x0;
                        if (copy) CopyRow(d, s + ay0[r] + px0[0], n);
                        else if (!smooth) { uint* row = s + ay0[r]; for (int i = 0; i < n; i++) d[i] = row[px0[i]]; }
                        else if (ss == 1) SmoothRow(d, s + ay0[r], s + ay1[r], (uint)ayw[r], px0, px1, pxw, n);
                        else BestRow(d, s + ay0[r * 2], s + ay1[r * 2], (uint)ayw[r * 2], s + ay0[r * 2 + 1], s + ay1[r * 2 + 1], (uint)ayw[r * 2 + 1], px0, px1, pxw, n);
                        if (alpha) BlendRow(d, n, x0, y0 + r, checker);
                    }
                }
            };
            if (bands == 1) band(0); else Parallel.For(0, bands, band);
        }

        /// <summary>Precomputes, for each target column (or row), which source pixels to mix. Every index is clamped.</summary>
        static void BuildAxis(ref int[] a0, ref int[] a1, ref int[] w, int start, int count, int ss, double origin, double extent, int size, int step, bool reverse, bool smooth)
        {
            int n = count * ss;
            if (a0.Length < n) { a0 = new int[n + 256]; a1 = new int[n + 256]; w = new int[n + 256]; }
            double inv = 1.0 / extent;
            for (int i = 0; i < n; i++)
            {
                double t = (start + (i + 0.5) / ss - origin) * inv;
                if (reverse) t = 1 - t;
                double c = t * size;
                if (!smooth)
                {
                    int k = c <= 0 ? 0 : c >= size - 1 ? size - 1 : (int)c;
                    a0[i] = k * step;
                    continue;
                }
                c -= 0.5;
                if (c <= 0) { a0[i] = 0; a1[i] = 0; w[i] = 0; }
                else if (c >= size - 1) { a0[i] = a1[i] = (size - 1) * step; w[i] = 0; }
                else
                {
                    int k = (int)c;
                    a0[i] = k * step;
                    a1[i] = (k + 1) * step;
                    w[i] = (int)((c - k) * 256);
                }
            }
        }

        // Four 8-bit channels are spread across one 64-bit number and mixed in a single multiply.
        const ulong Mask = 0x00FF00FF00FF00FFUL;

        static void SmoothRow(uint* d, uint* r0, uint* r1, uint wy, int* x0, int* x1, int* xw, int n)
        {
            uint iy = 256 - wy;
            for (int i = 0; i < n; i++)
            {
                int a = x0[i], b = x1[i];
                uint wx = (uint)xw[i], ix = 256 - wx;
                ulong p0 = r0[a], p1 = r0[b], p2 = r1[a], p3 = r1[b];
                p0 = (p0 | (p0 << 24)) & Mask; p1 = (p1 | (p1 << 24)) & Mask;
                p2 = (p2 | (p2 << 24)) & Mask; p3 = (p3 | (p3 << 24)) & Mask;
                ulong top = ((p0 * ix + p1 * wx) >> 8) & Mask;
                ulong bot = ((p2 * ix + p3 * wx) >> 8) & Mask;
                ulong m = ((top * iy + bot * wy) >> 8) & Mask;
                d[i] = (uint)(m | (m >> 24));
            }
        }

        static void BestRow(uint* d, uint* r0, uint* r1, uint wy, uint* q0, uint* q1, uint vy, int* x0, int* x1, int* xw, int n)
        {
            uint iy = 256 - wy, jy = 256 - vy;
            for (int i = 0; i < n; i++)
            {
                ulong sum = 0;
                for (int k = 0; k < 2; k++)
                {
                    int j = i * 2 + k, a = x0[j], b = x1[j];
                    uint wx = (uint)xw[j], ix = 256 - wx;
                    ulong p0 = r0[a], p1 = r0[b], p2 = r1[a], p3 = r1[b];
                    p0 = (p0 | (p0 << 24)) & Mask; p1 = (p1 | (p1 << 24)) & Mask;
                    p2 = (p2 | (p2 << 24)) & Mask; p3 = (p3 | (p3 << 24)) & Mask;
                    ulong top = ((p0 * ix + p1 * wx) >> 8) & Mask, bot = ((p2 * ix + p3 * wx) >> 8) & Mask;
                    sum += ((top * iy + bot * wy) >> 8) & Mask;

                    p0 = q0[a]; p1 = q0[b]; p2 = q1[a]; p3 = q1[b];
                    p0 = (p0 | (p0 << 24)) & Mask; p1 = (p1 | (p1 << 24)) & Mask;
                    p2 = (p2 | (p2 << 24)) & Mask; p3 = (p3 | (p3 << 24)) & Mask;
                    top = ((p0 * ix + p1 * wx) >> 8) & Mask; bot = ((p2 * ix + p3 * wx) >> 8) & Mask;
                    sum += ((top * jy + bot * vy) >> 8) & Mask;
                }
                sum = ((sum + 0x0002000200020002UL) >> 2) & Mask;
                d[i] = (uint)(sum | (sum >> 24));
            }
        }

        static void CopyRow(uint* d, uint* s, int n)
        {
            int i = 0;
            for (; i + 8 <= n; i += 8)
            {
                *(ulong*)(d + i) = *(ulong*)(s + i);
                *(ulong*)(d + i + 2) = *(ulong*)(s + i + 2);
                *(ulong*)(d + i + 4) = *(ulong*)(s + i + 4);
                *(ulong*)(d + i + 6) = *(ulong*)(s + i + 6);
            }
            for (; i < n; i++) d[i] = s[i];
        }

        /// <summary>Puts see-through pixels on a soft checkerboard.</summary>
        static void BlendRow(uint* d, int n, int x0, int y, int checker)
        {
            int cy = y / checker;
            for (int i = 0; i < n; i++)
            {
                uint p = d[i], a = p >> 24;
                if (a == 255) continue;
                uint bg = (((x0 + i) / checker + cy) & 1) == 0 ? 0x2E2E2Eu : 0x3A3A3Au;
                uint ia = 255 - a;
                uint rb = (((bg & 0xFF00FF) * ia + 0x800080) >> 8) & 0xFF00FF;
                uint g = (((bg & 0x00FF00) * ia + 0x008000) >> 8) & 0x00FF00;
                uint r = Math.Min(255, ((p >> 16) & 255) + (rb >> 16));
                uint gg = Math.Min(255, ((p >> 8) & 255) + (g >> 8));
                uint b = Math.Min(255, (p & 255) + (rb & 255));
                d[i] = 0xFF000000 | (r << 16) | (gg << 8) | b;
            }
        }

        public static void Fill(uint* dst, int stride, Rectangle r, uint color)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            ulong two = ((ulong)color << 32) | color;
            for (int y = r.Top; y < r.Bottom; y++)
            {
                uint* d = dst + (long)y * stride + r.Left;
                int i = 0;
                for (; i + 2 <= r.Width; i += 2) *(ulong*)(d + i) = two;
                if (i < r.Width) d[i] = color;
            }
        }
    }

    /// <summary>Off-screen surface that both the renderer and GDI+ can draw on.</summary>
    internal sealed unsafe class BackBuffer : IDisposable
    {
        public int Width, Height;
        public uint* Bits;
        public IntPtr Dc;
        public Graphics Graphics;
        IntPtr bitmap, old;

        public bool Ensure(int w, int h)
        {
            if (w == Width && h == Height && Bits != null) return true;
            Dispose();
            if (w < 1 || h < 1) return false;
            Native.BITMAPINFOHEADER bi = new Native.BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
            Dc = Native.CreateCompatibleDC(IntPtr.Zero);
            if (Dc == IntPtr.Zero) return false;
            IntPtr bits;
            bitmap = Native.CreateDIBSection(Dc, ref bi, 0, out bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) { Dispose(); return false; }
            old = Native.SelectObject(Dc, bitmap);
            Bits = (uint*)bits;
            Graphics = Graphics.FromHdc(Dc);
            Width = w; Height = h;
            return true;
        }

        public void Dispose()
        {
            if (Graphics != null) { Graphics.Dispose(); Graphics = null; }
            if (Dc != IntPtr.Zero)
            {
                if (old != IntPtr.Zero) Native.SelectObject(Dc, old);
                Native.DeleteDC(Dc);
            }
            if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
            Dc = bitmap = old = IntPtr.Zero;
            Bits = null;
            Width = Height = 0;
        }
    }
}
