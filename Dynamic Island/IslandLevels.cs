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
        internal static readonly DependencyProperty LevelProperty = DependencyProperty.Register("Level", typeof(double),
            typeof(LevelBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Level { get { return (double)GetValue(LevelProperty); } set { SetValue(LevelProperty, value); } }

        protected override void OnRender(DrawingContext context)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return;
            var track = new Rect(0, 0, ActualWidth, ActualHeight);
            double radius = ActualHeight / 2;
            context.DrawRoundedRectangle(Rail, null, track, radius, radius);
            if (Level <= 0) return;
            context.PushClip(new RectangleGeometry(track, radius, radius));
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, ActualWidth * Level, ActualHeight));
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
        const string SunGlyph = "M 13,9 A 4,4 0 1 1 5,9 A 4,4 0 1 1 13,9 Z "
            + "M 9,1 V 3 M 9,15 V 17 M 1,9 H 3 M 15,9 H 17 M 3.3,3.3 L 4.7,4.7 M 13.3,13.3 L 14.7,14.7 M 3.3,14.7 L 4.7,13.3 M 13.3,4.7 L 14.7,3.3";
        enum LevelKind { Brightness, Volume, Mute }
        readonly AudioBars levelBars = new AudioBars(23, 14, compactMotion: true);
        readonly TimerGauge levelTimerGauge = new TimerGauge(true);
        readonly LevelBar levelRail = new LevelBar { Height = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid levelBanner;
        ColumnDefinition levelLeft, levelRight;
        Border levelCoverBubble, levelBarsBubble, levelTimerBubble, levelCover;
        TextBlock levelCoverGlyph;
        System.Windows.Shapes.Path levelGlyph;
        DateTime levelUntil, nextBrightnessCheck;
        Dictionary<string, int> brightnessLevels = new Dictionary<string, int>();
        bool brightnessReading, levelBannerShown;
        double levelBannerWidth = LevelPillWidth;
        IInputElement levelReturnFocus;
        bool volumeLevelDeferred;
        LevelKind levelKind;

        void BuildLevelBanner()
        {
            levelBanner = new Grid { Height = LevelHeight, VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            levelLeft = new ColumnDefinition { Width = new GridLength(0) };
            levelRight = new ColumnDefinition { Width = new GridLength(0) };
            levelBanner.ColumnDefinitions.Add(levelLeft);
            levelBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LevelPillWidth) });
            levelBanner.ColumnDefinitions.Add(levelRight);

            levelGlyph = ActivityIcon(SunGlyph, Brushes.White, false, 18);
            levelGlyph.Margin = new Thickness(0, 0, 13, 0);
            var indicator = new DockPanel();
            DockPanel.SetDock(levelGlyph, Dock.Left);
            indicator.Children.Add(levelGlyph);
            indicator.Children.Add(levelRail);
            var pill = new Border { Child = indicator, Background = Surface, CornerRadius = new CornerRadius(LevelHeight / 2),
                Padding = new Thickness(15, 0, 15, 0) };
            Grid.SetColumn(pill, 1);
            levelBanner.Children.Add(pill);

            levelCover = Cover(24, out levelCoverGlyph);
            levelCover.HorizontalAlignment = HorizontalAlignment.Center;
            levelCoverBubble = LevelBubble(levelCover);
            levelCoverBubble.HorizontalAlignment = HorizontalAlignment.Right;
            levelCoverBubble.Margin = new Thickness(0, 0, LevelBubbleGap, 0);
            levelBanner.Children.Add(levelCoverBubble);

            levelBars.HorizontalAlignment = HorizontalAlignment.Center;
            levelBarsBubble = LevelBubble(levelBars);
            levelTimerGauge.Width = levelTimerGauge.Height = 22;
            levelTimerGauge.HorizontalAlignment = HorizontalAlignment.Center;
            levelTimerBubble = LevelBubble(levelTimerGauge);
            var activityBubbles = Row(levelBarsBubble, levelTimerBubble);
            Grid.SetColumn(activityBubbles, 2);
            activityBubbles.Margin = new Thickness(LevelBubbleGap, 0, 0, 0);
            levelTimerBubble.Margin = new Thickness(LevelBubbleGap, 0, 0, 0);
            levelBanner.Children.Add(activityBubbles);
            levelBanner.MouseRightButtonUp += (sender, e) => { FinishLevelBanner(); ToggleTools(); e.Handled = true; };
            overlayRoot.Children.Add(levelBanner);
        }

        static Border LevelBubble(UIElement child)
        {
            return new Border { Child = child, Background = Surface, Width = LevelBubbleWidth, Height = LevelBubbleWidth,
                CornerRadius = new CornerRadius(LevelBubbleWidth / 2), VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed };
        }

        void ShowLevelBanner(LevelKind kind, int percent, DateTime now)
        {
            if ((!testing && (!dockRunning || !IsVisible || fullScreen || hidden)) || bluetoothShown || currentCompletion != null) return;
            bool opening = !levelBannerShown;
            if (opening)
            {
                PrepareIslandTransition();
                levelReturnFocus = IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
                levelBannerShown = true;
                shell.Visibility = Visibility.Collapsed;
                levelBanner.Visibility = Visibility.Visible;
            }
            if (opening || kind != levelKind)
            {
                levelKind = kind;
                levelGlyph.Data = Geometry.Parse(kind == LevelKind.Brightness ? SunGlyph : kind == LevelKind.Mute ? MutedSpeakerGlyph : SpeakerGlyph);
                levelGlyph.Fill = kind == LevelKind.Brightness ? Brushes.White : null;
            }
            double from = levelRail.Level;
            double to = Math.Max(0, Math.Min(100, percent)) / 100.0;
            levelRail.BeginAnimation(LevelBar.LevelProperty, null);
            levelRail.Level = to;
            if (!opening && AnimateIsland && from != to)
                levelRail.BeginAnimation(LevelBar.LevelProperty, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(110))
                    { FillBehavior = FillBehavior.Stop, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            AutomationName(levelBanner, levelKind + " " + Math.Round(to * 100) + "%");
            levelUntil = now.AddSeconds(2);
            RenderLevelActivities();
            if (opening) ResizeIsland(requestedWidth);
        }

        void RenderLevelActivities()
        {
            if (!levelBannerShown) return;
            bool music = track != null && minimizedMediaIdentity == null;
            bool timer = countdown.Active;
            double sides = (music ? LevelBubbleWidth + LevelBubbleGap : 0)
                + (timer ? LevelBubbleWidth + LevelBubbleGap : 0);
            double width = LevelPillWidth + sides * 2;
            bool resized = Math.Abs(width - levelBannerWidth) > .5;
            if (resized) PrepareIslandTransition();
            levelBannerWidth = width;
            levelLeft.Width = levelRight.Width = new GridLength(sides);
            levelCoverBubble.Visibility = levelBarsBubble.Visibility = music ? Visibility.Visible : Visibility.Collapsed;
            levelTimerBubble.Visibility = timer ? Visibility.Visible : Visibility.Collapsed;
            if (music)
            {
                SetCover(levelCover, levelCoverGlyph, track);
                levelBars.Paused = !track.Playing;
            }
            if (timer)
                levelTimerGauge.SetFraction((double)countdown.Remaining.Ticks / countdown.Duration.Ticks);
            if (resized) ResizeIsland(requestedWidth);
        }

        void FinishLevelBanner()
        {
            if (!levelBannerShown) return;
            PrepareIslandTransition();
            levelBannerShown = false;
            levelBanner.Visibility = Visibility.Collapsed;
            shell.Visibility = bluetoothShown || currentCompletion != null ? Visibility.Collapsed : Visibility.Visible;
            ResizeIsland(requestedWidth);
            if (levelReturnFocus != null && IsActive) Keyboard.Focus(levelReturnFocus);
            levelReturnFocus = null;
        }

        void ExpireLevelBanner(DateTime now)
        {
            if (levelBannerShown && now >= levelUntil) FinishLevelBanner();
        }

        void ProcessVolumeLevel(int reading, bool changed, DateTime now)
        {
            if (!settings.Volume) { volumeLevelDeferred = false; return; }
            if (volume.IsMouseCaptureWithin || lyricsVolume.IsMouseCaptureWithin)
            {
                volumeLevelDeferred |= changed;
                return;
            }
            if (!changed && !volumeLevelDeferred) return;
            volumeLevelDeferred = false;
            ShowLevelBanner(muted ? LevelKind.Mute : LevelKind.Volume, muted ? 0 : reading, now);
        }

        async void PollBrightness(DateTime now)
        {
            if (brightnessReading || now < nextBrightnessCheck) return;
            brightnessReading = true;
            try
            {
                var readings = await Task.Run((Func<Dictionary<string, int>>)DisplayBrightness.Read);
                nextBrightnessCheck = DateTime.UtcNow.AddMilliseconds(readings.Count == 0 ? 4000 : 320);
                if (!dockRunning) return;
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
