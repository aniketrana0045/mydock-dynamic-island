using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DockIsland
{
    sealed class LevelBar : FrameworkElement
    {
        static readonly Brush Rail = new SolidColorBrush(Color.FromRgb(74, 74, 78));
        Brush rail, fill;
        readonly double cornerRadius;
        internal static readonly DependencyProperty LevelProperty = DependencyProperty.Register("Level", typeof(double),
            typeof(LevelBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Level { get { return (double)GetValue(LevelProperty); } set { SetValue(LevelProperty, value); } }

        public LevelBar(Brush rail = null, Brush fill = null, double cornerRadius = Double.PositiveInfinity)
        {
            this.rail = rail ?? Rail;
            this.fill = fill ?? Brushes.White;
            this.cornerRadius = cornerRadius;
        }

        public void SetPalette(Brush track, Brush progress)
        {
            rail = track;
            fill = progress;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            var track = new Rect(0, 0, ActualWidth, ActualHeight);
            double radius = Math.Min(cornerRadius, ActualHeight / 2);
            context.DrawRoundedRectangle(rail, null, track, radius, radius);
            if (Level <= 0) return;
            context.PushClip(new RectangleGeometry(track, radius, radius));
            context.DrawRectangle(fill, null, new Rect(0, 0, ActualWidth * Level, ActualHeight));
            context.Pop();
        }
    }

    static class DisplayBrightness
    {
        internal static Dictionary<string, int> Read()
        {
            var levels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\wmi",
                    "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE"))
                {
                    searcher.Options.Timeout = TimeSpan.FromMilliseconds(500);
                    using (var monitors = searcher.Get())
                        foreach (ManagementObject monitor in monitors)
                            using (monitor)
                            {
                                var name = monitor["InstanceName"] as string;
                                var value = monitor["CurrentBrightness"];
                                if (!String.IsNullOrEmpty(name) && value is byte && (byte)value <= 100)
                                    levels[name] = (byte)value;
                            }
                }
            }
            catch (ManagementException) { }
            catch (UnauthorizedAccessException) { }
            catch (COMException) { }
            return levels;
        }
    }

    sealed partial class IslandWindow
    {
        const double LevelPillWidth = 266, LevelHeight = 40, LevelBubbleWidth = 36, LevelBubbleGap = 6;
        const double SilentBadgeSize = 32;
        const double ChargingWidth = 260, ChargingHeight = 34;
        const double ChargingDisconnectedWidth = 290, ChargingDisconnectedHeight = 42;
        const string BellGlyph = "M 3,12 L 4.7,9.8 V 7 A 4.3,4.3 0 0 1 8,2.8 V 2 A 1,1 0 0 1 10,2 V 2.8 A 4.3,4.3 0 0 1 13.3,7 V 9.8 L 15,12 V 13 H 3 Z M 7,14 H 11 A 2,2 0 0 1 7,14 Z";
        const string SilentSlash = "M 1,2 L 17,16";
        static readonly Brush SilentRed = Paint("#EF654F"), ChargingGreen = Paint("#50F06E");
        static readonly Brush ChargingBatteryRail = Paint("#435346");
        static readonly Brush LowBatteryRail = Paint("#632D32"), LowBatteryFill = Paint("#FF676E");
        static readonly Brush ChargingDisconnectedRed = Paint("#FF3445");
        const string SunGlyph = "M 13,9 A 4,4 0 1 1 5,9 A 4,4 0 1 1 13,9 Z "
            + "M 9,1 V 3 M 9,15 V 17 M 1,9 H 3 M 15,9 H 17 M 3.3,3.3 L 4.7,4.7 M 13.3,13.3 L 14.7,14.7 M 3.3,14.7 L 4.7,13.3 M 13.3,4.7 L 14.7,3.3";
        enum LevelKind { Brightness, Volume, Mute, Silent }
        enum PowerNotice { Charging, Disconnected, LowBattery }
        readonly AudioBars levelBars = new AudioBars(23, 14, compactMotion: true);
        readonly TimerGauge levelTimerGauge = new TimerGauge(true);
        readonly LevelBar levelRail = new LevelBar { Height = 6, VerticalAlignment = VerticalAlignment.Center };
        readonly LevelBar chargingBattery = new LevelBar(ChargingBatteryRail, ChargingGreen, 4.5)
            { Width = 27, Height = 15.5, VerticalAlignment = VerticalAlignment.Center };
        Grid alertLayout;
        ColumnDefinition alertLeft, alertCenter, alertRight;
        StackPanel alertLeftRow, alertRightRow;
        Border levelPill, compactSilentBubble, alertSilentBubble, silentAlertBadge, movingSilentBadge;
        Border chargingPill, chargingTerminal;
        Canvas silentBadgeMotionLayer;
        readonly SolidColorBrush movingSilentFill = new SolidColorBrush(), movingSilentInk = new SolidColorBrush();
        Rect? pendingSilentBadgeOrigin;
        Rect silentBadgeFrom, silentBadgeTo;
        Border levelCoverBubble, levelBarsBubble, levelTimerBubble, levelCover;
        TextBlock levelCoverGlyph;
        TextBlock chargingPercent, chargingTitle, chargingHint;
        DockPanel levelIndicator, silentIndicator;
        System.Windows.Shapes.Path levelGlyph;
        DateTime levelUntil, nextBrightnessCheck, chargingUntil;
        Dictionary<string, int> brightnessLevels = new Dictionary<string, int>();
        ManagementEventWatcher brightnessWatcher;
        bool brightnessWatcherStarted, brightnessWatcherStopped;
        bool brightnessReading, levelBannerShown, chargingShown, chargingIsolated;
        double alertWidth = LevelPillWidth;
        IInputElement levelReturnFocus;
        bool volumeLevelDeferred, silentVolume, silentAlertPending;
        int? lowBatteryAfterDisconnect;
        PowerNotice currentPowerNotice;
        readonly Queue<Tuple<int, PowerNotice>> pendingPowerNotices = new Queue<Tuple<int, PowerNotice>>();
        readonly List<Tuple<LevelKind, int>> pendingLevels = new List<Tuple<LevelKind, int>>();
        int? pendingLowBattery;
        int displayedLevelPercent, emptyBrightnessReads;
        bool enablingEnergySaver;
        FrameworkElement animatedPriorityPill;
        DateTime animatedPriorityUntil;
        readonly ScaleTransform priorityPillScale = new ScaleTransform(1, 1);
        bool CanEnableEnergySaver { get { return chargingShown && currentPowerNotice == PowerNotice.LowBattery; } }
        LevelKind levelKind;
        bool ShowingPriorityAlert { get { return chargingShown || ShowingCall || ShowingCallEnded || bluetoothShown || levelBannerShown; } }
        bool ShowingAlertBubbles { get { return ShowingPriorityAlert || (currentCompletion != null && !fullScreen); } }

        void BuildLevelBanner()
        {
            alertLayout = new Grid { VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            alertLeft = new ColumnDefinition { Width = new GridLength(0) };
            alertCenter = new ColumnDefinition { Width = new GridLength(LevelPillWidth) };
            alertRight = new ColumnDefinition { Width = new GridLength(0) };
            alertLayout.ColumnDefinitions.Add(alertLeft);
            alertLayout.ColumnDefinitions.Add(alertCenter);
            alertLayout.ColumnDefinitions.Add(alertRight);

            levelGlyph = ActivityIcon(SunGlyph, Brushes.White, false, 18);
            levelGlyph.Margin = new Thickness(0, 0, 13, 0);
            levelIndicator = new DockPanel();
            DockPanel.SetDock(levelGlyph, Dock.Left);
            levelIndicator.Children.Add(levelGlyph);
            levelIndicator.Children.Add(levelRail);
            silentAlertBadge = new Border { Child = SilentBell(Brushes.White, SilentRed), Background = SilentRed,
                Width = 45, Height = 26, CornerRadius = new CornerRadius(13), VerticalAlignment = VerticalAlignment.Center };
            var silentText = Label("Silent", 15, SilentRed);
            silentText.HorizontalAlignment = HorizontalAlignment.Right;
            silentText.VerticalAlignment = VerticalAlignment.Center;
            silentIndicator = new DockPanel();
            DockPanel.SetDock(silentAlertBadge, Dock.Left);
            silentIndicator.Children.Add(silentAlertBadge);
            silentIndicator.Children.Add(silentText);
            var center = new Grid();
            center.Children.Add(levelIndicator);
            center.Children.Add(silentIndicator);
            levelPill = new Border { Child = center, Background = Surface, CornerRadius = new CornerRadius(LevelHeight / 2),
                Padding = new Thickness(15, 0, 15, 0), Height = LevelHeight, Visibility = Visibility.Collapsed };
            Grid.SetColumn(levelPill, 1);
            alertLayout.Children.Add(levelPill);

            chargingTerminal = new Border { Width = 2, Height = 6, Background = ChargingBatteryRail,
                CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) };
            var battery = Row(chargingBattery, chargingTerminal);
            battery.VerticalAlignment = VerticalAlignment.Center;
            chargingTitle = Label("Charging", 14, Brushes.White);
            chargingHint = Label("Plug in your charger", 10, Muted);
            var chargingText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            chargingText.Children.Add(chargingTitle);
            chargingText.Children.Add(chargingHint);
            chargingPercent = Label("", 14, ChargingGreen);
            chargingPercent.FontWeight = FontWeights.SemiBold;
            chargingPercent.VerticalAlignment = VerticalAlignment.Center;
            chargingPercent.Margin = new Thickness(0, 0, 10, 0);
            var chargingRow = new DockPanel();
            DockPanel.SetDock(battery, Dock.Right);
            DockPanel.SetDock(chargingPercent, Dock.Right);
            chargingRow.Children.Add(battery);
            chargingRow.Children.Add(chargingPercent);
            chargingRow.Children.Add(chargingText);
            chargingPill = new Border { Child = chargingRow, Background = Surface, CornerRadius = new CornerRadius(ChargingHeight / 2),
                Height = ChargingHeight, Padding = new Thickness(14, 0, 11, 0), Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(chargingPill, 1);
            chargingPill.MouseLeftButtonUp += (sender, e) => {
                if (!CanEnableEnergySaver) return;
                e.Handled = true;
                EnableEnergySaver();
            };
            alertLayout.Children.Add(chargingPill);

            levelCover = Cover(24, out levelCoverGlyph);
            levelCover.HorizontalAlignment = HorizontalAlignment.Center;
            levelCoverBubble = LevelBubble(levelCover);
            levelCoverBubble.Margin = new Thickness(0, 0, LevelBubbleGap, 0);
            alertSilentBubble = LevelBubble(SilentBell(SilentRed, Surface));
            alertSilentBubble.Margin = new Thickness(0, 0, LevelBubbleGap, 0);
            AutomationName(alertSilentBubble, "Silent");
            alertLeftRow = Row(alertSilentBubble, levelCoverBubble);
            alertLeftRow.HorizontalAlignment = HorizontalAlignment.Right;
            alertLayout.Children.Add(alertLeftRow);

            levelBars.HorizontalAlignment = HorizontalAlignment.Center;
            levelBarsBubble = LevelBubble(levelBars);
            levelTimerGauge.Width = levelTimerGauge.Height = 22;
            levelTimerGauge.HorizontalAlignment = HorizontalAlignment.Center;
            levelTimerBubble = LevelBubble(levelTimerGauge);
            alertRightRow = Row(levelBarsBubble, levelTimerBubble);
            Grid.SetColumn(alertRightRow, 2);
            levelBarsBubble.Margin = new Thickness(LevelBubbleGap, 0, 0, 0);
            levelTimerBubble.Margin = new Thickness(LevelBubbleGap, 0, 0, 0);
            alertLayout.Children.Add(alertRightRow);
            alertLayout.MouseRightButtonUp += (sender, e) => {
                if (chargingShown || ShowingCall || currentCompletion != null) return;
                if (bluetoothShown) FinishBluetoothBanner();
                else FinishLevelBanner();
                ToggleTools();
                e.Handled = true;
            };
            overlayRoot.Children.Add(alertLayout);
            movingSilentBadge = new Border { Child = SilentBell(movingSilentInk, movingSilentFill), Background = movingSilentFill };
            silentBadgeMotionLayer = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            silentBadgeMotionLayer.Children.Add(movingSilentBadge);
            islandViewport.Children.Add(silentBadgeMotionLayer);
        }

        static Grid SilentBell(Brush ink, Brush background)
        {
            const double size = 17;
            var icon = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            icon.Children.Add(ActivityIcon(BellGlyph, ink, true, size - 3));
            var clearance = ActivityIcon(SilentSlash, background, false, size);
            clearance.StrokeThickness = 3.5;
            icon.Children.Add(clearance);
            icon.Children.Add(ActivityIcon(SilentSlash, ink, false, size));
            return icon;
        }

        static Border LevelBubble(UIElement child)
        {
            return new Border { Child = child, Background = Surface, Width = LevelBubbleWidth, Height = LevelBubbleWidth,
                CornerRadius = new CornerRadius(LevelBubbleWidth / 2), VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed };
        }

        void ShowLevelBanner(LevelKind kind, int percent, DateTime now)
        {
            if (!testing && hidden) return;
            if (chargingShown || incomingCall != null || ShowingCallEnded || bluetoothShown || bluetoothQueue.Count > 0 || interruptedBluetooth != null
                || (levelBannerShown && (levelKind == LevelKind.Brightness) != (kind == LevelKind.Brightness)))
            {
                QueueLevelNotice(kind, percent);
                if (chargingShown)
                {
                    levelPill.Visibility = Visibility.Collapsed;
                    alertSilentBubble.Visibility = Visibility.Collapsed;
                    levelCoverBubble.Visibility = Visibility.Collapsed;
                    levelBarsBubble.Visibility = Visibility.Collapsed;
                    levelTimerBubble.Visibility = Visibility.Collapsed;
                }
                return;
            }
            if (levelBannerShown && levelKind == LevelKind.Silent && silentVolume && kind != LevelKind.Silent) return;
            displayedLevelPercent = percent;
            bool opening = !levelBannerShown;
            if (opening)
            {
                PrepareIslandTransition();
                levelReturnFocus = IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
                levelBannerShown = true;
                // Keep the shell mounted during the resize. Only its idle row
                // is hidden, avoiding a native visibility toggle that produces
                // the brief off/on blink seen during brightness changes.
                shell.Visibility = Visibility.Visible;
                compactActivities.Visibility = Visibility.Collapsed;
                levelPill.Visibility = Visibility.Visible;
                alertLayout.Visibility = Visibility.Visible;
            }
            if (opening || kind != levelKind)
            {
                levelKind = kind;
                levelIndicator.Visibility = kind == LevelKind.Silent ? Visibility.Collapsed : Visibility.Visible;
                silentIndicator.Visibility = kind == LevelKind.Silent ? Visibility.Visible : Visibility.Collapsed;
                levelGlyph.Data = Geometry.Parse(kind == LevelKind.Brightness ? SunGlyph : kind == LevelKind.Mute ? MutedSpeakerGlyph : SpeakerGlyph);
                levelGlyph.Fill = kind == LevelKind.Brightness ? Brushes.White : null;
            }
            double from = levelRail.Level;
            double to = Math.Max(0, Math.Min(100, percent)) / 100.0;
            levelRail.BeginAnimation(LevelBar.LevelProperty, null);
            levelRail.Level = to;
            if (!opening && AnimateIsland && from != to)
                levelRail.BeginAnimation(LevelBar.LevelProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(175))
                    { FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
            AutomationName(levelPill, kind == LevelKind.Silent ? "Silent" : kind + " " + Math.Round(to * 100) + "%");
            levelUntil = now.AddSeconds(kind == LevelKind.Silent ? 3 : 1);
            RenderAlertActivities();
            if (opening) ResizeIsland(requestedWidth);
        }

        void QueueLevelNotice(LevelKind kind, int percent)
        {
            var notice = Tuple.Create(kind, percent);
            int index = pendingLevels.FindIndex(item => (item.Item1 == LevelKind.Brightness) == (kind == LevelKind.Brightness));
            if (index < 0) pendingLevels.Add(notice);
            else pendingLevels[index] = notice;
        }

        void SuspendLevelNotice()
        {
            if (!levelBannerShown) return;
            if (!pendingLevels.Exists(item => (item.Item1 == LevelKind.Brightness) == (levelKind == LevelKind.Brightness)))
                pendingLevels.Insert(0, Tuple.Create(levelKind, displayedLevelPercent));
            FinishLevelBanner();
        }

        void ShowPendingLevel(DateTime now)
        {
            if (ShowingPriorityAlert || incomingCall != null || bluetoothQueue.Count > 0 || interruptedBluetooth != null
                || pendingLevels.Count == 0 || (!testing && hidden)) return;
            var notice = pendingLevels[0];
            pendingLevels.RemoveAt(0);
            ShowLevelBanner(notice.Item1, notice.Item2, now);
        }

        void RenderAlertActivities()
        {
            RenderCallVisibility();
            // The compact/idle row is a fallback surface. Never leave it in
            // the visual tree while another Island surface is active; doing
            // so lets its pill briefly overlap calls, alerts, or the player.
            bool silentCompactTransition = silentVolume && levelKind == LevelKind.Silent
                && !chargingShown && !expanded && !showingPlayer && !showingTimer;
            bool idleSurfaceAllowed = !expanded && !showingPlayer && !showingTimer
                && (!ShowingAlertBubbles || silentCompactTransition) && !chargingShown && !SearchOpen;
            compactActivities.Visibility = idleSurfaceAllowed
                ? Visibility.Visible : Visibility.Collapsed;
            if (SearchOpen && ShowingCall)
            {
                // Calls are the only activity allowed to share the screen
                // with Search. Keep the call card at the top and place the
                // glass Search panel directly beneath it.
                alertLayout.Visibility = Visibility.Visible;
                shell.Visibility = Visibility.Visible;
                shell.Margin = new Thickness(0, (ShowingCompactCall ? CompactCallHeight : CallHeight) + CallMediaGap, 0, 0);
                chargingPill.Visibility = Visibility.Collapsed;
                levelPill.Visibility = Visibility.Collapsed;
                bool callMediaBubble = incomingCall != null && incomingCall.Connected && track != null;
                // Keep artwork on the left and put its visualizer on the right
                // side of the call card, never between artwork and the call.
                PlaceMediaVisualizer(false);
                alertLeftRow.Visibility = callMediaBubble ? Visibility.Visible : Visibility.Collapsed;
                alertRightRow.Visibility = callMediaBubble ? Visibility.Visible : Visibility.Collapsed;
                alertCenter.Width = new GridLength(ShowingCompactCall ? CompactCallWidth : CallWidth);
                alertLeft.Width = new GridLength(callMediaBubble ? LevelBubbleWidth + LevelBubbleGap : 0);
                alertRight.Width = new GridLength(callMediaBubble ? LevelBubbleWidth + LevelBubbleGap : 0);
                levelCoverBubble.Visibility = callMediaBubble ? Visibility.Visible : Visibility.Collapsed;
                levelBarsBubble.Visibility = callMediaBubble ? Visibility.Visible : Visibility.Collapsed;
                if (callMediaBubble)
                {
                    SetCover(levelCover, levelCoverGlyph, track);
                    levelBars.Paused = !track.Playing;
                }
                return;
            }
            if (SearchOpen)
            {
                alertLayout.Visibility = Visibility.Collapsed;
                shell.Visibility = Visibility.Visible;
                shell.Margin = new Thickness(0);
                if (Math.Abs(targetWidth - GlassSearchWidth) > .5) ResizeIsland(GlassSearchWidth);
                return;
            }
            shell.Margin = new Thickness(0);
            alertLayout.Visibility = ShowingAlertBubbles && !SearchOpen ? Visibility.Visible : Visibility.Collapsed;
            shell.Visibility = (ShowingAlertBubbles && !SearchOpen) || (fullScreen && !SearchOpen) ? Visibility.Collapsed : Visibility.Visible;
            UpdatePriorityMotion();
            if (!ShowingAlertBubbles) return;
            // Charging and Charger Disconnected are the highest-priority
            // power notices. Suppress every lower-priority side activity
            // while either notice is visible.
            bool isolated = fullScreen || chargingShown;
            bool music = !isolated && track != null && minimizedMediaIdentity == null;
            bool timer = !isolated && countdown.Active;
            bool silent = !isolated && silentVolume && !(levelBannerShown && levelKind == LevelKind.Silent);
            double sides = ((music ? 1 : 0) + (timer || silent ? 1 : 0)) * (LevelBubbleWidth + LevelBubbleGap);
            double pillWidth = chargingShown ? (currentPowerNotice == PowerNotice.Disconnected ? ChargingDisconnectedWidth : ChargingWidth)
                : ShowingCall ? (ShowingCompactCall ? CompactCallWidth : ExpandedCallWidth)
                : ShowingCallEnded ? CallEndedWidth
                : bluetoothShown ? BluetoothWidth : levelBannerShown ? LevelPillWidth : CompletionWidth;
            double width = pillWidth + sides * 2;
            bool resized = Math.Abs(width - alertWidth) > .5;
            if (resized) PrepareIslandTransition();
            alertWidth = width;
            alertCenter.Width = new GridLength(pillWidth);
            alertLeft.Width = alertRight.Width = new GridLength(sides);
            bool callHasPanel = ShowingCallMediaPlayer || ShowingCallTools;
            PlaceMediaVisualizer(false);
            alertLeftRow.VerticalAlignment = alertRightRow.VerticalAlignment = callHasPanel ? VerticalAlignment.Top : VerticalAlignment.Stretch;
            alertLeftRow.Height = alertRightRow.Height = callHasPanel ? CallHeight : Double.NaN;
            alertSilentBubble.Visibility = silent ? Visibility.Visible : Visibility.Collapsed;
            levelPill.Visibility = levelBannerShown && !chargingShown ? Visibility.Visible : Visibility.Collapsed;
            levelCoverBubble.Visibility = levelBarsBubble.Visibility = music ? Visibility.Visible : Visibility.Collapsed;
            levelTimerBubble.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
            if (music)
            {
                SetCover(levelCover, levelCoverGlyph, track);
                levelBars.Paused = !track.Playing;
            }
            if (timer)
                levelTimerGauge.SetFraction(countdown.Duration.Ticks == 0 ? 0 : (double)countdown.Remaining.Ticks / countdown.Duration.Ticks);
            if (resized) ResizeIsland(requestedWidth);
        }

        void PlaceMediaVisualizer(bool withMediaBubble)
        {
            var current = levelBarsBubble.Parent as Panel;
            var target = withMediaBubble ? alertLeftRow : alertRightRow;
            if (current == target) return;
            if (current != null) current.Children.Remove(levelBarsBubble);
            target.Children.Add(levelBarsBubble);
            levelBarsBubble.Margin = withMediaBubble
                ? new Thickness(LevelBubbleGap, 0, LevelBubbleGap, 0)
                : new Thickness(LevelBubbleGap, 0, 0, 0);
        }

        void PrepareSilentBadgeCollapse()
        {
            if (!AnimateIsland || pendingIslandFrame != null || expanded || showingPlayer || showingTimer
                || !silentVolume || levelKind != LevelKind.Silent || !silentAlertBadge.IsVisible
                || silentAlertBadge.ActualWidth <= 0 || silentAlertBadge.ActualHeight <= 0) return;

            Point origin = silentAlertBadge.TranslatePoint(new Point(), islandViewport);
            origin.X -= islandViewport.ActualWidth / 2;
            silentAlertBadge.Opacity = 0;
            try { PrepareIslandTransition(); }
            finally { silentAlertBadge.Opacity = 1; }
            if (pendingIslandFrame != null)
                pendingSilentBadgeOrigin = new Rect(origin, silentAlertBadge.RenderSize);
        }

        void BeginSilentBadgeMotion(Rect? origin, double width, double height)
        {
            StopSilentBadgeMotion();
            if (!origin.HasValue || !silentVolume || ShowingAlertBubbles || expanded || showingPlayer || showingTimer) return;

            overlayRoot.Arrange(new Rect(0, 0, width, height));
            Point destination = compactSilentBubble.TranslatePoint(new Point(), overlayRoot);
            destination.X -= width / 2;
            silentBadgeFrom = origin.Value;
            silentBadgeTo = new Rect(destination, compactSilentBubble.RenderSize);
            compactSilentBubble.Opacity = 0;
            silentBadgeMotionLayer.Visibility = Visibility.Visible;
        }

        void DrawSilentBadgeMotion(double progress)
        {
            if (silentBadgeMotionLayer.Visibility != Visibility.Visible) return;
            double t = TransitionEase(progress, 0, 1);
            movingSilentBadge.Width = silentBadgeFrom.Width + (silentBadgeTo.Width - silentBadgeFrom.Width) * t;
            movingSilentBadge.Height = silentBadgeFrom.Height + (silentBadgeTo.Height - silentBadgeFrom.Height) * t;
            movingSilentBadge.CornerRadius = new CornerRadius(movingSilentBadge.Height / 2);
            Canvas.SetLeft(movingSilentBadge, islandViewport.Width / 2 + silentBadgeFrom.X + (silentBadgeTo.X - silentBadgeFrom.X) * t);
            Canvas.SetTop(movingSilentBadge, silentBadgeFrom.Y + (silentBadgeTo.Y - silentBadgeFrom.Y) * t);
            var red = ((SolidColorBrush)SilentRed).Color;
            double fill = 1 - t;
            movingSilentFill.Color = Color.FromRgb((byte)(red.R * fill), (byte)(red.G * fill), (byte)(red.B * fill));
            movingSilentInk.Color = Color.FromRgb((byte)(255 + (red.R - 255) * t),
                (byte)(255 + (red.G - 255) * t), (byte)(255 + (red.B - 255) * t));
        }

        void StopSilentBadgeMotion()
        {
            silentBadgeMotionLayer.Visibility = Visibility.Collapsed;
            compactSilentBubble.Opacity = 1;
        }

        void FinishLevelBanner(bool animateSilentBadge = false)
        {
            if (!levelBannerShown) return;
            if (animateSilentBadge) PrepareSilentBadgeCollapse();
            PrepareIslandTransition();
            levelRail.BeginAnimation(LevelBar.LevelProperty, null);
            StopPriorityMotion();
            levelBannerShown = false;
            levelPill.Visibility = Visibility.Collapsed;
            alertLayout.Opacity = 1;
            // Reconcile both surfaces before starting the resize animation.
            // This prevents the newly revealed idle pill from appearing in a
            // separate frame above the collapsing brightness/volume pill.
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
            if (levelReturnFocus != null && IsActive) Keyboard.Focus(levelReturnFocus);
            levelReturnFocus = null;
        }

        void ExpireLevelBanner(DateTime now)
        {
            if (levelBannerShown && now >= levelUntil) FinishLevelBanner(animateSilentBadge: true);
        }

        void ProcessVolumeLevel(int reading, bool changed, DateTime now)
        {
            bool enteredSilent = !silentVolume && reading == 0;
            silentVolume = reading == 0;
            if (!silentVolume || !settings.Volume)
            {
                silentAlertPending = false;
                pendingLevels.RemoveAll(item => item.Item1 == LevelKind.Silent);
            }
            if (!settings.Volume) { volumeLevelDeferred = false; return; }
            if (enteredSilent && changed && (testing || !hidden))
                silentAlertPending = true;
            if (volume.IsMouseCaptureWithin || lyricsVolume.IsMouseCaptureWithin)
            {
                volumeLevelDeferred |= changed;
                return;
            }
            if (silentVolume)
            {
                volumeLevelDeferred = false;
                if (silentAlertPending && (testing || !hidden))
                {
                    silentAlertPending = false;
                    ShowLevelBanner(LevelKind.Silent, 0, now);
                }
                return;
            }
            if (!changed && !volumeLevelDeferred) return;
            volumeLevelDeferred = false;
            ShowLevelBanner(muted ? LevelKind.Mute : LevelKind.Volume, muted ? 0 : reading, now);
        }

        void AdvancePowerNotice(DateTime now)
        {
            if (!chargingShown || now < chargingUntil) return;
            if (pendingPowerNotices.Count > 0)
            {
                var notice = pendingPowerNotices.Dequeue();
                PresentPowerNotice(notice.Item1, now, notice.Item2);
                return;
            }
            int? next = lowBatteryAfterDisconnect ?? pendingLowBattery;
            lowBatteryAfterDisconnect = pendingLowBattery = null;
            if (next.HasValue && settings.Power && !hidden)
            {
                lowBatteryNotified = true;
                PresentPowerNotice(next.Value, now, PowerNotice.LowBattery);
            }
            else FinishChargingNotice();
        }

        async void EnableEnergySaver()
        {
            if (testing || enablingEnergySaver || !CanEnableEnergySaver) return;
            enablingEnergySaver = true;
            FinishChargingNotice();
            try
            {
                if (!await WindowsDesktop.TryEnableEnergySaverAsync())
                    await WindowsDesktop.EnableEnergySaverInSettingsAsync();
            }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
            finally { enablingEnergySaver = false; }
        }

        void ShowChargingNotice(int percent, DateTime now, PowerNotice notice = PowerNotice.Charging)
        {
            if (!testing && hidden) return;
            if (chargingShown && currentPowerNotice != PowerNotice.LowBattery)
            {
                if (notice == PowerNotice.LowBattery) pendingLowBattery = percent;
                else pendingPowerNotices.Enqueue(Tuple.Create(percent, notice));
                return;
            }
            if (chargingShown && notice == PowerNotice.LowBattery) return;
            PresentPowerNotice(percent, now, notice);
        }

        void PresentPowerNotice(int percent, DateTime now, PowerNotice notice)
        {
            if (!testing && !chargingShown) UpdateVisibility();
            PrepareIslandTransition();
            chargingShown = true;
            chargingIsolated = chargingIsolated || fullScreen;
            currentPowerNotice = notice;
            chargingUntil = now.AddSeconds(3);
            if (animatedPriorityPill == chargingPill) StopPriorityMotion();
            SuspendBluetoothNotice();
            SuspendLevelNotice();
            completionBanner.Visibility = Visibility.Collapsed;
            shell.Visibility = SearchOpen ? Visibility.Visible : Visibility.Collapsed;
            bool hasBatteryReading = percent >= 0 && percent <= 100;
            bool lowBattery = notice == PowerNotice.LowBattery;
            bool disconnected = notice == PowerNotice.Disconnected;
            chargingTitle.Text = lowBattery ? percent + "% Battery" : disconnected ? "Charger Disconnected" : "Charging";
            chargingTitle.Foreground = disconnected ? ChargingDisconnectedRed : Brushes.White;
            chargingPill.Height = disconnected ? ChargingDisconnectedHeight : ChargingHeight;
            chargingPill.CornerRadius = new CornerRadius(chargingPill.Height / 2);
            chargingTitle.FontWeight = lowBattery ? FontWeights.SemiBold : FontWeights.Normal;
            chargingHint.Visibility = lowBattery ? Visibility.Visible : Visibility.Collapsed;
            chargingHint.Text = "Click to turn on Energy Saver";
            chargingPill.Cursor = lowBattery ? Cursors.Hand : Cursors.Arrow;
            chargingPercent.Text = hasBatteryReading ? percent + "%" : "";
            chargingPercent.Visibility = lowBattery ? Visibility.Collapsed : Visibility.Visible;
            bool redBattery = lowBattery || (disconnected && hasBatteryReading && percent <= 20);
            chargingPercent.Foreground = redBattery ? LowBatteryFill : ChargingGreen;
            var rail = redBattery ? LowBatteryRail : ChargingBatteryRail;
            chargingTerminal.Background = rail;
            chargingBattery.SetPalette(rail, redBattery ? LowBatteryFill : ChargingGreen);
            chargingBattery.Level = hasBatteryReading ? percent / 100.0 : 0;
            AutomationName(chargingPill, lowBattery ? chargingTitle.Text + ". Turn on Energy Saver"
                : chargingTitle.Text + " " + chargingPercent.Text);
            chargingPill.Visibility = Visibility.Visible;
            alertLayout.Visibility = SearchOpen ? Visibility.Collapsed : Visibility.Visible;
            RenderAlertActivities();
            ResizeIsland(SearchOpen ? GlassSearchWidth : requestedWidth);
            if (!testing)
            {
                UpdateVisibility();
                WindowsDesktop.RaiseIsland(handle);
            }
        }

        void UpdatePriorityMotion()
        {
            if (testing || !settings.Animation || !SystemParameters.ClientAreaAnimation
                || (!fullScreen && !chargingIsolated) || !ShowingPriorityAlert)
            {
                StopPriorityMotion();
                return;
            }

            FrameworkElement pill = chargingShown ? chargingPill : bluetoothShown ? bluetoothBanner
                : ShowingCall ? (ShowingCompactCall ? compactCallBanner : callBanner)
                : ShowingCallEnded ? callEndedBanner : levelPill;
            DateTime deadline = chargingShown ? chargingUntil : bluetoothShown ? bluetoothUntil
                : ShowingCall ? DateTime.MaxValue : ShowingCallEnded ? callEndedUntil : levelUntil;
            bool entering = animatedPriorityPill != pill;
            if (!entering && animatedPriorityUntil == deadline) return;
            double startScale = entering ? .92 : priorityPillScale.ScaleX;
            double startOpacity = entering ? .15 : alertLayout.Opacity;
            animatedPriorityPill = pill;
            animatedPriorityUntil = deadline;

            alertLayout.RenderTransformOrigin = new Point(.5, .5);
            alertLayout.RenderTransform = priorityPillScale;
            var fade = new DoubleAnimationUsingKeyFrames();
            var scale = new DoubleAnimationUsingKeyFrames();
            bool expires = deadline != DateTime.MaxValue;
            double remaining = expires ? Math.Max(1, (deadline - DateTime.UtcNow).TotalMilliseconds) : 0;
            double entrance = expires ? Math.Min(150, remaining * .35) : 150;

            fade.KeyFrames.Add(new LinearDoubleKeyFrame(startOpacity, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            scale.KeyFrames.Add(new LinearDoubleKeyFrame(startScale, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            var appearAt = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(entrance));
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, appearAt, easeOut));
            scale.KeyFrames.Add(new EasingDoubleKeyFrame(1, appearAt, easeOut));
            if (expires)
            {
                var exitStart = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Math.Max(entrance, remaining - 160)));
                var exitEnd = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(remaining));
                fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, exitStart));
                scale.KeyFrames.Add(new LinearDoubleKeyFrame(1, exitStart));
                var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
                fade.KeyFrames.Add(new EasingDoubleKeyFrame(0, exitEnd, easeIn));
                scale.KeyFrames.Add(new EasingDoubleKeyFrame(.88, exitEnd, easeIn));
            }
            alertLayout.BeginAnimation(OpacityProperty, fade);
            priorityPillScale.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
            priorityPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
        }

        void StopPriorityMotion()
        {
            if (animatedPriorityPill == null) return;
            animatedPriorityPill = null;
            alertLayout.BeginAnimation(OpacityProperty, null);
            priorityPillScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            priorityPillScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            alertLayout.ClearValue(RenderTransformProperty);
        }

        void IsolateChargingNotice()
        {
            chargingIsolated = true;
            FinishIslandResize();
            RenderAlertActivities();
        }

        void FinishChargingNotice()
        {
            if (!chargingShown) return;
            PrepareIslandTransition();
            chargingShown = false;
            chargingIsolated = false;
            chargingPill.Visibility = Visibility.Collapsed;
            completionBanner.Visibility = currentCompletion == null ? Visibility.Collapsed : Visibility.Visible;
            alertLayout.Visibility = ShowingAlertBubbles ? Visibility.Visible : Visibility.Collapsed;
            shell.Visibility = ShowingAlertBubbles ? Visibility.Collapsed : Visibility.Visible;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
        }

        void StartBrightnessWatcher()
        {
            if (testing || brightnessWatcherStarted || brightnessWatcherStopped) return;
            brightnessWatcherStarted = true;
            try
            {
                var scope = new ManagementScope(@"root\wmi");
                var watcher = new ManagementEventWatcher(scope, new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
                watcher.EventArrived += OnBrightnessEvent;
                watcher.Start();
                if (brightnessWatcherStopped)
                {
                    try { watcher.Stop(); } catch (Exception) { }
                    try { watcher.Dispose(); } catch (Exception) { }
                    return;
                }
                brightnessWatcher = watcher;
            }
            catch (Exception) { }
        }

        void OnBrightnessEvent(object sender, EventArrivedEventArgs e)
        {
            if (brightnessWatcherStopped) return;
            try
            {
                var ev = e.NewEvent;
                if (ev == null) return;
                object raw = ev["Brightness"];
                if (!(raw is byte)) return;
                int level = (byte)raw;
                if (level < 0 || level > 100) return;
                string key = ev["InstanceName"] as string ?? "";
                Dispatcher.BeginInvoke(new Action(() => {
                    if (brightnessWatcherStopped) return;
                    int previous;
                    if (key.Length > 0)
                    {
                        if (!brightnessLevels.TryGetValue(key, out previous) || previous != level)
                        {
                            brightnessLevels[key] = level;
                            ShowLevelBanner(LevelKind.Brightness, level, DateTime.UtcNow);
                        }
                    }
                    else
                        ShowLevelBanner(LevelKind.Brightness, level, DateTime.UtcNow);
                }));
            }
            catch (Exception) { }
        }

        void StopBrightnessWatcher()
        {
            brightnessWatcherStopped = true;
            var watcher = brightnessWatcher;
            brightnessWatcher = null;
            if (watcher == null) return;
            try { watcher.Stop(); } catch (Exception) { }
            try { watcher.Dispose(); } catch (Exception) { }
        }

        async void PollBrightness(DateTime now)
        {
            if (brightnessReading || now < nextBrightnessCheck) return;
            brightnessReading = true;
            try
            {
                bool initWatcher = !brightnessWatcherStarted && !brightnessWatcherStopped;
                var readings = await Task.Run(() => {
                    var current = DisplayBrightness.Read();
                    if (initWatcher) StartBrightnessWatcher();
                    return current;
                });
                if (brightnessWatcher != null)
                {
                    emptyBrightnessReads = 0;
                    nextBrightnessCheck = DateTime.UtcNow.AddSeconds(30);
                }
                else if (readings.Count == 0)
                {
                    emptyBrightnessReads++;
                    nextBrightnessCheck = DateTime.UtcNow.AddMilliseconds(emptyBrightnessReads >= 5 ? 30000 : 5000);
                }
                else
                {
                    emptyBrightnessReads = 0;
                    nextBrightnessCheck = DateTime.UtcNow.AddMilliseconds(5000);
                }
                foreach (var reading in readings)
                {
                    int previous;
                    if (brightnessLevels.TryGetValue(reading.Key, out previous) && previous != reading.Value)
                    {
                        ShowLevelBanner(LevelKind.Brightness, reading.Value, DateTime.UtcNow);
                        break;
                    }
                }
                brightnessLevels = readings;
            }
            finally { brightnessReading = false; }
        }
    }
}
