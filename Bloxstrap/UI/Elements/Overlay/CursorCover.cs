using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Bloxstrap.UI.Elements.Overlay
{
    /// <summary>
    /// PSYstrap: a tiny window you can't see, under the pointer while the mouse is the controller's camera stick. Roblox notices
    /// every bit of mouse movement and switches between controller and mouse all the time then, which makes its cursor and buttons
    /// flicker. It only does that while its own window is under the pointer.
    /// </summary>
    public sealed class CursorCover : Window
    {
        private const int Size = 16;

        public CursorCover()
        {
            Title = "PSYstrap cursor cover";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // fully see-through windows let the pointer through
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Cursor = Cursors.None;
            Width = Height = Size;
            Left = Top = -100;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            // never takes the focus from Roblox, and isn't in Alt+Tab
            IntPtr handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(handle, GWL_EXSTYLE, GetWindowLong(handle, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        }

        /// <summary>Puts the pointer there too.</summary>
        /// <param name="x">Screen pixels.</param>
        public void ShowAt(int x, int y)
        {
            if (!IsVisible)
                Show();

            IntPtr handle = new WindowInteropHelper(this).Handle;

            // only if something changed: moving a window makes the picture stutter a little
            if (WindowFromPoint(new POINT { X = x, Y = y }) != handle)
                SetWindowPos(handle, HWND_TOPMOST, x - Size / 2, y - Size / 2, Size, Size, SWP_NOACTIVATE);

            if (!GetCursorPos(out var at) || at.X != x || at.Y != y)
                SetCursorPos(x, y);
        }

        private const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        private const uint SWP_NOACTIVATE = 0x10;
        private static readonly IntPtr HWND_TOPMOST = new(-1);

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
