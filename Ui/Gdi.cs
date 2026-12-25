using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace KeyFraps.Ui
{
    // Duenne GDI-Hilfen fuer die Tab-Ueberblendung: 32bpp-DIB-Sections in Speicher-DCs, BitBlt/AlphaBlend ohne GDI+.
    internal static class Gdi
    {
        public const int SrcCopy = 0x00CC0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int Size, Width, Height;
            public short Planes, BitCount;
            public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLENDFUNCTION
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateSolidBrush(int colorRef);
        [DllImport("gdi32.dll")] public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("msimg32.dll")] private static extern bool AlphaBlend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, BLENDFUNCTION bf);
        [DllImport("user32.dll")] private static extern int FillRect(IntPtr hdc, ref RECT r, IntPtr brush);
        [DllImport("user32.dll")] public static extern IntPtr GetDCEx(IntPtr hwnd, IntPtr clip, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);

        public static IntPtr NewDib(int w, int h, out IntPtr bits, out IntPtr hdc, out IntPtr oldObj)
        {
            var bi = new BITMAPINFOHEADER { Size = Marshal.SizeOf<BITMAPINFOHEADER>(), Width = w, Height = -h, Planes = 1, BitCount = 32 }; // top-down
            IntPtr bmp = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
            hdc = CreateCompatibleDC(IntPtr.Zero);
            oldObj = bmp == IntPtr.Zero ? IntPtr.Zero : SelectObject(hdc, bmp);
            return bmp;
        }

        public static void FreeDib(IntPtr bmp, IntPtr hdc, IntPtr oldObj)
        {
            if (hdc != IntPtr.Zero)
            {
                if (oldObj != IntPtr.Zero) SelectObject(hdc, oldObj);
                DeleteDC(hdc);
            }
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
        }

        public static void Fill(IntPtr hdc, int w, int h, IntPtr brush)
        {
            var r = new RECT { Left = 0, Top = 0, Right = w, Bottom = h };
            FillRect(hdc, ref r, brush);
        }

        // Konstantes Alpha (0..255) ohne Quell-Alphakanal.
        public static void Blend(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int alpha)
        {
            var bf = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = (byte)Math.Clamp(alpha, 0, 255) };
            AlphaBlend(dst, x, y, w, h, src, sx, sy, w, h, bf);
        }

        public static int Rgb(Color c) => c.R | (c.G << 8) | (c.B << 16);
    }

    // Opaker 32bpp-Puffer (DIB-Section) mit Speicher-DC. Bmp (GDI+) ist nur eine Sicht auf dieselben Pixel (Rueckfall DrawToBitmap).
    internal sealed class Dib : IDisposable
    {
        public readonly int W, H;
        public IntPtr Hdc { get; private set; }
        public IntPtr Bits { get; private set; }
        private IntPtr _bmp, _old;
        private Bitmap _view;

        public Dib(int w, int h)
        {
            W = Math.Max(1, w);
            H = Math.Max(1, h);
            _bmp = Gdi.NewDib(W, H, out IntPtr bits, out IntPtr hdc, out _old);
            Bits = bits;
            Hdc = hdc;
            if (_bmp == IntPtr.Zero) { Dispose(); throw new OutOfMemoryException("CreateDIBSection"); }
        }

        public Bitmap Bmp => _view ??= new Bitmap(W, H, W * 4, System.Drawing.Imaging.PixelFormat.Format32bppRgb, Bits);

        // RGB (ohne Alpha) des Pixels
        public int Pixel(int x, int y) => System.Runtime.InteropServices.Marshal.ReadInt32(Bits, (y * W + x) * 4) & 0xFFFFFF;

        public void Dispose()
        {
            _view?.Dispose();
            _view = null;
            Gdi.FreeDib(_bmp, Hdc, _old);
            _bmp = Hdc = Bits = _old = IntPtr.Zero;
        }
    }
}
