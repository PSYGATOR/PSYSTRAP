using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Bloxstrap.UI.Elements.Overlay
{
    /// <summary>
    /// PSYstrap HUD window. Click-through, never takes focus, never appears in alt-tab or the taskbar.
    /// OverlayController positions it over Roblox and feeds it values.
    /// </summary>
    public partial class OverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private static readonly Brush GoodBrush = Frozen(Color.FromRgb(0x5F, 0xE0, 0x4C));  // logo green
        private static readonly Brush OkayBrush = Frozen(Color.FromRgb(0xF2, 0xC1, 0x4E));  // crown gold
        private static readonly Brush BadBrush = Frozen(Color.FromRgb(0xFF, 0x5A, 0x6E));   // crown red
        private static readonly Brush PlainBrush = Frozen(Colors.White);

        public IntPtr Handle { get; private set; }

        public OverlayWindow()
        {
            InitializeComponent();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            Handle = new WindowInteropHelper(this).Handle;
            int style = GetWindowLong(Handle, GWL_EXSTYLE);
            SetWindowLong(Handle, GWL_EXSTYLE, style | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        }

        private double _size = 1;

        /// <param name="size">1 is the normal size.</param>
        public void Shrink(double size)
        {
            if (Math.Abs(size - _size) < .01)
                return;

            _size = size;
            WidgetPanel.LayoutTransform = new ScaleTransform(size, size);
            UpdateLayout();
        }

        public void ApplyVisibility(OverlaySettings settings, bool framerateAvailable)
        {
            _lastSettings = settings;
            _lastFramerateAvailable = framerateAvailable;

            if (!_countersVisible)
            {
                MenuHintText.Text = MenuHintFor(settings);
                return;
            }

            FramerateWidget.Visibility = settings.ShowFramerate ? Visibility.Visible : Visibility.Collapsed;
            ClicksWidget.Visibility = settings.ShowClicksPerSecond ? Visibility.Visible : Visibility.Collapsed;
            MemoryWidget.Visibility = settings.ShowMemory ? Visibility.Visible : Visibility.Collapsed;
            SessionWidget.Visibility = settings.ShowSessionTime ? Visibility.Visible : Visibility.Collapsed;
            ClockWidget.Visibility = settings.ShowClock ? Visibility.Visible : Visibility.Collapsed;
            ServerWidget.Visibility = settings.ShowServer ? Visibility.Visible : Visibility.Collapsed;
            PlaytimeWidget.Visibility = settings.ShowPlaytime ? Visibility.Visible : Visibility.Collapsed;
            MenuHintText.Text = MenuHintFor(settings);

            if (!framerateAvailable)
            {
                FramerateText.Text = "n/a";
                FramerateText.Foreground = PlainBrush;
            }
        }

        private bool _countersVisible = true;
        private OverlaySettings? _lastSettings;
        private bool _lastFramerateAvailable;

        /// <summary>Hides every counter (the "Show counters" switch) while keeping the macro pill usable.</summary>
        public void SetCountersVisible(bool visible)
        {
            if (visible == _countersVisible)
                return;

            _countersVisible = visible;

            if (visible && _lastSettings is not null)
            {
                ApplyVisibility(_lastSettings, _lastFramerateAvailable);
                return;
            }

            foreach (var widget in new[] { FramerateWidget, ClicksWidget, MemoryWidget, SessionWidget, ClockWidget, ServerWidget, PlaytimeWidget })
                widget.Visibility = Visibility.Collapsed;
        }

        private static string MenuHintFor(OverlaySettings settings) =>
            $"{settings.MenuKey.ToEnumName()}: PSYstrap menu" + (settings.HoldForWheel ? "  (hold: wheel)" : "");

        public void ShowMenuHint(bool show) => MenuHint.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

        /// <param name="shown">With the frame generator's frames, when it's working.</param>
        public void SetFramerate(double fps, double? shown = null)
        {
            FramerateText.Text = Math.Round(fps).ToString(CultureInfo.InvariantCulture) + (shown is double all ? $" \u2192 {Math.Round(all).ToString(CultureInfo.InvariantCulture)}" : "");
            FramerateText.Foreground = fps >= 55 ? GoodBrush : fps >= 30 ? OkayBrush : BadBrush;
        }

        /// <summary>Recording/playing status pill; null hides it. Recording is red, playing green, paused gold.</summary>
        public void SetMacroStatus(string? text, bool recording = false, bool paused = false)
        {
            if (text is null)
            {
                MacroWidget.Visibility = Visibility.Collapsed;
                return;
            }

            MacroWidget.Visibility = Visibility.Visible;
            MacroText.Text = text;
            MacroText.Foreground = recording ? BadBrush : paused ? OkayBrush : GoodBrush;
        }

        /// <summary>Status of the keyboard as a controller; null hides it.</summary>
        public void SetControllerStatus(string? text, bool working)
        {
            ControllerWidget.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
            ControllerText.Text = text ?? "";
            ControllerText.Foreground = working ? GoodBrush : OkayBrush;
        }

        public void SetClicks(int left, int right) => ClicksText.Text = $"{left} | {right}";

        public void SetMemory(long bytes) => MemoryText.Text = $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";

        public void SetSession(TimeSpan elapsed) => SessionText.Text = elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture);

        public void SetServer(string? text) => ServerText.Text = text ?? "not in a game";

        public void SetPlaytime(TimeSpan? today) => PlaytimeText.Text = today is null
            ? "--"
            : today.Value.TotalHours >= 1 ? $"{(int)today.Value.TotalHours}h {today.Value.Minutes}m" : $"{today.Value.Minutes}m";

        public void SetClock(DateTime now) => ClockText.Text = now.ToString("t", CultureInfo.CurrentCulture);

        private bool _hiddenFromCapture;

        /// <summary>
        /// While a smart macro runs, the HUD is left out of screen captures so its own pills can't confuse detectors.
        /// (It also hides from screenshots/recordings meanwhile.)
        /// </summary>
        public void SetHiddenFromCapture(bool hidden)
        {
            if (hidden == _hiddenFromCapture || Handle == IntPtr.Zero)
                return;

            _hiddenFromCapture = hidden;
            SetWindowDisplayAffinity(Handle, hidden ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
        }

        private const uint WDA_NONE = 0x0, WDA_EXCLUDEFROMCAPTURE = 0x11;

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    }
}
