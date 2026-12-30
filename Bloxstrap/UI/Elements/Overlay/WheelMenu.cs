using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Bloxstrap.UI.Elements.Controls;

using Wpf.Ui.Common;
using Wpf.Ui.Extensions;

namespace Bloxstrap.UI.Elements.Overlay
{
    /// <summary>One slice of the wheel.</summary>
    /// <param name="Detail">Small text shown in the middle while the slice is picked.</param>
    /// <param name="Available">False draws it faded (it still explains itself when picked).</param>
    public record WheelItem(string Id, SymbolRegular Symbol, string Label, string Detail, bool Available = true);

    /// <summary>
    /// PSYstrap: the quick wheel, drawn like the logo (wobbly marker outlines, hatched green for the picked slice, a gold
    /// ring in the middle). Only draws; the window works out what the mouse points at. The outlines are seeded, so they
    /// stay the same shape while slices light up.
    /// </summary>
    public class WheelMenu : FrameworkElement
    {
        /// <summary><see cref="Selected"/> when the mouse is on the middle.</summary>
        public const int Hub = -1;

        private const double HubRatio = 0.36;  // hub size, compared to the wheel
        private const double GapDegrees = 2.6;

        private static readonly Brush SliceFill = Solid(0xF2, 0x0B, 0x1A, 0x0F);
        private static readonly Brush HubFill = Solid(0xFA, 0x07, 0x12, 0x0A);
        private static readonly Brush Line = Solid(0xFF, 0x27, 0xB5, 0x2B);
        private static readonly Brush PickedLine = Solid(0xFF, 0x17, 0x76, 0x1D);
        private static readonly Brush Gold = Solid(0xFF, 0xE9, 0xB6, 0x32);
        private static readonly Brush Green = Solid(0xFF, 0x3C, 0xF0, 0x2A);
        private static readonly Brush Ink = Solid(0xFF, 0xEE, 0xF8, 0xEC);
        private static readonly Brush SoftInk = Solid(0xFF, 0xC3, 0xDC, 0xC3);
        private static readonly Brush DarkInk = Solid(0xFF, 0x06, 0x2A, 0x08);

        private static readonly Typeface Marker = new(new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/"), "./Resources/Fonts/#Permanent Marker"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface Hand = new(new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/"), "./Resources/Fonts/#Patrick Hand"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface Icons = new(new System.Windows.Media.FontFamily(new Uri("pack://application:,,,/Wpf.Ui;component/"), "./Fonts/#FluentSystemIcons-Regular"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        private readonly ImageSource _logo = new BitmapImage(new Uri("pack://application:,,,/Resources/BootstrapperStyles/PSY/Logo.png"));

        private IReadOnlyList<WheelItem> _items = Array.Empty<WheelItem>();
        private int _selected = Hub;

        // outlines, remade only when the size or the number of slices changes
        private double _madeFor;
        private (Geometry Fill, Geometry Line, Geometry Second)[] _slices = Array.Empty<(Geometry, Geometry, Geometry)>();
        private (Geometry Fill, Geometry Line, Geometry Second) _hub;

        public WheelMenu()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public IReadOnlyList<WheelItem> Items
        {
            get => _items;
            set { _items = value; _madeFor = 0; _selected = Hub; InvalidateVisual(); }
        }

        /// <summary>Index of the picked slice, or <see cref="Hub"/>.</summary>
        public int Selected
        {
            get => _selected;
            set
            {
                if (value == _selected)
                    return;

                _selected = value;
                InvalidateVisual();
            }
        }

        private double Outer => Math.Min(ActualWidth, ActualHeight) / 2 - 14;

        /// <summary>What a point (from the middle of the wheel) is on. Goes by direction only, so overshooting is fine.</summary>
        public int HitTestDirection(Vector fromCenter)
        {
            if (_items.Count == 0 || fromCenter.Length < Outer * HubRatio)
                return Hub;

            double degrees = Math.Atan2(fromCenter.X, -fromCenter.Y) * 180 / Math.PI; // 0 = up, clockwise
            double step = 360.0 / _items.Count;
            return (int)Math.Floor(((degrees + step / 2 + 360) % 360) / step) % _items.Count;
        }

        #region Drawing
        protected override void OnRender(DrawingContext dc)
        {
            double outer = Outer;

            if (_items.Count == 0 || outer < 60)
                return;

            MakeOutlines(outer);

            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            double unit = outer / 260; // sizes below are for a wheel of 260

            dc.PushTransform(new TranslateTransform(center.X, center.Y));

            for (int i = 0; i < _items.Count; i++)
            {
                if (i != _selected)
                    DrawSlice(dc, i, outer, unit);
            }

            // last, so the picked one sits on top of its neighbours
            if (_selected != Hub)
                DrawSlice(dc, _selected, outer, unit);

            DrawHub(dc, outer, unit);
            dc.Pop();
        }

        private void DrawSlice(DrawingContext dc, int index, double outer, double unit)
        {
            var item = _items[index];
            bool picked = index == _selected;
            var (fill, line, second) = _slices[index];
            double angle = index * 2 * Math.PI / _items.Count;
            var direction = new Vector(Math.Sin(angle), -Math.Cos(angle));

            // the picked slice steps out of the wheel a little
            if (picked)
                dc.PushTransform(new TranslateTransform(direction.X * 9 * unit, direction.Y * 9 * unit));

            bool lit = picked && item.Available;
            dc.DrawGeometry(lit ? SketchBorder.HatchBrush : SliceFill, null, fill);

            Brush stroke = lit ? PickedLine : Line;

            if (!item.Available)
                dc.PushOpacity(0.45);

            dc.DrawGeometry(null, MarkerPen(stroke, 3 * unit), line);
            dc.PushOpacity(0.7);
            dc.DrawGeometry(null, MarkerPen(stroke, 1.6 * unit), second);
            dc.Pop();

            var middle = new Point(direction.X * outer * 0.69, direction.Y * outer * 0.69);
            Brush ink = lit ? DarkInk : Ink;

            var icon = Text(item.Symbol.GetString(), Icons, 34 * unit, lit ? DarkInk : Green);
            var label = Text(item.Label, Marker, 15.5 * unit, ink, 104 * unit);
            double height = icon.Height + label.Height;

            dc.DrawText(icon, new Point(middle.X - icon.Width / 2, middle.Y - height / 2));
            dc.DrawText(label, new Point(middle.X - label.MaxTextWidth / 2, middle.Y - height / 2 + icon.Height + 1 * unit));

            if (!item.Available)
                dc.Pop();

            if (picked)
                dc.Pop();
        }

        private void DrawHub(DrawingContext dc, double outer, double unit)
        {
            bool picked = _selected == Hub;
            double radius = outer * HubRatio - 6 * unit;

            dc.DrawGeometry(HubFill, null, _hub.Fill);
            dc.DrawGeometry(null, MarkerPen(Gold, (picked ? 4.5 : 3) * unit), _hub.Line);
            dc.PushOpacity(0.7);
            dc.DrawGeometry(null, MarkerPen(Gold, 1.6 * unit), _hub.Second);
            dc.Pop();

            if (picked)
            {
                double size = radius * 1.12;
                dc.PushTransform(new RotateTransform(-6));
                dc.DrawImage(_logo, new Rect(-size / 2, -size / 2 - 12 * unit, size, size));
                dc.Pop();

                var full = Text("full menu", Marker, 16 * unit, Ink);
                dc.DrawText(full, new Point(-full.Width / 2, radius * 0.44));
                return;
            }

            var item = _items[_selected];
            var title = Text(item.Label, Marker, 19 * unit, item.Available ? Green : SoftInk, radius * 1.62);
            var detail = Text(item.Detail, Hand, 15.5 * unit, SoftInk, radius * 1.56);
            double height = title.Height + detail.Height;

            dc.DrawText(title, new Point(-title.MaxTextWidth / 2, -height / 2));
            dc.DrawText(detail, new Point(-detail.MaxTextWidth / 2, -height / 2 + title.Height));
        }

        private FormattedText Text(string text, Typeface typeface, double size, Brush brush, double maxWidth = 0)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

            if (maxWidth > 0)
            {
                formatted.MaxTextWidth = maxWidth;
                formatted.TextAlignment = TextAlignment.Center;
                formatted.Trimming = TextTrimming.WordEllipsis;
                formatted.MaxLineCount = 3;
            }

            return formatted;
        }

