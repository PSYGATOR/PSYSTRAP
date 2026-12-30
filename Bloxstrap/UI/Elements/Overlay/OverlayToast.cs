using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

using Bloxstrap.UI.Elements.Controls;

namespace Bloxstrap.UI.Elements.Overlay
{
    /// <summary>PSYstrap: a short message over Roblox, for things done from the wheel. Click-through, never takes focus.</summary>
    public class OverlayToast : Window
    {
        private readonly TextBlock _text;

        public IntPtr Handle { get; private set; }

        public DateTime Until { get; private set; } = DateTime.MinValue;

        public OverlayToast()
        {
            Title = "PSYstrap message";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            UseLayoutRounding = true;

            _text = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/"), "./Resources/Fonts/#Patrick Hand"),
                FontSize = 22,
                MaxWidth = 460,
                Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xF8, 0xEC)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };

            Content = new SketchBorder
            {
                Margin = new Thickness(3),
                Padding = new Thickness(18, 8, 18, 9),
                Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0A, 0x17, 0x0E)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE9, 0xB6, 0x32)),
                BorderThickness = 2.6,
                CornerRadius = 12,
                Roughness = 1.8,
                Child = _text
            };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            Handle = new WindowInteropHelper(this).Handle;
            SetWindowLong(Handle, -20, GetWindowLong(Handle, -20) | 0x20 | 0x80 | 0x08000000); // transparent, tool window, no activate
        }

        public void Say(string text, double seconds)
        {
            _text.Text = text;
            Until = DateTime.Now.AddSeconds(seconds);
        }

        public void Clear() => Until = DateTime.MinValue;

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
