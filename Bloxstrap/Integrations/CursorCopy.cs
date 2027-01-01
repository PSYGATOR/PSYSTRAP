using System.Runtime.InteropServices;

namespace Bloxstrap.Integrations
{
    /// <summary>
    /// PSYstrap: a copy of the cursor in a tiny window of its own, for when the real one is somewhere else. Shows what the real one
    /// looks like, and hides when Roblox hides it. Everything on one thread that handles window messages.
    /// </summary>
    internal sealed unsafe class CursorCopy : IDisposable
    {
        private const int Size = 128;

        private readonly IntPtr _window, _screen, _memory, _bitmap;
        private readonly int* _pixels;
        private IntPtr _cursor;
        private int _hotX, _hotY;
        private bool _shown;

        public CursorCopy()
        {
            _window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST, "Static", "PSYstrap cursor", WS_POPUP,
                0, 0, Size, Size, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            var info = new BITMAPINFO { Size = 40, Width = Size, Height = -Size, Planes = 1, Bits = 32 };
            _screen = GetDC(IntPtr.Zero);
            _memory = CreateCompatibleDC(_screen);
            _bitmap = CreateDIBSection(_memory, ref info, 0, out _pixels, IntPtr.Zero, 0);
            SelectObject(_memory, _bitmap);
        }

        /// <summary>Looks at the real cursor again.</summary>
        public void Refresh()
        {
            var info = new CURSORINFO { Size = sizeof(CURSORINFO) };
            bool show = GetCursorInfo(ref info) && (info.Flags & CURSOR_SHOWING) != 0 && info.Cursor != IntPtr.Zero;

            if (show && info.Cursor != _cursor)
            {
                _cursor = info.Cursor;
                Draw();
            }

            if (show != _shown)
            {
                _shown = show;
                ShowWindow(_window, show ? SW_SHOWNOACTIVATE : SW_HIDE);
            }
        }

        /// <summary>Above the picture and the counters.</summary>
        public void Raise() => SetWindowPos(_window, new IntPtr(-1), 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);

        public void MoveTo(int x, int y) => SetWindowPos(_window, IntPtr.Zero, x - _hotX, y - _hotY, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        public void Hide()
        {
            _shown = false;
            ShowWindow(_window, SW_HIDE);
        }

        private void Draw()
        {
            (_hotX, _hotY) = (0, 0);

            if (GetIconInfo(_cursor, out var icon))
            {
                (_hotX, _hotY) = (icon.HotX, icon.HotY);
                DeleteObject(icon.Mask);
                DeleteObject(icon.Color);
            }

            // Old cursors don't say how see-through they are. Drawn on black and on white, the difference tells
            var black = DrawOn(0);
            var white = DrawOn(0xFFFFFF);

            for (int i = 0; i < Size * Size; i++)
            {
                int alpha = 255 - Math.Clamp((white[i] >> 8 & 255) - (black[i] >> 8 & 255), 0, 255);
                _pixels[i] = alpha << 24 | Math.Min(black[i] >> 16 & 255, alpha) << 16 | Math.Min(black[i] >> 8 & 255, alpha) << 8 | Math.Min(black[i] & 255, alpha);
            }

            var size = new POINT { X = Size, Y = Size };
            var from = default(POINT);
            int blend = 255 << 16 | 1 << 24; // source over, with the alpha of every pixel
            UpdateLayeredWindow(_window, _screen, IntPtr.Zero, ref size, _memory, ref from, 0, ref blend, 2);
        }

        private int[] DrawOn(int background)
        {
            new Span<int>(_pixels, Size * Size).Fill(background);
            DrawIconEx(_memory, 0, 0, _cursor, 0, 0, 0, IntPtr.Zero, 3);
            GdiFlush();
            return new Span<int>(_pixels, Size * Size).ToArray();
        }

        public void Dispose()
        {
            DestroyWindow(_window);
            DeleteDC(_memory);
            DeleteObject(_bitmap);
            ReleaseDC(IntPtr.Zero, _screen);
        }

        #region Native
        private const uint WS_POPUP = 0x80000000, WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 8;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
        private const int CURSOR_SHOWING = 1, SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO { public int Size, Flags; public IntPtr Cursor; public POINT At; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO { public int IsIcon, HotX, HotY; public IntPtr Mask, Color; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, PerMeterX, PerMeterY, Used, Important, Colors; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr cursor, out ICONINFO info);
        [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr cursor, int width, int height, int step, IntPtr brush, int flags);
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr at, ref POINT size, IntPtr dc, ref POINT from, int key, ref int blend, int flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, int usage, out int* bits, IntPtr section, int offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
        #endregion
    }
}
