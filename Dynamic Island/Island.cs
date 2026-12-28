using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DockIsland
{
    sealed class IslandSettings
    {
        public bool Media = true, Power = true, Volume = true, Animation = true, Hotkey = true;
        public string Display = "";
        public int Offset = 4;

        public static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyDock Dynamic Island", "settings.ini"); }
        }

        public static IslandSettings Load(string path)
        {
            var settings = new IslandSettings();
            if (!File.Exists(path)) return settings;
            foreach (var line in File.ReadLines(path))
            {
                var pair = line.Split(new[] { '=' }, 2);
                if (pair.Length != 2) continue;
                bool enabled;
                if (Boolean.TryParse(pair[1], out enabled))
                {
                    switch (pair[0])
                    {
                        case "Media": settings.Media = enabled; break;
                        case "Power": settings.Power = enabled; break;
                        case "Volume": settings.Volume = enabled; break;
                        case "Animation": settings.Animation = enabled; break;
                        case "Hotkey": settings.Hotkey = enabled; break;
                    }
                }
                if (pair[0] == "Display") settings.Display = pair[1];
                int offset;
                if (pair[0] == "Offset" && Int32.TryParse(pair[1], out offset))
                    settings.Offset = Math.Max(0, Math.Min(100, offset));
            }
            return settings;
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var pending = path + ".tmp";
            File.WriteAllLines(pending, new[] {
                "Media=" + Media, "Power=" + Power, "Volume=" + Volume,
                "Animation=" + Animation, "Hotkey=" + Hotkey, "Display=" + Display, "Offset=" + Offset
            });
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
        }

    }

    sealed class Countdown
    {
        readonly Stopwatch elapsed = new Stopwatch();
        TimeSpan duration;
        public bool Active { get; private set; }
        public bool Running { get { return elapsed.IsRunning; } }
        public TimeSpan Duration { get { return duration; } }
        public TimeSpan Remaining { get { return TimeSpan.FromTicks(Math.Max(0, (duration - elapsed.Elapsed).Ticks)); } }
        public void Start(TimeSpan length) { duration = length; Active = true; elapsed.Restart(); }
        public void Toggle() { if (Active) { if (Running) elapsed.Stop(); else elapsed.Start(); } }
        public void Clear() { Active = false; elapsed.Reset(); }
        public bool FinishIfDue()
        {
            if (!Active || Remaining > TimeSpan.Zero) return false;
            Clear();
            return true;
        }
    }

    sealed class AudioBars : FrameworkElement
    {
        const int PausedDotCount = 4;
        readonly double[] levels;
        readonly double attack, release, gain;
        readonly bool quietDots;
        Brush[] colors;
        bool paused;

        public bool Paused
        {
            get { return paused; }
            set
            {
                if (paused == value) return;
                paused = value;
                InvalidateVisual();
            }
        }

        public AudioBars(double width, double height, bool softMotion = false, bool compactMotion = false)
        {
            attack = compactMotion ? .029 : softMotion ? .092 : .047;
            release = compactMotion ? .102 : softMotion ? .26 : .18;
            gain = compactMotion ? .86 : softMotion ? .87 : 1;
            quietDots = !softMotion;
            levels = new double[softMotion ? SpectrumAnalyzer.DetailedBandCount : SpectrumAnalyzer.BandCount];
            Width = width;
            Height = height;
            VerticalAlignment = VerticalAlignment.Center;
            IsHitTestVisible = false;
            SetPalette(softMotion ? ArtworkPalette.For(null, levels.Length) : ArtworkPalette.ForPlayerWave(null, levels.Length));
        }

        public void SetPalette(Color[] palette)
        {
            colors = palette.Select(color => {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return (Brush)brush;
            }).ToArray();
            InvalidateVisual();
        }

        public void Advance(double[] bands, double elapsedSeconds)
        {
            double elapsed = Math.Min(.1, Math.Max(0, elapsedSeconds));
            bool changed = false;
            for (int band = 0; band < levels.Length; band++)
            {
                double target = bands[band] * gain;
                double response = target > levels[band] ? attack : release;
                double next = levels[band] + (target - levels[band]) * (1 - Math.Exp(-elapsed / response));
                changed |= Math.Abs(levels[band] - next) > .001;
                levels[band] = next;
            }
            if (changed && IsVisible) InvalidateVisual();
        }

        public void Reset()
        {
            Array.Clear(levels, 0, levels.Length);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext context)
        {
            if (Paused)
            {
                double spacing = ActualWidth / PausedDotCount;
                double radius = spacing * .23;
                for (int i = 0; i < PausedDotCount; i++)
                {
                    int color = i * (colors.Length - 1) / (PausedDotCount - 1);
                    context.DrawEllipse(colors[color], null,
                        new Point((i + .5) * spacing, ActualHeight / 2), radius, radius);
                }
                return;
            }
            double step = ActualWidth / levels.Length;
            for (int i = 0; i < levels.Length; i++)
            {
                double width = Math.Max(1, step * .56);
                double height = 2 + (ActualHeight - 2) * levels[i];
                if (quietDots) height = Math.Max(width, height);
                double radius = Math.Min(width, height) / 2;
                context.DrawRoundedRectangle(colors[i], null, new Rect(i * step + (step - width) / 2,
                    (ActualHeight - height) / 2, width, height), radius, radius);
            }
        }
    }

    sealed partial class IslandWindow : Window
    {
        static readonly Brush White = Paint("#F3F7FA"), Muted = Paint("#A8B8C5"), Mint = Paint("#80EBC6");
        static readonly Brush Surface = Brushes.Black, Control = Paint("#1D2A36"), Edge = Paint("#384F5D");
        static readonly ControlTemplate ButtonSkin = BuildButtonSkin(true);
        static readonly ControlTemplate TransportButtonSkin = BuildButtonSkin(false);
        const string PreviousGlyph = "M 1,9 L 8,4 V 14 Z M 9,9 L 16,4 V 14 Z";
        const string NextGlyph = "M 2,4 L 9,9 L 2,14 Z M 10,4 L 17,9 L 10,14 Z";
        const string PlayGlyph = "M 5,3 L 15,9 L 5,15 Z";
        const string PauseGlyph = "M 5,2 H 8 V 16 H 5 Z M 11,2 H 14 V 16 H 11 Z";
        const string PlayerPreviousGlyph = "M 9,3.5 Q 10,3 10,4.25 V 15.75 Q 10,17 9,16.5 L 1.5,11 Q 0.4,10 1.5,9 Z M 18,3.5 Q 19,3 19,4.25 V 15.75 Q 19,17 18,16.5 L 10.5,11 Q 9.4,10 10.5,9 Z";
        const string PlayerNextGlyph = "M 2,3.5 Q 1,3 1,4.25 V 15.75 Q 1,17 2,16.5 L 9.5,11 Q 10.6,10 9.5,9 Z M 11,3.5 Q 10,3 10,4.25 V 15.75 Q 10,17 11,16.5 L 18.5,11 Q 19.6,10 18.5,9 Z";
        const string PlayerPlayGlyph = "M 6,2.5 Q 4.5,1.5 4.5,3.25 V 16.75 Q 4.5,18.5 6,17.5 L 17,11.25 Q 19,10 17,8.75 Z";
        const string PlayerPauseGlyph = "M 3,3 Q 3,1.5 4.5,1.5 H 7 Q 8.5,1.5 8.5,3 V 17 Q 8.5,18.5 7,18.5 H 4.5 Q 3,18.5 3,17 Z M 11.5,3 Q 11.5,1.5 13,1.5 H 15.5 Q 17,1.5 17,3 V 17 Q 17,18.5 15.5,18.5 H 13 Q 11.5,18.5 11.5,17 Z";
        const double ExpandedWidth = 414;
        const double PlayerWidth = 374, IdleWidth = 76, CompactMediaWidth = 148;
        readonly IslandSettings settings;
        readonly Countdown countdown = new Countdown();
        readonly DispatcherTimer clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        readonly DispatcherTimer leaveDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(145) };
        readonly Border shell;
        readonly Grid islandViewport = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top };
        readonly RectangleGeometry transitionClip = new RectangleGeometry();
        static readonly DependencyProperty ResizeProgressProperty = DependencyProperty.Register("ResizeProgress", typeof(double), typeof(IslandWindow),
            new PropertyMetadata(1.0, (sender, e) => ((IslandWindow)sender).DrawIslandTransition((double)e.NewValue)));
        readonly Border transitionSurface = new Border { Background = Brushes.Black, CornerRadius = new CornerRadius(23),
            IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        readonly Image outgoingIsland = new Image { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
        readonly DockPanel header;
        readonly StackPanel player = new StackPanel();
        readonly Grid floatingPlayerHost = new Grid();
        readonly StackPanel details = new StackPanel(), live = new StackPanel(), search = new StackPanel(), preferences = new StackPanel();
        readonly StackPanel tabs;
        readonly TextBlock headline, timerLabel, powerLabel, status, mediaTitle, mediaArtist, mediaElapsed, mediaRemaining, volumeLabel;
        readonly TextBlock compactGlyph, playerGlyph;
        readonly Border compactCover, playerCover;
        readonly AudioBars compactBars = new AudioBars(23, 14, compactMotion: true), playerBars = new AudioBars(29, 22);
        readonly Button previous, toggle, next, pauseTimer, clearTimer, mute;
        readonly Slider seek, volume;
        readonly TextBox searchBox;
        readonly ListBox results;
        readonly EventWaitHandle signal;
        readonly bool testing;
        readonly DockSession dock;
        Forms.NotifyIcon tray;
        MediaSessions media;
        MediaState track;
        MediaState requestedPlayback;
        long requestedPlaybackUntil;
        ImageSource visualizerArtwork;
        AudioSpectrumCapture spectrumCapture;
        TimeSpan? lastMeterFrame;
        List<AppEntry> apps;
        IntPtr handle;
        bool expanded, hidden, dockRunning, fullScreen, hotkeyRegistered, loadingSearch, mediaBusy, syncingControls, playPausePending;
        bool showingPlayer, pinned, suppressHover, compactActive;
        bool playerDoubleClick, resizeQueued;
        bool resizingIsland, pendingLyricsReveal, revealLyricsDuringResize;
        BitmapSource pendingIslandFrame;
        Size pendingIslandSize, resizeFrom, resizeTo;
        string minimizedMediaIdentity;
        int resizeGeneration;
        string page = "Live", alert = "", mediaError = "";
        DateTime nextDockCheck, fastDockCheckUntil, nextMedia, nextSensors, alertUntil;
        double compactWidth = IdleWidth, targetWidth = IdleWidth;
        int powerState = -1, volumeState = -1;
        float? pendingVolume;
        bool muted;
        Forms.Screen activeDisplay;

        public IslandWindow(IslandSettings settings, EventWaitHandle signal, bool testing)
        {
            this.settings = settings;
            this.signal = signal;
            this.testing = testing;
            if (!testing) dock = new DockSession(Path.GetFullPath(Path.Combine(Forms.Application.StartupPath, "..")));
            Title = "MyDock Dynamic Island";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = compactWidth;
            SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Segoe UI");
            Foreground = White;
            UseLayoutRounding = true;
            shell = new Border { Background = Surface, CornerRadius = new CornerRadius(16), ClipToBounds = true };
            var body = new StackPanel();
            shell.Child = body;
            BuildActivityRoot();
            islandViewport.SizeChanged += delegate { ClipIslandTransition(); };

            header = new DockPanel { Margin = new Thickness(9, 0, 9, 0), Height = 32, Background = Brushes.Transparent, Focusable = true };
            AutomationName(header, "Expand or collapse Dynamic Island");
            header.MouseWheel += (sender, e) => { if (e.Delta < 0) { Summon("Search"); e.Handled = true; } };
            header.KeyDown += (sender, e) => {
                if (e.Key == Key.Enter || e.Key == Key.Space) { TogglePlayer(); e.Handled = true; }
            };
            compactCover = Cover(19, out compactGlyph);
            DockPanel.SetDock(compactCover, Dock.Left);
            DockPanel.SetDock(compactBars, Dock.Right);
            header.Children.Add(compactCover);
            header.Children.Add(compactBars);
            headline = Label("", 11, Muted);
            headline.TextAlignment = TextAlignment.Center;
            header.Children.Add(headline);
            BuildActivityViews(body);

            details.Margin = new Thickness(13, 3, 13, 12);
            details.Visibility = Visibility.Collapsed;
            body.Children.Add(details);
            tabs = Row(
                ActionButton("Live", "Live activities", () => Expand(true, "Live")),
                ActionButton("Search", "Search installed apps", () => Expand(true, "Search")),
                ActionButton("Settings", "Dynamic Island settings", () => Expand(true, "Settings")),
                ActionButton("Tools", "Open island tools", () => Expand(true, lastTool)),
                ActionButton("−", "Collapse island", () => Expand(false, page)));
            details.Children.Add(tabs);
            details.Children.Add(live);
            details.Children.Add(search);
            details.Children.Add(preferences);
            status = Label("", 11, Mint);
            status.TextWrapping = TextWrapping.Wrap;
            status.Margin = new Thickness(1, 5, 1, 0);
            details.Children.Add(status);

            mediaTitle = Label("No media playing", 15, White);
            mediaTitle.FontWeight = FontWeights.SemiBold;
            mediaArtist = Label("", 12, Muted);
            playerCover = Cover(49, out playerGlyph);
            var identity = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            AutomationName(identity, "Pin player. Double-click to collapse paused media.");
            shell.PreviewMouseLeftButtonDown += (sender, e) => { playerDoubleClick = e.ClickCount == 2; };
            shell.MouseLeftButtonUp += (sender, e) => {
                bool onPlayerTop = showingPlayer && !lyricsOpen && e.GetPosition(identity).Y <= identity.ActualHeight;
                bool onMusicTab = playerDoubleClick && expanded && page == "Music" && identity.IsMouseOver;
                if (!header.IsMouseOver && !onPlayerTop && !onMusicTab) return;
                PlayerClick(playerDoubleClick);
                playerDoubleClick = false;
                e.Handled = true;
            };
            DockPanel.SetDock(playerCover, Dock.Left);
            DockPanel.SetDock(playerBars, Dock.Right);
            identity.Children.Add(playerCover);
            identity.Children.Add(playerBars);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            text.Children.Add(mediaTitle);
            text.Children.Add(mediaArtist);
            identity.Children.Add(text);
            player.Children.Add(identity);
            var timeline = new DockPanel { Margin = new Thickness(0, 5, 0, 2) };
            mediaElapsed = Label("–", 11, Brushes.White);
            mediaRemaining = Label("–", 11, Brushes.White);
            DockPanel.SetDock(mediaElapsed, Dock.Left);
            DockPanel.SetDock(mediaRemaining, Dock.Right);
            timeline.Children.Add(mediaElapsed);
            timeline.Children.Add(mediaRemaining);
            seek = CreatePlaybackSlider(false);
            seek.Margin = new Thickness(8, 3, 8, 3);
            timeline.Children.Add(seek);
            player.Children.Add(timeline);
            previous = RegularPlayerButton(PlayerPreviousGlyph, true, 29, "Previous track", async () => await MediaCommand("TrySkipPreviousAsync", 0));
            toggle = RegularPlayerButton(PlayerPlayGlyph, true, 32, "Play or pause", async () => await ToggleMediaPlayback());
            next = RegularPlayerButton(PlayerNextGlyph, true, 29, "Next track", async () => await MediaCommand("TrySkipNextAsync", 0));
            var transport = new Grid { Margin = new Thickness(2, 1, 2, 0) };
            foreach (var width in new[] { 0.72, 1.0, 1.15, 1.0, 0.72 })
                transport.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            lyricsButton = RegularPlayerButton(LyricsIcon, false, 20, "Show lyrics", OpenLyrics);
            var audioOutput = RegularPlayerButton(OutputIcon, false, 20,
                "Choose Windows audio output", () => OpenTarget("ms-settings:sound"));
            Grid.SetColumn(previous, 1);
            Grid.SetColumn(toggle, 2);
            Grid.SetColumn(next, 3);
            Grid.SetColumn(audioOutput, 4);
            transport.Children.Add(lyricsButton);
            transport.Children.Add(previous);
            transport.Children.Add(toggle);
            transport.Children.Add(next);
            transport.Children.Add(audioOutput);
            player.Children.Add(transport);
            player.Margin = new Thickness(14, 12, 14, 10);
            player.Visibility = Visibility.Collapsed;
            floatingPlayerHost.Children.Add(player);
            body.Children.Add(floatingPlayerHost);
            body.Children.Add(BuildLyrics());
            live.Children.Add(Card(Row(ActionButton("Now Playing", "Open the media player", () => ShowPlayer(true)))));

            timerLabel = Label("Timer ready", 14, White);
            pauseTimer = PillActionButton("Pause", "Pause or resume timer", NeutralButtonFill, White, () => { countdown.Toggle(); Render(); });
            clearTimer = PillActionButton("Cancel", "Cancel timer", NeutralButtonFill, White, CancelCountdown);
            pauseTimer.Margin = new Thickness(0, 0, 8, 0);
            var timerControls = BuildTimerControls();
            live.Children.Add(Card(Row(ActionButton("Timer", "Open countdown timer", () => Expand(true, "Timer")),
                ActionButton("Alarms", "Open scheduled alarms", () => Expand(true, "Alarms")))));

            powerLabel = Label("Reading power status…", 12, Muted);
            volumeLabel = Label("Volume", 12, White);
            volume = new Slider { Minimum = 0, Maximum = 100, Width = 165, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(7, 0, 5, 0) };
            AutomationName(volume, "Windows output volume");
            volume.ValueChanged += delegate { if (!syncingControls) pendingVolume = (float)(volume.Value / 100); };
            mute = ActionButton("Mute", "Toggle output mute", ToggleMute);
            live.Children.Add(Card(powerLabel, Row(volumeLabel, volume, mute),
                Row(ActionButton("Notifications", "Open Windows Notification Center", () => OpenShortcut(Forms.Keys.N)),
                    ActionButton("Quick settings", "Open Windows Quick Settings", () => OpenShortcut(Forms.Keys.A)),
                    ActionButton("Focus", "Open Windows Focus settings", () => OpenTarget("ms-settings:quiethours")))));

            searchBox = new TextBox { Height = 33, Margin = new Thickness(1, 8, 1, 5), Padding = new Thickness(7, 4, 7, 3),
                Background = Control, Foreground = White, BorderBrush = Edge, FontSize = 14 };
            AutomationName(searchBox, "Search installed apps");
            searchBox.TextChanged += delegate { FilterSearch(); };
            searchBox.PreviewKeyDown += (sender, e) => {
                if (e.Key == Key.Enter) { LaunchSelected(); e.Handled = true; }
                if (e.Key == Key.Down && results.Items.Count > 0) { results.Focus(); e.Handled = true; }
            };
            search.Children.Add(searchBox);
            results = new ListBox { Background = Control, Foreground = White, BorderBrush = Edge, MaxHeight = 196, MinHeight = 36 };
            AutomationName(results, "App search results");
            results.MouseDoubleClick += delegate { LaunchSelected(); };
            results.KeyDown += (sender, e) => { if (e.Key == Key.Enter) { LaunchSelected(); e.Handled = true; } };
            search.Children.Add(results);
            search.Children.Add(Row(ActionButton("Open", "Open selected app", LaunchSelected),
                ActionButton("Windows Search", "Search Windows for files, apps and settings", () => OpenShortcut(Forms.Keys.S))));

            BuildPreferences();
            BuildTools(timerControls);
            shell.MouseEnter += delegate { leaveDelay.Stop(); };
            shell.MouseLeave += delegate { leaveDelay.Stop(); leaveDelay.Start(); };
            shell.PreviewMouseRightButtonUp += (sender, e) => {
                if (expanded && details.IsMouseOver) return;
                ToggleTools();
                e.Handled = true;
            };
            leaveDelay.Tick += delegate { leaveDelay.Stop(); if (!shell.IsMouseOver) LeavePlayer(); };
            PreviewKeyDown += (sender, e) => {
                if (e.Key != Key.Escape) return;
                if (currentCompletion != null) { DismissCompletion(); e.Handled = true; }
                else if (expanded || showingPlayer || showingTimer) { DismissPanel(); e.Handled = true; }
            };
            Deactivated += delegate {
                if (!lyricsFileDialog && !notesDeletePromptOpen && !levelBannerShown && currentCompletion == null && (expanded || pinned || timerDetailsOpen))
                    DismissPanel();
            };
            SourceInitialized += delegate {
                handle = new WindowInteropHelper(this).Handle;
                WindowsDesktop.SetOverlayWindowStyle(handle);
                HwndSource.FromHwnd(handle).AddHook(OnMessage);
                SetHotkey();
                SetClipboardListening();
                Position();
            };
            SizeChanged += delegate { Position(); };
            if (!testing)
            {
                CreateTray();
                clock.Tick += Tick;
                clock.Start();
            }
            Closed += delegate {
                clock.Stop();
                leaveDelay.Stop();
                StopAudioMeter();
                CloseLyrics();
                CancelLyricsRequest();
                StopTools();
                StopCompletionSound();
                resizeGeneration++;
                pendingIslandFrame = null;
                ResetBluetooth();
                if (hotkeyRegistered) WindowsDesktop.UnregisterHotKey(handle, 1);
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
            };
            SelectPage();
            Render();
        }

        static Brush Paint(string value)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value);
            brush.Freeze();
            return brush;
        }

        static void AutomationName(DependencyObject control, string name)
        {
            System.Windows.Automation.AutomationProperties.SetName(control, name);
        }

        static TextBlock Label(string text, double size, Brush color)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = color, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center };
        }

        static Button ActionButton(string label, string accessibleName, Action click)
        {
            var button = new Button { Content = label, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 2, 5, 2),
                MinHeight = 28, Foreground = White, Background = Control, BorderBrush = Edge, Cursor = Cursors.Hand,
                ToolTip = accessibleName, Template = ButtonSkin };
            AutomationName(button, accessibleName);
            button.Click += delegate { click(); };
            return button;
        }

        static Button TransportButton(string label, string name, Action click)
        {
            var button = ActionButton(label, name, click);
            button.Template = TransportButtonSkin;
            button.FocusVisualStyle = null;
            button.Background = Paint("#11151B");
            button.BorderBrush = Brushes.Transparent;
            button.Height = 38;
            button.FontSize = 14;
            button.Margin = new Thickness(4, 1, 4, 1);
            return button;
        }

        Button RegularPlayerButton(string glyph, bool filled, double size, string name, Action click)
        {
            var button = PlayerSideButton(ActivityIcon(glyph, Brushes.White, filled, size), name, click);
            button.Padding = new Thickness(0);
            button.Height = 44;
            button.Margin = new Thickness(2, 1, 2, 1);
            return button;
        }

        static Border Cover(double size, out TextBlock glyph)
        {
            glyph = Label("♫", size * 0.52, White);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            return new Border { Child = glyph, Width = size, Height = size, Background = Control,
                VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(size * 0.24) };
        }

        static void SetCover(Border cover, TextBlock glyph, MediaState media)
        {
            ImageSource image = media == null ? null : media.Artwork;
            if (image != null)
            {
                var current = cover.Background as ImageBrush;
                if (current == null || current.ImageSource != image)
                    cover.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                glyph.Visibility = Visibility.Hidden;
            }
            else
            {
                cover.Background = Control;
                glyph.Text = media != null && media.Video ? "▶" : "♫";
                glyph.Visibility = Visibility.Visible;
            }
        }

        Slider CreatePlaybackSlider(bool lyricsStyle)
        {
            var slider = new Slider { Maximum = 1, IsEnabled = false, IsMoveToPointEnabled = true,
                Foreground = White, Template = BuildTimelineSkin(lyricsStyle), FocusVisualStyle = null };
            AutomationName(slider, "Playback position");
            slider.PreviewMouseLeftButtonUp += async delegate {
                if (track != null && track.CanSeek) await MediaCommand("TryChangePlaybackPositionAsync", slider.Value);
            };
            slider.KeyUp += async (sender, e) => {
                if (track != null && track.CanSeek && (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up
                    || e.Key == Key.Down || e.Key == Key.Home || e.Key == Key.End || e.Key == Key.PageUp || e.Key == Key.PageDown))
                    await MediaCommand("TryChangePlaybackPositionAsync", slider.Value);
            };
            return slider;
        }

        static ControlTemplate BuildTimelineSkin(bool lyricsStyle = false)
        {
            const string markup = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Slider"">
  <Grid Height=""15"" Background=""Transparent"">
    <Track x:Name=""PART_Track"">
      <Track.DecreaseRepeatButton>
        <RepeatButton Command=""Slider.DecreaseLarge"" Focusable=""False"">
          <RepeatButton.Template>
            <ControlTemplate TargetType=""RepeatButton"">
              <Border Height=""5"" Background=""#FFFFFF"" CornerRadius=""2"" />
            </ControlTemplate>
          </RepeatButton.Template>
        </RepeatButton>
      </Track.DecreaseRepeatButton>
      <Track.Thumb>
        <Thumb Width=""9"">
          <Thumb.Template>
            <ControlTemplate TargetType=""Thumb"">
              <Border Height=""8"" Background=""#FFFFFF"" CornerRadius=""4"" />
            </ControlTemplate>
          </Thumb.Template>
        </Thumb>
      </Track.Thumb>
      <Track.IncreaseRepeatButton>
        <RepeatButton Command=""Slider.IncreaseLarge"" Focusable=""False"">
          <RepeatButton.Template>
            <ControlTemplate TargetType=""RepeatButton"">
              <Border Height=""5"" Background=""#292D34"" CornerRadius=""2"" />
            </ControlTemplate>
          </RepeatButton.Template>
        </RepeatButton>
      </Track.IncreaseRepeatButton>
    </Track>
  </Grid>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(lyricsStyle
                ? markup.Replace("Height=\"15\"", "Height=\"19\"").Replace("Height=\"5\"", "Height=\"4\"")
                    .Replace("Width=\"9\"", "Width=\"11\"").Replace("Height=\"8\"", "Height=\"11\"")
                    .Replace("CornerRadius=\"4\"", "CornerRadius=\"5.5\"").Replace("#292D34", "#62FFFFFF") : markup);
        }

        static ControlTemplate BuildButtonSkin(bool highlightInteractions)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Outline");
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            if (!highlightInteractions) return template;

            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, Paint("#2B4250"), "Outline"));
            template.Triggers.Add(hover);
            var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty, Mint, "Outline"));
            template.Triggers.Add(focus);
            var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(OpacityProperty, 0.42, "Outline"));
            template.Triggers.Add(disabled);
            return template;
        }

        static StackPanel Row(params UIElement[] elements)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var element in elements) row.Children.Add(element);
            return row;
        }

        static Border Card(params UIElement[] elements)
        {
            var panel = new StackPanel();
            foreach (var element in elements) panel.Children.Add(element);
            return new Border { Child = panel, Padding = new Thickness(9, 6, 9, 6), Margin = new Thickness(0, 5, 0, 0),
                Background = Paint("#151F29"), CornerRadius = new CornerRadius(8) };
        }

        void BuildPreferences()
        {
            var toggles = new WrapPanel { Margin = new Thickness(0, 5, 0, 2) };
            toggles.Children.Add(SettingToggle("Media", settings.Media, b => { settings.Media = b; nextMedia = DateTime.MinValue; if (!b) track = null; }));
            toggles.Children.Add(SettingToggle("Power alerts", settings.Power, b => settings.Power = b));
            toggles.Children.Add(SettingToggle("Volume alerts", settings.Volume, b => settings.Volume = b));
            toggles.Children.Add(SettingToggle("Animate", settings.Animation, b => settings.Animation = b));
            toggles.Children.Add(SettingToggle("Ctrl+Alt+Space", settings.Hotkey, b => { settings.Hotkey = b; SetHotkey(); }));
            if (!testing)
            {
                var startup = SettingToggle("Follow Dock at sign-in", false, IslandStartup.SetStartup);
                startup.IsEnabled = false;
                preferences.IsVisibleChanged += async (sender, e) => {
                    if (!preferences.IsVisible || startup.IsEnabled) return;
                    try { startup.IsChecked = await Task.Run((Func<bool>)IslandStartup.StartsWithWindows); }
                    catch (Exception ex) { status.Text = "Startup settings could not be read. " + ex.GetBaseException().Message; }
                    finally { startup.IsEnabled = true; }
                };
                toggles.Children.Add(startup);
            }
            preferences.Children.Add(PreferencesCard(toggles));

            var displays = new ComboBox { MinWidth = 175, Margin = new Thickness(7, 2, 2, 2), SelectedValuePath = "Tag",
                Style = (Style)PreferenceStyles["DisplayPicker"], ItemContainerStyle = (Style)PreferenceStyles["DisplayItem"] };
            AutomationName(displays, "Island display");
            displays.Items.Add(new ComboBoxItem { Content = "Primary display", Tag = "" });
            if (!testing)
                foreach (var screen in Forms.Screen.AllScreens)
                    displays.Items.Add(new ComboBoxItem { Content = screen.DeviceName, Tag = screen.DeviceName });
            displays.SelectedValue = settings.Display;
            if (displays.SelectedIndex < 0) displays.SelectedIndex = 0;
            if (displays.SelectedIndex == -1) displays.SelectedIndex = 0;
            displays.SelectionChanged += delegate { settings.Display = displays.SelectedValue as string ?? ""; Position(true); SaveSettings(); };
            var offset = new Slider { Minimum = 0, Maximum = 100, Width = 165, TickFrequency = 1, IsSnapToTickEnabled = true,
                Value = settings.Offset, Margin = new Thickness(7, 4, 4, 4), VerticalAlignment = VerticalAlignment.Center,
                Template = BuildTimelineSkin() };
            AutomationName(offset, "Top offset in pixels");
            var amount = Label(settings.Offset + " px", 12, Muted);
            offset.ValueChanged += delegate { settings.Offset = (int)offset.Value; amount.Text = settings.Offset + " px"; Position(); };
            offset.AddHandler(Slider.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((sender, e) => SaveSettings()), true);
            offset.KeyUp += delegate { SaveSettings(); };
            preferences.Children.Add(PreferencesCard(Row(Label("Display", 12, White), displays), Row(Label("Top offset", 12, White), offset, amount)));
        }

        CheckBox SettingToggle(string label, bool current, Action<bool> change)
        {
            var box = new CheckBox { Content = label, IsChecked = current, Foreground = White, Margin = new Thickness(0, 3, 6, 3),
                Style = (Style)PreferenceStyles["SettingToggle"] };
            box.Click += delegate {
                try { change(box.IsChecked == true); SaveSettings(); Render(); }
                catch (Exception ex) { box.IsChecked = box.IsChecked != true; status.Text = ex.GetBaseException().Message; }
            };
            return box;
        }

        void SaveSettings()
        {
            if (testing) return;
            try { settings.Save(IslandSettings.FilePath); }
            catch (Exception ex) { status.Text = "Settings could not be saved. " + ex.GetBaseException().Message; }
        }

        void CreateTray()
        {
            tray = new Forms.NotifyIcon { Text = "MyDock Dynamic Island", Icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath) };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Dynamic Island", null, (sender, e) => Summon("Live"));
            menu.Items.Add("Dynamic Island Settings", null, (sender, e) => Summon("Settings"));
            menu.Items.Add("Show / hide island", null, (sender, e) => { hidden = !hidden; Expand(false, page); UpdateVisibility(); });
            menu.Items.Add("Exit", null, (sender, e) => Close());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { Summon("Live"); };
        }

        void PreviewPlayer()
        {
            if (!expanded && !showingPlayer && !showingTimer && !levelBannerShown && !suppressHover && track != null)
                ShowPlayer(false);
        }

        void PlayerClick(bool doubleClick)
        {
            if (doubleClick)
            {
                if (track != null && !track.Playing)
                {
                    minimizedMediaIdentity = track.Identity;
                    Render();
                    DismissPanel();
                }
                return;
            }
            if (!pinned) TogglePlayer();
        }

        void TogglePlayer()
        {
            if (pinned || expanded) DismissPanel();
            else if (track != null) ShowPlayer(true);
        }

        void LeavePlayer()
        {
            suppressHover = false;
            if (!bluetoothShown && !levelBannerShown && currentCompletion == null
                && ((showingPlayer && !pinned) || (showingTimer && !timerDetailsOpen))) Expand(false, page);
        }

        void DismissPanel()
        {
            suppressHover = shell.IsMouseOver;
            Expand(false, page);
        }

        void ShowPlayer(bool keepOpen, bool withLyrics = false)
        {
            bool opening = !showingPlayer || lyricsOpen != withLyrics;
            if (opening)
            {
                PrepareIslandTransition();
                if (withLyrics && pendingIslandFrame != null) pendingLyricsReveal = true;
            }
            if (!withLyrics) CloseLyrics();
            expanded = false;
            showingPlayer = true;
            pinned = keepOpen;
            showingTimer = timerDetailsOpen = false;
            timerPeek.Visibility = timerDetails.Visibility = Visibility.Collapsed;
            details.Visibility = Visibility.Collapsed;
            compactActivities.Visibility = Visibility.Collapsed;
            shell.Background = Surface;
            shell.CornerRadius = new CornerRadius(25);
            PlaceMusicPlayer(floatingPlayerHost);
            lyricsOpen = withLyrics;
            player.Visibility = withLyrics ? Visibility.Collapsed : Visibility.Visible;
            lyricsPanel.Visibility = withLyrics ? Visibility.Visible : Visibility.Collapsed;
            ResizeIsland(withLyrics ? LyricsWidth : PlayerWidth);
            if (withLyrics && opening && !testing)
            {
                CompositionTarget.Rendering += AnimateLyricMotion;
                FollowCurrentLyric(true);
            }
            if (keepOpen && !testing) Activate();
        }

        void PlaceMusicPlayer(Panel host)
        {
            var parent = player.Parent as Panel;
            if (parent == host) return;
            if (parent != null) parent.Children.Remove(player);
            host.Children.Add(player);
        }

        void AnimateAudioBars(object sender, EventArgs e)
        {
            if (spectrumCapture == null) return;
            var timestamp = ((RenderingEventArgs)e).RenderingTime;
            double elapsed = lastMeterFrame.HasValue ? (timestamp - lastMeterFrame.Value).TotalSeconds : 0;
            lastMeterFrame = timestamp;
            var spectrum = spectrumCapture.Levels;
            compactBars.Advance(spectrumCapture.CompactBands, elapsed);
            if (levelBannerShown) levelBars.Advance(spectrumCapture.CompactBands, elapsed);
            playerBars.Advance(spectrum.Bands, elapsed);
            lyricsBars.Advance(spectrum.DetailedBands, elapsed);
        }

        void StopAudioMeter()
        {
            if (spectrumCapture == null) return;
            spectrumCapture.Stop();
            spectrumCapture = null;
            CompositionTarget.Rendering -= AnimateAudioBars;
            lastMeterFrame = null;
            compactBars.Reset();
            levelBars.Reset();
            playerBars.Reset();
            lyricsBars.Reset();
        }

        void SetHotkey()
        {
            if (handle == IntPtr.Zero || testing) return;
            if (hotkeyRegistered) WindowsDesktop.UnregisterHotKey(handle, 1);
            hotkeyRegistered = dockRunning && settings.Hotkey && WindowsDesktop.RegisterHotKey(handle, 1, 0x4003, 0x20);
            if (dockRunning && settings.Hotkey && !hotkeyRegistered) status.Text = "Ctrl+Alt+Space is already in use.";
        }

        IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int mouseActivate = 0x0021, leftButtonDown = 0x0201, noActivateAndEat = 4;
            if (message == mouseActivate && ((lParam.ToInt64() >> 16) & 0xFFFF) == leftButtonDown
                && track == null && !expanded && !showingPlayer && !countdown.Active && !bluetoothShown && currentCompletion == null)
            {
                handled = true;
                return new IntPtr(noActivateAndEat);
            }
            if (message == 0x0312 && wParam.ToInt32() == 1)
            {
                Summon("Search");
                handled = true;
            }
            else if (message == 0x031D && clipboardListening)
            {
                clipboardAttempts = 3;
                handled = true;
            }
            else if (message == 0x0006 && (wParam.ToInt64() & 0xFFFF) != 0 && lParam != IntPtr.Zero)
            {
                clipboardReturnWindow = lParam;
            }
            return IntPtr.Zero;
        }

        void Summon(string targetPage)
        {
            if (!dockRunning) return;
            hidden = false;
            UpdateVisibility();
            if (fullScreen) return;
            Expand(true, targetPage);
            Activate();
            if (targetPage == "Search") searchBox.Focus();
        }

        void Expand(bool open, string targetPage)
        {
            if (showingPlayer || showingTimer || open != expanded || (open && page != targetPage)) PrepareIslandTransition();
            CloseLyrics();
            if (page == "Notes" && (!open || targetPage != "Notes")) SaveNotes();
            expanded = open;
            showingPlayer = pinned = false;
            showingTimer = timerDetailsOpen = false;
            page = targetPage;
            player.Visibility = Visibility.Collapsed;
            timerPeek.Visibility = timerDetails.Visibility = Visibility.Collapsed;
            bool toolsOpen = open && IsToolsPage(page);
            compactActivities.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            shell.CornerRadius = new CornerRadius(toolsOpen ? 24 : open ? 20 : 16);
            shell.Background = open ? Surface : Brushes.Transparent;
            details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SelectPage();
            if (open && page == "Search" && !testing) LoadSearch();
            ResizeIsland(toolsOpen ? (page == "Notes" ? NotesWidth : ToolsWidth) : open ? ExpandedWidth : compactWidth);
            if (open && page == "Search" && !testing)
                Dispatcher.BeginInvoke(new Action(() => searchBox.Focus()), DispatcherPriority.Input);
        }

        void SelectPage()
        {
            live.Visibility = page == "Live" ? Visibility.Visible : Visibility.Collapsed;
            search.Visibility = page == "Search" ? Visibility.Visible : Visibility.Collapsed;
            preferences.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
            SelectToolsPage();
            StylePreferencesTabs(page == "Settings");
        }

        bool AnimateIsland
        {
            get { return !testing && settings.Animation && SystemParameters.ClientAreaAnimation && IsVisible && !fullScreen && !hidden; }
        }

        void PrepareIslandTransition()
        {
            if (!AnimateIsland || pendingIslandFrame != null || islandViewport.ActualWidth < 2 || islandViewport.ActualHeight < 2) return;
            pendingIslandSize = islandViewport.RenderSize;
            var dpi = VisualTreeHelper.GetDpi(islandViewport);
            var frame = new RenderTargetBitmap((int)Math.Ceiling(pendingIslandSize.Width * dpi.DpiScaleX),
                (int)Math.Ceiling(pendingIslandSize.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            frame.Render(islandViewport);
            frame.Freeze();
            pendingIslandFrame = frame;
        }

        void ResizeIsland(double width)
        {
            requestedWidth = width;
            if (currentCompletion != null) width = CompletionWidth;
            else if (bluetoothShown) width = BluetoothWidth;
            else if (levelBannerShown) width = levelBannerWidth;
            if (targetWidth == width && pendingIslandFrame == null) return;
            targetWidth = width;
            if (!AnimateIsland || pendingIslandFrame == null)
            {
                FinishIslandResize();
                return;
            }
            if (resizeQueued) return;
            resizeQueued = true;
            Dispatcher.BeginInvoke(new Action(BeginIslandResize), DispatcherPriority.DataBind);
        }

        void BeginIslandResize()
        {
            resizeQueued = false;
            var frame = pendingIslandFrame;
            var from = pendingIslandSize;
            bool revealLyrics = pendingLyricsReveal && lyricsOpen;
            pendingIslandFrame = null;
            pendingLyricsReveal = false;
            if (frame == null) return;
            if (!AnimateIsland)
            {
                FinishIslandResize();
                return;
            }

            int generation = ++resizeGeneration;
            bool interrupted = resizingIsland;
            resizingIsland = false;
            BeginAnimation(ResizeProgressProperty, null);
            overlayRoot.Width = targetWidth;
            overlayRoot.ClearValue(HeightProperty);
            overlayRoot.Measure(new Size(targetWidth, Double.PositiveInfinity));
            double height = Math.Max(1, overlayRoot.DesiredSize.Height);
            overlayRoot.Height = height;

            // Keep the native window stationary while its centered, clipped viewport animates.
            SizeToContent = SizeToContent.Manual;
            Width = Math.Max(Math.Max(from.Width, targetWidth), interrupted ? Width : 0);
            Height = Math.Max(Math.Max(from.Height, height), interrupted ? Height : 0);

            outgoingIsland.Source = frame;
            outgoingIsland.Width = from.Width;
            outgoingIsland.Height = from.Height;
            outgoingIsland.Visibility = transitionSurface.Visibility = Visibility.Visible;
            resizeFrom = from;
            resizeTo = new Size(targetWidth, height);
            revealLyricsDuringResize = revealLyrics;
            resizingIsland = true;
            islandViewport.Clip = transitionClip;
            DrawIslandTransition(0);

            var duration = TimeSpan.FromMilliseconds(revealLyrics ? 330 : 260);
            var resize = new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.HoldEnd };
            resize.Completed += delegate { if (resizeGeneration == generation && pendingIslandFrame == null) FinishIslandResize(); };
            BeginAnimation(ResizeProgressProperty, resize);
        }

        void DrawIslandTransition(double progress)
        {
            if (!resizingIsland) return;
            double sizeProgress = TransitionEase(progress, 0, 1);
            islandViewport.Width = resizeFrom.Width + (resizeTo.Width - resizeFrom.Width) * sizeProgress;
            islandViewport.Height = resizeFrom.Height + (resizeTo.Height - resizeFrom.Height) * sizeProgress;
            outgoingIsland.Opacity = 1 - TransitionEase(progress, .12, revealLyricsDuringResize ? .65 : .57);
            overlayRoot.Opacity = TransitionEase(progress, revealLyricsDuringResize ? .51 : .38, .96);
            transitionSurface.Opacity = TransitionEase(progress, 0, .17) * (1 - TransitionEase(progress, .84, 1));
        }

        internal static double TransitionEase(double progress, double start, double end)
        {
            double t = Math.Max(0, Math.Min(1, (progress - start) / (end - start)));
            return t * t * (3 - 2 * t);
        }

        void ClipIslandTransition()
        {
            if (!resizingIsland) return;
            var size = islandViewport.RenderSize;
            double radius = Math.Min(23, Math.Min(size.Width, size.Height) / 2);
            transitionClip.Rect = new Rect(size);
            transitionClip.RadiusX = transitionClip.RadiusY = radius;
        }

        void FinishIslandResize()
        {
            resizeGeneration++;
            resizingIsland = false;
            pendingIslandFrame = null;
            pendingLyricsReveal = false;
            BeginAnimation(ResizeProgressProperty, null);
            islandViewport.ClearValue(WidthProperty);
            islandViewport.ClearValue(HeightProperty);
            islandViewport.Clip = null;
            overlayRoot.Opacity = 1;
            overlayRoot.Width = targetWidth;
            overlayRoot.ClearValue(HeightProperty);
            outgoingIsland.Source = null;
            outgoingIsland.Visibility = transitionSurface.Visibility = Visibility.Collapsed;
            Width = targetWidth;
            ClearValue(HeightProperty);
            SizeToContent = SizeToContent.Height;
        }

        void Position(bool refreshDisplay = false)
        {
            if (testing || handle == IntPtr.Zero) return;
            if (refreshDisplay || activeDisplay == null)
                activeDisplay = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == settings.Display) ?? Forms.Screen.PrimaryScreen;
            if (activeDisplay != null) WindowsDesktop.Position(handle, activeDisplay, settings.Offset);
        }

        void UpdateVisibility()
        {
            if (testing || handle == IntPtr.Zero) return;
            fullScreen = dockRunning && activeDisplay != null && WindowsDesktop.IsFullScreenOn(handle, activeDisplay);
            if (!dockRunning || hidden || fullScreen)
            {
                if (!IsVisible) return;
                bluetoothQueue.Clear();
                FinishBluetoothBanner();
                FinishLevelBanner();
                leaveDelay.Stop();
                Expand(false, page);
                FinishIslandResize();
                Hide();
            }
            else if (!IsVisible)
            {
                Show();
                Position(true);
            }
        }

        async void Tick(object sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            if (now >= nextDockCheck) CheckDock(now);
            if (signal.WaitOne(0)) Summon("Live");
            UpdateVisibility();
            TickTools(now);
            if (countdown.FinishIfDue())
            {
                EnqueueCompletion(CurrentTimerName, countdown.Duration);
            }
            if (!dockRunning) return;
            ExpireLevelBanner(now);
            if (now >= nextSensors)
            {
                nextSensors = now.AddMilliseconds(900);
                Position(true);
                if (IsVisible) WindowsDesktop.RaiseIsland(handle);
                ReadPower();
            }
            ApplyVolume();
            ReadOutputVolume(now);
            PollBrightness(now);
            Render();
            PollBluetooth(now);
            RenderBluetooth(now);
            if (settings.Media && now >= nextMedia && !mediaBusy) await RefreshMedia();
        }

        void CheckDock(DateTime now)
        {
            bool running = dock.IsRunning();
            int checkDelay = !running && now < fastDockCheckUntil ? 250 : 1000;
            nextDockCheck = now.AddMilliseconds(checkDelay);
            var interval = TimeSpan.FromMilliseconds(running ? 220 : checkDelay);
            if (clock.Interval != interval) clock.Interval = interval;
            if (dockRunning == running) return;

            dockRunning = running;
            tray.Visible = running;
            SetHotkey();
            SetClipboardListening();
            if (running)
            {
                nextMedia = nextSensors = DateTime.MinValue;
            }
            else
            {
                StopAudioMeter();
                ResetBluetooth();
                track = null;
                media = null;
                requestedPlayback = null;
                brightnessLevels.Clear();
                nextBrightnessCheck = DateTime.MinValue;
                volumeState = -1;
                volumeLevelDeferred = false;
                UpdateLyrics();
            }
        }

        async Task RefreshMedia()
        {
            mediaBusy = true;
            bool hadTrack = track != null;
            try
            {
                if (media == null) media = new MediaSessions();
                var state = await media.ReadAsync();
                track = settings.Media && dockRunning ? state : null;
                ReconcileRequestedPlayback(track, Stopwatch.GetTimestamp());
                mediaError = "";
                nextMedia = DateTime.UtcNow.AddMilliseconds(lyricsOpen ? 200 : 650);
            }
            catch (Exception)
            {
                track = null;
                mediaError = "Windows media sessions unavailable";
                nextMedia = DateTime.UtcNow.AddSeconds(15);
            }
            finally { mediaBusy = false; }
            Render();
            if (!hadTrack && track != null && musicPill.IsMouseOver) PreviewPlayer();
        }

        async Task MediaCommand(string command, double seconds)
        {
            try
            {
                bool accepted = media != null && await media.ControlAsync(command, seconds);
                status.Text = accepted ? "" : "The media app declined that control.";
                nextMedia = DateTime.MinValue;
            }
            catch (Exception) { status.Text = "The media session is no longer available."; }
        }

        async Task ToggleMediaPlayback()
        {
            if (playPausePending || media == null || track == null) return;
            var current = track;
            bool playing = !current.Playing;
            double requestedPosition = current.PositionAt(Stopwatch.GetTimestamp());
            playPausePending = true;
            try
            {
                bool accepted = await media.SetPlaybackAsync(playing);
                status.Text = accepted ? "" : "The media app did not respond to play/pause.";
                lyricsPlay.ToolTip = accepted ? "Play or pause" : status.Text;
                if (accepted && track != null && track.Identity == current.Identity)
                {
                    long now = Stopwatch.GetTimestamp();
                    // Use the click-time position for pause so the lyric clock does not run ahead during the command.
                    track.SetPlayback(playing, playing ? track.PositionAt(now) : requestedPosition, now);
                    requestedPlayback = track;
                    requestedPlaybackUntil = now + 2 * Stopwatch.Frequency;
                    Render();
                }
            }
            catch (Exception) { status.Text = "The media session is no longer available."; }
            finally
            {
                playPausePending = false;
                nextMedia = DateTime.MinValue;
            }
            if (dockRunning && settings.Media && !mediaBusy) await RefreshMedia();
        }

        void ReconcileRequestedPlayback(MediaState state, long now)
        {
            if (requestedPlayback == null) return;
            if (state == null || state.Identity != requestedPlayback.Identity || state.Playing == requestedPlayback.Playing
                || now >= requestedPlaybackUntil)
            {
                requestedPlayback = null;
                return;
            }
            state.SetPlayback(requestedPlayback.Playing, requestedPlayback.PositionAt(now), now);
        }

        void ReadPower()
        {
            var power = Forms.SystemInformation.PowerStatus;
            bool battery = (power.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) == 0
                && power.BatteryChargeStatus != Forms.BatteryChargeStatus.Unknown;
            var line = power.PowerLineStatus;
            var percent = (int)Math.Round(power.BatteryLifePercent * 100);
            powerLabel.Text = battery ? "Battery  " + percent + "%  ·  " + (line == Forms.PowerLineStatus.Online ? "Plugged in" : "On battery")
                : "Power  ·  " + (line == Forms.PowerLineStatus.Online ? "AC connected" : "Status unavailable");
            int currentPower = (int)line;
            if (battery && settings.Power && powerState >= 0 && powerState != currentPower && line != Forms.PowerLineStatus.Unknown)
                Alert((line == Forms.PowerLineStatus.Online ? "Power connected" : "On battery") + "  ·  " + percent + "%", 4);
            powerState = currentPower;
        }

        void ReadOutputVolume(DateTime now)
        {
            try
            {
                bool wasMuted = muted;
                var reading = AudioVolume.Use(endpoint => {
                    float level;
                    endpoint.GetMasterVolumeLevelScalar(out level);
                    endpoint.GetMute(out muted);
                    return (int)Math.Round(level * 100);
                });
                bool changed = volumeState >= 0 && (reading != volumeState || muted != wasMuted);
                volumeState = reading;
                syncingControls = true;
                if (pendingVolume == null && !volume.IsMouseCaptureWithin) volume.Value = reading;
                syncingControls = false;
                volume.IsEnabled = mute.IsEnabled = true;
                mute.Content = muted ? "Unmute" : "Mute";
                ProcessVolumeLevel(reading, changed, now);
            }
            catch (COMException) { volume.IsEnabled = mute.IsEnabled = false; volumeState = -1; }
            volumeLabel.Text = volumeState < 0 ? "Audio unavailable" : (muted ? "Muted" : "Volume");
            SyncLyricsVolume();
        }

        void ApplyVolume()
        {
            if (!pendingVolume.HasValue) return;
            float requested = pendingVolume.Value;
            pendingVolume = null;
            try { AudioVolume.Use(endpoint => { endpoint.SetMasterVolumeLevelScalar(requested, IntPtr.Zero); return true; }); }
            catch (COMException) { status.Text = "Windows audio output is unavailable."; }
        }

        void ToggleMute()
        {
            try
            {
                AudioVolume.Use(endpoint => { endpoint.SetMute(!muted, IntPtr.Zero); return true; });
                ReadOutputVolume(DateTime.UtcNow);
                Render();
            }
            catch (COMException) { status.Text = "Windows audio output is unavailable."; }
        }

        void StartTimer()
        {
            var duration = SelectedTimerDuration();
            if (duration == TimeSpan.Zero)
            {
                timerStatus.Text = "Choose at least one second.";
                return;
            }
            timerStatus.Text = "";
            CurrentTimerName = "Timer";
            CancelTimerCompletion();
            countdown.Start(duration);
            Render();
        }

        void CancelCountdown()
        {
            countdown.Clear();
            CancelTimerCompletion();
            Render();
        }

        void Alert(string message, double seconds)
        {
            alert = message;
            alertUntil = DateTime.UtcNow.AddSeconds(seconds);
        }

        static string TimeLabel(TimeSpan time, bool countdownDisplay)
        {
            int seconds = (int)(countdownDisplay ? Math.Ceiling(time.TotalSeconds) : Math.Floor(time.TotalSeconds));
            return (seconds / 60) + ":" + (seconds % 60).ToString("00");
        }

        void Render()
        {
            var song = track == null ? "" : (String.IsNullOrWhiteSpace(track.Title) ? "Now playing" : track.Title);
            var showAlert = DateTime.UtcNow < alertUntil;
            bool hasMedia = track != null;
            header.Cursor = hasMedia ? Cursors.Hand : Cursors.Arrow;
            bool playbackStopped = compactActive && (!hasMedia || !track.Playing);
            compactActive = hasMedia && track.Playing;
            if (!hasMedia || compactActive || minimizedMediaIdentity != track.Identity) minimizedMediaIdentity = null;
            bool showCompactMedia = hasMedia && minimizedMediaIdentity == null;
            bool split = showCompactMedia && countdown.Active;
            bool showMusicPill = showCompactMedia || !countdown.Active || showAlert;
            double musicWidth = showCompactMedia ? CompactMediaWidth : showAlert ? 194 : IdleWidth;
            double badgeWidth = split ? TimerBadgeWidth : TimerSoloWidth;
            double badgeGap = countdown.Active && showMusicPill ? ActivityGap : 0;
            double nextCompactWidth = (showMusicPill ? musicWidth : 0) + (countdown.Active ? badgeWidth + badgeGap : 0);
            if (!expanded && !showingPlayer && !showingTimer && !bluetoothShown && !levelBannerShown && currentCompletion == null
                && Math.Abs(nextCompactWidth - compactWidth) > .5) PrepareIslandTransition();
            compactCover.Visibility = compactBars.Visibility = showCompactMedia ? Visibility.Visible : Visibility.Collapsed;
            compactBars.Paused = playerBars.Paused = hasMedia && !compactActive;
            headline.Text = showCompactMedia ? "" : showAlert ? alert : "";
            musicPill.Width = musicWidth;
            musicPill.Visibility = showMusicPill ? Visibility.Visible : Visibility.Collapsed;
            timerBadge.Visibility = countdown.Active ? Visibility.Visible : Visibility.Collapsed;
            timerBadge.Width = badgeWidth;
            timerBadge.Margin = new Thickness(badgeGap, 0, 0, 0);
            compactTimerText.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
            compactWidth = nextCompactWidth;
            RenderTimer();
            if (showingPlayer && ((!lyricsOpen && playbackStopped) || track == null)) DismissPanel();
            if (!expanded && !showingPlayer && !showingTimer)
            {
                shell.Background = Brushes.Transparent;
                ResizeIsland(compactWidth);
            }
            if (!testing)
            {
                bool meterVisible = compactActive && (compactBars.IsVisible || playerBars.IsVisible || lyricsBars.IsVisible
                    || (levelBannerShown && levelBarsBubble.IsVisible));
                if (meterVisible && spectrumCapture == null)
                {
                    spectrumCapture = new AudioSpectrumCapture();
                    CompositionTarget.Rendering += AnimateAudioBars;
                }
                else if (!meterVisible) StopAudioMeter();
            }
            var artwork = track == null ? null : track.Artwork;
            if (artwork != visualizerArtwork)
            {
                visualizerArtwork = artwork;
                var playerPalette = ArtworkPalette.ForPlayerWave(artwork, SpectrumAnalyzer.BandCount);
                compactBars.SetPalette(playerPalette);
                playerBars.SetPalette(playerPalette);
                levelBars.SetPalette(playerPalette);
                lyricsBars.SetPalette(ArtworkPalette.For(artwork, SpectrumAnalyzer.DetailedBandCount));
                ApplyLyricsPalette(ArtworkPalette.For(artwork, SpectrumAnalyzer.BandCount), artwork);
            }
            SetCover(compactCover, compactGlyph, track);
            SetCover(playerCover, playerGlyph, track);
            RenderLevelActivities();
            timerLabel.Text = countdown.Active ? CurrentTimerName + (countdown.Running ? "" : " · Paused") : "Timer ready";
            ((TextBlock)pauseTimer.Content).Text = countdown.Running ? "Pause" : "Resume";
            pauseTimer.IsEnabled = clearTimer.IsEnabled = countdown.Active;
            mediaTitle.Text = track == null ? (!settings.Media ? "Media disabled" : mediaError == "" ? "No media playing" : mediaError) : song;
            mediaArtist.Text = track == null ? "" : track.Artist;
            previous.IsEnabled = track != null && track.CanPrevious;
            next.IsEnabled = track != null && track.CanNext;
            toggle.IsEnabled = track != null;
            if (mediaTogglePlaying != compactActive)
            {
                mediaTogglePlaying = compactActive;
                toggle.Content = ActivityIcon(compactActive ? PlayerPauseGlyph : PlayerPlayGlyph, Brushes.White, true, 32);
            }
            UpdatePlaybackSlider(seek, mediaElapsed, mediaRemaining);
            UpdateLyrics();
        }

        void UpdatePlaybackSlider(Slider slider, TextBlock elapsed, TextBlock remaining)
        {
            slider.IsEnabled = track != null && track.CanSeek;
            if (!slider.IsMouseCaptureWithin)
            {
                slider.Maximum = track == null ? 1 : Math.Max(1, track.Duration);
                slider.Value = track == null ? 0 : track.Position;
            }
            double position = slider.Value;
            elapsed.Text = track == null ? "–" : TimeLabel(TimeSpan.FromSeconds(position), false);
            remaining.Text = track == null || track.Duration <= 0 ? "–"
                : "−" + TimeLabel(TimeSpan.FromSeconds(Math.Max(0, track.Duration - position)), false);
            slider.ToolTip = track == null ? null : elapsed.Text + " / " + TimeLabel(TimeSpan.FromSeconds(track.Duration), false);
        }

        async void LoadSearch()
        {
            if (apps != null || loadingSearch) return;
            loadingSearch = true;
            status.Text = "Loading apps…";
            try { apps = await WindowsDesktop.ListAppsAsync(); status.Text = apps.Count == 0 ? "No installed apps were returned." : ""; FilterSearch(); }
            catch (Exception) { status.Text = "App search is unavailable. Windows Search is still available below."; }
            finally { loadingSearch = false; }
        }

        void FilterSearch()
        {
            if (apps == null) return;
            string term = searchBox.Text.Trim();
            results.ItemsSource = apps.Where(app => app.Name.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .OrderByDescending(app => app.Name.StartsWith(term, StringComparison.CurrentCultureIgnoreCase)).Take(12).ToList();
            if (results.Items.Count > 0) results.SelectedIndex = 0;
            status.Text = results.Items.Count > 0 ? "" : "No matching apps.";
        }

        void LaunchSelected()
        {
            var app = results.SelectedItem as AppEntry;
            if (app == null) return;
            try { WindowsDesktop.LaunchApp(app); Expand(false, page); }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
        }

        void OpenTarget(string target)
        {
            try { WindowsDesktop.Open(target); Expand(false, page); }
            catch (Exception ex) { status.Text = ex.GetBaseException().Message; }
        }

        void OpenShortcut(Forms.Keys key)
        {
            Expand(false, page);
            WindowsDesktop.Shortcut(key);
        }

        internal Size TestLayout(string target, string image)
        {
            if (target == "Idle")
            {
                PlayerClick(false);
                PlayerClick(true);
                bool handled = false;
                var mouseActivate = OnMessage(IntPtr.Zero, 0x0021, IntPtr.Zero, new IntPtr(0x02010001), ref handled);
                if (expanded || showingPlayer || !handled || mouseActivate.ToInt32() != 4)
                    throw new InvalidOperationException("A left click opened or activated the idle Island.");
                handled = false;
                OnMessage(IntPtr.Zero, 0x0021, IntPtr.Zero, new IntPtr(0x02040001), ref handled);
                ToggleTools();
                if (handled || !expanded || !IsToolsPage(page))
                    throw new InvalidOperationException("The idle Island could not open its right-click tools.");
                Expand(false, page);
            }
            else if (target == "Lyrics")
            {
                track = new MediaState { Title = "City Lights", Artist = "Sample track", Playing = true,
                    CanPrevious = true, CanNext = true, CanSeek = true, Position = 18,
                    Duration = 135, Identity = "lyrics-test", Artwork = SampleDarkArtwork() };
                Render();
                ShowPlayer(true, true);
                var document = LyricsDocument.Parse("[offset:500]\n[00:04.20]A light in every window\n"
                    + "[00:10.00][01:00.00]The city settles in\n[00:17.50]Footsteps fade around the corner\n"
                    + "[00:24.00]I watch the evening change\n[00:36.00]A quiet train rolls by\n"
                    + "[00:39.00]The crossing lights blink out\n[00:42.00]A bicycle turns down the lane\n"
                    + "[00:46.00]The river catches the last of the light");
                SetLyrics(document, "");
                if (document.Lines.Count != 9 || document.CurrentLine(4.5) != -1 || document.CurrentLine(4.71) != 0
                    || activeLyric != 2 || lyricsVisual.Width != lyricsVisual.Height || lyricsVisual.Background != null)
                    throw new InvalidOperationException("The lyrics view did not parse or highlight timed lines.");
                var backdrop = lyricsArtworkLayer.Background as ImageBrush;
                if (backdrop == null || backdrop.ImageSource != track.Artwork || !(lyricsArtworkLayer.Effect is System.Windows.Media.Effects.BlurEffect))
                    throw new InvalidOperationException("The lyrics panel is missing its blurred album artwork.");
                track.Position = 31;
                Render();
                if (activeLyric != 3 || !lyricsSeek.IsEnabled || lyricsSeek.Value != 31
                    || lyricsElapsed.Text != "0:31" || lyricsRemaining.Text != "−1:44")
                    throw new InvalidOperationException("Seeking did not update the lyrics timeline.");
                var buttons = new[] { lyricsPrevious, lyricsPlay, lyricsNext, lyricsMute };
                if (buttons.Any(button => button.Background != Brushes.Transparent || button.Template.Triggers.Count != 0))
                    throw new InvalidOperationException("The lyrics playback icons have a visible button surface.");
                volumeState = 64;
                SyncLyricsVolume();
                if (!lyricsVolume.IsEnabled || lyricsVolume.Value != 64 || pendingVolume.HasValue)
                    throw new InvalidOperationException("Windows volume did not synchronize to the lyrics slider.");
                lyricsVolume.Value = 40;
                if (pendingVolume != .4f)
                    throw new InvalidOperationException("The lyrics volume slider did not queue a Windows volume change.");
                pendingVolume = null;
                SyncLyricsVolume();
                track.Position = 18;
                Render();
                long pauseAt = Stopwatch.GetTimestamp();
                lyricScrollByUser = false;
                lyricScrollFrame = pauseAt;
                track.SetPlayback(false, 18, pauseAt);
                requestedPlayback = track;
                requestedPlaybackUntil = pauseAt + 2 * Stopwatch.Frequency;
                var stale = new MediaState { Identity = track.Identity, Playing = true, Position = 22, Duration = 135 };
                ReconcileRequestedPlayback(stale, pauseAt + Stopwatch.Frequency);
                Render();
                if (stale.Playing || stale.Position != 18 || lyricsShowingPause || lyricScrollFrame != 0
                    || ((System.Windows.Shapes.Path)lyricsPlay.Content).Data.Bounds != Geometry.Parse(PlayGlyph).Bounds)
                    throw new InvalidOperationException("Paused media did not freeze lyrics and show the play triangle.");
                requestedPlayback = null;
                track.SetPlayback(true, 18, Stopwatch.GetTimestamp());
                Render();
                lyricsBars.Advance(new[] { .24, .34, .47, .69, .56, .64, .83, .55, .67, .50, .39, .57, .46, .33, .20 }, .1);
            }
            else if (target == "Compact" || target == "Paused" || target == "Player" || target == "Dual Activity")
            {
                track = new MediaState { Title = "Passing Lights", Artist = "Sample media session", Playing = true,
                    Artwork = SampleDarkArtwork(), Duration = 210, Position = 63,
                    CanPrevious = true, CanNext = true, CanSeek = true };
                var sampleTrack = track;
                Render();
                var previewBands = new[] { .28, .68, .85, .44, .73, .36 };
                compactBars.Advance(previewBands, .1);
                playerBars.Advance(previewBands, .1);
                PreviewPlayer();
                if (!showingPlayer || pinned) throw new InvalidOperationException("Hover did not open a temporary player.");
                LeavePlayer();
                if (showingPlayer) throw new InvalidOperationException("Leaving did not collapse the preview.");
                PreviewPlayer();
                PlayerClick(false);
                LeavePlayer();
                if (!showingPlayer || !pinned) throw new InvalidOperationException("Click did not pin the player.");
                PlayerClick(true);
                if (!showingPlayer || !pinned) throw new InvalidOperationException("Double-click hid playing media.");
                track.Playing = false;
                Render();
                if (showingPlayer || pinned || compactWidth != CompactMediaWidth || compactCover.Visibility != Visibility.Visible
                    || !(compactCover.Background is ImageBrush) || !compactBars.Paused || !playerBars.Paused)
                    throw new InvalidOperationException("Pausing did not keep the compact artwork and steady visualizer.");
                suppressHover = false;
                PreviewPlayer();
                if (!showingPlayer || pinned) throw new InvalidOperationException("Hover did not show the paused session.");
                PlayerClick(false);
                PlayerClick(true);
                Render();
                if (showingPlayer || pinned || compactWidth != IdleWidth || compactCover.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Double-click did not restore the plain idle pill.");
                suppressHover = false;
                PreviewPlayer();
                if (!showingPlayer) throw new InvalidOperationException("Hover did not reopen minimized paused media.");
                LeavePlayer();
                track.Playing = true;
                Render();
                if (compactWidth != CompactMediaWidth || compactBars.Paused)
                    throw new InvalidOperationException("Playback did not restore the compact media display after minimization.");
                track = null;
                suppressHover = false;
                Render();
                PreviewPlayer();
                if (showingPlayer || compactBars.Visibility != Visibility.Collapsed || compactWidth != IdleWidth)
                    throw new InvalidOperationException("Closed media did not clear the compact preview.");
                track = sampleTrack;
                track.Playing = target != "Paused";
                Render();
                compactBars.Advance(previewBands, .1);
                playerBars.Advance(previewBands, .1);
                if (target == "Player")
                {
                    ShowPlayer(true);
                    var controls = player.Children.OfType<Grid>().Single().Children.Cast<Button>();
                    if (controls.Count() != 5 || controls.Any(button => button.Template.Triggers.Count != 0 || button.FocusVisualStyle != null))
                        throw new InvalidOperationException("The player buttons must have stable colors and no focus outline.");
                    if (!controls.Contains(lyricsButton) || controls.Any(button => {
                        var icon = button.Content as System.Windows.Shapes.Path;
                        return button.Background != Brushes.Black || icon == null
                            || (icon.Fill != Brushes.White && icon.Stroke != Brushes.White);
                    })) throw new InvalidOperationException("The regular player is missing white icons or the lyrics control.");
                }
                if (target == "Dual Activity")
                {
                    countdown.Start(TimeSpan.FromSeconds(84));
                    Render();
                    if (timerBadge.Visibility != Visibility.Visible || musicPill.Visibility != Visibility.Visible
                        || compactWidth != CompactMediaWidth + TimerBadgeWidth + ActivityGap)
                        throw new InvalidOperationException("Timer and media did not share the collapsed view.");
                }
            }
            else if (target == "Timer Peek" || target == "Timer Detail")
            {
                CurrentTimerName = "Coffee";
                countdown.Start(TimeSpan.FromSeconds(53));
                Render();
                ShowTimer(false);
                if (!showingTimer || timerDetailsOpen) throw new InvalidOperationException("Timer hover did not open the preview.");
                LeavePlayer();
                if (showingTimer) throw new InvalidOperationException("Timer preview did not close when the pointer left.");
                ShowTimer(true);
                LeavePlayer();
                if (!showingTimer || !timerDetailsOpen) throw new InvalidOperationException("Pinned timer did not stay open.");
                if (target == "Timer Peek") ShowTimer(false);
            }
            else if (target == "Brightness Level" || target == "Volume Level")
            {
                bool brightness = target == "Brightness Level";
                if (!brightness)
                {
                    track = new MediaState { Title = "Sample song", Playing = true, Artwork = SampleDarkArtwork() };
                    countdown.Start(TimeSpan.FromMinutes(1));
                    Render();
                    ShowPlayer(true);
                }
                var now = DateTime.UtcNow;
                var kind = brightness ? LevelKind.Brightness : LevelKind.Volume;
                ShowLevelBanner(kind, 67, now);
                ExpireLevelBanner(now.AddMilliseconds(1999));
                if (!levelBannerShown || levelRail.Level != .67 || shell.Visibility != Visibility.Collapsed
                    || levelCoverBubble.Visibility != (brightness ? Visibility.Collapsed : Visibility.Visible)
                    || levelBarsBubble.Visibility != levelCoverBubble.Visibility || levelTimerBubble.Visibility != levelCoverBubble.Visibility)
                    throw new InvalidOperationException("The level indicator did not preserve its activity bubbles for two seconds.");
                ExpireLevelBanner(now.AddSeconds(2));
                if (levelBannerShown || shell.Visibility != Visibility.Visible || targetWidth != (brightness ? IdleWidth : PlayerWidth)
                    || (showingPlayer == brightness))
                    throw new InvalidOperationException("The level indicator did not restore the previous Island view.");
                ShowLevelBanner(kind, 67, now);
                levelBars.Advance(new[] { .24, .57, .86, .71, .48, .33 }, .1);
            }
            else if (target == "Bluetooth")
            {
                var now = DateTime.UtcNow;
                var device = new BluetoothAccessory { Id = "sample", Name = "Wireless Earbuds", Battery = 84 };
                ShowBluetoothBanner(device, now);
                RenderBluetooth(now.AddMilliseconds(2999));
                if (!bluetoothShown || bluetoothBattery.Text != "84%") throw new InvalidOperationException("Bluetooth banner did not retain its battery display.");
                RenderBluetooth(now.AddSeconds(3));
                if (bluetoothShown || shell.Visibility != Visibility.Visible || targetWidth != compactWidth)
                    throw new InvalidOperationException("Bluetooth banner did not restore the preceding island view.");
                ShowBluetoothBanner(device, now);
            }
            else if (target == "Timer Running")
            {
                Expand(true, "Timer");
                timerHours.SetValueDirect(23);
                timerHours.Advance(1);
                timerMinutes.SetValueDirect(0);
                timerMinutes.Advance(-1);
                timerSeconds.SetValueDirect(59);
                timerSeconds.Advance(1);
                if (timerHours.Value != 23 || timerMinutes.Value != 59 || timerSeconds.Value != 0)
                    throw new InvalidOperationException("Timer wheel endpoints or wrapping failed.");
                timerHours.SetValueDirect(2);
                timerMinutes.SetValueDirect(37);
                timerSeconds.SetValueDirect(8);
                StartTimer();
                if (!countdown.Running || countdown.Duration != new TimeSpan(2, 37, 8) || TimerText() != "2:37:08"
                    || timerPicker.Visibility != Visibility.Collapsed || timerTabDetails.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Start did not use all three timer wheels.");
                Expand(true, "Alarms");
                if (timerPane.Visibility != Visibility.Collapsed || alarmPane.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Alarms did not remain separate from the running timer.");
                Expand(true, "Timer");
            }
            else if (target == "Alarm Editor")
            {
                Expand(true, "Alarms");
                OpenAlarmEditor(new IslandAlarm { DueUtc = DateTime.UtcNow.AddHours(1), ScheduledMinutes = 12 * 60 + 15,
                    RepeatDays = (1 << (int)DayOfWeek.Monday) | (1 << (int)DayOfWeek.Friday), Label = "Alarm" });
                if (AlarmWheelMinutes() != 735 || alarmEditor.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Editing a saved alarm did not restore its time.");
                SetAlarmWheels(15);
                if (AlarmWheelMinutes() != 15 || alarmPeriod.Value != 0 || alarmHours.Value != 11)
                    throw new InvalidOperationException("The alarm editor did not convert midnight to 12 AM.");
                SetAlarmWheels(735);
                SaveAlarmEditor();
                var savedAlarm = alarms.Single();
                if (savedAlarm.ScheduledMinutes != 735 || savedAlarm.RepeatDays != 34)
                    throw new InvalidOperationException("The alarm editor did not retain selected weekdays.");
                OpenAlarmEditor(savedAlarm);
            }
            else if (target == "Timer Complete" || target == "Alarm Ringing")
            {
                Expand(true, "Notes");
                TimeSpan? repeat = target == "Timer Complete" ? (TimeSpan?)TimeSpan.FromSeconds(91) : null;
                string label = repeat.HasValue ? "Timer" : "Morning alarm";
                EnqueueCompletion(label, repeat);
                if (completionBanner.Visibility != Visibility.Visible || shell.Visibility != Visibility.Collapsed
                    || (repeatTimerButton.Visibility == Visibility.Visible) != repeat.HasValue)
                    throw new InvalidOperationException("The completion banner did not show the correct actions.");
                if (repeat.HasValue)
                {
                    EnqueueCompletion("Scheduled alarm", null);
                    if (currentCompletion.RepeatDuration.HasValue || repeatTimerButton.Visibility != Visibility.Collapsed)
                        throw new InvalidOperationException("A scheduled alarm did not take priority over an open timer alert.");
                    DismissCompletion();
                    if (currentCompletion == null || currentCompletion.RepeatDuration != repeat || !currentCompletion.Silent)
                        throw new InvalidOperationException("The interrupted timer did not retain its repeat action without replaying audio.");
                    RepeatCompletedTimer();
                    if (!countdown.Running || countdown.Duration != repeat.Value)
                        throw new InvalidOperationException("Repeat did not start the same timer duration.");
                    countdown.Clear();
                }
                else DismissCompletion();
                if (currentCompletion != null || shell.Visibility != Visibility.Visible || page != "Notes" || !expanded)
                    throw new InvalidOperationException("Dismissing the completion banner did not restore the previous view.");
                EnqueueCompletion(label, repeat);
            }
            else if (target == "Note Editor")
            {
                SeedNotesPreview();
                Expand(true, "Notes");
                int originalCount = notes.Count;
                OpenNote(new IslandNote());
                noteEditor.Text = "Ideas\nWrite down the decisions from the call";
                notesReadFailed = true;
                SaveNoteAndReturn();
                if (openNote == null || notesEditorView.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("An unsuccessful save closed the note editor.");
                notesReadFailed = false;
                SaveNoteAndReturn();
                if (openNote != null || notesEditorView.Visibility != Visibility.Collapsed || notesListFrame.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("A successful save did not return to the notes list.");
                if (notes.Count != originalCount + 1 || notesRows.Children.Count != notes.Count)
                    throw new InvalidOperationException("Creating a note did not add it to the notes list.");
                OpenNote(notes.Last());
                if (noteEditor.Text != "Ideas\nWrite down the decisions from the call")
                    throw new InvalidOperationException("Opening a note did not restore its content.");
            }
            else if (IsToolsPage(target))
            {
                ToggleTools();
                if (!expanded || page != "Timer") throw new InvalidOperationException("Right-click tools did not open on Timer.");
                ToggleTools();
                if (expanded) throw new InvalidOperationException("Right-click tools did not close.");
                SeedToolsPreview();
                Expand(true, target);
                if (target == "Clipboard" && (clipboardItems.Orientation != Orientation.Horizontal
                    || clipboardItems.Children.Count != 5
                    || clipboardItems.Children.Cast<Button>().Any(card => card.Width != card.Height)))
                    throw new InvalidOperationException("The clipboard should display five square cards in a horizontal row.");
                if (target == "Clipboard")
                {
                    var footerButtons = clipboardPane.Children.OfType<DockPanel>().Single().Children.OfType<Button>().ToArray();
                    if (footerButtons.Length != 2 || footerButtons.Any(button => button.Template != RoundControlSkin
                        || button.Background != NeutralButtonFill || button.Height != 43))
                        throw new InvalidOperationException("The clipboard actions do not use the dark pill style.");
                }
                if (target == "Alarms")
                {
                    CloseAlarmEditor();
                    for (int i = 0; i < 5; i++)
                        alarms.Add(new IslandAlarm { Label = "Example alarm " + (i + 1), DueUtc = DateTime.UtcNow.AddHours(i + 3) });
                    RefreshAlarms();
                    if (alarmItems.Children.Count != 6 || !alarmListPanel.Children.OfType<IslandListScrollViewer>().Any())
                        throw new InvalidOperationException("The alarm list did not use the narrow dark scrollbar.");
                }
                if (target == "Notes")
                {
                    if (notesPane.Width != notesPane.Height || notesRows.Children.Count != 5
                        || addNote.Template != RoundControlSkin || addNote.Background != NeutralButtonFill || addNote.Width != addNote.Height)
                        throw new InvalidOperationException("The square notes panel did not show the list.");
                    var existingNotes = notes.ToArray();
                    notes.Add(new IslandNote { Text = "Delete this sample", ModifiedUtc = DateTime.UtcNow.AddSeconds(1) });
                    RefreshNotesList();
                    var row = (DockPanel)((Border)notesRows.Children[0]).Child;
                    var delete = (Button)row.Children[0];
                    if (DockPanel.GetDock(delete) != Dock.Right) throw new InvalidOperationException("The delete icon was not on the right.");
                    delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!notes.SequenceEqual(existingNotes) || openNote != null || notesRows.Children.Count != existingNotes.Length)
                        throw new InvalidOperationException("The row delete button did not remove only its own note.");
                    notes.Add(new IslandNote { Text = "Older note\nStill available below the fifth row", ModifiedUtc = DateTime.UtcNow.AddDays(-12) });
                    notes.Add(new IslandNote { Text = "Another older note", ModifiedUtc = DateTime.UtcNow.AddDays(-15) });
                    RefreshNotesList();
                }
                if (target == "Music")
                {
                    if (player.Parent != musicTabHost || player.Visibility != Visibility.Visible || !expanded || showingPlayer)
                        throw new InvalidOperationException("The Music tab did not host the shared player.");
                    DismissPanel();
                    ShowPlayer(false);
                    if (player.Parent != floatingPlayerHost || !showingPlayer)
                        throw new InvalidOperationException("The floating player did not reopen after leaving Music.");
                    Expand(true, "Music");
                    track = new MediaState { Title = "Passing Lights", Artist = "Sample media session", Playing = true,
                        Duration = 210, Position = 63, CanPrevious = true, CanNext = true, CanSeek = true,
                        Artwork = SampleDarkArtwork() };
                    Render();
                    playerBars.Advance(new[] { .35, .56, .83, .36, .66, .31 }, .1);
                }
                if (target == "Timer")
                {
                    timerHours.SetValueDirect(9);
                    timerMinutes.SetValueDirect(37);
                }
            }
            else if (target != "Idle") Expand(true, target);
            overlayRoot.Width = targetWidth;
            overlayRoot.Measure(new Size(targetWidth, Double.PositiveInfinity));
            overlayRoot.Arrange(new Rect(overlayRoot.DesiredSize));
            if (target == "Notes")
            {
                double frameTop = notesListFrame.TranslatePoint(new Point(), notesPane).Y;
                double buttonBottom = addNote.TranslatePoint(new Point(0, addNote.ActualHeight), notesPane).Y;
                double headingBottom = notesHeading.TranslatePoint(new Point(0, notesHeading.ActualHeight), notesPane).Y;
                if (Math.Max(buttonBottom, headingBottom) >= frameTop)
                    throw new InvalidOperationException("The Notes header must sit above the saved notes border.");
                if (Math.Abs(notesList.ActualHeight - NotesVisibleRows * NotesRowHeight) > 1
                    || Math.Abs(notesRows.ActualHeight - 7 * NotesRowHeight) > 1 || notesList.CanContentScroll)
                    throw new InvalidOperationException("The Notes list did not keep five visible rows and scroll to the older notes.");
            }
            if (target == "Lyrics")
            {
                if (overlayRoot.DesiredSize.Width < 610 * 1.25 || lyricsScroll.ActualHeight < 285)
                    throw new InvalidOperationException("The lyrics panel did not retain its wider layout and taller viewport.");
                double visualCenter = lyricsVisual.TranslatePoint(new Point(lyricsVisual.ActualWidth / 2, 0), overlayRoot).X;
                double seekCenter = lyricsSeek.TranslatePoint(new Point(lyricsSeek.ActualWidth / 2, 0), overlayRoot).X;
                double playCenter = lyricsPlay.TranslatePoint(new Point(lyricsPlay.ActualWidth / 2, 0), overlayRoot).X;
                if (lyricsSeek.ActualWidth < 220 || Math.Abs(visualCenter - seekCenter) > 1
                    || Math.Abs(visualCenter - playCenter) > 1)
                    throw new InvalidOperationException("The visualizer is not centered over the wider playback controls.");
                double controlEdge = lyricsSeek.TranslatePoint(new Point(lyricsSeek.ActualWidth, 0), overlayRoot).X;
                double lyricsEdge = lyricsScroll.TranslatePoint(new Point(), overlayRoot).X;
                if (lyricsEdge - controlEdge < 48)
                    throw new InvalidOperationException("The lyrics are too close to the playback controls.");
                ScrollLyricsBy(72);
                long resumeAt = lyricFollowAfter;
                AdvanceLyricMotion(resumeAt - 1);
                if (lyricFollowAfter == 0) throw new InvalidOperationException("Lyrics followed playback during manual scrolling.");
                AdvanceLyricMotion(resumeAt);
                if (lyricFollowAfter != 0) throw new InvalidOperationException("Lyrics did not resume following playback.");
                lyricsScroll.ScrollToTop();
            }
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(overlayRoot.DesiredSize.Width),
                (int)Math.Ceiling(overlayRoot.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(overlayRoot);
            if (target == "Lyrics")
            {
                var clickPoint = lyricsPlay.TranslatePoint(new Point(5, lyricsPlay.ActualHeight / 2), overlayRoot);
                var hitTest = VisualTreeHelper.HitTest(overlayRoot, clickPoint);
                DependencyObject hit = hitTest == null ? null : hitTest.VisualHit;
                while (hit != null && hit != lyricsPlay) hit = VisualTreeHelper.GetParent(hit);
                if (hit != lyricsPlay || !lyricsPlay.IsEnabled)
                    throw new InvalidOperationException("The transparent lyrics play/pause button does not accept clicks.");
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(image)) encoder.Save(stream);
            var finalSize = overlayRoot.DesiredSize;
            if (target == "Lyrics")
            {
                overlayRoot.Height = finalSize.Height;
                islandViewport.Width = 250;
                islandViewport.Height = 100;
                islandViewport.Measure(finalSize);
                islandViewport.Arrange(new Rect(finalSize));
                double center = overlayRoot.TranslatePoint(new Point(overlayRoot.ActualWidth / 2, 0), islandViewport).X;
                if (Math.Abs(overlayRoot.ActualWidth - finalSize.Width) > 1 || Math.Abs(overlayRoot.ActualHeight - finalSize.Height) > 1
                    || Math.Abs(center - islandViewport.ActualWidth / 2) > 1)
                    throw new InvalidOperationException("The player was resized or moved off center inside the animation viewport.");
            }
            return finalSize;
        }

        internal void OpenInitialPage()
        {
            Dispatcher.BeginInvoke(new Action(() => Summon("Live")), DispatcherPriority.ApplicationIdle);
        }

        internal static BitmapSource SampleDarkArtwork()
        {
            const int side = 32;
            var bytes = new byte[side * side * 4];
            for (int i = 0; i < bytes.Length; i += 4)
            {
                bool warm = (i / 4 % side) + (i / 4 / side) < side;
                bytes[i] = warm ? (byte)10 : (byte)48;
                bytes[i + 1] = warm ? (byte)16 : (byte)33;
                bytes[i + 2] = warm ? (byte)58 : (byte)4;
                bytes[i + 3] = 255;
            }
            return BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, bytes, side * 4);
        }

        internal void Start()
        {
            var now = DateTime.UtcNow;
            fastDockCheckUntil = now.AddSeconds(30);
            CheckDock(now);
            new WindowInteropHelper(this).EnsureHandle();
            UpdateVisibility();
        }
    }

    static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--self-test") return SelfTest(args[1]);
            if (args.Length == 2 && args[0] == "--desktop-test") return DesktopTest(args[1]).GetAwaiter().GetResult();
            if (args.Length == 1 && args[0] == "--migrate-startup")
            {
                try { IslandStartup.MigrateLegacy(); return 0; }
                catch (Exception) { return 1; }
            }
            try
            {
                bool first;
                string instanceId;
                using (var hash = System.Security.Cryptography.SHA256.Create())
                    instanceId = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Forms.Application.StartupPath.ToUpperInvariant())));
                using (var singleton = new Mutex(true, @"Local\MyDockDynamicIsland.SingleInstance." + instanceId, out first))
                using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MyDockDynamicIsland.Show." + instanceId))
                {
                    var background = args.Contains("--follow-dock") || args.Contains("--quiet");
                    if (!first) { if (!background) signal.Set(); return 0; }
                    var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                    var window = new IslandWindow(IslandSettings.Load(IslandSettings.FilePath), signal, false);
                    app.MainWindow = window;
                    window.Start();
                    if (!background) window.OpenInitialPage();
                    return app.Run();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "MyDock Dynamic Island", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        static int SelfTest(string path)
        {
            var report = new List<string>();
            try
            {
                var saved = path + ".ini";
                new IslandSettings { Media = false, Offset = 39 }.Save(saved);
                if (IslandSettings.Load(saved).Media || IslandSettings.Load(saved).Offset != 39)
                    throw new InvalidOperationException("Settings round trip failed.");
                new IslandSettings { Media = true, Offset = 20 }.Save(saved);
                if (IslandSettings.Load(saved).Offset != 20) throw new InvalidOperationException("Settings overwrite failed.");
                File.Delete(saved);
                report.Add("Settings round trip and atomic replacement passed.");
                var timer = new Countdown();
                timer.Start(TimeSpan.FromMilliseconds(150));
                timer.Toggle();
                var remaining = timer.Remaining;
                Thread.Sleep(20);
                if (timer.Remaining != remaining) throw new InvalidOperationException("Pause failed.");
                timer.Toggle();
                Thread.Sleep(200);
                if (!timer.FinishIfDue() || timer.FinishIfDue()) throw new InvalidOperationException("Timer completion failed.");
                timer.Start(TimeSpan.FromMinutes(1));
                timer.Clear();
                if (timer.Active || timer.Running) throw new InvalidOperationException("Cancel failed.");
                report.Add("Timer start, pause, resume, completion and cancel passed.");
                var display = new System.Drawing.Rectangle(-1920, 0, 1920, 1080);
                if (!WindowsDesktop.CoversDisplay(display, display)
                    || !WindowsDesktop.CoversDisplay(new System.Drawing.Rectangle(-1918, 1, 1918, 1078), display)
                    || WindowsDesktop.CoversDisplay(new System.Drawing.Rectangle(-1920, 0, 1920, 1040), display)
                    || WindowsDesktop.CoversDisplay(new System.Drawing.Rectangle(0, 0, 1920, 1080), display)
                    || !WindowsDesktop.IsNormalMaximized(true, 0x15070000)
                    || WindowsDesktop.IsNormalMaximized(true, 0x11030000)
                    || WindowsDesktop.IsNormalMaximized(false, 0x10CF0000))
                    throw new InvalidOperationException("Full-screen display bounds check failed.");
                report.Add("Full-screen bounds and maximized custom-title-bar checks passed.");
                var dockFolder = Path.GetFullPath(Path.Combine(Forms.Application.StartupPath, ".."));
                if (!DockSession.IsInstalledDock(dockFolder, Path.Combine(dockFolder, "Dock_64.exe"))
                    || !DockSession.IsInstalledDock(dockFolder, Path.Combine(dockFolder, "Dock_64.original.exe"))
                    || !DockSession.IsInstalledDock(dockFolder, Path.Combine(dockFolder, "dock.exe"))
                    || DockSession.IsInstalledDock(dockFolder, Path.Combine(dockFolder, "other", "Dock_64.exe"))
                    || DockSession.IsInstalledDock(dockFolder, Path.Combine(dockFolder, "Mydock.exe")))
                    throw new InvalidOperationException("Dock installation matching failed.");
                report.Add("Dock process matching passed for this installation and excludes other copies and helpers.");
                RunToolsSelfTest(path, report);
                var artworkColors = ArtworkPalette.For(IslandWindow.SampleDarkArtwork(), 5);
                if (artworkColors.Distinct().Count() < 3 || artworkColors.Any(color =>
                    .2126 * color.R + .7152 * color.G + .0722 * color.B < 160))
                    throw new InvalidOperationException("Dark artwork did not produce a bright mixed palette.");
                var posterColors = ArtworkPalette.ForPlayerWave(IslandWindow.SampleDarkArtwork(), SpectrumAnalyzer.BandCount);
                if (posterColors.Length != 6 || !posterColors.Any(color => color.R > 170 && color.R > 2 * color.G)
                    || !posterColors.Any(color => color.B > 170 && color.G > .63 * color.B && color.G < .74 * color.B && color.R < .15 * color.B))
                    throw new InvalidOperationException("The player visualizers did not retain both dominant poster hues.");
                report.Add("Dark artwork produces a bright, mixed visualizer palette.");
                TestAudioSpectrum(report);
                var connectionHistory = new BluetoothConnections();
                var accessory = new BluetoothAccessory { Id = "one", Name = "AirPods", Battery = 84 };
                if (connectionHistory.Update(new[] { accessory }).Count != 0
                    || connectionHistory.Update(new BluetoothAccessory[0]).Count != 0
                    || connectionHistory.Update(new[] { accessory, accessory }).Count != 1
                    || !accessory.Earbuds || BluetoothDevices.BatteryPercent(255).HasValue
                    || BluetoothDevices.BatteryPercent((byte)0) != 0
                    || BluetoothDevices.NormalizeAddress("00:11:22:33:44:55") != "001122334455")
                    throw new InvalidOperationException("Bluetooth transition or battery validation failed.");
                report.Add("Bluetooth initial baseline, reconnect, duplicate suppression, and battery validation passed.");
                using (var sound = IslandWindow.LoadCompletionSound())
                {
                    var duration = IslandWindow.ReadAlertDuration(sound.Stream);
                    var sequence = new AlertAudioSequence();
                    if (duration <= TimeSpan.Zero || sequence.Start(true, duration) != AlertAudioAction.Play
                        || sequence.Delay != duration + TimeSpan.FromSeconds(2)
                        || sequence.Advance() != AlertAudioAction.Play || sequence.Delay != duration + TimeSpan.FromSeconds(2)
                        || sequence.Advance() != AlertAudioAction.Play || sequence.Delay.HasValue
                        || sequence.Advance() != AlertAudioAction.None)
                        throw new InvalidOperationException("The timer did not schedule three plays with two-second gaps.");
                    sequence.Start(true, duration);
                    sequence.Cancel();
                    if (sequence.Advance() != AlertAudioAction.None || sequence.Delay.HasValue
                        || sequence.Start(false, duration) != AlertAudioAction.Loop || sequence.Delay != TimeSpan.FromMinutes(5)
                        || sequence.Advance() != AlertAudioAction.Stop || sequence.Delay.HasValue)
                        throw new InvalidOperationException("The alarm loop or playback cancellation check failed.");
                    sequence.Start(false, duration);
                    sequence.Cancel();
                    if (sequence.Advance() != AlertAudioAction.None || sequence.Delay.HasValue)
                        throw new InvalidOperationException("A canceled alarm still had a scheduled audio step.");
                    sound.Stream.Dispose();
                }
                report.Add("The bundled WAV, three timer plays with two-second gaps, five-minute alarm loop, and cancellation passed.");
                bool playing = false;
                var playbackCommands = new List<string>();
                Func<string, Task<bool>> explicitOnly = command => {
                    playbackCommands.Add(command);
                    if (command == "TryTogglePlayPauseAsync") return Task.FromResult(false);
                    playing = command == "TryPlayAsync";
                    return Task.FromResult(true);
                };
                Func<Task<bool>> mediaKey = () => { playbackCommands.Add("MediaKey"); playing = !playing; return Task.FromResult(true); };
                if (!MediaSessions.SetPlaybackAsync(true, () => playing, explicitOnly, mediaKey).GetAwaiter().GetResult() || !playing
                    || !MediaSessions.SetPlaybackAsync(false, () => playing, explicitOnly, mediaKey).GetAwaiter().GetResult() || playing
                    || !playbackCommands.SequenceEqual(new[] { "TryTogglePlayPauseAsync", "TryPlayAsync", "TryTogglePlayPauseAsync", "TryPauseAsync" }))
                    throw new InvalidOperationException("Play/pause did not fall back to the correct command for the current state.");
                if (!MediaSessions.SetPlaybackAsync(true, () => playing, command => Task.FromResult(false), mediaKey).GetAwaiter().GetResult()
                    || !playing || playbackCommands.Last() != "MediaKey")
                    throw new InvalidOperationException("Play/pause did not use the Windows media-key fallback.");
                report.Add("Play/pause state, explicit command fallback and media-key fallback passed.");
                var timedLyrics = LyricsProvider.ReadResponse("{\"message\":{\"header\":{\"status_code\":200},"
                    + "\"body\":{\"subtitle\":{\"subtitle_body\":\"[00:02.00]Sample line\",\"subtitle_copyright\":\"Sample credit\"}}}}", "subtitle");
                var restrictedLyrics = LyricsProvider.ReadResponse("{\"message\":{\"header\":{\"status_code\":200},"
                    + "\"body\":{\"lyrics\":{\"lyrics_body\":\"Sample line\",\"restricted\":1}}}}", "lyrics");
                if (timedLyrics == null || timedLyrics.CurrentLine(2) != 0 || restrictedLyrics != null)
                    throw new InvalidOperationException("The lyrics provider response parser failed.");
                var browserSong = LyricsProvider.SongMatches(new MediaState {
                    Title = "Sample Artist — Sample Track (Official Music Video)", Artist = "Sample Channel", Video = true }).First();
                var webPlayerSong = LyricsProvider.SongMatches(new MediaState {
                    Title = "Sample Track", Artist = "Sample Artist" }).Single();
                if (browserSong.Key != "Sample Track" || browserSong.Value != "Sample Artist" || !browserSong.Equals(webPlayerSong))
                    throw new InvalidOperationException("The lyrics lookup could not match a browser video title to normal song metadata.");
                int publicMatch = LyricsProvider.BestPublicMatch("[{\"id\":1,\"trackName\":\"Sample Track\","
                    + "\"artistName\":\"Different Artist\",\"duration\":215,\"hasSyncedLyrics\":true},"
                    + "{\"id\":2,\"trackName\":\"Sample Track\",\"artistName\":\"Sample Artist & Guest Artist\","
                    + "\"duration\":216,\"hasSyncedLyrics\":true},{\"id\":3,\"trackName\":\"Sample Track\","
                    + "\"artistName\":\"Sample Artist\",\"duration\":265,\"hasSyncedLyrics\":true}]",
                    "Sample Track", "Sample Artist, Guest Artist", "", 215);
                var publicLyrics = LyricsProvider.ReadPublicLyrics("{\"syncedLyrics\":\"[00:02.00]Sample line\",\"plainLyrics\":\"Sample text\"}");
                if (publicMatch != 2 || publicLyrics == null || publicLyrics.CurrentLine(2) != 0)
                    throw new InvalidOperationException("Key-free lyrics lookup could not select or read a timed result.");
                var lyricClock = new MediaState { Position = 1.75, Duration = 4, Playing = true, PositionRate = 1.5,
                    PositionSampledAt = Stopwatch.Frequency };
                if (publicLyrics.CurrentLine(lyricClock.PositionAt(Stopwatch.Frequency * 3 / 2)) != 0
                    || lyricClock.PositionAt(Stopwatch.Frequency * 4) != 4)
                    throw new InvalidOperationException("Lyrics did not use the playing timeline between media updates.");
                lyricClock.Playing = false;
                if (lyricClock.PositionAt(Stopwatch.Frequency * 4) != lyricClock.Position)
                    throw new InvalidOperationException("The lyric clock advanced while playback was paused.");
                double scrollPosition = 0, scrollVelocity = 0;
                IslandWindow.StepScrollMotion(ref scrollPosition, ref scrollVelocity, 56, 16, 1.0 / 60);
                if (scrollPosition <= 0 || scrollPosition > 5 || scrollVelocity <= 0)
                    throw new InvalidOperationException("Lyrics scrolling did not ease into motion.");
                double firstPosition = scrollPosition;
                IslandWindow.StepScrollMotion(ref scrollPosition, ref scrollVelocity, 112, 16, 1.0 / 60);
                if (scrollPosition <= firstPosition || scrollPosition > firstPosition + 10)
                    throw new InvalidOperationException("Repeated scrolling interrupted the glide.");
                for (int frame = 0; frame < 60; frame++)
                    IslandWindow.StepScrollMotion(ref scrollPosition, ref scrollVelocity, 112, 16, 1.0 / 60);
                if (Math.Abs(scrollPosition - 112) > .1 || Math.Abs(scrollVelocity) > .1)
                    throw new InvalidOperationException("Lyrics scrolling did not settle at the requested line.");
                report.Add("Lyrics provider responses, browser matching, track versions and timestamp checks passed.");
                foreach (var page in new[] { "Idle", "Compact", "Paused", "Dual Activity", "Player", "Timer Peek", "Timer Detail", "Bluetooth",
                    "Live", "Search", "Settings", "Clipboard", "Notes", "Note Editor", "Timer", "Timer Running", "Alarms", "Alarm Editor", "Music",
                    "Timer Complete", "Alarm Ringing", "Lyrics", "Brightness Level", "Volume Level" })
                {
                    var window = new IslandWindow(new IslandSettings(), null, true);
                    var size = window.TestLayout(page, path + "." + page + ".png");
                    var compact = page == "Idle" || page == "Compact" || page == "Paused" || page == "Dual Activity";
                    var shortPanel = page == "Timer Peek" || page == "Bluetooth" || page == "Timer Complete" || page == "Alarm Ringing"
                        || page == "Brightness Level" || page == "Volume Level";
                    if (compact ? size.Width < 60 || size.Width > 190 || size.Height > 35
                        : size.Width < 200 || size.Width > (page == "Lyrics" ? 766 : 460)
                            || size.Height < (shortPanel ? 32 : 80) || size.Height > 450)
                        throw new InvalidOperationException(page + " page has unexpected dimensions: " + size);
                    report.Add(page + " layout passed (" + size + ").");
                }
                return 0;
            }
            catch (Exception ex) { report.Add(ex.ToString()); return 1; }
            finally { File.WriteAllLines(path, report, Encoding.UTF8); }
        }

        static void RunToolsSelfTest(string path, List<string> report)
        {
            var history = new ClipboardHistory();
            for (int i = 0; i < 6; i++) history.Add(new ClipboardItem { Text = "Sample " + i });
            history.Add(new ClipboardItem { Text = "Sample 2" });
            if (history.Items.Count != 5 || history.Items[0].Text != "Sample 2" || history.Items[4].Text != "Sample 1")
                throw new InvalidOperationException("Clipboard history ordering, deduplication, or limit failed.");
            history.Clear();
            if (history.Items.Count != 0) throw new InvalidOperationException("Clipboard history clear failed.");
            report.Add("Clipboard order, five-item limit, duplicate handling, and clear passed.");

            DateTime date = new DateTime(2032, 3, 2, 18, 0, 0, DateTimeKind.Utc);
            DateTime alarmTime;
            if (!IslandAlarm.TrySchedule(450, 0, date, TimeZoneInfo.Utc, out alarmTime)
                || alarmTime != new DateTime(2032, 3, 3, 7, 30, 0, DateTimeKind.Utc)
                || !IslandAlarm.TrySchedule(1170, 0, date, TimeZoneInfo.Utc, out alarmTime)
                || alarmTime != new DateTime(2032, 3, 2, 19, 30, 0, DateTimeKind.Utc))
                throw new InvalidOperationException("Alarm time or next-day rollover failed.");
            DateTime invalid;
            if (IslandAlarm.TrySchedule(1455, 0, date, TimeZoneInfo.Utc, out invalid))
                throw new InvalidOperationException("Invalid alarm time accepted.");
            DateTime repeat;
            if (!IslandAlarm.TrySchedule(450, 1 << (int)DayOfWeek.Monday, date, TimeZoneInfo.Utc, out repeat)
                || repeat.DayOfWeek != DayOfWeek.Monday || repeat.TimeOfDay != TimeSpan.FromMinutes(450)
                || repeat <= date)
                throw new InvalidOperationException("The repeat weekday was not scheduled.");

            string notesPath = path + ".notes";
            string notesLibrary = path + ".notes-library";
            string alarmsPath = path + ".alarms";
            try
            {
                const string original = "Saved original note\r\nKeep this line.";
                IslandData.Write(notesPath, original);
                var notes = NotesStore.Read(notesLibrary, notesPath);
                if (notes.Count != 1 || notes[0].Text != original)
                    throw new InvalidOperationException("The previously saved note did not load.");
                notes.Add(new IslandNote { Text = "Second note\nCafé ☕", ModifiedUtc = date });
                NotesStore.Write(notesLibrary, notes);
                NotesStore.Write(notesLibrary, notes);
                var reopened = NotesStore.Read(notesLibrary, notesPath);
                if (reopened.Count != 2 || reopened[0].Text != original || reopened[1].Text != notes[1].Text
                    || reopened[1].ModifiedUtc != date || File.ReadAllText(notesPath) != original)
                    throw new InvalidOperationException("Multiple notes or original note preservation failed.");
                string title, excerpt;
                reopened[1].GetPreview(out title, out excerpt);
                if (title != "Second note" || excerpt != "Café ☕")
                    throw new InvalidOperationException("The note title or preview was incorrect.");
                reopened.RemoveAt(1);
                NotesStore.Write(notesLibrary, reopened);
                var remainingNotes = NotesStore.Read(notesLibrary, notesPath);
                if (remainingNotes.Count != 1 || remainingNotes[0].Text != original)
                    throw new InvalidOperationException("Deleting a note did not persist independently of the other notes.");
                IslandData.Write(alarmsPath, alarmTime.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) + "	"
                    + Convert.ToBase64String(Encoding.UTF8.GetBytes("Old alarm")));
                var legacy = IslandData.ReadAlarms(alarmsPath);
                if (legacy.Count != 1 || legacy[0].DueUtc != alarmTime || legacy[0].RepeatDays != 0)
                    throw new InvalidOperationException("A previously saved alarm did not load.");
                IslandData.WriteAlarms(alarmsPath, new[] { new IslandAlarm { DueUtc = repeat, Label = "Sample alarm",
                    RepeatDays = 2, ScheduledMinutes = 450 } });
                var saved = IslandData.ReadAlarms(alarmsPath);
                if (saved.Count != 1 || saved[0].DueUtc != repeat || saved[0].Label != "Sample alarm"
                    || saved[0].RepeatDays != 2 || saved[0].ScheduledMinutes != 450)
                    throw new InvalidOperationException("Alarm persistence failed.");
                IslandData.WriteAlarms(alarmsPath, new IslandAlarm[0]);
                if (IslandData.ReadAlarms(alarmsPath).Count != 0)
                    throw new InvalidOperationException("Alarm removal did not persist.");
            }
            finally
            {
                File.Delete(notesPath);
                File.Delete(notesLibrary);
                File.Delete(alarmsPath);
            }
            report.Add("Multiple notes, legacy note preservation, weekday scheduling, saved alarms, and alarm compatibility passed.");
        }

        static void TestAudioSpectrum(List<string> report)
        {
            const int sampleRate = 48000;
            var bins = new[] { 5, 12, 34, 95, 250, 680 };
            var analyzer = new SpectrumAnalyzer(sampleRate);
            for (int band = 0; band < bins.Length; band++)
            {
                analyzer.Reset();
                for (int i = 0; i < SpectrumAnalyzer.FrameSize; i++)
                {
                    float value = (float)(.24 * Math.Sin(2 * Math.PI * bins[band] * i / SpectrumAnalyzer.FrameSize));
                    analyzer.Add(value, -value);
                }
                if (analyzer.Levels.Bands[band] < .5 || analyzer.Levels.Bands[band] > .70
                    || analyzer.Levels.Bands.Where((level, index) => index != band).Any(level => level > .1))
                    throw new InvalidOperationException("The spectrum did not isolate band " + (band + 1) + ".");
            }
            var midrangeBins = new[] { 44, 65, 90 };
            for (int band = 0; band < midrangeBins.Length; band++)
            {
                analyzer.Reset();
                for (int i = 0; i < SpectrumAnalyzer.FrameSize; i++)
                {
                    float value = (float)(.24 * Math.Sin(2 * Math.PI * midrangeBins[band] * i / SpectrumAnalyzer.FrameSize));
                    analyzer.Add(value, value);
                }
                int detailedBand = 6 + band;
                if (analyzer.Levels.DetailedBands[detailedBand] < .5
                    || analyzer.Levels.DetailedBands.Where((level, index) => index != detailedBand).Any(level => level > .1))
                    throw new InvalidOperationException("The lyrics spectrum did not isolate detailed band " + (detailedBand + 1) + ".");
            }
            analyzer.Reset();
            for (int i = 0; i < SpectrumAnalyzer.FrameSize; i++) analyzer.Add(0, 0);
            if (analyzer.Levels.Bands.Concat(analyzer.Levels.DetailedBands).Any(level => level != 0))
                throw new InvalidOperationException("A silent signal moved the spectrum.");
            var compact = new SpectrumAnalyzer(sampleRate, compact: true);
            for (int i = 0; i < SpectrumAnalyzer.FrameSize; i++) compact.Add(0, 0);
            for (int i = 0; i < 1024; i++)
            {
                float pulse = (float)(.35 * Math.Sin(2 * Math.PI * 1000 * i / sampleRate));
                analyzer.Add(pulse, pulse);
                compact.Add(pulse, pulse);
            }
            double compactPeak = compact.Levels.Bands[3];
            if (compactPeak < .5 || compactPeak < analyzer.Levels.Bands[3] + .12
                || compact.Levels.Bands.Where((level, index) => index != 3).Any(level => level > compactPeak))
                throw new InvalidOperationException("The compact spectrum did not respond to the short pulse in the correct band.");
            for (int i = 0; i < 1536; i++) compact.Add(0, 0);
            if (compact.Levels.Bands[3] >= compactPeak - .15)
                throw new InvalidOperationException("The compact spectrum held its peak after the pulse ended.");
            report.Add("Six-band player spectrum, fifteen-band lyrics spectrum, stereo phase, silence, and compact pulse response passed.");
        }

        static async Task<int> DesktopTest(string path)
        {
            var report = new List<string>();
            var dockFolder = Path.GetFullPath(Path.Combine(Forms.Application.StartupPath, ".."));
            report.Add("MyDockFinder running from this installation: " + new DockSession(dockFolder).IsRunning());
            try
            {
                var power = Forms.SystemInformation.PowerStatus;
                report.Add("Power: " + power.PowerLineStatus + ", " + power.BatteryChargeStatus);
            }
            catch (Exception ex) { report.Add("Power: " + ex.GetBaseException().Message); }
            try
            {
                var volume = AudioVolume.Use(endpoint => { float level; endpoint.GetMasterVolumeLevelScalar(out level); return level; });
                report.Add("Audio endpoint: " + Math.Round(volume * 100) + "%");
            }
            catch (Exception ex) { report.Add("Audio endpoint: " + ex.GetBaseException().Message); }
            try
            {
                var apps = await WindowsDesktop.ListAppsAsync();
                report.Add("App launcher: " + apps.Count + " apps");
            }
            catch (Exception ex) { report.Add("App launcher: " + ex.GetBaseException().Message); }
            try
            {
                var media = await new MediaSessions().ReadAsync();
                report.Add(media == null ? "Media: connected, no active session" :
                    "Media: connected to active session. Artwork supplied: " + (media.Artwork != null));
            }
            catch (Exception ex) { report.Add("Media: " + ex.GetBaseException().Message); }
            var spectrum = new AudioSpectrumCapture();
            try
            {
                await Task.Delay(900);
                report.Add("Windows audio loopback opened: " + spectrum.IsCapturing + "; audio packets received: " + spectrum.ReceivedPackets);
                report.Add("Spectrum bands: " + String.Join(", ", spectrum.Levels.Bands.Select(level => level.ToString("0.00"))));
            }
            finally { spectrum.Stop(); }
            try
            {
                using (var devices = new BluetoothDevices())
                {
                    await Task.Delay(1300);
                    var connected = await devices.ReadAsync();
                    report.Add("Bluetooth watcher started: " + devices.WatcherStarted + (devices.WatcherError == null ? "" : " (" + devices.WatcherError + ")"));
                    report.Add("Bluetooth connection query succeeded. Accessories: " + connected.Select(device => device.Id).Distinct().Count()
                        + "; battery readings: " + connected.Count(device => device.Battery.HasValue));
                }
            }
            catch (Exception ex) { report.Add("Bluetooth: " + ex.GetBaseException().Message); }
            File.WriteAllLines(path, report, Encoding.UTF8);
            return 0;
        }
    }
}