        private static Pen MarkerPen(Brush brush, double thickness) =>
            new(brush, thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        private static Brush Solid(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }
        #endregion

        #region Outlines
        private void MakeOutlines(double outer)
        {
            if (Math.Abs(outer - _madeFor) < 0.5)
                return;

            _madeFor = outer;
            double inner = outer * (HubRatio + 0.035);
            double rough = Math.Max(1, outer / 150);

            _slices = Enumerable.Range(0, _items.Count).Select(i =>
            {
                double step = 360.0 / _items.Count;
                double from = i * step - step / 2, to = from + step;

                // the gap between slices is the same width all the way out, not a wedge
                double outerGap = GapDegrees / 2, innerGap = outerGap * outer / inner;
                var points = new List<Point>();
                Arc(points, outer, from + outerGap, to - outerGap);
                Arc(points, inner, to - innerGap, from + innerGap);
                return Sketch(points, rough, 100 + i * 17);
            }).ToArray();

            var hub = new List<Point>();
            Arc(hub, outer * HubRatio - 6 * outer / 260, 0, 345);
            _hub = Sketch(hub, rough, 77);
        }

        private static void Arc(List<Point> points, double radius, double from, double to)
        {
            int count = Math.Max(4, (int)(Math.Abs(to - from) * Math.PI / 180 * radius / 20));

            for (int i = 0; i <= count; i++)
            {
                double angle = (from + (to - from) * i / count) * Math.PI / 180;
                var point = new Point(Math.Sin(angle) * radius, -Math.Cos(angle) * radius);
                points.Add(point);

                // arc ends twice: the smoothing below would cut the corners off otherwise
                if (i == 0 || i == count)
                    points.Add(point);
            }
        }

        private static (Geometry Fill, Geometry Line, Geometry Second) Sketch(List<Point> points, double rough, int seed) =>
            (Smooth(points, rough * 0.4, seed, true), Smooth(points, rough, seed, false), Smooth(points, rough * 1.5, seed * 7 + 3, false));

        /// <summary>A closed shape with every point nudged a little; open lines run past their start like a marker does.</summary>
        private static Geometry Smooth(List<Point> source, double rough, int seed, bool closed)
        {
            var random = new Random(seed);
            double Jitter() => (random.NextDouble() * 2 - 1) * rough;
            var points = source.Select(p => new Point(p.X + Jitter(), p.Y + Jitter())).ToList();

            if (!closed)
            {
                points.Add(points[0]);
                points.Add(points[1] + new Vector(Jitter(), Jitter()));
            }

            static Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

            var geometry = new StreamGeometry();

            using (var context = geometry.Open())
            {
                context.BeginFigure(closed ? Mid(points[^1], points[0]) : points[0], closed, closed);

                for (int i = 0; i < (closed ? points.Count : points.Count - 1); i++)
                    context.QuadraticBezierTo(points[i], Mid(points[i], points[(i + 1) % points.Count]), true, true);
            }

            geometry.Freeze();
            return geometry;
        }
        #endregion
    }
}
