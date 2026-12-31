using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

using Bloxstrap.UI.Elements.Base;
using Bloxstrap.UI.ViewModels.Overlay;

namespace Bloxstrap.UI.Elements.Overlay
{
    /// <summary>
    /// PSYstrap in-game menu: the quick wheel and the full menu, in one window over all of Roblox. Hidden rather than
    /// closed, so it opens instantly next time. OverlayController decides when it opens and what a wheel pick does.
    /// </summary>
    public partial class OverlayMenuWindow : Window
    {
        private static readonly Brush MenuDim = Frozen(0xE4), ShadersDim = Frozen(0x9E), WheelDim = Frozen(0x73);

        private readonly DispatcherTimer _tracker;
        private bool _allowClose;

        /// <summary>The user is done with the menu (Esc, or a click next to it).</summary>
        public event EventHandler? CloseRequested;

        /// <summary>A click while the wheel is open; picks whatever the mouse points at.</summary>
        public event EventHandler? WheelClicked;

        public IntPtr Handle => new WindowInteropHelper(this).Handle;

        public bool IsWheel { get; private set; }

        /// <summary>The counters are being set up, so they should be visible next to the menu.</summary>
        public bool ShowsCounters => IsVisible && (IsWheel || CountersPage.Visibility == Visibility.Visible);

        public OverlayMenuWindow(OverlayOptionsViewModel viewModel)
        {
            // always the PSYstrap look, like the counters, whatever theme the settings window uses
            if (!WpfUiWindow.IsPsyTheme)
            {
                Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ThemeType.Dark });
                Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/UI/Style/PSY.xaml") });
            }

            DataContext = viewModel;
            InitializeComponent();
            RefreshFooter();
            viewModel.Changed += (_, _) => RefreshFooter();

            _tracker = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _tracker.Tick += (_, _) => TrackMouse();

            SizeChanged += (_, _) => FitToWindow();
        }

        /// <summary>Creates the window handle and lays everything out once, so the first real opening isn't slow.</summary>
        public void Prepare()
        {
            new WindowInteropHelper(this).EnsureHandle();
            Screen.Measure(new Size(980, 600));
        }

        private void RefreshFooter()
        {
            var overlay = App.Settings.Prop.Overlay;
            string key = overlay.MenuKey.ToEnumName();
            FooterText.Text = overlay.HoldForWheel ? $"Tap {key} to close.\nHold it for the quick wheel." : $"Press {key} to close.";
        }

        /// <summary>Everything is drawn for a normal sized window and scaled to the one Roblox has.</summary>
        private void FitToWindow()
        {
            if (ActualWidth < 1 || ActualHeight < 1)
                return;

            double scale = Math.Clamp(Math.Min(ActualWidth / 1060, ActualHeight / 670), 0.4, 1.35);
            Screen.LayoutTransform = new ScaleTransform(scale, scale);
            Wheel.Width = Wheel.Height = Math.Clamp(Math.Min(ActualWidth, ActualHeight) * 0.82, 230, 760);
        }

        #region Showing
        /// <summary>Switches to the wheel. The caller shows and places the window.</summary>
        public void UseWheel(IReadOnlyList<WheelItem> items)
        {
            IsWheel = true;
            Backdrop.Background = WheelDim;
            Screen.Visibility = Visibility.Collapsed;
            Wheel.Items = items;
            Wheel.Visibility = Visibility.Visible;
            Appear(Wheel);
            _tracker.Start();
        }

        /// <summary>Switches to the full menu, on the page it was last on.</summary>
        public void UseMenu()
        {
            _tracker.Stop();
            IsWheel = false;
            Backdrop.Background = PageDim;
            Wheel.Visibility = Visibility.Collapsed;
            Screen.Visibility = Visibility.Visible;
            Appear(Screen);
        }

        /// <summary>Lighter while picking a shader, so you can see what it does to the game.</summary>
        private Brush PageDim => ShadersPage.Visibility == Visibility.Visible ? ShadersDim : MenuDim;

        /// <summary>Puts the keyboard on the page names, so the arrow keys work straight away.</summary>
        public void FocusMenu()
        {
            var open = Sections.Children.OfType<RadioButton>().First(section => section.IsChecked == true);
            open.Focus();
        }

        private static void Appear(UIElement element)
        {
            if (!SystemParameters.ClientAreaAnimation)
                return;

            element.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)) { FillBehavior = FillBehavior.Stop });
        }

        public void HideMenu()
        {
            _tracker.Stop();
            CommitTyping();
            Hide();
            IsWheel = false;
        }
        #endregion

        #region Wheel
        public int Picked => Wheel.Selected;

        /// <summary>Middle of the wheel, in screen pixels.</summary>
        public Point WheelCenter => PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));

        /// <summary>Uses the real mouse position, so it keeps working when the mouse is past the wheel.</summary>
        public void TrackMouse()
        {
            if (!IsWheel || !IsVisible || !GetCursorPos(out var mouse))
                return;

            var here = PointFromScreen(new Point(mouse.X, mouse.Y));
            Wheel.Selected = Wheel.HitTestDirection(new Vector(here.X - ActualWidth / 2, here.Y - ActualHeight / 2));
        }

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            if (IsWheel)
            {
                e.Handled = true;
                TrackMouse();

                if (e.ChangedButton == MouseButton.Left)
                    WheelClicked?.Invoke(this, EventArgs.Empty);
                else
                    CloseRequested?.Invoke(this, EventArgs.Empty);
            }

            base.OnPreviewMouseDown(e);
        }
        #endregion

        #region Full menu
        private void Section_Checked(object sender, RoutedEventArgs e)
        {
            if (CountersPage is null)
                return; // still loading

            CommitTyping();
            string open = (string)((FrameworkElement)sender).Tag;

            foreach (var (name, page) in new (string, FrameworkElement)[] { ("Server", ServerPage), ("Shaders", ShadersPage), ("Alts", AltsPage), ("Speed", SpeedPage), ("Macros", MacrosPage), ("Controller", ControllerPage), ("Counters", CountersPage) })
                page.Visibility = name == open ? Visibility.Visible : Visibility.Collapsed;

            Backdrop.Background = PageDim;
            Scroller.ScrollToTop();
        }

        // arrow keys move along the page names and open them as they go
        private void Section_Focused(object sender, KeyboardFocusChangedEventArgs e) => ((RadioButton)sender).IsChecked = true;

        private void Number_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
                return;

            ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }

        /// <summary>The number boxes save when they lose focus, which hiding the window doesn't count as.</summary>
        private static void CommitTyping() => (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        private void Backdrop_Click(object sender, MouseButtonEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
            }

            base.OnKeyDown(e);
        }
        #endregion

        protected override void OnClosing(CancelEventArgs e)
        {
            // Alt+F4 just hides it
            if (!_allowClose)
            {
                e.Cancel = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }

            base.OnClosing(e);
        }

        public void ForceClose()
        {
            _tracker.Stop();
            _allowClose = true;
            Close();
        }

        private static Brush Frozen(byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, 0x05, 0x0E, 0x08));
            brush.Freeze();
            return brush;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);
    }
}
