using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace DockIsland
{
    sealed class TimerGauge : FrameworkElement
    {
        public static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(255, 154, 69));
        static readonly Brush Track = new SolidColorBrush(Color.FromRgb(64, 49, 40));
        readonly bool ring;
        readonly Pen ringTrack, ringProgress;
        double fraction = -1;
        internal double Fraction { get { return fraction; } }

        public TimerGauge(bool ring, Brush ringFill = null, Brush ringRail = null, PenLineCap ringCap = PenLineCap.Round)
        {
            this.ring = ring;
            Height = ring ? 21 : 14;
            if (ring)
            {
                Width = 21;
                ringTrack = new Pen(ringRail ?? Track, 2.5);
                ringProgress = new Pen(ringFill ?? Accent, 2.5) { StartLineCap = ringCap, EndLineCap = ringCap };
                ringTrack.Freeze();
                ringProgress.Freeze();
            }
            IsHitTestVisible = false;
        }

        public void SetFraction(double value)
        {
            if (Math.Abs(value - fraction) < 0.0001) return;
            fraction = value;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            if (!ring)
            {
                const int segments = 25;
                double step = ActualWidth / segments;
                double width = Math.Min(9, Math.Max(1, step - 3));
                for (int i = 0; i < segments; i++)
                {
                    var fill = i < Math.Ceiling(fraction * segments) ? Accent : Track;
                    drawing.DrawRoundedRectangle(fill, null, new Rect(i * step + (step - width) / 2, 0, width, ActualHeight), 2.5, 2.5);
                }
                return;
            }

            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            double radius = Math.Max(0, Math.Min(center.X, center.Y) - 1.75);
            drawing.DrawEllipse(null, ringTrack, center, radius, radius);
            if (fraction >= 0.999) drawing.DrawEllipse(null, ringProgress, center, radius, radius);
            else if (fraction > 0)
            {
                double angle = fraction * Math.PI * 2;
                var arc = new StreamGeometry();
                using (var geometry = arc.Open())
                {
                    geometry.BeginFigure(new Point(center.X, center.Y - radius), false, false);
                    geometry.ArcTo(new Point(center.X + Math.Sin(angle) * radius, center.Y - Math.Cos(angle) * radius),
                        new Size(radius, radius), 0, fraction > 0.5, SweepDirection.Clockwise, true, true);
                }
                drawing.DrawGeometry(null, ringProgress, arc);
            }
        }
    }

    sealed partial class IslandWindow
    {
        const double TimerPeekWidth = 306, TimerDetailWidth = 344, TimerSoloWidth = 110, TimerBadgeWidth = 33, ActivityGap = 7;
        const double BluetoothWidth = 300, BluetoothHeight = LevelBubbleWidth;
        const string BluetoothGlyph = "M 4,4 L 12,12 L 8,16 V 0 L 12,4 L 4,12";
        const string OutputIcon = "M 3,12 Q 0,9 3,5 Q 5,2 9,2 Q 13,2 15,5 Q 18,9 15,12 M 6,10 Q 3.8,8.4 6,6.7 Q 9,4.5 12,6.7 Q 14.2,8.4 12,10 M 9,10 L 13,15 H 5 Z";
        static readonly Brush TimerButtonFill = Paint("#432318"), NeutralButtonFill = Paint("#202024");
        static readonly Brush BluetoothCharge = Paint("#90FA9C"), BluetoothChargeTrack = Paint("#3B3B40");
        static readonly Brush BluetoothConnectedInk = Paint("#365593"), BluetoothDisconnectedInk = Paint("#718591"),
            BluetoothCrossInk = Paint("#F54856");
        readonly BluetoothConnections bluetoothConnections = new BluetoothConnections();
        BluetoothDevices bluetoothDevices;
        readonly Queue<BluetoothConnectionChange> bluetoothQueue = new Queue<BluetoothConnectionChange>();
        BluetoothConnectionChange interruptedBluetooth;
        readonly TimerGauge compactTimerGauge = new TimerGauge(true), expandedTimerGauge = new TimerGauge(false);
        readonly TimerGauge timerTabGauge = new TimerGauge(false);
        Border timerBadge, musicPill, bluetoothBanner;
        Grid overlayRoot;
        StackPanel compactActivities, timerDetails;
        FrameworkElement timerPeek, timerTabDetails, timerPicker;
        TextBlock compactTimerText, timerPeekValue, timerDetailValue, timerDetailTitle, timerTabValue, timerStatus;
        TextBlock bluetoothName, bluetoothStatus, timerPeekPauseGlyph, timerDetailPauseGlyph;
        System.Windows.Shapes.Path bluetoothIcon, bluetoothCross;
        TimerGauge bluetoothBattery;
        Grid bluetoothBatteryDisplay;
        TimerWheel timerHours, timerMinutes, timerSeconds;
        IInputElement bluetoothFocus;
        bool showingTimer, timerDetailsOpen, bluetoothBusy, bluetoothShown, bluetoothErrorShown, mediaTogglePlaying;
        double requestedWidth = IdleWidth;
        DateTime nextBluetooth, bluetoothUntil;
        int bluetoothGeneration;
        BluetoothConnectionChange currentBluetoothChange;

        void BuildActivityRoot()
        {
            overlayRoot = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                ClipToBounds = true };
            overlayRoot.Children.Add(shell);
            islandViewport.Children.Add(transitionSurface);
            islandViewport.Children.Add(overlayRoot);
            islandViewport.Children.Add(outgoingIsland);
            Content = islandViewport;
            BuildLevelBanner();
            BuildCompletionBanner();
            BuildCallBanner();
            bluetoothIcon = ActivityIcon(BluetoothGlyph, BluetoothConnectedInk, false, 24);
            bluetoothIcon.StrokeThickness = 2.4;
            bluetoothCross = ActivityIcon("M 2,2 L 10,10 M 10,2 L 2,10", BluetoothCrossInk, false, 11);
            bluetoothCross.StrokeThickness = 2.5;
            var bluetoothSymbol = Row(bluetoothIcon, bluetoothCross);
            bluetoothSymbol.HorizontalAlignment = HorizontalAlignment.Left;
            bluetoothSymbol.VerticalAlignment = VerticalAlignment.Center;
            bluetoothName = Label("", 14, Brushes.White);
            bluetoothName.FontWeight = FontWeights.SemiBold;
            bluetoothName.TextAlignment = TextAlignment.Center;
            bluetoothName.TextTrimming = TextTrimming.CharacterEllipsis;
            bluetoothStatus = Label("Disconnected", 10, Muted);
            bluetoothStatus.TextAlignment = TextAlignment.Center;
            var bluetoothText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            bluetoothText.Children.Add(bluetoothName);
            bluetoothText.Children.Add(bluetoothStatus);
            bluetoothBattery = new TimerGauge(true, BluetoothCharge, BluetoothChargeTrack, PenLineCap.Flat) { Width = 27, Height = 27 };
            bluetoothBatteryDisplay = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            bluetoothBatteryDisplay.Children.Add(bluetoothBattery);
            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(43) });
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(43) });
            Grid.SetColumn(bluetoothText, 1);
            Grid.SetColumn(bluetoothBatteryDisplay, 2);
            layout.Children.Add(bluetoothSymbol);
            layout.Children.Add(bluetoothText);
            layout.Children.Add(bluetoothBatteryDisplay);
            bluetoothBanner = new Border { Background = Surface, Height = BluetoothHeight, CornerRadius = new CornerRadius(BluetoothHeight / 2),
                Padding = new Thickness(14, 0, 14, 0), Child = layout, Visibility = Visibility.Collapsed };
            Grid.SetColumn(bluetoothBanner, 1);
            alertLayout.Children.Add(bluetoothBanner);
        }

        void BuildActivityViews(StackPanel body)
        {
            compactActivities = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            compactSilentBubble = LevelBubble(SilentBell(SilentRed, Surface));
            compactSilentBubble.Width = compactSilentBubble.Height = SilentBadgeSize;
            compactSilentBubble.CornerRadius = new CornerRadius(SilentBadgeSize / 2);
            compactSilentBubble.Margin = new Thickness(0, 0, ActivityGap, 0);
            AutomationName(compactSilentBubble, "Silent");
            compactActivities.Children.Add(compactSilentBubble);
            musicPill = new Border { Child = header, Background = Surface, CornerRadius = new CornerRadius(16), Width = IdleWidth };
            musicPill.MouseEnter += delegate { PreviewPlayer(); };
            compactActivities.Children.Add(musicPill);
            compactTimerText = Label("", 12, TimerGauge.Accent);
            compactTimerText.FontWeight = FontWeights.SemiBold;
            compactTimerText.Margin = new Thickness(6, 0, 0, 0);
            var badgeRow = Row(compactTimerGauge, compactTimerText);
            badgeRow.HorizontalAlignment = HorizontalAlignment.Center;
            timerBadge = new Border { Background = Surface, CornerRadius = new CornerRadius(17), Height = 33,
                Width = TimerBadgeWidth, Child = badgeRow, Cursor = Cursors.Hand, Focusable = true, Visibility = Visibility.Collapsed };
            AutomationName(timerBadge, "Open countdown timer");
            timerBadge.MouseEnter += delegate { if (!expanded && !showingPlayer && !showingTimer && !suppressHover) ShowTimer(false); };
            timerBadge.MouseLeftButtonUp += (sender, e) => { ShowTimer(true); e.Handled = true; };
            timerBadge.KeyDown += (sender, e) => {
                if (e.Key == Key.Enter || e.Key == Key.Space) { ShowTimer(true); e.Handled = true; }
            };
            compactActivities.Children.Add(timerBadge);
            body.Children.Add(compactActivities);

            timerDetailTitle = Label("", 14, TimerGauge.Accent);
            timerPeekValue = TimerValue(32);
            timerDetailValue = TimerValue(32);
            var peekControls = TimerActions(out timerPeekPauseGlyph);
            var peekBody = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(peekControls, Dock.Left);
            peekBody.Children.Add(peekControls);
            var peekTime = Row(Label("Timer", 13, TimerGauge.Accent), timerPeekValue);
            peekTime.HorizontalAlignment = HorizontalAlignment.Right;
            peekTime.Background = Brushes.Transparent;
            peekTime.Cursor = Cursors.Hand;
            peekTime.MouseLeftButtonUp += (sender, e) => { ShowTimer(true); e.Handled = true; };
            peekBody.Children.Add(peekTime);
            timerPeek = new Border { Padding = new Thickness(9, 6, 13, 6), Child = peekBody, Visibility = Visibility.Collapsed };
            body.Children.Add(timerPeek);

            timerDetails = new StackPanel { Margin = new Thickness(15, 13, 15, 12), Visibility = Visibility.Collapsed };
            var scaleMarks = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var label = Label("Countdown", 11, Muted);
            scaleMarks.Children.Add(label);
            timerDetails.Children.Add(scaleMarks);
            timerDetails.Children.Add(expandedTimerGauge);
            var summary = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(timerDetailValue, Dock.Right);
            summary.Children.Add(timerDetailValue);
            summary.Children.Add(timerDetailTitle);
            timerDetails.Children.Add(summary);
            timerDetails.Children.Add(TimerActions(out timerDetailPauseGlyph));
            body.Children.Add(timerDetails);
        }

        StackPanel TimerActions(out TextBlock pauseGlyph)
        {
            var pause = RoundTimerButton("Ⅱ", "Pause or resume timer", TimerButtonFill, TimerGauge.Accent, () => {
                countdown.Toggle();
                Render();
            });
            pauseGlyph = (TextBlock)pause.Content;
            var stop = RoundTimerButton("×", "Cancel timer", NeutralButtonFill, White, () => {
                CancelCountdown();
                DismissPanel();
                Render();
            });
            return Row(pause, stop);
        }

        static Button RoundTimerButton(string text, string accessible, Brush fill, Brush ink, Action action)
        {
            var button = ActionButton(text, accessible, action);
            button.Content = Label(text, 21, ink);
            ((TextBlock)button.Content).FontWeight = FontWeights.SemiBold;
            button.Template = RoundControlSkin;
            button.Width = button.Height = 41;
            button.Background = fill;
            button.Margin = new Thickness(0, 0, 7, 0);
            return button;
        }

        static readonly ControlTemplate RoundControlSkin = BuildRoundControlSkin();

        static ControlTemplate BuildRoundControlSkin()
        {
            var face = new FrameworkElementFactory(typeof(Border), "Face");
            face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            face.SetValue(Border.CornerRadiusProperty, new CornerRadius(21));
            face.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            face.AppendChild(content);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = face };
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, Muted, "Face"));
            template.Triggers.Add(hover);
            var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, White, "Face"));
            template.Triggers.Add(focus);
            return template;
        }

        static TextBlock TimerValue(double size)
        {
            var value = Label("", size, TimerGauge.Accent);
            value.FontWeight = FontWeights.Light;
            value.Margin = new Thickness(8, 0, 0, 0);
            return value;
        }

        void ShowTimer(bool detail)
        {
            if (!countdown.Active) return;
            if (!showingTimer || timerDetailsOpen != detail) PrepareIslandTransition();
            CloseLyrics();
            expanded = showingPlayer = pinned = false;
            showingTimer = true;
            timerDetailsOpen = detail;
            compactActivities.Visibility = player.Visibility = details.Visibility = Visibility.Collapsed;
            timerPeek.Visibility = detail ? Visibility.Collapsed : Visibility.Visible;
            timerDetails.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
            shell.Background = Surface;
            shell.CornerRadius = new CornerRadius(detail ? 24 : 26);
            ResizeIsland(detail ? TimerDetailWidth : TimerPeekWidth);
            if (detail && !testing) Activate();
        }

        string TimerText()
        {
            int seconds = (int)Math.Ceiling(countdown.Remaining.TotalSeconds);
            if (seconds >= 3600)
                return (seconds / 3600) + ":" + (seconds / 60 % 60).ToString("00") + ":" + (seconds % 60).ToString("00");
            return seconds < 60 ? seconds + "s" : TimeLabel(countdown.Remaining, true);
        }

        void RenderTimer()
        {
            if (!countdown.Active && showingTimer) DismissPanel();
            var runningView = countdown.Active ? Visibility.Visible : Visibility.Collapsed;
            bool switchingViews = expanded && page == "Timer" && timerTabDetails.Visibility != runningView;
            if (switchingViews) PrepareIslandTransition();
            double fraction = countdown.Duration.Ticks == 0 ? 0 : (double)countdown.Remaining.Ticks / countdown.Duration.Ticks;
            compactTimerGauge.SetFraction(fraction);
            expandedTimerGauge.SetFraction(fraction);
            timerTabGauge.SetFraction(fraction);
            compactTimerText.Text = timerPeekValue.Text = timerDetailValue.Text = timerTabValue.Text = TimerText();
            timerDetailTitle.Text = CurrentTimerName;
            timerPeekPauseGlyph.Text = timerDetailPauseGlyph.Text = countdown.Running ? "Ⅱ" : "▶";
            timerTabDetails.Visibility = runningView;
            timerPicker.Visibility = countdown.Active ? Visibility.Collapsed : Visibility.Visible;
            if (switchingViews) ResizeIsland(requestedWidth);
        }

        string CurrentTimerName { get; set; }

        UIElement BuildTimerControls()
        {
            CurrentTimerName = "Timer";
            timerHours = CreateTimerWheel("hours", 23, 0, false);
            timerMinutes = CreateTimerWheel("min", 59, 5, true);
            timerSeconds = CreateTimerWheel("sec", 59, 0, true);
            var picker = new StackPanel { Margin = new Thickness(12, 0, 12, 4) };
            picker.Children.Add(BuildWheelPicker(timerHours, timerMinutes, timerSeconds));

            var start = PillActionButton("Start", "Start countdown", Paint("#162B20"), Mint, StartTimer);
            var cancel = PillActionButton("Cancel", "Close timer picker", NeutralButtonFill, White, DismissPanel);
            start.IsEnabled = SelectedTimerDuration() > TimeSpan.Zero;
            foreach (var wheel in new[] { timerHours, timerMinutes, timerSeconds })
                wheel.ValueChanged += delegate {
                    start.IsEnabled = SelectedTimerDuration() > TimeSpan.Zero;
                    timerStatus.Text = "";
                };
            timerStatus = ToolStatus();
            var pickerActions = new DockPanel { Margin = new Thickness(0, 9, 0, 0) };
            DockPanel.SetDock(start, Dock.Right);
            DockPanel.SetDock(cancel, Dock.Left);
            pickerActions.Children.Add(start);
            pickerActions.Children.Add(cancel);
            pickerActions.Children.Add(timerStatus);
            picker.Children.Add(pickerActions);
            timerPicker = picker;

            timerTabValue = TimerValue(28);
            var summary = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            DockPanel.SetDock(timerTabValue, Dock.Right);
            summary.Children.Add(timerTabValue);
            summary.Children.Add(timerLabel);
            var liveActions = Row(pauseTimer, clearTimer);
            liveActions.Margin = new Thickness(0, 8, 0, 0);
            var runningCard = Card(summary, timerTabGauge, liveActions);
            runningCard.Background = Brushes.Black;
            timerTabDetails = runningCard;
            var timer = new StackPanel();
            timer.Children.Add(timerPicker);
            timer.Children.Add(timerTabDetails);
            return timer;
        }

        static Grid BuildWheelPicker(params TimerWheel[] values)
        {
            var wheels = new Grid { Margin = new Thickness(4, 0, 4, 0), Height = TimerWheel.PickerHeight };
            var selectionBand = new Border { Background = Paint("#232327"), Height = 40,
                CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            wheels.Children.Add(selectionBand);
            var columns = new UniformGrid { Rows = 1, Columns = values.Length };
            foreach (var wheel in values) columns.Children.Add(wheel);
            wheels.Children.Add(columns);
            return wheels;
        }

        TimerWheel CreateTimerWheel(string unit, int limit, int initial, bool wraps)
        {
            var wheel = new TimerWheel(unit, limit, initial, wraps, () => !testing && settings.Animation);
            wheel.KeyDown += (sender, e) => {
                if (e.Key != Key.Enter) return;
                StartTimer();
                e.Handled = true;
            };
            return wheel;
        }

        static Button PillActionButton(string text, string name, Brush fill, Brush ink, Action action)
        {
            var button = RoundTimerButton(text, name, fill, ink, action);
            button.Width = 91;
            button.Height = 43;
            button.Margin = new Thickness(0);
            ((TextBlock)button.Content).FontSize = 14;
            return button;
        }

        TimeSpan SelectedTimerDuration()
        {
            return new TimeSpan(timerHours.Value, timerMinutes.Value, timerSeconds.Value);
        }

        static System.Windows.Shapes.Path ActivityIcon(string path, Brush brush, bool filled, double size)
        {
            var geometry = Geometry.Parse(path);
            geometry.Freeze();
            return new System.Windows.Shapes.Path { Data = geometry, Stroke = filled ? null : brush,
                Fill = filled ? brush : null, StrokeThickness = 1.4, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = size, Height = size,
                Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        }

        Button PlayerSideButton(FrameworkElement icon, string label, Action action)
        {
            var button = TransportButton("", label, action);
            button.Content = icon;
            button.Background = Surface;
            return button;
        }

        async void PollBluetooth(DateTime now)
        {
            if (bluetoothBusy || now < nextBluetooth) return;
            nextBluetooth = now.AddMilliseconds(8000);
            bluetoothBusy = true;
            int generation = bluetoothGeneration;
            try
            {
                if (bluetoothDevices == null)
                {
                    // Give the watcher time to enumerate existing connections before arming banners.
                    bluetoothDevices = new BluetoothDevices();
                    if (!bluetoothDevices.WatcherStarted && !String.IsNullOrEmpty(bluetoothDevices.WatcherError) && !bluetoothErrorShown)
                    {
                        bluetoothErrorShown = true;
                        status.Text = "Bluetooth watcher unavailable: " + bluetoothDevices.WatcherError;
                    }
                    return;
                }
                var devices = await bluetoothDevices.ReadAsync();
                if (generation != bluetoothGeneration) return;
                if (devices.Any(device => !device.Battery.HasValue))
                    nextBluetooth = DateTime.UtcNow.AddMilliseconds(4000);
                foreach (var change in bluetoothConnections.Update(devices))
                    if (!hidden) bluetoothQueue.Enqueue(change);
                if (currentBluetoothChange != null && currentBluetoothChange.Connected)
                {
                    var update = devices.FirstOrDefault(device => String.Equals(device.Id, currentBluetoothChange.Device.Id,
                        StringComparison.OrdinalIgnoreCase) && device.Battery.HasValue);
                    if (update != null) UpdateBluetoothCharge(update.Battery);
                }
            }
            catch (Exception) { if (generation == bluetoothGeneration) nextBluetooth = now.AddSeconds(10); }
            finally { bluetoothBusy = false; }
        }

        void RenderBluetooth(DateTime now)
        {
            if (bluetoothShown && now >= bluetoothUntil) FinishBluetoothBanner();
            if (chargingShown || bluetoothShown || ShowingCallEnded || (incomingCall != null && !incomingCall.Connected)
                || (!testing && hidden)) return;
            if (interruptedBluetooth == null && bluetoothQueue.Count == 0) return;
            var notice = interruptedBluetooth ?? bluetoothQueue.Dequeue();
            interruptedBluetooth = null;
            SuspendLevelNotice();
            ShowBluetoothBanner(notice, now);
        }

        void ShowBluetoothBanner(BluetoothConnectionChange change, DateTime now)
        {
            PrepareIslandTransition();
            currentBluetoothChange = change;
            bluetoothShown = true;
            bluetoothUntil = now.AddSeconds(3);
            bluetoothFocus = IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
            bluetoothName.Text = change.Device.Name;
            bluetoothIcon.Stroke = change.Connected ? BluetoothConnectedInk : BluetoothDisconnectedInk;
            bluetoothCross.Visibility = bluetoothStatus.Visibility = change.Connected ? Visibility.Collapsed : Visibility.Visible;
            bluetoothBatteryDisplay.Visibility = change.Connected ? Visibility.Visible : Visibility.Collapsed;
            if (change.Connected) UpdateBluetoothCharge(change.Device.Battery);
            else AutomationName(bluetoothBanner, bluetoothName.Text + " disconnected");
            shell.Visibility = Visibility.Collapsed;
            bluetoothBanner.Visibility = Visibility.Visible;
            alertLayout.Visibility = Visibility.Visible;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
        }

        void UpdateBluetoothCharge(int? percent)
        {
            bluetoothBattery.SetFraction(percent.GetValueOrDefault() / 100.0);
            bluetoothBatteryDisplay.ToolTip = percent.HasValue ? percent.Value + "% battery" : "Battery level unavailable";
            AutomationName(bluetoothBanner, bluetoothName.Text + " connected, " + bluetoothBatteryDisplay.ToolTip);
        }

        void SuspendBluetoothNotice()
        {
            if (!bluetoothShown) return;
            interruptedBluetooth = currentBluetoothChange;
            FinishBluetoothBanner();
        }

        void FinishBluetoothBanner()
        {
            if (!bluetoothShown) return;
            PrepareIslandTransition();
            bluetoothShown = false;
            currentBluetoothChange = null;
            bluetoothBanner.Visibility = Visibility.Collapsed;
            if (!ShowingAlertBubbles) alertLayout.Visibility = Visibility.Collapsed;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
            if (bluetoothFocus != null && IsActive) Keyboard.Focus(bluetoothFocus);
            bluetoothFocus = null;
        }

        void ResetBluetooth()
        {
            bluetoothGeneration++;
            bluetoothConnections.Reset();
            bluetoothQueue.Clear();
            interruptedBluetooth = null;
            FinishBluetoothBanner();
            nextBluetooth = DateTime.MinValue;
            if (bluetoothDevices != null) bluetoothDevices.Dispose();
            bluetoothDevices = null;
        }
    }
}
