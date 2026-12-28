using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DockIsland
{
    sealed class TimerWheel : FrameworkElement
    {
        public const double PickerHeight = 184;
        const double CurveRadius = 89, RowAngle = 0.33, DragStep = 29;
        static readonly Typeface NumberFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Typeface UnitFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        static readonly Brush ActiveInk = Brushes.White;
        static readonly Pen FocusOutline = new Pen(new SolidColorBrush(Color.FromRgb(112, 112, 120)), 1);
        static readonly DependencyProperty PositionProperty = DependencyProperty.Register("Position", typeof(double),
            typeof(TimerWheel), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        readonly string unit;
        readonly int count;
        readonly bool wraps;
        readonly Func<bool> animate;
        readonly Func<int, string> display;
        int wheelRemainder, target, value;
        double dragOrigin, dragStart;
        bool dragging, moved;

        public event EventHandler ValueChanged;

        public TimerWheel(string unit, int maxValue, int initial, bool wraps, Func<bool> animate, Func<int, string> display = null)
        {
            this.unit = unit;
            count = maxValue + 1;
            this.wraps = wraps;
            this.animate = animate;
            this.display = display ?? (number => number.ToString(CultureInfo.CurrentCulture));
            Height = PickerHeight;
            Focusable = true;
            Cursor = Cursors.SizeNS;
            ClipToBounds = true;
            AutomationProperties.SetHelpText(this, "Scroll, drag, or use the Up and Down arrow keys.");
            SetValueDirect(initial);
        }

        public int Value { get { return value; } }

        double Position
        {
            get { return (double)GetValue(PositionProperty); }
            set { SetValue(PositionProperty, value); }
        }

        int Normalize(int position)
        {
            if (!wraps) return Math.Max(0, Math.Min(count - 1, position));
            int remainder = position % count;
            return remainder < 0 ? remainder + count : remainder;
        }

        static int Nearest(double position)
        {
            return (int)Math.Floor(position + 0.5);
        }

        void UpdateValue(int position)
        {
            int next = Normalize(position);
            AutomationProperties.SetName(this, (display(next) + " " + UnitLabel(next)).TrimEnd());
            if (value == next) return;
            value = next;
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }

        string UnitLabel(int amount)
        {
            return unit == "hours" && amount == 1 ? "hour" : unit;
        }

        internal void SetValueDirect(int position)
        {
            target = Normalize(position);
            BeginAnimation(PositionProperty, null);
            Position = target;
            UpdateValue(target);
        }

        internal void Advance(int steps)
        {
            SetTarget(target + steps);
        }

        void SetTarget(int position)
        {
            if (!wraps) position = Normalize(position);
            var current = Position;
            target = position;
            UpdateValue(position);
            BeginAnimation(PositionProperty, null);
            Position = position;
            if (animate() && SystemParameters.ClientAreaAnimation && IsVisible && Math.Abs(current - position) > .01)
            {
                var motion = new DoubleAnimation(current, position, TimeSpan.FromMilliseconds(150)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                };
                BeginAnimation(PositionProperty, motion);
            }
        }

        protected override void OnRender(DrawingContext drawing)
        {
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            double position = Position;
            int centered = Nearest(position);
            double centerY = ActualHeight / 2;
            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            for (int offset = -4; offset <= 4; offset++)
            {
                int index = centered + offset;
                if (!wraps && (index < 0 || index >= count)) continue;
                double angle = (index - position) * RowAngle;
                if (Math.Abs(angle) > 1.43) continue;
                bool selected = offset == 0;
                double projection = Math.Cos(angle);
                double y = centerY + CurveRadius * Math.Sin(angle);
                int amount = Normalize(index);
                byte shade = (byte)(70 + 115 * projection * projection);
                var ink = selected ? ActiveInk : new SolidColorBrush(Color.FromRgb(shade, shade, (byte)(shade + 3)));
                var number = new FormattedText(display(amount), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, NumberFace, selected ? 27 : 11 + 12 * projection, ink, pixelsPerDip);
                double x = (ActualWidth - number.Width) / 2;
                if (selected && unit.Length != 0)
                {
                    var label = new FormattedText(UnitLabel(amount), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        UnitFace, 12, Brushes.LightGray, pixelsPerDip);
                    x = (ActualWidth - number.Width - 6 - label.Width) / 2;
                    drawing.DrawText(label, new Point(x + number.Width + 6, y - number.Height / 2 + number.Baseline - label.Baseline));
                }
                drawing.DrawText(number, new Point(x, y - number.Height / 2));
            }
            if (IsKeyboardFocused && ActualWidth > 2)
                drawing.DrawRoundedRectangle(null, FocusOutline, new Rect(1, centerY - 20, ActualWidth - 2, 40), 8, 8);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            wheelRemainder += e.Delta;
            int steps = wheelRemainder / 120;
            wheelRemainder %= 120;
            if (steps != 0) Advance(-steps);
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            dragging = CaptureMouse();
            moved = false;
            dragStart = e.GetPosition(this).Y;
            dragOrigin = Position;
            BeginAnimation(PositionProperty, null);
            Position = dragOrigin;
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            double delta = dragStart - e.GetPosition(this).Y;
            if (!moved && Math.Abs(delta) < 4) return;
            moved = true;
            double next = dragOrigin + delta / DragStep;
            Position = wraps ? next : Math.Max(0, Math.Min(count - 1, next));
            UpdateValue(Nearest(Position));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!dragging) return;
            dragging = false;
            ReleaseMouseCapture();
            if (moved) SetTarget(Nearest(Position));
            else
            {
                double row = (dragStart - ActualHeight / 2) / CurveRadius;
                row = Math.Asin(Math.Max(-.98, Math.Min(.98, row))) / RowAngle;
                SetTarget(Nearest(dragOrigin + row));
            }
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!dragging) return;
            dragging = false;
            SetTarget(Nearest(Position));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.Key)
            {
                case Key.Up: Advance(-1); break;
                case Key.Down: Advance(1); break;
                case Key.PageUp: Advance(-5); break;
                case Key.PageDown: Advance(5); break;
                case Key.Home: SetValueDirect(0); break;
                case Key.End: SetValueDirect(count - 1); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsKeyboardFocusedChanged(e);
            InvalidateVisual();
        }
    }
}
