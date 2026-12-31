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
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace DockIsland
{
    sealed class IslandSettings
    {
        public bool Media = true, Power = true, Volume = true, Animation = true, Hotkey = true;
        public int MotionBlur = 1; // 0 = Low, 1 = Medium, 2 = High
        public string MainShortcut = "Ctrl+Alt+Space", HideShortcut = "Ctrl+Shift+Z";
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
                int motionBlur;
                if (pair[0] == "MotionBlur" && Int32.TryParse(pair[1], out motionBlur))
                    settings.MotionBlur = Math.Max(0, Math.Min(2, motionBlur));
                if (pair[0] == "MainShortcut" && !String.IsNullOrWhiteSpace(pair[1])) settings.MainShortcut = pair[1].Trim();
                if (pair[0] == "HideShortcut" && !String.IsNullOrWhiteSpace(pair[1])) settings.HideShortcut = pair[1].Trim();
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
                , "MotionBlur=" + MotionBlur, "MainShortcut=" + MainShortcut, "HideShortcut=" + HideShortcut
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
            // Compact indicators intentionally become dots at low levels. The
            // expanded player should remain visibly bar-shaped even when the
            // loopback signal is quiet (for example while a call is active).
            quietDots = compactMotion;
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
        readonly DispatcherTimer audioMeterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        readonly DispatcherTimer leaveDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(145) };
        readonly DispatcherTimer temporaryHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        readonly ScaleTransform temporaryHideScale = new ScaleTransform();
        readonly Border shell;
        readonly Grid islandViewport = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top };
        readonly RectangleGeometry transitionClip = new RectangleGeometry();
        readonly ScaleTransform overlayStretchScale = new ScaleTransform(1, 1);
        readonly ScaleTransform outgoingStretchScale = new ScaleTransform(1, 1);
        readonly BlurEffect transitionMotionBlur = new BlurEffect { Radius = 0, KernelType = KernelType.Gaussian };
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
        readonly TextBlock timerLabel, powerLabel, status, mediaTitle, mediaArtist, mediaElapsed, mediaRemaining, volumeLabel;
        readonly TextBlock compactGlyph, playerGlyph;
        readonly Border compactCover, playerCover;
        readonly AudioBars compactBars = new AudioBars(23, 14, compactMotion: true), playerBars = new AudioBars(29, 22);
        readonly Button previous, toggle, next, pauseTimer, clearTimer, mute;
        readonly Slider seek, volume;
        readonly TextBox searchBox;
        readonly ListBox results;
        readonly EventWaitHandle signal;
        readonly bool testing;
        Forms.NotifyIcon tray;
        System.Drawing.Icon trayIcon;
        Forms.ToolStripMenuItem trayHideItem;
        CheckBox mainHotkeyToggle;
        string hotkeyError = "";
        MediaSessions media;
        MediaState track;
        MediaState requestedPlayback;
        long requestedPlaybackUntil;
        ImageSource visualizerArtwork;
        AudioSpectrumCapture spectrumCapture;
        double mediaVisualizerPhase;
        TimeSpan? lastMeterFrame;
        List<AppEntry> apps;
        DateTime appsLoadedAt;
        IntPtr handle, foregroundBeforeIsland;
        FullscreenShortcut fullscreenShortcut;
        bool showInFullscreen;
        static readonly TimeSpan MediaSessionGrace = TimeSpan.FromSeconds(2);
        DateTime mediaSessionMissingSince;
        bool expanded, hidden, fullScreen, hotkeyRegistered, loadingSearch, mediaBusy, syncingControls, playPausePending;
        bool showingPlayer, pinned, suppressHover, compactActive;
        bool temporaryHideHotkeyRegistered, temporarilyHidden, systemPromptOpen;
        bool playerDoubleClick, resizeQueued, openingMediaSource;
        bool resizingIsland, pendingLyricsReveal, revealLyricsDuringResize;
        bool pendingSingleSurface, resizeSingleSurface;
        BitmapSource pendingIslandFrame;
        Size pendingIslandSize, resizeFrom, resizeTo;
        string minimizedMediaIdentity;
        int resizeGeneration;
        string page = "Live", mediaError = "";
        DateTime nextMedia, nextSensors;
        double compactWidth = IdleWidth, targetWidth = IdleWidth;
        int powerState = -1, volumeState = -1;
        bool lowBatteryNotified;
        float? pendingVolume;
        bool muted;
        Forms.Screen activeDisplay;

        public IslandWindow(IslandSettings settings, EventWaitHandle signal, bool testing)
        {
            this.settings = settings;
            this.signal = signal;
            this.testing = testing;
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
            islandViewport.RenderTransformOrigin = new Point(.5, .5);
            islandViewport.RenderTransform = temporaryHideScale;
            temporaryHideTimer.Tick += delegate { RestoreTemporarilyHiddenIsland(); };
            islandViewport.SizeChanged += delegate { ClipIslandTransition(); };

            header = new DockPanel { Margin = new Thickness(9, 0, 9, 0), Height = 32, Background = Brushes.Transparent,
                Focusable = true, LastChildFill = false };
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
            BuildActivityViews(body);

            details.Margin = new Thickness(13, 3, 13, 12);
            details.Visibility = Visibility.Collapsed;
            body.Children.Add(details);
            islandDetailsHost = body;
            tabs = Row(
                ActionButton("Live", "Live activities", () => Expand(true, "Live")),
                ActionButton("Search", "Search apps, files, and folders", () => Expand(true, "Search")),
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
            AutomationName(identity, "Open playing media. Double-click to collapse paused media.");
            identity.ToolTip = "Click to open the playing media";
            identity.PreviewMouseLeftButtonDown += (sender, e) => {
                if (!ShowingCallMediaPlayer || e.ClickCount != 1 || track == null) return;
                e.Handled = true;
                OpenPlayingMedia(track);
            };
            shell.PreviewMouseLeftButtonDown += (sender, e) => {
                playerDoubleClick = e.ClickCount == 2;
                if (e.ClickCount != 1 || track == null || !track.Playing) return;
                bool onPlayer = showingPlayer && !lyricsOpen;
                var point = e.GetPosition(identity);
                if (!onPlayer || !identity.IsVisible || point.X < 0 || point.Y < 0
                    || point.X >= identity.ActualWidth || point.Y >= identity.ActualHeight) return;
                e.Handled = true;
                OpenPlayingMedia(track);
            };
            shell.MouseLeftButtonUp += (sender, e) => {
                bool onPlayerTop = identity.IsMouseOver && showingPlayer && !lyricsOpen;
                if (!header.IsMouseOver && !onPlayerTop) return;
                bool doubleClick = playerDoubleClick;
                playerDoubleClick = false;
                e.Handled = true;
                if ((header.IsMouseOver || showingPlayer || doubleClick) && !openingMediaSource
                    && (!onPlayerTop || doubleClick || track == null || !track.Playing))
                    PlayerClick(doubleClick);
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
            previous = RegularPlayerButton(PlayerPreviousGlyph, true, 29, "Previous track", async () => await StepRegularPlayerAsync(1));
            toggle = RegularPlayerButton(PlayerPlayGlyph, true, 32, "Play or pause", async () => await ToggleRegularPlayerAsync());
            next = RegularPlayerButton(PlayerNextGlyph, true, 29, "Next track", async () => await StepRegularPlayerAsync(-1));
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

            BuildSearchPane(out searchBox, out results);
            searchBox.TextChanged += delegate { FilterSearch(); };
            searchBox.PreviewMouseDown += delegate {
                if (!SearchOpen || testing) return;
                FocusSearchInput();
            };
            searchBox.PreviewKeyDown += (sender, e) => {
                if (e.Key == Key.Enter) { LaunchSelected(); e.Handled = true; }
                if (e.Key == Key.Down && results.Items.Count > 0)
                {
                    results.Focus();
                    var selection = results.ItemContainerGenerator.ContainerFromItem(results.SelectedItem) as ListBoxItem;
                    if (selection != null) selection.Focus();
                    e.Handled = true;
                }
            };
            results.PreviewMouseUp += (sender, e) => {
                if (!SearchOpen || e.ChangedButton != MouseButton.Left) return;
                var element = e.OriginalSource as DependencyObject;
                var row = ItemsControl.ContainerFromElement(results, element) as ListBoxItem;
                if (row == null) return;
                var result = row.Content as IslandSearchResult;
                if (result == null) return;
                e.Handled = true;
                LaunchSearchResult(result);
            };
            results.KeyDown += (sender, e) => { if (e.Key == Key.Enter) { LaunchSelected(); e.Handled = true; } };

            BuildPreferences();
            BuildTools(timerControls);
            shell.MouseEnter += delegate { leaveDelay.Stop(); };
            shell.MouseLeave += delegate { leaveDelay.Stop(); leaveDelay.Start(); };
            shell.PreviewMouseRightButtonUp += (sender, e) => {
                if (expanded && details.IsMouseOver) return;
                ToggleTools();
                e.Handled = true;
            };
            leaveDelay.Tick += delegate {
                if (resizingIsland || resizeQueued) return;
                leaveDelay.Stop();
                if (!shell.IsMouseOver) LeavePlayer();
            };
            PreviewKeyDown += (sender, e) => {
                if (e.Key != Key.Escape) return;
                if (currentCompletion != null) { DismissCompletion(); e.Handled = true; }
                else if (expanded || showingPlayer || showingTimer) { DismissPanel(); e.Handled = true; }
            };
            Deactivated += delegate {
                Dispatcher.BeginInvoke(new Action(() => {
                    if (ShouldDismissOnFocusLoss()) DismissPanel();
                }), DispatcherPriority.Input);
            };
            SourceInitialized += delegate {
                handle = new WindowInteropHelper(this).Handle;
                WindowsDesktop.SetOverlayWindowStyle(handle);
                HwndSource.FromHwnd(handle).AddHook(OnMessage);
                SetHotkey();
                SetClipboardListening();
                if (!testing)
                {
                    fullscreenShortcut = new FullscreenShortcut(() =>
                        Dispatcher.BeginInvoke(new Action(() => UpdateVisibility(true)), DispatcherPriority.Input));
                    if (!fullscreenShortcut.IsRegistered) status.Text = "The fullscreen shortcut could not be registered.";
                }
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
                temporaryHideTimer.Stop();
                StopAudioMeter();
                CloseLyrics();
                CancelLyricsRequest();
                StopTools();
                if (spotifyEmbeddedPlayer != null) spotifyEmbeddedPlayer.Dispose();
                if (fullscreenShortcut != null) fullscreenShortcut.Dispose();
                searchGeneration++;
                everythingSearch.Dispose();
                StopCompletionSound();
                resizeGeneration++;
                pendingIslandFrame = null;
                ResetBluetooth();
                StopBrightnessWatcher();
                if (hotkeyRegistered) WindowsDesktop.UnregisterHotKey(handle, 1);
                if (temporaryHideHotkeyRegistered) WindowsDesktop.UnregisterHotKey(handle, 2);
                if (tray != null) { tray.Visible = false; tray.Dispose(); }
                if (trayIcon != null) { trayIcon.Dispose(); trayIcon = null; }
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
            var slider = new Slider { Maximum = 1, IsEnabled = false,
                Foreground = White, Template = BuildTimelineSkin(lyricsStyle), FocusVisualStyle = null };
            AutomationName(slider, "Playback position");
            slider.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(async (sender, e) => {
                var timeline = slider.Template.FindName("PART_Track", slider) as Track;
                if (e.ChangedButton != MouseButton.Left || !slider.IsEnabled || timeline == null
                    || timeline.Thumb.IsMouseOver) return;
                double position = TimelinePosition(timeline, e.GetPosition(timeline).X);
                if (Double.IsNaN(position)) return;
                e.Handled = true;
                slider.Focus();
                slider.Value = position;
                await SeekPlayerAsync(lyricsStyle, slider.Value);
            }), true);
            slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(async (sender, e) => {
                if (!e.Canceled) await SeekPlayerAsync(lyricsStyle, slider.Value);
            }), true);
            slider.KeyUp += async (sender, e) => {
                if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down
                    || e.Key == Key.Home || e.Key == Key.End || e.Key == Key.PageUp || e.Key == Key.PageDown)
                    await SeekPlayerAsync(lyricsStyle, slider.Value);
            };
            return slider;
        }

        static double TimelinePosition(Track timeline, double x)
        {
            double halfThumb = timeline.Thumb.ActualWidth / 2;
            double travel = timeline.ActualWidth - 2 * halfThumb;
            if (travel <= 0) return Double.NaN;
            double fraction = Math.Max(0, Math.Min(1, (x - halfThumb) / travel));
            return timeline.Minimum + fraction * (timeline.Maximum - timeline.Minimum);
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
            mainHotkeyToggle = SettingToggle(String.IsNullOrWhiteSpace(settings.MainShortcut) ? "Enable shortcut" : settings.MainShortcut,
                settings.Hotkey, b => { settings.Hotkey = b; SetHotkey(); });
            toggles.Children.Add(mainHotkeyToggle);
            if (!testing)
            {
                var startup = SettingToggle("Start with Windows", false, IslandStartup.SetStartup);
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

            var mainShortcut = new TextBox { Text = settings.MainShortcut, Width = 175, Margin = new Thickness(7, 2, 2, 2),
                Foreground = White, Background = Paint("#1D2A36"), BorderBrush = Edge, BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 3, 7, 3) };
            var hideShortcut = new TextBox { Text = settings.HideShortcut, Width = 175, Margin = new Thickness(7, 2, 2, 2),
                Foreground = White, Background = Paint("#1D2A36"), BorderBrush = Edge, BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 3, 7, 3) };
            AutomationName(mainShortcut, "Main Island shortcut");
            AutomationName(hideShortcut, "Temporary hide shortcut");
            Action applyShortcuts = () => {
                settings.MainShortcut = mainShortcut.Text.Trim();
                settings.HideShortcut = hideShortcut.Text.Trim();
                if (mainHotkeyToggle != null)
                    mainHotkeyToggle.Content = String.IsNullOrWhiteSpace(settings.MainShortcut) ? "Enable shortcut" : settings.MainShortcut;
                UpdateTrayLabels();
                SaveSettings();
                SetHotkey();
            };
            mainShortcut.LostFocus += delegate { applyShortcuts(); };
            hideShortcut.LostFocus += delegate { applyShortcuts(); };
            mainShortcut.KeyDown += (sender, e) => { if (e.Key == Key.Enter) { applyShortcuts(); e.Handled = true; } };
            hideShortcut.KeyDown += (sender, e) => { if (e.Key == Key.Enter) { applyShortcuts(); e.Handled = true; } };
            preferences.Children.Add(PreferencesCard(Row(Label("Island shortcut", 12, White), mainShortcut),
                Row(Label("Hide shortcut", 12, White), hideShortcut)));

            var displays = new ComboBox { MinWidth = 175, Margin = new Thickness(7, 2, 2, 2), SelectedValuePath = "Tag",
                Style = (Style)PreferenceStyles["DisplayPicker"], ItemContainerStyle = (Style)PreferenceStyles["DisplayItem"] };
            AutomationName(displays, "Island display");
            Action refreshDisplays = () => {
                syncingControls = true;
                try
                {
                    displays.Items.Clear();
                    displays.Items.Add(new ComboBoxItem { Content = "Primary display", Tag = "" });
                    if (!testing)
                        foreach (var screen in Forms.Screen.AllScreens)
                            displays.Items.Add(new ComboBoxItem { Content = screen.DeviceName, Tag = screen.DeviceName });
                    displays.SelectedValue = settings.Display;
                    if (displays.SelectedIndex < 0) displays.SelectedIndex = 0;
                }
                finally { syncingControls = false; }
            };
            refreshDisplays();
            if (!testing)
                preferences.IsVisibleChanged += delegate { if (preferences.IsVisible) refreshDisplays(); };
            displays.SelectionChanged += delegate {
                if (syncingControls) return;
                settings.Display = displays.SelectedValue as string ?? "";
                Position(true);
                SaveSettings();
            };
            var motionBlur = new ComboBox { MinWidth = 175, Margin = new Thickness(7, 2, 2, 2), SelectedValuePath = "Tag",
                Style = (Style)PreferenceStyles["DisplayPicker"], ItemContainerStyle = (Style)PreferenceStyles["DisplayItem"] };
            AutomationName(motionBlur, "Motion blur strength");
            motionBlur.Items.Add(new ComboBoxItem { Content = "Low", Tag = 0 });
            motionBlur.Items.Add(new ComboBoxItem { Content = "Medium", Tag = 1 });
            motionBlur.Items.Add(new ComboBoxItem { Content = "High", Tag = 2 });
            motionBlur.SelectedIndex = Math.Max(0, Math.Min(2, settings.MotionBlur));
            motionBlur.SelectionChanged += delegate {
                if (motionBlur.SelectedIndex >= 0) settings.MotionBlur = motionBlur.SelectedIndex;
                SaveSettings();
            };
            var offset = new Slider { Minimum = 0, Maximum = 100, Width = 165, TickFrequency = 1, IsSnapToTickEnabled = true,
                Value = settings.Offset, Margin = new Thickness(7, 4, 4, 4), VerticalAlignment = VerticalAlignment.Center,
                Template = BuildTimelineSkin() };
            AutomationName(offset, "Top offset in pixels");
            var amount = Label(settings.Offset + " px", 12, Muted);
            offset.ValueChanged += delegate { settings.Offset = (int)offset.Value; amount.Text = settings.Offset + " px"; Position(); };
            offset.AddHandler(Slider.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((sender, e) => SaveSettings()), true);
            offset.KeyUp += delegate { SaveSettings(); };
            preferences.Children.Add(PreferencesCard(Row(Label("Display", 12, White), displays),
                Row(Label("Top offset", 12, White), offset, amount),
                Row(Label("Motion blur", 12, White), motionBlur)));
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
            trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            tray = new Forms.NotifyIcon { Text = "MyDock Dynamic Island", Icon = trayIcon };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Dynamic Island", null, (sender, e) => Summon("Live"));
            menu.Items.Add("Dynamic Island Settings", null, (sender, e) => Summon("Settings"));
            menu.Items.Add("Show / hide island", null, (sender, e) => { hidden = !hidden; Expand(false, page); UpdateVisibility(); });
            trayHideItem = new Forms.ToolStripMenuItem("Hide for 5 seconds", null, (sender, e) => TemporarilyHideIsland());
            UpdateTrayLabels();
            menu.Items.Add(trayHideItem);
            menu.Items.Add("Exit", null, (sender, e) => Close());
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { Summon("Live"); };
        }

        void UpdateTrayLabels()
        {
            if (trayHideItem == null) return;
            trayHideItem.Text = String.IsNullOrWhiteSpace(settings.HideShortcut)
                ? "Hide for 5 seconds" : "Hide for 5 seconds (" + settings.HideShortcut + ")";
        }

        void PreviewPlayer()
        {
            if (!expanded && !showingPlayer && !showingTimer && !ShowingAlertBubbles && !suppressHover && track != null)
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

        bool IsOwnInteractiveWindowFocused()
        {
            return spotifyEmbeddedPlayer != null && spotifyEmbeddedPlayer.ContainsFocus();
        }

        bool ShouldDismissOnFocusLoss()
        {
            return !testing && !IsActive && !temporarilyHidden && !lyricsFileDialog && !notesDeletePromptOpen
                && !systemPromptOpen && !levelBannerShown && !IsOwnInteractiveWindowFocused()
                && currentCompletion == null && (expanded || pinned || timerDetailsOpen)
                && !(showingPlayer && (shell.IsMouseOver || playPausePending))
                && !(ShowingCallTools && (callToolsPanel.IsMouseOver || continuingMusic || playPausePending));
        }

        void OnSpotifyFocusLostOutside()
        {
            if (ShouldDismissOnFocusLoss()) DismissPanel();
        }

        void SyncSpotifyHost()
        {
            if (spotifyEmbeddedPlayer == null) return;
            bool blockedByAlert = chargingShown || bluetoothShown || ShowingCallEnded
                || levelBannerShown || currentCompletion != null || (ShowingCall && !ShowingCallTools);
            bool shouldShow = !testing && !resizingIsland && !resizeQueued && !temporarilyHidden && !hidden && !fullScreen
                && IsVisible && spotifyWebViewOpen && expanded && page == "Music"
                && !blockedByAlert;
            if (shouldShow)
            {
                if (!spotifyWebSlot.IsLoaded || !spotifyWebSlot.IsArrangeValid)
                    UpdateLayout();
                if (spotifyWebSlot.IsVisible)
                    spotifyEmbeddedPlayer.DockTo(spotifyWebSlot, this);
                else
                    spotifyEmbeddedPlayer.HideHost();
            }
            else
                spotifyEmbeddedPlayer.HideHost();
        }

        async void OpenPlayingMedia(MediaState current)
        {
            if (openingMediaSource || String.IsNullOrWhiteSpace(current.SourceAppId)) return;
            openingMediaSource = true;
            try
            {
                if (IsEmbeddedSpotifyTrack(current, spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack)
                    || IsEmbeddedSourceApp(current.SourceAppId))
                {
                    SetSpotifyWebMode(true);
                    Summon("Music");
                    return;
                }
                if (await WindowsDesktop.FocusMediaSourceAsync(current) && showingPlayer && !lyricsOpen)
                    DismissPanel();
            }
            finally { openingMediaSource = false; }
        }

        void TogglePlayer()
        {
            if (pinned || expanded) DismissPanel();
            else if (track != null) ShowPlayer(true);
        }

        void LeavePlayer()
        {
            if (temporarilyHidden) return;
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
            EndCallLyrics();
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
            if (opening && pendingIslandFrame != null && AnimateIsland)
                overlayRoot.Opacity = 0;
            player.Visibility = withLyrics ? Visibility.Collapsed : Visibility.Visible;
            lyricsPanel.Visibility = withLyrics ? Visibility.Visible : Visibility.Collapsed;
            if (withLyrics) UpdateLyrics();
            ResizeIsland(withLyrics ? LyricsWidth : PlayerWidth);
            if (withLyrics && opening && !testing)
            {
                CompositionTarget.Rendering -= AnimateLyricMotion;
                CompositionTarget.Rendering += AnimateLyricMotion;
                FollowCurrentLyric(true);
            }
            SyncSpotifyHost();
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
            long now = Stopwatch.GetTimestamp();
            double elapsed = lastMeterFrame.HasValue
                ? (double)(now - lastMeterFrame.Value.Ticks) / Stopwatch.Frequency
                : 0.05;
            if (elapsed <= 0 || elapsed > 0.25) elapsed = 0.05;
            lastMeterFrame = new TimeSpan(now);
            bool needCompact = compactBars.IsVisible || (ShowingAlertBubbles && levelBarsBubble.IsVisible);
            bool needPlayer = playerBars.IsVisible;
            bool needLyrics = lyricsBars.IsVisible;
            if (!needCompact && !needPlayer && !needLyrics && !ShowingCompactCall) return;
            var spectrum = (needPlayer || needLyrics) ? spectrumCapture.Levels : null;
            var mediaBands = needCompact ? spectrumCapture.CompactBands : null;
            if (needCompact && track != null && track.Playing && mediaBands.Max() < .01)
            {
                // Some browser/player sessions do not expose loopback samples
                // even though playback is active. Keep the media visualizer
                // visibly alive without using it for the call indicator.
                mediaVisualizerPhase += elapsed;
                var fallback = new double[SpectrumAnalyzer.BandCount];
                for (int band = 0; band < fallback.Length; band++)
                    fallback[band] = .16 + (.28 * (.5 + .5 * Math.Sin(mediaVisualizerPhase * 3.1 + band * .9)));
                mediaBands = fallback;
            }
            if (compactBars.IsVisible) compactBars.Advance(mediaBands, elapsed);
            if (ShowingCompactCall)
            {
                // Keep the call indicator independent from the music meter. The
                // compact media bubble follows playback audio; the call pill reads
                // only the calling app's Windows audio session off the UI thread.
                SampleCallAudioLevel(incomingCall == null ? null : incomingCall.Source);
                callVisualizerPhase += elapsed;
                var callBands = new double[SpectrumAnalyzer.BandCount];
                double callPeak = callAudioLevel;
                for (int band = 0; band < callBands.Length; band++)
                {
                    double wave = .5 + .5 * Math.Sin(callVisualizerPhase * 3.4 + band * .82);
                    callBands[band] = callPeak <= .002 ? 0 : callPeak * (.3 + wave * .7);
                }
                callBars.Advance(callBands, elapsed);
            }
            if (ShowingAlertBubbles && levelBarsBubble.IsVisible) levelBars.Advance(mediaBands, elapsed);
            if (needPlayer) playerBars.Advance(spectrum.Bands, elapsed);
            if (needLyrics)
            {
                var detailed = spectrum.DetailedBands;
                var boosted = new double[SpectrumAnalyzer.DetailedBandCount];
                bool silent = detailed.Max() < .01;
                if (silent && track != null && track.Playing)
                {
                    for (int i = 0; i < boosted.Length; i++)
                        boosted[i] = .16 + (.28 * (.5 + .5 * Math.Sin(mediaVisualizerPhase * 3.1 + i * .55)));
                }
                else
                {
                    for (int i = 0; i < boosted.Length; i++)
                    {
                        double v = detailed[i];
                        if (i >= 5 && v > .005)
                            v = Math.Min(1.0, Math.Pow(v, .62) * (1.0 + (i - 4) * .06));
                        boosted[i] = v;
                    }
                }
                lyricsBars.Advance(boosted, elapsed);
            }
        }

        void StopAudioMeter()
        {
            if (spectrumCapture == null) return;
            spectrumCapture.Stop();
            spectrumCapture = null;
            audioMeterTimer.Stop();
            audioMeterTimer.Tick -= AnimateAudioBars;
            lastMeterFrame = null;
            callAudioLevel = 0;
            compactBars.Reset();
            callBars.Reset();
            levelBars.Reset();
            playerBars.Reset();
            lyricsBars.Reset();
        }

        void SetHotkey()
        {
            if (handle == IntPtr.Zero || testing) return;
            if (hotkeyRegistered) WindowsDesktop.UnregisterHotKey(handle, 1);
            if (temporaryHideHotkeyRegistered) WindowsDesktop.UnregisterHotKey(handle, 2);
            string previousError = hotkeyError;
            hotkeyError = "";
            uint modifiers, key;
            bool mainValid = TryParseShortcut(settings.MainShortcut, out modifiers, out key);
            hotkeyRegistered = settings.Hotkey && mainValid
                && WindowsDesktop.RegisterHotKey(handle, 1, modifiers, key);
            if (settings.Hotkey && !hotkeyRegistered)
                hotkeyError = mainValid ? settings.MainShortcut + " is already in use." : "Invalid Island shortcut.";
            bool hideValid = TryParseShortcut(settings.HideShortcut, out modifiers, out key);
            temporaryHideHotkeyRegistered = hideValid
                && WindowsDesktop.RegisterHotKey(handle, 2, modifiers, key);
            if (!temporaryHideHotkeyRegistered)
            {
                string hideMsg = hideValid ? settings.HideShortcut + " is already in use." : "Invalid hide shortcut.";
                hotkeyError = hotkeyError.Length == 0 ? hideMsg : hotkeyError + " " + hideMsg;
            }
            if (hotkeyError.Length > 0) status.Text = hotkeyError;
            else if (status.Text == previousError) status.Text = "";
        }

        internal static bool TryParseShortcut(string value, out uint modifiers, out uint key)
        {
            modifiers = 0x4000; // MOD_NOREPEAT
            key = 0;
            if (String.IsNullOrWhiteSpace(value)) return false;
            foreach (var raw in value.Split('+'))
            {
                string part = raw.Trim();
                if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || part.Equals("Control", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0002;
                else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0001;
                else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0004;
                else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase) || part.Equals("Windows", StringComparison.OrdinalIgnoreCase)) modifiers |= 0x0008;
                else if (part.Equals("Space", StringComparison.OrdinalIgnoreCase)) key = (uint)Forms.Keys.Space;
                else if (part.Equals("Esc", StringComparison.OrdinalIgnoreCase)) key = (uint)Forms.Keys.Escape;
                else if (part.Equals("Enter", StringComparison.OrdinalIgnoreCase)) key = (uint)Forms.Keys.Return;
                else if (part.Equals("Plus", StringComparison.OrdinalIgnoreCase)) key = (uint)Forms.Keys.Oemplus;
                else if (part.Equals("Minus", StringComparison.OrdinalIgnoreCase)) key = (uint)Forms.Keys.OemMinus;
                else if (part.Length == 1 && part[0] >= '0' && part[0] <= '9') key = (uint)(Forms.Keys.D0 + (part[0] - '0'));
                else
                {
                    Forms.Keys parsed;
                    if (!Enum.TryParse(part, true, out parsed)) return false;
                    var code = parsed & Forms.Keys.KeyCode;
                    if (code <= Forms.Keys.RButton || code == Forms.Keys.MButton || code == Forms.Keys.XButton1 || code == Forms.Keys.XButton2
                        || code == Forms.Keys.ShiftKey || code == Forms.Keys.ControlKey || code == Forms.Keys.Menu)
                        return false;
                    key = (uint)code;
                }
            }
            return key != 0 && (modifiers & 0x000F) != 0;
        }

        IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int mouseActivate = 0x0021, leftButtonDown = 0x0201, rightButtonDown = 0x0204;
            const int noActivate = 3, noActivateAndEat = 4;
            if (message == mouseActivate)
            {
                int mouseMessage = (int)((lParam.ToInt64() >> 16) & 0xFFFF);
                if (mouseMessage == rightButtonDown && !expanded)
                {
                    // Let the pill receive the click before opening and focusing the tools.
                    handled = true;
                    return new IntPtr(noActivate);
                }
                if (mouseMessage == leftButtonDown && track == null && !expanded && !showingPlayer
                    && !countdown.Active && !bluetoothShown && !ShowingCall && currentCompletion == null)
                {
                    handled = true;
                    return new IntPtr(noActivateAndEat);
                }
            }
            if (message == 0x0312 && wParam.ToInt32() == 1)
            {
                if (SearchOpen) DismissPanel();
                else Summon("Search");
                handled = true;
            }
            else if (message == 0x0312 && wParam.ToInt32() == 2)
            {
                TemporarilyHideIsland();
                handled = true;
            }
            else if (message == 0x031D && clipboardListening)
            {
                clipboardAttempts = 3;
                handled = true;
            }
            else if (message == 0x0006 && (wParam.ToInt64() & 0xFFFF) != 0 && lParam != IntPtr.Zero)
            {
                foregroundBeforeIsland = lParam;
                clipboardReturnWindow = lParam;
            }
            return IntPtr.Zero;
        }

        void Summon(string targetPage)
        {
            if (temporarilyHidden) return;
            hidden = false;
            UpdateVisibility();
            if (fullScreen && targetPage != "Search") return;
            Expand(true, targetPage);
            if (targetPage == "Search")
            {
                UpdateVisibility();
                FocusSearchInput();
            }
            Activate();
            if (targetPage == "Search") FocusSearchInput();
        }

        void FocusSearchInput()
        {
            if (!SearchOpen || testing) return;
            if (!IsVisible) Show();
            Topmost = true;
            if (handle != IntPtr.Zero)
            {
                WindowsDesktop.RaiseIsland(handle);
                SyncSpotifyHost();
                WindowsDesktop.FocusIsland(handle);
            }
            Activate();
            Focus();
            searchBox.Focus();
            Keyboard.Focus(searchBox);
            Dispatcher.BeginInvoke(new Action(() => {
                if (!SearchOpen) return;
                if (handle != IntPtr.Zero) WindowsDesktop.FocusIsland(handle);
                Activate();
                searchBox.Focus();
                Keyboard.Focus(searchBox);
            }), DispatcherPriority.Input);
        }

        bool SearchOpen { get { return expanded && page == "Search"; } }

        void Expand(bool open, string targetPage)
        {
            bool searchWasOpen = SearchOpen;
            bool searchWillOpen = open && targetPage == "Search";
            EndCallLyrics();
            if (searchWillOpen)
            {
                // Search is a standalone surface. Collapse any call hover
                // media/tools panel before laying out the search glass.
                callExpanded = false;
                callHoverExpanded = false;
                callToolsOpen = false;
            }
            if (showingPlayer || showingTimer || open != expanded || (open && page != targetPage)) PrepareIslandTransition();
            CloseLyrics();
            bool hadCallTools = callToolsOpen;
            if (!open || searchWillOpen) RestoreCallTools();
            if (page == "Notes" && (!open || targetPage != "Notes")) SaveNotes();
            expanded = open;
            showingPlayer = pinned = false;
            showingTimer = timerDetailsOpen = false;
            page = targetPage;
            player.Visibility = Visibility.Collapsed;
            timerPeek.Visibility = timerDetails.Visibility = Visibility.Collapsed;
            bool toolsOpen = open && IsToolsPage(page);
            compactActivities.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            bool searchOpen = SearchOpen;
            if (!searchOpen)
            {
                if (searchWasOpen) searchGeneration++;
                ClearSearchGlass();
            }
            shell.CornerRadius = new CornerRadius(toolsOpen ? 24 : open ? 20 : 16);
            shell.Background = open && !searchOpen ? Surface : Brushes.Transparent;
            details.Margin = searchOpen ? new Thickness(0) : new Thickness(13, 3, 13, 12);
            details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SelectPage();
            if (searchOpen && !testing)
            {
                LoadSearch();
                if (!searchWasOpen) FilterSearch();
            }
            ResizeIsland(searchOpen ? GlassSearchWidth : toolsOpen ? ToolsWidthFor(page)
                : open ? ExpandedWidth : compactWidth);
            if (hadCallTools || searchWasOpen != searchOpen) RenderAlertActivities();
            SyncSpotifyHost();
            if (open && page == "Search" && !testing)
                FocusSearchInput();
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
            get { return !testing && settings.Animation && SystemParameters.ClientAreaAnimation && IsVisible && !fullScreen && !chargingIsolated && !hidden; }
        }

        void PrepareIslandTransition()
        {
            if (spotifyEmbeddedPlayer != null) spotifyEmbeddedPlayer.HideHost();
            if (!AnimateIsland || pendingIslandFrame != null || islandViewport.ActualWidth < 2 || islandViewport.ActualHeight < 2) return;
            pendingIslandSize = islandViewport.RenderSize;
            pendingSingleSurface = HasSingleIslandSurface;
            var dpi = VisualTreeHelper.GetDpi(islandViewport);
            var frame = new RenderTargetBitmap((int)Math.Ceiling(pendingIslandSize.Width * dpi.DpiScaleX),
                (int)Math.Ceiling(pendingIslandSize.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            frame.Render(islandViewport);
            frame.Freeze();
            pendingIslandFrame = frame;
        }

        bool HasSingleIslandSurface
        {
            get { return !ShowingAlertBubbles && !silentVolume && !(expanded && page == "Search")
                && (expanded || showingPlayer || showingTimer || track == null || !countdown.Active); }
        }

        void ResizeIsland(double width)
        {
            // Search is a top-priority overlay. Keep its glass pill at the
            // search width even when another activity tries to resize the
            // island (charging, calls, media, brightness, etc.).
            if (SearchOpen)
            {
                width = GlassSearchWidth;
                shell.Margin = ShowingCall
                    ? new Thickness(0, (ShowingCompactCall ? CompactCallHeight : CallHeight) + CallMediaGap, 0, 0)
                    : new Thickness(0);
            }
            requestedWidth = width;
            if (ShowingAlertBubbles && !SearchOpen) width = alertWidth;
            if (targetWidth == width && pendingIslandFrame == null) return;
            if (resizingIsland && pendingIslandFrame == null) PrepareIslandTransition();
            targetWidth = width;
            if (!AnimateIsland || pendingIslandFrame == null)
            {
                FinishIslandResize();
                return;
            }
            if (resizeQueued) return;
            resizeQueued = true;
            // Install the outgoing frame immediately. Deferring this to the
            // next dispatcher pass exposed one frame of the new layout,
            // which looked like a blink during alert dismissal.
            BeginIslandResize();
        }

        void BeginIslandResize()
        {
            resizeQueued = false;
            var frame = pendingIslandFrame;
            var from = pendingIslandSize;
            bool revealLyrics = pendingLyricsReveal && lyricsOpen;
            bool singleSurface = pendingSingleSurface && HasSingleIslandSurface;
            pendingSingleSurface = false;
            bool stableCallCard = pendingCallPanelTransition && ShowingCall && !ShowingCompactCall;
            pendingCallPanelTransition = false;
            Rect? silentBadgeOrigin = pendingSilentBadgeOrigin;
            pendingIslandFrame = null;
            pendingLyricsReveal = false;
            pendingSilentBadgeOrigin = null;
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
            RenderOptions.SetBitmapScalingMode(outgoingIsland, BitmapScalingMode.LowQuality);
            outgoingIsland.Visibility = Visibility.Visible;
            transitionSurface.Background = revealLyrics && lyricsPanel.Background != null ? lyricsPanel.Background : Brushes.Black;
            transitionSurface.Visibility = singleSurface ? Visibility.Visible : Visibility.Collapsed;
            resizeSingleSurface = singleSurface;
            resizeFrom = from;
            resizeTo = new Size(targetWidth, height);
            revealLyricsDuringResize = revealLyrics;
            if (!stableCallCard)
            {
                overlayRoot.ClearValue(CacheModeProperty);
                overlayRoot.ClearValue(RenderTransformProperty);
                outgoingIsland.ClearValue(RenderTransformProperty);
            }
            else
            {
                overlayRoot.ClearValue(CacheModeProperty);
                overlayRoot.ClearValue(RenderTransformProperty);
                outgoingIsland.ClearValue(RenderTransformProperty);
            }
            ResetCallPanelTransition();
            resizingCallPanel = stableCallCard;
            if (resizingCallPanel)
            {
                double top = CallHeight + CallMediaGap;
                outgoingIsland.Clip = new RectangleGeometry(new Rect(0, top, from.Width, Math.Max(0, from.Height - top)));
                callMediaPanel.RenderTransform = callToolsPanel.RenderTransform = callPanelSlide;
                alertLeftRow.RenderTransform = callLeftSlide;
                alertRightRow.RenderTransform = callRightSlide;
            }
            resizingIsland = true;
            // A very light blur masks sub-pixel edge changes while the two
            // surfaces crossfade. It is removed as soon as the transition ends.
            transitionMotionBlur.Radius = 0;
            islandViewport.Effect = RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly ? null : transitionMotionBlur;
            islandViewport.Clip = transitionClip;
            BeginSilentBadgeMotion(silentBadgeOrigin, targetWidth, height);
            DrawIslandTransition(0);
            if (revealLyrics) overlayRoot.UpdateLayout();

            var distance = Math.Max(Math.Abs(targetWidth - from.Width), Math.Abs(height - from.Height));
            var duration = TimeSpan.FromMilliseconds(IslandTransitionDuration(distance, interrupted, revealLyrics,
                silentBadgeMotionLayer.Visibility == Visibility.Visible));
            var resize = new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.HoldEnd };
            Timeline.SetDesiredFrameRate(resize, 60);
            resize.Completed += delegate { if (resizeGeneration == generation && pendingIslandFrame == null) FinishIslandResize(); };
            BeginAnimation(ResizeProgressProperty, resize);
        }

        void DrawIslandTransition(double progress)
        {
            if (!resizingIsland) return;
            double clamped = Math.Max(0, Math.Min(1, progress));
            double sizeProgress = 1 - Math.Pow(1 - clamped, 3.2);
            double width = resizeFrom.Width + (resizeTo.Width - resizeFrom.Width) * sizeProgress;
            double height = resizeFrom.Height + (resizeTo.Height - resizeFrom.Height) * sizeProgress;
            islandViewport.Width = width;
            islandViewport.Height = height;
            UpdateIslandTransitionClip(width, height);
            if (resizingCallPanel)
            {
                double fadeIn = TransitionEase(progress, .1, .9);
                outgoingIsland.Opacity = 1 - TransitionEase(progress, 0, .7);
                overlayRoot.Opacity = 1;
                transitionSurface.Opacity = 0;
                callMediaPanel.Opacity = callToolsPanel.Opacity = fadeIn;
                callPanelSlide.Y = -5 * (1 - sizeProgress);
                callLeftSlide.X = (resizeTo.Width - resizeFrom.Width) * (1 - sizeProgress) / 2;
                callRightSlide.X = -callLeftSlide.X;
            }
            else
            {
                bool shrinking = resizeTo.Width < resizeFrom.Width - .5 || resizeTo.Height < resizeFrom.Height - .5;
                if (resizeSingleSurface)
                {
                    transitionSurface.Opacity = 1;
                    outgoingIsland.Opacity = 1 - TransitionEase(progress, 0, shrinking ? .35 : .28);
                    overlayRoot.Opacity = TransitionEase(progress, shrinking ? .25 : .22, .85);
                }
                else
                {
                    double outgoingEnd = shrinking ? .86 : .72;
                    double overlayStart = shrinking ? .24 : .06;
                    double overlayEnd = shrinking ? .92 : .80;
                    outgoingIsland.Opacity = 1 - TransitionEase(progress, shrinking ? .38 : .08, outgoingEnd);
                    overlayRoot.Opacity = TransitionEase(progress, overlayStart, overlayEnd);
                    transitionSurface.Opacity = 0;
                }
            }
            DrawSilentBadgeMotion(progress);
            if (islandViewport.Effect != null)
            {
                double blurProgress = Math.Max(0, Math.Min(1, progress));
                double blurStrength = settings.MotionBlur == 0 ? 1.2 : settings.MotionBlur == 2 ? 4.2 : 2.6;
                transitionMotionBlur.Radius = blurStrength * 4 * blurProgress * (1 - blurProgress);
            }
        }

        internal static double IslandTransitionDuration(double distance, bool interrupted, bool lyrics, bool silentBadge)
        {
            double duration = 185 + Math.Min(95, distance * .22);
            if (silentBadge) duration = Math.Max(260, duration);
            return interrupted ? Math.Min(duration, 220) : duration;
        }

        internal static double TransitionEase(double progress, double start, double end)
        {
            double t = Math.Max(0, Math.Min(1, (progress - start) / (end - start)));
            // Quintic ease-in-out keeps velocity and acceleration gentle at
            // both ends, avoiding the visible snap during rapid transitions.
            return t * t * t * (t * (t * 6 - 15) + 10);
        }

        void ClipIslandTransition()
        {
            if (!resizingIsland) return;
            UpdateIslandTransitionClip(islandViewport.Width, islandViewport.Height);
        }

        void UpdateIslandTransitionClip(double width, double height)
        {
            double radius = resizeSingleSurface ? Math.Min(25, Math.Min(width, height) / 2) : 0;
            transitionClip.Rect = new Rect(0, 0, width, height);
            transitionClip.RadiusX = transitionClip.RadiusY = radius;
        }

        void ResetCallPanelTransition()
        {
            if (!resizingCallPanel) return;
            resizingCallPanel = false;
            outgoingIsland.Clip = null;
            callMediaPanel.Opacity = callToolsPanel.Opacity = 1;
            callMediaPanel.ClearValue(RenderTransformProperty);
            callToolsPanel.ClearValue(RenderTransformProperty);
            alertLeftRow.ClearValue(RenderTransformProperty);
            alertRightRow.ClearValue(RenderTransformProperty);
        }

        void FinishIslandResize()
        {
            resizeGeneration++;
            resizingIsland = false;
            pendingIslandFrame = null;
            pendingLyricsReveal = false;
            pendingSilentBadgeOrigin = null;
            pendingCallPanelTransition = false;
            pendingSingleSurface = resizeSingleSurface = false;
            ResetCallPanelTransition();
            StopSilentBadgeMotion();
            BeginAnimation(ResizeProgressProperty, null);
            islandViewport.ClearValue(WidthProperty);
            islandViewport.ClearValue(HeightProperty);
            islandViewport.Clip = null;
            transitionMotionBlur.Radius = 0;
            islandViewport.ClearValue(EffectProperty);
            overlayRoot.ClearValue(CacheModeProperty);
            overlayRoot.ClearValue(RenderTransformProperty);
            outgoingIsland.ClearValue(RenderTransformProperty);
            overlayStretchScale.ScaleX = overlayStretchScale.ScaleY = 1;
            outgoingStretchScale.ScaleX = outgoingStretchScale.ScaleY = 1;
            overlayRoot.Opacity = 1;
            overlayRoot.Width = targetWidth;
            overlayRoot.ClearValue(HeightProperty);
            outgoingIsland.Source = null;
            transitionSurface.Background = Brushes.Black;
            outgoingIsland.Visibility = transitionSurface.Visibility = Visibility.Collapsed;
            Width = targetWidth;
            ClearValue(HeightProperty);
            SizeToContent = SizeToContent.Height;
            UpdateLayout();
            SyncSpotifyHost();
            if (!expanded && !showingPlayer && !showingTimer && resizeFrom.Width >= 400)
                WindowsDesktop.TrimCurrentWorkingSet();
        }

        void Position(bool refreshDisplay = false)
        {
            if (testing || handle == IntPtr.Zero) return;
            if (refreshDisplay || activeDisplay == null)
                activeDisplay = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == settings.Display) ?? Forms.Screen.PrimaryScreen;
            if (activeDisplay != null) WindowsDesktop.Position(handle, activeDisplay, settings.Offset);
            SyncSpotifyHost();
        }

        internal static bool ApplyFullscreenOverride(bool displayingFullscreen, bool shortcutPressed, ref bool showInFullscreen)
        {
            showInFullscreen = displayingFullscreen && (showInFullscreen != shortcutPressed);
            return displayingFullscreen && !showInFullscreen;
        }

        void UpdateVisibility(bool toggleFullscreenOverride = false)
        {
            if (testing || handle == IntPtr.Zero) return;
            bool wasFullScreen = fullScreen;
            bool displayingFullscreen = activeDisplay != null
                && WindowsDesktop.IsFullScreenOn(handle, foregroundBeforeIsland, activeDisplay, incomingCall);
            fullScreen = ApplyFullscreenOverride(displayingFullscreen, toggleFullscreenOverride, ref showInFullscreen);
            if (chargingShown && fullScreen && !chargingIsolated) IsolateChargingNotice();
            if (wasFullScreen != fullScreen)
            {
                if (fullScreen)
                {
                    leaveDelay.Stop();
                    if (!SearchOpen && (expanded || showingPlayer || showingTimer)) Expand(false, page);
                    FinishIslandResize();
                }
                RenderAlertActivities();
            }
            if (temporarilyHidden && !hidden) return;
            if (hidden || (fullScreen && !ShowingPriorityAlert && !SearchOpen))
            {
                if (!IsVisible) return;
                leaveDelay.Stop();
                Expand(false, page);
                FinishIslandResize();
                Hide();
                SyncSpotifyHost();
            }
            else if (!IsVisible)
            {
                Show();
                Position(true);
                if (ShowingPriorityAlert || SearchOpen || showInFullscreen) WindowsDesktop.RaiseIsland(handle);
                SyncSpotifyHost();
            }
        }

        bool CanTemporarilyHideIsland()
        {
            return !temporarilyHidden && !hidden && IsVisible && islandViewport.IsHitTestVisible;
        }

        void TemporarilyHideIsland()
        {
            if (!CanTemporarilyHideIsland()) return;
            temporarilyHidden = true;
            leaveDelay.Stop();
            SyncSpotifyHost();
            islandViewport.IsHitTestVisible = false;
            Action hide = () => {
                if (!temporarilyHidden) return;
                if (IsVisible) Hide();
                temporaryHideTimer.Start();
            };
            if (settings.Animation && SystemParameters.ClientAreaAnimation) AnimateTemporaryVisibility(false, hide);
            else hide();
        }

        void RestoreTemporarilyHiddenIsland()
        {
            temporaryHideTimer.Stop();
            temporarilyHidden = false;
            UpdateVisibility();
            if (IsVisible && settings.Animation && SystemParameters.ClientAreaAnimation)
                AnimateTemporaryVisibility(true, ResetTemporaryVisibility);
            else ResetTemporaryVisibility();
        }

        void AnimateTemporaryVisibility(bool showing, Action complete)
        {
            var animation = new DoubleAnimation(showing ? 0 : 1, showing ? 1 : 0, TimeSpan.FromMilliseconds(220))
                { EasingFunction = new CubicEase { EasingMode = showing ? EasingMode.EaseOut : EasingMode.EaseIn } };
            temporaryHideScale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
            islandViewport.BeginAnimation(OpacityProperty, animation);
            animation.Completed += delegate { complete(); };
            temporaryHideScale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        }

        void ResetTemporaryVisibility()
        {
            temporaryHideScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            temporaryHideScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            islandViewport.BeginAnimation(OpacityProperty, null);
            islandViewport.IsHitTestVisible = true;
        }

        async void Tick(object sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            if (signal.WaitOne(0)) Summon("Live");
            UpdateVisibility();
            AdvancePowerNotice(now);
            AdvanceCallEndedNotice(now);
            UpdateCallPresentation(now);
            TickTools(now);
            bool renderDue = countdown.FinishIfDue();
            if (renderDue)
            {
                EnqueueCompletion(CurrentTimerName, countdown.Duration);
            }
            ExpireLevelBanner(now);
            if (now >= nextSensors)
            {
                nextSensors = now.AddMilliseconds(900);
                Position(true);
                if (IsVisible)
                {
                    WindowsDesktop.RaiseIsland(handle);
                    SyncSpotifyHost();
                }
                ReadPower(now);
            }
            ApplyVolume();
            ReadOutputVolume(now);
            PollBrightness(now);
            if (renderDue || countdown.Running || (incomingCall != null && incomingCall.Connected) || mediaSessionMissingSince != DateTime.MinValue
                || (track != null && track.Playing && (showingPlayer || MusicPlayerOpen || (expanded && page == "Live") || ShowingCallMediaPlayer || lyricsOpen)))
                Render();
            PollBluetooth(now);
            RenderBluetooth(now);
            ShowPendingLevel(now);
            UpdateVisibility();
            RefreshSearchGlass(now);
            PollIncomingCall(now);
            if (settings.Media && now >= nextMedia && !mediaBusy) await RefreshMedia();
        }

        async Task RefreshMedia()
        {
            mediaBusy = true;
            bool hadTrack = track != null;
            try
            {
                if (media == null) media = new MediaSessions();
                var state = await media.ReadAsync();
                var embedded = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
                if (settings.Media && embedded != null && embedded.Playing == true)
                {
                    if (state == null || !IsEmbeddedSpotifyTrack(state, embedded))
                        state = SpotifyMusicTrack();
                    else
                    {
                        if (state.Artwork == null && !String.IsNullOrEmpty(embedded.ArtworkUrl) && embedded.ArtworkUrl == cachedSpotifyArtUrl)
                            state.Artwork = cachedSpotifyArt;
                        if (embedded.Duration > 0 && state.Duration <= 0)
                        {
                            state.Duration = embedded.Duration;
                            state.Position = embedded.Position;
                            state.PositionSampledAt = embedded.SampledAt;
                            state.PositionRate = 1;
                        }
                        if (embedded.CanSeek) state.CanSeek = true;
                    }
                }
                else if (settings.Media && (state == null || !IsNativeSpotify(state) || !state.Playing))
                {
                    var spotifySession = await media.FindSessionAsync(s => IsNativeSpotify(s) && s.Playing);
                    if (spotifySession != null) state = spotifySession;
                }
                track = settings.Media ? state : null;
                ReconcileRequestedPlayback(track, Stopwatch.GetTimestamp());
                if (MusicPlayerOpen) await RefreshNativeSpotifyAsync();
                mediaError = "";
                nextMedia = DateTime.UtcNow.AddMilliseconds(lyricsOpen ? 250 : (track != null && track.Playing) ? 900 : 1800);
            }
            catch (Exception)
            {
                media = null;
                track = null;
                mediaError = "Windows media sessions unavailable";
                nextMedia = DateTime.UtcNow.AddSeconds(15);
            }
            finally { mediaBusy = false; }
            ObserveMusic(track);
            Render();
            if (!hadTrack && track != null && musicPill.IsMouseOver) PreviewPlayer();
        }

        async Task MediaCommand(string command, double seconds)
        {
            try
            {
                var embedded = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
                if (track != null && IsEmbeddedSpotifyTrack(track, embedded) && spotifyEmbeddedPlayer != null)
                {
                    string action = command == "TrySkipPreviousAsync" ? "previous"
                        : command == "TrySkipNextAsync" ? "next"
                        : command == "TryChangePlaybackPositionAsync" ? "seek" : "";
                    if (action != "" && await spotifyEmbeddedPlayer.ControlAsync(action, seconds) == "controlled")
                    {
                        status.Text = "";
                        nextMedia = DateTime.MinValue;
                        return;
                    }
                }
                var controls = media;
                if (incomingCall != null && incomingCall.Connected && track != null)
                {
                    string identity = track.Identity;
                    controls = new MediaSessions();
                    if (await controls.FindSessionAsync(state => state.Identity == identity, true) == null) controls = null;
                }
                bool accepted = controls != null && await controls.ControlAsync(command, seconds);
                status.Text = accepted ? "" : "The media app declined that control.";
                nextMedia = DateTime.MinValue;
            }
            catch (Exception) { status.Text = "The media session is no longer available."; }
        }

        async Task ToggleMediaPlayback()
        {
            if (playPausePending || track == null) return;
            var current = track;
            bool playing = !current.Playing;
            double requestedPosition = current.PositionAt(Stopwatch.GetTimestamp());
            playPausePending = true;
            try
            {
                bool accepted = false;
                var embedded = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
                if (IsEmbeddedSpotifyTrack(current, embedded) && spotifyEmbeddedPlayer != null)
                    accepted = await spotifyEmbeddedPlayer.ControlAsync(playing ? "resume" : "pause") == "controlled";
                if (!accepted && media != null)
                {
                    var controls = new MediaSessions();
                    bool duringCall = incomingCall != null && incomingCall.Connected;
                    var live = duringCall ? await controls.FindSessionAsync(state => state.Identity == current.Identity, true)
                        : await controls.ReadAsync();
                    accepted = live != null && live.Identity == current.Identity
                        && await controls.SetPlaybackConfirmedAsync(playing, !duringCall);
                    if (!accepted && live != null && live.Identity == current.Identity)
                    {
                        accepted = await WindowsDesktop.TryControlBrowserPlaybackAsync(current, playing);
                    }
                }
                status.Text = accepted ? "" : "The media app did not respond to play/pause.";
                if (MusicPlayerOpen) musicStatus.Text = accepted ? "" : status.Text;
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
            if (settings.Media && !mediaBusy) await RefreshMedia();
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

        void ReadPower(DateTime now)
        {
            var power = Forms.SystemInformation.PowerStatus;
            bool battery = (power.BatteryChargeStatus & Forms.BatteryChargeStatus.NoSystemBattery) == 0
                && power.BatteryChargeStatus != Forms.BatteryChargeStatus.Unknown;
            var line = power.PowerLineStatus;
            var percent = (int)Math.Round(power.BatteryLifePercent * 100);
            powerLabel.Text = battery ? "Battery  " + percent + "%  ·  " + (line == Forms.PowerLineStatus.Online ? "Plugged in" : "On battery")
                : "Power  ·  " + (line == Forms.PowerLineStatus.Online ? "AC connected" : "Status unavailable");
            ProcessPowerReading(battery, line, percent, now);
        }

        void ProcessPowerReading(bool battery, Forms.PowerLineStatus line, int percent, DateTime now)
        {
            bool validCharge = battery && percent >= 0 && percent <= 100;
            if (validCharge && percent > 20) lowBatteryNotified = false;
            bool lowOnBattery = validCharge && percent <= 20 && line == Forms.PowerLineStatus.Offline;
            if (lowBatteryAfterDisconnect.HasValue)
                lowBatteryAfterDisconnect = lowOnBattery ? (int?)percent : null;
            if (pendingLowBattery.HasValue)
                pendingLowBattery = lowOnBattery ? (int?)percent : null;
            if (lowOnBattery && !lowBatteryNotified && chargingShown && currentPowerNotice == PowerNotice.Disconnected)
                lowBatteryAfterDisconnect = percent;
            bool warnLow = settings.Power && lowOnBattery
                && !lowBatteryNotified && !lowBatteryAfterDisconnect.HasValue && !hidden;
            int currentPower = (int)line;
            if (settings.Power && powerState >= 0 && powerState != (int)Forms.PowerLineStatus.Unknown
                && powerState != currentPower && line != Forms.PowerLineStatus.Unknown)
            {
                if (line == Forms.PowerLineStatus.Online)
                {
                    lowBatteryAfterDisconnect = null;
                    ShowChargingNotice(percent, now);
                }
                else if (!hidden)
                {
                    ShowChargingNotice(percent, now, PowerNotice.Disconnected);
                    lowBatteryAfterDisconnect = lowOnBattery ? (int?)percent : null;
                    warnLow = false;
                }
            }
            if (warnLow)
            {
                lowBatteryNotified = true;
                ShowChargingNotice(percent, now, PowerNotice.LowBattery);
            }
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
            catch (COMException)
            {
                volume.IsEnabled = mute.IsEnabled = false;
                volumeState = -1;
                silentVolume = silentAlertPending = false;
                if (levelBannerShown && levelKind == LevelKind.Silent) FinishLevelBanner();
            }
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

        static string TimeLabel(TimeSpan time, bool countdownDisplay)
        {
            int seconds = (int)(countdownDisplay ? Math.Ceiling(time.TotalSeconds) : Math.Floor(time.TotalSeconds));
            return (seconds / 60) + ":" + (seconds % 60).ToString("00");
        }

        bool MediaSessionRecovering(DateTime now)
        {
            return mediaSessionMissingSince != DateTime.MinValue && now - mediaSessionMissingSince < MediaSessionGrace;
        }

        void Render()
        {
            bool hasMedia = track != null;
            var now = DateTime.UtcNow;
            if (hasMedia) mediaSessionMissingSince = DateTime.MinValue;
            else if ((showingPlayer || ShowingCallMediaPlayer) && mediaSessionMissingSince == DateTime.MinValue)
                mediaSessionMissingSince = now;
            header.Cursor = hasMedia ? Cursors.Hand : Cursors.Arrow;
            compactActive = hasMedia && track.Playing;
            if (!hasMedia || compactActive || minimizedMediaIdentity != track.Identity) minimizedMediaIdentity = null;
            bool showCompactMedia = hasMedia && minimizedMediaIdentity == null;
            bool split = showCompactMedia && countdown.Active;
            bool showMusicPill = showCompactMedia || !countdown.Active;
            double musicWidth = showCompactMedia ? CompactMediaWidth : IdleWidth;
            double badgeWidth = split ? TimerBadgeWidth : TimerSoloWidth;
            double badgeGap = countdown.Active && showMusicPill ? ActivityGap : 0;
            double nextCompactWidth = (showMusicPill ? musicWidth : 0) + (countdown.Active ? badgeWidth + badgeGap : 0)
                + (silentVolume ? SilentBadgeSize + ActivityGap : 0);
            if (!expanded && !showingPlayer && !showingTimer && !ShowingAlertBubbles
                && Math.Abs(nextCompactWidth - compactWidth) > .5) PrepareIslandTransition();
            compactCover.Visibility = compactBars.Visibility = showCompactMedia ? Visibility.Visible : Visibility.Collapsed;
            compactBars.Paused = hasMedia && !compactActive;
            compactSilentBubble.Visibility = silentVolume ? Visibility.Visible : Visibility.Collapsed;
            musicPill.Width = musicWidth;
            musicPill.Visibility = showMusicPill ? Visibility.Visible : Visibility.Collapsed;
            timerBadge.Visibility = countdown.Active ? Visibility.Visible : Visibility.Collapsed;
            timerBadge.Width = badgeWidth;
            timerBadge.Margin = new Thickness(badgeGap, 0, 0, 0);
            compactTimerText.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
            compactWidth = nextCompactWidth;
            RenderTimer();
            if (showingPlayer && !hasMedia && !shell.IsMouseOver && !playPausePending && !MediaSessionRecovering(now))
                DismissPanel();
            if (!expanded && !showingPlayer && !showingTimer)
            {
                shell.Background = Brushes.Transparent;
                ResizeIsland(compactWidth);
            }
            if (!testing)
            {
                bool meterVisible = (ShowingCompactCall && compactCallBanner.IsVisible)
                    || (compactActive && (compactBars.IsVisible || playerBars.IsVisible || lyricsBars.IsVisible
                        || (ShowingAlertBubbles && levelBarsBubble.IsVisible)));
                if (meterVisible && spectrumCapture == null)
                {
                    spectrumCapture = new AudioSpectrumCapture();
                    audioMeterTimer.Tick -= AnimateAudioBars;
                    audioMeterTimer.Tick += AnimateAudioBars;
                    audioMeterTimer.Start();
                }
                else if (!meterVisible && (!temporarilyHidden || !compactActive)) StopAudioMeter();
            }
            var artwork = track == null ? null : track.Artwork;
            if (artwork != visualizerArtwork)
            {
                visualizerArtwork = artwork;
                var playerPalette = ArtworkPalette.ForPlayerWave(artwork, SpectrumAnalyzer.BandCount);
                compactBars.SetPalette(playerPalette);
                levelBars.SetPalette(playerPalette);
                lyricsBars.SetPalette(ArtworkPalette.For(artwork, SpectrumAnalyzer.DetailedBandCount));
                ApplyLyricsPalette(ArtworkPalette.For(artwork, SpectrumAnalyzer.BandCount), artwork);
            }
            SetCover(compactCover, compactGlyph, track);
            RenderAlertActivities();
            RenderCallTimer();
            timerLabel.Text = countdown.Active ? CurrentTimerName + (countdown.Running ? "" : " · Paused") : "Timer ready";
            ((TextBlock)pauseTimer.Content).Text = countdown.Running ? "Pause" : "Resume";
            pauseTimer.IsEnabled = clearTimer.IsEnabled = countdown.Active;
            RenderRegularPlayer();
            UpdateLyrics();
        }

        bool MusicPlayerOpen { get { return expanded && page == "Music" && !ShowingCallMediaPlayer; } }

        bool UseSpotifyTransport { get { return MusicPlayerOpen || (ShowingCallMediaPlayer && CallSpotifyTrack() != null); } }

        MediaState RegularPlayerTrack { get { return MusicPlayerOpen ? SpotifyMusicTrack()
            : ShowingCallMediaPlayer ? CallSpotifyTrack() ?? track : track; } }

        MusicBookmark IdleMusicSong { get { return savedPlayerSong ?? musicHistory.FirstOrDefault(); } }
        ImageSource regularPlayerArtwork;

        async Task StepRegularPlayerAsync(int step)
        {
            if (UseSpotifyTransport)
            {
                if (RegularPlayerTrack != null) await ControlSpotifyMusicAsync(step > 0 ? "previous" : "next");
                else
                {
                    var saved = NeighborSavedSong(IdleMusicSong, step);
                    if (saved != null) ContinueMusic(saved, true);
                }
                return;
            }
            await MediaCommand(step > 0 ? "TrySkipPreviousAsync" : "TrySkipNextAsync", 0);
        }

        async Task ToggleRegularPlayerAsync()
        {
            if (UseSpotifyTransport)
            {
                var spotify = RegularPlayerTrack;
                if (spotify == null && IdleMusicSong != null) ContinueMusic(IdleMusicSong);
                else await ControlSpotifyMusicAsync(spotify != null && spotify.Playing ? "pause" : "resume");
                return;
            }
            await ToggleMediaPlayback();
        }

        void RenderRegularPlayer()
        {
            var active = RegularPlayerTrack;
            var saved = MusicPlayerOpen && active == null ? IdleMusicSong : null;
            bool playing = active != null && active.Playing;
            var artwork = active != null ? active.Artwork : saved == null ? null : saved.CoverImage;
            if (artwork != regularPlayerArtwork)
            {
                regularPlayerArtwork = artwork;
                playerBars.SetPalette(ArtworkPalette.ForPlayerWave(artwork, SpectrumAnalyzer.BandCount));
            }
            SetCover(playerCover, playerGlyph, active ?? (saved == null ? null : new MediaState { Artwork = artwork }));
            playerBars.Paused = !playing && (active != null || MusicPlayerOpen);
            mediaTitle.Text = active != null ? (String.IsNullOrWhiteSpace(active.Title) ? "Now playing" : active.Title)
                : saved != null ? saved.Title : MusicPlayerOpen ? "Spotify"
                    : !settings.Media ? "Media disabled" : mediaError == "" ? "No media playing" : mediaError;
            mediaArtist.Text = active != null ? active.Artist : saved == null ? "" : saved.Artist;
            previous.IsEnabled = active != null ? active.CanPrevious : saved != null && !continuingMusic && NeighborSavedSong(saved, 1) != null;
            next.IsEnabled = active != null ? active.CanNext : saved != null && !continuingMusic && NeighborSavedSong(saved, -1) != null;
            toggle.IsEnabled = MusicPlayerOpen ? settings.Media && !continuingMusic : active != null;
            lyricsButton.IsEnabled = !MusicPlayerOpen || (active != null && track != null && active.Identity == track.Identity);
            if (mediaTogglePlaying != playing)
            {
                mediaTogglePlaying = playing;
                toggle.Content = ActivityIcon(playing ? PlayerPauseGlyph : PlayerPlayGlyph, Brushes.White, true, 32);
            }
            AutomationName(toggle, playing ? "Pause" : "Play");
            UpdatePlaybackSlider(seek, mediaElapsed, mediaRemaining, active, saved);
        }

        void UpdatePlaybackSlider(Slider slider, TextBlock elapsed, TextBlock remaining)
        {
            UpdatePlaybackSlider(slider, elapsed, remaining, track, null);
        }

        void UpdatePlaybackSlider(Slider slider, TextBlock elapsed, TextBlock remaining, MediaState active, MusicBookmark saved)
        {
            bool hasTrack = active != null || saved != null;
            double duration = active != null ? active.Duration : saved == null ? 0 : saved.Duration;
            slider.IsEnabled = CanSeekPlayer(active);
            if (!slider.IsMouseCaptureWithin)
            {
                slider.Maximum = Math.Max(1, duration);
                slider.Value = active != null ? active.Position : saved == null ? 0 : saved.Position;
            }
            double position = slider.Value;
            elapsed.Text = hasTrack ? TimeLabel(TimeSpan.FromSeconds(position), false) : "–";
            remaining.Text = duration <= 0 ? "–"
                : "−" + TimeLabel(TimeSpan.FromSeconds(Math.Max(0, duration - position)), false);
            slider.ToolTip = hasTrack ? elapsed.Text + " / " + TimeLabel(TimeSpan.FromSeconds(duration), false) : null;
        }

        const double GlassSearchWidth = 456, SearchResultRowHeight = 50;
        const int VisibleSearchResults = 4;
        TextBlock searchPlaceholder, searchStatus;
        Border searchMatches, searchGlassBackdrop, searchResultsBackdrop;
        readonly EverythingSearch everythingSearch = new EverythingSearch();
        List<IslandSearchResult> everythingMatches;
        int searchGeneration;
        bool searchingEverything;
        StackPanel searchBelowField;
        bool readingSearchGlass;
        int searchGlassGeneration;
        DateTime nextSearchGlassRead;

        void BuildSearchPane(out TextBox input, out ListBox matches)
        {
            search.Margin = new Thickness(1, 1, 1, 2);
            var icon = ActivityIcon("M 13,8 A 5,5 0 1 1 3,8 A 5,5 0 1 1 13,8 M 11.6,11.7 L 16,16",
                Paint("#BBBBBB"), false, 19);
            icon.StrokeThickness = 1.6;
            icon.Margin = new Thickness(0, 0, 12, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(icon, Dock.Left);

            const string inputTemplate = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""TextBox"">
  <ScrollViewer x:Name=""PART_ContentHost"" Background=""Transparent"" VerticalAlignment=""Center"" Focusable=""False"" />
</ControlTemplate>";
            input = new TextBox { Foreground = White, CaretBrush = White, SelectionBrush = Paint("#626779"),
                Background = Brushes.Transparent, FontSize = 23, MinHeight = 46, MaxLength = 512, VerticalContentAlignment = VerticalAlignment.Center,
                Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(inputTemplate) };
            AutomationName(input, "Search apps, files, and folders");
            searchPlaceholder = Label("Search", 23, Paint("#AAAAAA"));
            searchPlaceholder.VerticalAlignment = VerticalAlignment.Center;
            searchPlaceholder.IsHitTestVisible = false;
            var field = new Grid();
            field.Children.Add(input);
            field.Children.Add(searchPlaceholder);
            var entry = new DockPanel { LastChildFill = true };
            entry.Children.Add(icon);
            entry.Children.Add(field);
            var capsule = SearchGlass(31);
            capsule.Background = new LinearGradientBrush(new GradientStopCollection {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Colors.Black, .48),
                new GradientStop(Color.FromArgb(226, 4, 4, 4), .60),
                new GradientStop(Color.FromArgb(171, 9, 9, 9), .79),
                new GradientStop(Color.FromArgb(118, 16, 16, 16), 1)
            }, new Point(.5, 0), new Point(.5, 1));
            capsule.BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                new GradientStop(Color.FromRgb(33, 33, 33), 0),
                new GradientStop(Color.FromRgb(47, 47, 47), .55),
                new GradientStop(Color.FromRgb(91, 91, 91), 1)
            }, new Point(.5, 0), new Point(.5, 1));
            capsule.Padding = new Thickness(20, 7, 20, 7);
            capsule.Child = entry;
            capsule.MouseLeftButtonDown += delegate { searchBox.Focus(); };
            searchGlassBackdrop = new Border { CornerRadius = capsule.CornerRadius, IsHitTestVisible = false,
                OpacityMask = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Colors.Transparent, 0),
                    new GradientStop(Colors.Transparent, .48),
                    new GradientStop(Color.FromArgb(185, 0, 0, 0), 1)
                }, new Point(.5, 0), new Point(.5, 1)) };
            var glassField = new Grid();
            glassField.Children.Add(searchGlassBackdrop);
            glassField.Children.Add(capsule);
            search.Children.Add(glassField);

            const string rowStyle = @"
<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
       xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""ListBoxItem"">
  <Setter Property=""Foreground"" Value=""#F3F3F3""/>
  <Setter Property=""HorizontalContentAlignment"" Value=""Stretch""/>
  <Setter Property=""Height"" Value=""50""/>
  <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""ListBoxItem"">
        <Border x:Name=""Row""
                CornerRadius=""10"" Margin=""0,1"" Padding=""10,0,10,0"" Background=""Transparent"">
          <ContentPresenter HorizontalAlignment=""Stretch"" VerticalAlignment=""Stretch""/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Row"" Property=""Background"" Value=""#151515""/></Trigger>
          <Trigger Property=""IsSelected"" Value=""True""><Setter TargetName=""Row"" Property=""Background"" Value=""#232323""/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";
            var scroller = new FrameworkElementFactory(typeof(IslandListScrollViewer), "ResultScroller");
            scroller.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scroller.SetValue(UIElement.FocusableProperty, false);
            scroller.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            scroller.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroller.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, e) =>
                ((IslandListScrollViewer)sender).Animate = () => settings.Animation));
            scroller.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            matches = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                Template = new ControlTemplate(typeof(ListBox)) { VisualTree = scroller },
                Foreground = White, FontSize = 15, ClipToBounds = true, ItemTemplate = BuildSearchResultTemplate(),
                ItemContainerStyle = (Style)System.Windows.Markup.XamlReader.Parse(rowStyle) };
            ScrollViewer.SetCanContentScroll(matches, true);
            VirtualizingPanel.SetScrollUnit(matches, ScrollUnit.Pixel);
            ScrollViewer.SetHorizontalScrollBarVisibility(matches, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(matches, ScrollBarVisibility.Hidden);
            matches.PreviewKeyDown += (sender, e) => {
                if (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Home || e.Key == Key.End
                    || e.Key == Key.PageUp || e.Key == Key.PageDown) StopSearchScroll();
            };
            AutomationName(matches, "Search results");
            searchMatches = SearchGlass(20);
            searchMatches.Background = Brushes.Transparent;
            searchResultsBackdrop = new Border { CornerRadius = new CornerRadius(19), IsHitTestVisible = false,
                OpacityMask = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Colors.Transparent, 0),
                    new GradientStop(Color.FromArgb(85, 0, 0, 0), .52),
                    new GradientStop(Color.FromArgb(200, 0, 0, 0), 1)
                }, new Point(.5, 0), new Point(.5, 1)) };
            var resultsTint = new Border { CornerRadius = searchResultsBackdrop.CornerRadius, Padding = new Thickness(6),
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromArgb(247, 6, 6, 7), 0),
                    new GradientStop(Color.FromArgb(221, 8, 8, 10), .43),
                    new GradientStop(Color.FromArgb(165, 15, 15, 18), 1)
                }, new Point(.5, 0), new Point(.5, 1)), Child = matches };
            var resultsGlass = new Grid();
            resultsGlass.Children.Add(searchResultsBackdrop);
            resultsGlass.Children.Add(resultsTint);
            searchMatches.Child = resultsGlass;

            searchStatus = Label("", 13, Paint("#CCCCCC"));
            searchStatus.Margin = new Thickness(12, 4, 12, 4);
            searchStatus.TextWrapping = TextWrapping.Wrap;
            searchBelowField = new StackPanel { Margin = new Thickness(0, 7, 0, 0), Visibility = Visibility.Collapsed };
            searchBelowField.Children.Add(searchMatches);
            searchBelowField.Children.Add(searchStatus);
            search.Children.Add(searchBelowField);
        }

        DataTemplate BuildSearchResultTemplate()
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            var tile = new FrameworkElementFactory(typeof(Grid));
            tile.SetValue(FrameworkElement.WidthProperty, 32.0);
            tile.SetValue(FrameworkElement.HeightProperty, 32.0);
            tile.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 11, 0));
            tile.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            tile.SetValue(DockPanel.DockProperty, Dock.Left);

            var placeholder = new FrameworkElementFactory(typeof(Border));
            placeholder.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            placeholder.SetValue(Border.BackgroundProperty, Paint("#292929"));
            var glyph = new FrameworkElementFactory(typeof(TextBlock));
            glyph.SetValue(TextBlock.TextProperty, "\uECAA");
            glyph.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe MDL2 Assets"));
            glyph.SetValue(TextBlock.ForegroundProperty, Paint("#BBBBBB"));
            glyph.SetValue(TextBlock.FontSizeProperty, 15.0);
            glyph.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            placeholder.AppendChild(glyph);
            tile.AppendChild(placeholder);

            var icon = new FrameworkElementFactory(typeof(Image));
            icon.SetValue(Image.StretchProperty, Stretch.Uniform);
            icon.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(LoadSearchResultIcon));
            tile.AppendChild(icon);
            row.AppendChild(tile);

            var label = new FrameworkElementFactory(typeof(Border));
            label.SetValue(Border.BorderBrushProperty, Paint("#242424"));
            label.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
            label.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Location"));
            var lines = new FrameworkElementFactory(typeof(StackPanel));
            lines.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
            title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            title.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            lines.AppendChild(title);
            var location = new FrameworkElementFactory(typeof(TextBlock), "ResultPath");
            location.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Location"));
            location.SetValue(TextBlock.FontSizeProperty, 11.0);
            location.SetValue(TextBlock.ForegroundProperty, Paint("#AAAAAA"));
            location.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            lines.AppendChild(location);
            label.AppendChild(lines);
            row.AppendChild(label);
            var template = new DataTemplate { VisualTree = row };
            var appRow = new DataTrigger { Binding = new System.Windows.Data.Binding("Location"), Value = null };
            appRow.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "ResultPath"));
            template.Triggers.Add(appRow);
            return template;
        }

        async void LoadSearchResultIcon(object sender, RoutedEventArgs e)
        {
            var image = (Image)sender;
            var result = image.DataContext as IslandSearchResult;
            if (testing || result == null || result.Command != null) return;
            var app = result.App;
            if (app != null)
            {
                if (app.SearchIcon == null) app.SearchIcon = Task.Run(() => WindowsDesktop.ReadAppIcon(app));
                result.Icon = app.SearchIcon;
            }
            else if (result.Icon == null)
                result.Icon = Task.Run(() => WindowsDesktop.ReadSearchPathIcon(result.Location, result.Folder));
            var poster = await result.Icon;
            if (poster == null || image.DataContext != result) return;
            image.Source = poster;
            var tile = image.Parent as Grid;
            if (tile != null) tile.Children[0].Visibility = Visibility.Collapsed;
        }

        static Border SearchGlass(double radius)
        {
            return new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
                Background = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Colors.Black, 0),
                    new GradientStop(Colors.Black, .61),
                    new GradientStop(Color.FromArgb(246, 10, 10, 10), .84),
                    new GradientStop(Color.FromArgb(235, 25, 25, 25), 1)
                }, new Point(.5, 0), new Point(.5, 1)),
                BorderBrush = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Color.FromRgb(13, 13, 13), 0),
                    new GradientStop(Color.FromRgb(20, 20, 20), .53),
                    new GradientStop(Color.FromRgb(61, 61, 61), 1)
                }, new Point(.8, 0), new Point(.28, 1)) };
        }

        void ClearSearchGlass()
        {
            searchGlassGeneration++;
            nextSearchGlassRead = DateTime.MinValue;
            searchGlassBackdrop.Background = searchResultsBackdrop.Background = null;
        }

        bool SearchGlassVisible
        {
            get { return IsVisible && SearchOpen && !temporarilyHidden && searchGlassBackdrop.IsVisible; }
        }

        async void RefreshSearchGlass(DateTime now)
        {
            if (!SearchGlassVisible)
            {
                if (searchGlassBackdrop.Background != null || searchResultsBackdrop.Background != null
                    || readingSearchGlass && nextSearchGlassRead != DateTime.MinValue)
                    ClearSearchGlass();
                return;
            }
            if (readingSearchGlass || now < nextSearchGlassRead || resizingIsland
                || searchGlassBackdrop.ActualWidth < 32 || searchGlassBackdrop.ActualHeight < 16) return;

            var bounds = SearchBackdropBounds(searchGlassBackdrop);
            var resultBounds = searchResultsBackdrop.IsVisible && searchResultsBackdrop.ActualHeight > 16
                ? SearchBackdropBounds(searchResultsBackdrop) : System.Drawing.Rectangle.Empty;
            var windowBottom = PointToScreen(new Point(ActualWidth, ActualHeight));
            int bottom = (int)Math.Ceiling(windowBottom.Y);
            bool searchOnly = searchBelowField.Visibility != Visibility.Visible;
            int generation = searchGlassGeneration;
            readingSearchGlass = true;
            nextSearchGlassRead = now.AddMilliseconds(380);
            try
            {
                var samples = await Task.Run(() => Tuple.Create(ReadSearchGlass(bounds, bottom, searchOnly),
                    resultBounds.IsEmpty ? null : ReadSearchGlass(resultBounds, bottom, false)));
                if (generation != searchGlassGeneration || !SearchGlassVisible) return;
                searchGlassBackdrop.Background = SearchBackdropBrush(samples.Item1);
                searchResultsBackdrop.Background = searchResultsBackdrop.IsVisible ? SearchBackdropBrush(samples.Item2) : null;
            }
            finally { readingSearchGlass = false; }
        }

        static System.Drawing.Rectangle SearchBackdropBounds(FrameworkElement panel)
        {
            var topLeft = panel.PointToScreen(new Point(0, 0));
            var bottomRight = panel.PointToScreen(new Point(panel.ActualWidth, panel.ActualHeight));
            return System.Drawing.Rectangle.FromLTRB((int)Math.Floor(topLeft.X), (int)Math.Floor(topLeft.Y),
                (int)Math.Ceiling(bottomRight.X), (int)Math.Ceiling(bottomRight.Y));
        }

        static ImageBrush SearchBackdropBrush(BitmapSource sample)
        {
            if (sample == null) return null;
            var brush = new ImageBrush(sample) { Stretch = Stretch.Fill, Viewbox = new Rect(.018, .04, .964, .92) };
            brush.Freeze();
            return brush;
        }

        static BitmapSource ReadSearchGlass(System.Drawing.Rectangle bounds, int windowBottom, bool searchOnly)
        {
            if (bounds.Width < 32 || bounds.Height < 16) return null;
            var center = new System.Drawing.Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            var display = Forms.Screen.FromPoint(center).Bounds;
            int stripSize = Math.Max(16, bounds.Height / 2);

            // Sample nearby uncovered pixels so the glass never feeds its own dark surface back into the tint.
            var lower = new System.Drawing.Rectangle(bounds.Left, windowBottom + 4, bounds.Width, stripSize);
            if (searchOnly && display.Contains(lower)) return ReadBackdropStrip(lower);

            var left = new System.Drawing.Rectangle(bounds.Left - stripSize - 6, center.Y, stripSize, stripSize);
            var right = new System.Drawing.Rectangle(bounds.Right + 6, center.Y, stripSize, stripSize);
            return ReadBackdropSides(display.Contains(left) ? left : System.Drawing.Rectangle.Empty,
                display.Contains(right) ? right : System.Drawing.Rectangle.Empty);
        }

        static BitmapSource ReadBackdropStrip(System.Drawing.Rectangle strip)
        {
            try
            {
                using (var pixels = new System.Drawing.Bitmap(strip.Width, strip.Height,
                    System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(pixels))
                        graphics.CopyFromScreen(strip.Location, System.Drawing.Point.Empty, strip.Size, System.Drawing.CopyPixelOperation.SourceCopy);
                    return BlurSearchGlass(pixels);
                }
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
            catch (ExternalException) { return null; }
            catch (ArgumentException) { return null; }
        }

        static BitmapSource ReadBackdropSides(System.Drawing.Rectangle left, System.Drawing.Rectangle right)
        {
            var leftSample = left.IsEmpty ? null : ReadBackdropStrip(left);
            var rightSample = right.IsEmpty ? null : ReadBackdropStrip(right);
            if (leftSample == null || rightSample == null) return leftSample ?? rightSample;

            var first = new byte[3];
            var last = new byte[3];
            leftSample.CopyPixels(new Int32Rect(leftSample.PixelWidth / 2, leftSample.PixelHeight / 2, 1, 1), first, 3, 0);
            rightSample.CopyPixels(new Int32Rect(rightSample.PixelWidth / 2, rightSample.PixelHeight / 2, 1, 1), last, 3, 0);
            const int width = 24;
            var colors = new byte[width * 3];
            for (int x = 0; x < width; x++)
                for (int channel = 0; channel < 3; channel++)
                    colors[x * 3 + channel] = (byte)((first[channel] * (width - 1 - x) + last[channel] * x) / (width - 1));
            var gradient = BitmapSource.Create(width, 1, 96, 96, PixelFormats.Bgr24, null, colors, colors.Length);
            gradient.Freeze();
            return gradient;
        }

        static BitmapSource BlurSearchGlass(System.Drawing.Bitmap pixels)
        {
            // Keep a deliberately low-resolution texture so text and window details blur away.
            int width = Math.Max(4, pixels.Width / 32);
            int height = Math.Max(3, pixels.Height / 24);
            using (var sample = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
            {
                using (var graphics = System.Drawing.Graphics.FromImage(sample))
                {
                    graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    graphics.DrawImage(pixels, 0, 0, width, height);
                }
                var area = new System.Drawing.Rectangle(0, 0, width, height);
                var data = sample.LockBits(area, System.Drawing.Imaging.ImageLockMode.ReadOnly, sample.PixelFormat);
                try
                {
                    var buffer = new byte[data.Stride * height];
                    Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                    var photo = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, buffer, data.Stride);
                    photo.Freeze();
                    return photo;
                }
                finally { sample.UnlockBits(data); }
            }
        }

        async void LoadSearch()
        {
            if (loadingSearch || (apps != null && DateTime.UtcNow - appsLoadedAt < TimeSpan.FromSeconds(60))) return;
            loadingSearch = true;
            try
            {
                apps = await WindowsDesktop.ListAppsAsync();
                appsLoadedAt = DateTime.UtcNow;
            }
            catch (Exception) { }
            finally
            {
                loadingSearch = false;
                if (SearchOpen) ShowSearchResults(searchBox.Text.Trim(), true);
            }
        }

        async void FilterSearch()
        {
            string term = searchBox.Text.Trim();
            int generation = ++searchGeneration;
            everythingMatches = null;
            if (IsKillCommand(term))
            {
                string processTerm = term.Length > 4 ? term.Substring(4).Trim() : "";
                searchingEverything = !testing && SearchOpen && processTerm.Length > 0;
                ShowSearchResults(term, false);
                searchStatus.Text = term.Length == 4
                    ? "Type an app or process name, then press Enter."
                    : "Press Enter to stop the exact matching process.";
                searchStatus.Visibility = Visibility.Visible;
                ResizeIsland(requestedWidth);
                if (!searchingEverything) return;
                await Task.Delay(150);
                if (generation != searchGeneration) return;
                everythingMatches = await everythingSearch.Query(processTerm);
                if (generation != searchGeneration) return;
                searchingEverything = false;
                ShowSearchResults(term, true);
                return;
            }
            searchingEverything = !testing && SearchOpen && term.Length > 0;
            ShowSearchResults(term, false);
            if (!searchingEverything) return;
            await Task.Delay(150);
            if (generation != searchGeneration) return;
            var matches = await everythingSearch.Query(term);
            if (generation != searchGeneration) return;
            everythingMatches = matches;
            searchingEverything = false;
            ShowSearchResults(term, true);
        }

        void ShowSearchResults(string term, bool keepSelection)
        {
            string searchTerm = IsKillCommand(term) && term.Length > 4 ? term.Substring(4).Trim() : term;
            bool killSearch = IsKillCommand(term);
            var systemMatches = new[] { "shutdown", "restart", "sleep", "hibernate" }
                .Where(command => term.Length >= 3 && command.StartsWith(term, StringComparison.CurrentCultureIgnoreCase))
                .Select(command => new IslandSearchResult {
                    Name = char.ToUpper(command[0]) + command.Substring(1),
                    Location = "System action",
                    Command = command
                });
            IslandSearchResult killAction = null;
            if (term.StartsWith("kill", StringComparison.CurrentCultureIgnoreCase))
                killAction = new IslandSearchResult {
                    Name = "Kill process",
                    Location = "Press Enter to stop the exact matching process",
                    Command = "kill"
                };
            var appMatches = (searchTerm.Length == 0 || apps == null ? Enumerable.Empty<AppEntry>() : apps)
                .Where(app => app.Name.IndexOf(searchTerm, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .Select(app => new IslandSearchResult {
                    Name = killSearch ? "KILL " + app.Name : app.Name,
                    KillTarget = killSearch ? app.Name : null,
                    App = app
                });
            var fileMatches = (everythingMatches ?? Enumerable.Empty<IslandSearchResult>()).Select(result => killSearch
                ? new IslandSearchResult { Name = "KILL " + result.Name, KillTarget = result.Location ?? result.Name,
                    Location = result.Location, Folder = result.Folder, Icon = result.Icon, App = result.App }
                : result);
            var matches = systemMatches.Concat(appMatches).Concat(fileMatches)
                .OrderByDescending(result => String.Equals(result.Name, term, StringComparison.CurrentCultureIgnoreCase)
                    || (result.Command == "kill" && IsKillCommand(term)))
                // Installed applications are the primary recommendation. Keep
                // indexed files ahead of folders so a matching app never gets
                // pushed below a directory with the same text.
                .ThenByDescending(result => result.App != null)
                .ThenByDescending(result => result.Command != null)
                .ThenBy(result => result.Folder ? 1 : 0)
                .ThenByDescending(result => String.Equals(result.Name, term, StringComparison.CurrentCultureIgnoreCase))
                .ThenByDescending(result => result.Name.StartsWith(term, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            if (killAction != null && !matches.Any(result => result.Command == null))
                matches.Insert(0, killAction);
            var selected = keepSelection && !IsKillCommand(term) ? results.SelectedItem as IslandSearchResult : null;
            int selectedIndex = selected == null ? -1 : matches.FindIndex(result =>
                result.App == selected.App && String.Equals(result.Location, selected.Location, StringComparison.OrdinalIgnoreCase));
            if (selectedIndex < 0 && matches.Count > 0) selectedIndex = 0;
            bool showBelow = term.Length > 0;
            string message = "";
            if (showBelow)
            {
                if (!testing && !searchingEverything && everythingMatches == null)
                    message = everythingSearch.BlockedByElevation
                        ? "Everything is running as administrator. Enable the Everything Service to search files."
                        : "Everything is unavailable. Run Everything to search files and folders.";
                else if (matches.Count == 0)
                    message = searchingEverything || loadingSearch ? "Searching…" : "No matches.";
            }
            bool showStatus = message.Length > 0;
            bool changedHeight = SearchOpen
                && (showBelow != (searchBelowField.Visibility == Visibility.Visible)
                    || showStatus != (searchStatus.Visibility == Visibility.Visible)
                    || Math.Min(matches.Count, VisibleSearchResults) != Math.Min(results.Items.Count, VisibleSearchResults));
            if (changedHeight) PrepareIslandTransition();
            searchPlaceholder.Visibility = searchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            searchBelowField.Visibility = showBelow ? Visibility.Visible : Visibility.Collapsed;
            StopSearchScroll();
            results.ItemsSource = matches;
            results.Height = SearchResultRowHeight * Math.Min(matches.Count, VisibleSearchResults);
            results.SelectedIndex = selectedIndex;
            if (results.SelectedItem != null) results.ScrollIntoView(results.SelectedItem);
            searchMatches.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (matches.Count == 0) searchResultsBackdrop.Background = null;
            searchStatus.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
            searchStatus.Text = message;
            if (changedHeight) ResizeIsland(requestedWidth);
        }

        void StopSearchScroll()
        {
            var scroller = results.Template.FindName("ResultScroller", results) as IslandListScrollViewer;
            if (scroller != null) scroller.StopScroll();
        }

        void LaunchSelected()
        {
            if (TryHandleSystemCommand()) return;
            var selected = results.SelectedItem as IslandSearchResult
                ?? (results.Items.Count > 0 ? results.Items[0] as IslandSearchResult : null);
            if (selected != null && selected.KillTarget != null) { TryHandleKillCommand(selected.KillTarget); return; }
            if (TryHandleKillCommand()) return;
            if (selected != null) LaunchSearchResult(selected);
        }

        bool TryHandleSystemCommand()
        {
            return TryHandleSystemCommand(searchBox.Text.Trim());
        }

        bool TryHandleSystemCommand(string command)
        {
            if (!command.Equals("shutdown", StringComparison.OrdinalIgnoreCase)
                && !command.Equals("sleep", StringComparison.OrdinalIgnoreCase)
                && !command.Equals("hibernate", StringComparison.OrdinalIgnoreCase)
                && !command.Equals("restart", StringComparison.OrdinalIgnoreCase)) return false;

            string action = Char.ToUpper(command[0]) + command.Substring(1).ToLowerInvariant();
            if (!testing)
            {
                systemPromptOpen = true;
                try
                {
                    if (MessageBox.Show(this, action + " the PC now?", "Dynamic Island", MessageBoxButton.YesNo,
                        MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return true;
                }
                finally { systemPromptOpen = false; }
            }

            try
            {
                if (command.Equals("shutdown", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
                else if (command.Equals("restart", StringComparison.OrdinalIgnoreCase))
                    Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { CreateNoWindow = true, UseShellExecute = false });
                else
                    SetSuspendState(command.Equals("hibernate", StringComparison.OrdinalIgnoreCase), false, false);
            }
            catch (Exception ex)
            {
                searchStatus.Text = ex.GetBaseException().Message;
                searchStatus.Visibility = Visibility.Visible;
                ResizeIsland(requestedWidth);
            }
            CompleteSearchLaunch();
            return true;
        }

        [DllImport("PowrProf.dll", SetLastError = true)]
        static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        [StructLayout(LayoutKind.Sequential)]
        struct RestartManagerProcess
        {
            public int ProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME StartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RestartManagerInfo
        {
            public RestartManagerProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
            public int ApplicationType;
            public uint AppStatus;
            public uint SessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint sessionHandle, int flags, StringBuilder sessionKey);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint sessionHandle, uint fileCount, string[] files,
            uint appCount, IntPtr apps, uint serviceCount, string[] services);
        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint sessionHandle, out uint needed, ref uint count,
            [In, Out] RestartManagerInfo[] processes, ref uint rebootReasons);
        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint sessionHandle);

        static List<int> ProcessesLockingPath(string path)
        {
            const int maxFiles = 4096;
            string full = Path.GetFullPath(path);
            var files = new List<string>();
            if (File.Exists(full)) files.Add(full);
            else if (Directory.Exists(full))
            {
                var pending = new Queue<string>();
                pending.Enqueue(full);
                while (pending.Count > 0 && files.Count < maxFiles)
                {
                    string folder = pending.Dequeue();
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(folder))
                        {
                            files.Add(file);
                            if (files.Count >= maxFiles) break;
                        }
                        if (files.Count >= maxFiles) break;
                        foreach (string child in Directory.EnumerateDirectories(folder))
                        {
                            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                                pending.Enqueue(child);
                        }
                    }
                    catch (UnauthorizedAccessException) { }
                    catch (IOException) { }
                }
            }
            if (files.Count == 0) return new List<int>();
            uint session;
            int result = RmStartSession(out session, 0, new StringBuilder(64));
            if (result != 0) return new List<int>();
            try
            {
                result = RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, IntPtr.Zero, 0, null);
                if (result != 0) return new List<int>();
                uint needed, count = 0, reasons = 0;
                result = RmGetList(session, out needed, ref count, null, ref reasons);
                if (result != 0 && result != 234) return new List<int>();
                if (needed == 0) return new List<int>();
                var infos = new RestartManagerInfo[needed];
                count = needed;
                result = RmGetList(session, out needed, ref count, infos, ref reasons);
                if (result != 0) return new List<int>();
                return infos.Take((int)count).Select(info => info.Process.ProcessId).Distinct().ToList();
            }
            finally { RmEndSession(session); }
        }

        bool TryHandleKillCommand(string selectedProcess = null)
        {
            string query = searchBox.Text.Trim();
            if (selectedProcess == null && !IsKillCommand(query)) return false;

            string processQuery = selectedProcess ?? query.Substring(4).Trim();
            if (processQuery.Length == 0)
            {
                searchStatus.Text = "Type an exact app or process name after kill.";
                searchStatus.Visibility = Visibility.Visible;
                ResizeIsland(requestedWidth);
                CompleteSearchLaunch();
                return true;
            }

            string pathQuery = processQuery.Trim('"');
            if (File.Exists(pathQuery) || Directory.Exists(pathQuery))
            {
                string fullPath = Path.GetFullPath(pathQuery).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string islandPath = Path.GetFullPath(Forms.Application.ExecutablePath);
                bool stopIsland = String.Equals(fullPath, islandPath, StringComparison.OrdinalIgnoreCase)
                    || (Directory.Exists(fullPath) && islandPath.StartsWith(fullPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                if (stopIsland)
                {
                    CompleteSearchLaunch();
                    Close();
                    return true;
                }
                StopLockingProcessesAsync(pathQuery);
                return true;
            }

            string normalizedQuery = processQuery.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processQuery.Substring(0, processQuery.Length - 4) : processQuery;
            if (String.Equals(normalizedQuery, "file explorer", StringComparison.OrdinalIgnoreCase)
                || String.Equals(normalizedQuery, "windows explorer", StringComparison.OrdinalIgnoreCase)
                || String.Equals(normalizedQuery, "fileexplorer", StringComparison.OrdinalIgnoreCase))
                normalizedQuery = "explorer";
            int currentId = Process.GetCurrentProcess().Id;
            int stopped = 0;
            var processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.Id != currentId
                            && (String.Equals(process.ProcessName, normalizedQuery, StringComparison.OrdinalIgnoreCase)
                                || String.Equals(process.MainWindowTitle, processQuery, StringComparison.OrdinalIgnoreCase))
                            && !process.HasExited)
                        {
                            process.Kill();
                            stopped++;
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }

            if (selectedProcess == null && stopped == 0 && results.Items.Count > 0)
            {
                var suggestion = results.Items.Cast<IslandSearchResult>()
                    .FirstOrDefault(item => item.Command == null && item.KillTarget != null
                        && !String.Equals(item.KillTarget, processQuery, StringComparison.OrdinalIgnoreCase));
                if (suggestion != null)
                {
                    TryHandleKillCommand(suggestion.KillTarget);
                    return true;
                }
            }

            searchStatus.Text = stopped == 0
                ? "No exact running process matched ‘" + processQuery + "’."
                : "Stopped " + stopped + " process" + (stopped == 1 ? "" : "es") + ".";
            searchStatus.Visibility = Visibility.Visible;
            ResizeIsland(requestedWidth);
            CompleteSearchLaunch();
            return true;
        }

        async void StopLockingProcessesAsync(string pathQuery)
        {
            int generation = searchGeneration;
            int pathCurrentId = Process.GetCurrentProcess().Id;
            searchStatus.Text = "Checking processes locking the path…";
            searchStatus.Visibility = Visibility.Visible;
            ResizeIsland(requestedWidth);
            var lockingIds = await Task.Run(() => ProcessesLockingPath(pathQuery));
            int stoppedPathProcesses = 0;
            foreach (int processId in lockingIds)
            {
                if (processId == pathCurrentId) continue;
                try
                {
                    using (var process = Process.GetProcessById(processId))
                    {
                        if (!process.HasExited) { process.Kill(); stoppedPathProcesses++; }
                    }
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            if (!SearchOpen || generation != searchGeneration) return;
            searchStatus.Text = stoppedPathProcesses == 0
                ? "No process is locking ‘" + pathQuery + "’."
                : "Stopped " + stoppedPathProcesses + " process" + (stoppedPathProcesses == 1 ? "" : "es") + " locking the path.";
            searchStatus.Visibility = Visibility.Visible;
            ResizeIsland(requestedWidth);
            CompleteSearchLaunch();
        }

        static bool IsKillCommand(string value)
        {
            return value.Equals("kill", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("kill ", StringComparison.OrdinalIgnoreCase);
        }

        void LaunchSearchResult(IslandSearchResult result)
        {
            try
            {
                if (!testing)
                {
                    if (String.Equals(result.Command, "kill", StringComparison.OrdinalIgnoreCase)) TryHandleKillCommand();
                    else if (result.Command != null) TryHandleSystemCommand(result.Command);
                    else if (IsKillCommand(searchBox.Text)) TryHandleKillCommand(result.KillTarget ?? result.Name);
                    else if (result.App != null) WindowsDesktop.LaunchApp(result.App);
                    else WindowsDesktop.Open(result.Location);
                }
                if (result.Command == null) CompleteSearchLaunch();
            }
            catch (Exception ex)
            {
                searchStatus.Text = ex.GetBaseException().Message;
                searchStatus.Visibility = Visibility.Visible;
                ResizeIsland(requestedWidth);
            }
        }

        void CompleteSearchLaunch()
        {
            Expand(false, page);
            searchBox.Clear();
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
                mouseActivate = OnMessage(IntPtr.Zero, 0x0021, IntPtr.Zero, new IntPtr(0x02040001), ref handled);
                var rightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                    { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent };
                shell.RaiseEvent(rightClick);
                if (!handled || mouseActivate.ToInt32() != 3 || !rightClick.Handled || !expanded || !IsToolsPage(page))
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
                var pausedSong = track;
                track = null;
                Render();
                if (!showingPlayer || !lyricsOpen || lyricsPlay.IsEnabled)
                    throw new InvalidOperationException("Losing a session momentarily dismissed the lyrics view.");
                track = new MediaState { Identity = "lyrics-next-track", Title = "New song", Artist = "Sample track",
                    Duration = 135, Playing = true, Artwork = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
                        new byte[] { 60, 120, 220, 255 }, 4) };
                Render();
                var refreshedBackdrop = lyricsArtworkLayer.Background as ImageBrush;
                if (!lyricsOpen || lyricsTitle.Text != track.Title || refreshedBackdrop == null || refreshedBackdrop.ImageSource != track.Artwork)
                    throw new InvalidOperationException("The lyrics background did not switch to the new song's artwork.");
                track = pausedSong;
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
                if (!showingPlayer || !pinned || mediaTogglePlaying || !playerBars.Paused)
                    throw new InvalidOperationException("Pausing dismissed the open player or failed to update its controls.");
                track = null;
                Render();
                if (!showingPlayer || toggle.IsEnabled)
                    throw new InvalidOperationException("Losing the session momentarily during Next dismissed the player.");
                track = sampleTrack;
                Render();
                if (!showingPlayer || !toggle.IsEnabled || mediaTitle.Text != sampleTrack.Title)
                    throw new InvalidOperationException("The player did not recover when the media session returned.");
                DismissPanel();
                Render();
                if (compactWidth != CompactMediaWidth || compactCover.Visibility != Visibility.Visible
                    || !(compactCover.Background is ImageBrush) || !compactBars.Paused)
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
                    track.SourceAppId = "msedgewebview2";
                    track.CanSeek = false;
                    browserMusicIdentity = track.Identity;
                    browserMusic = MusicSource.FromAddress("https://open.spotify.com/");
                    ShowPlayer(true);
                    Render();
                    if (!seek.IsEnabled) throw new InvalidOperationException("The hover timeline disabled Spotify Web seeking.");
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
                ExpireLevelBanner(now.AddMilliseconds(999));
                if (!levelBannerShown || levelRail.Level != .67 || shell.Visibility != Visibility.Collapsed
                    || levelCoverBubble.Visibility != (brightness ? Visibility.Collapsed : Visibility.Visible)
                    || levelBarsBubble.Visibility != levelCoverBubble.Visibility || levelTimerBubble.Visibility != levelCoverBubble.Visibility)
                    throw new InvalidOperationException("The level indicator did not preserve its activity bubbles for one second.");
                ExpireLevelBanner(now.AddSeconds(1));
                if (levelBannerShown || shell.Visibility != Visibility.Visible || targetWidth != (brightness ? IdleWidth : PlayerWidth)
                    || (showingPlayer == brightness))
                    throw new InvalidOperationException("The level indicator did not restore the previous Island view.");
                ShowLevelBanner(kind, 67, now);
                levelBars.Advance(new[] { .24, .57, .86, .71, .48, .33 }, .1);
            }
            else if (target == "Silent Alert" || target == "Silent Compact")
            {
                var now = DateTime.UtcNow;
                ProcessVolumeLevel(0, false, now);
                Render();
                if (levelBannerShown || compactSilentBubble.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Starting at zero volume should show the badge immediately.");
                ProcessVolumeLevel(36, false, now);
                track = new MediaState { Title = "Sample song", Playing = true, Artwork = SampleDarkArtwork() };
                countdown.Start(TimeSpan.FromMinutes(1));
                Render();
                ProcessVolumeLevel(0, true, now);
                Render();
                ExpireLevelBanner(now.AddMilliseconds(2999));
                if (!levelBannerShown || levelKind != LevelKind.Silent || silentIndicator.Visibility != Visibility.Visible
                    || levelCoverBubble.Visibility != Visibility.Visible || levelBarsBubble.Visibility != Visibility.Visible
                    || levelTimerBubble.Visibility != Visibility.Visible || alertSilentBubble.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Silent did not cover three seconds with music and timer in side bubbles.");
                ExpireLevelBanner(now.AddSeconds(3));
                ProcessVolumeLevel(0, false, now.AddSeconds(3));
                Render();
                if (levelBannerShown || compactSilentBubble.Visibility != Visibility.Visible
                    || compactActivities.Children[0] != compactSilentBubble || targetWidth != compactWidth)
                    throw new InvalidOperationException("Silent did not collapse into the leftmost bubble.");
                ShowChargingNotice(67, now.AddSeconds(4));
                if (alertSilentBubble.Visibility != Visibility.Collapsed || levelCoverBubble.Visibility != Visibility.Collapsed
                    || levelTimerBubble.Visibility != Visibility.Collapsed || chargingPill.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("A power notice did not suppress lower-priority activity bubbles.");
                FinishChargingNotice();
                PresentCompletion(new CompletionNotice { Label = "Morning alarm", Silent = true });
                if (alertSilentBubble.Visibility != Visibility.Visible || levelCoverBubble.Visibility != Visibility.Visible
                    || levelTimerBubble.Visibility != Visibility.Visible || alertCenter.Width.Value != CompletionWidth)
                    throw new InvalidOperationException("An alarm did not retain the silent, music and timer bubbles.");
                DismissCompletion();
                ProcessVolumeLevel(36, true, now.AddSeconds(5));
                Render();
                if (silentVolume || compactSilentBubble.Visibility != Visibility.Collapsed || alertSilentBubble.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The silent bubble remained after raising the volume.");
                ProcessVolumeLevel(0, true, now.AddSeconds(6));
                Render();
                if (target == "Silent Compact") ExpireLevelBanner(now.AddSeconds(9));
                levelBars.Advance(new[] { .24, .57, .86, .71, .48, .33 }, .1);
            }
            else if (target == "Call Media")
            {
                track = new MediaState { Title = "Sample song", Artist = "Sample artist", Playing = true,
                    CanPrevious = true, CanNext = true, CanSeek = true, Position = 32, Duration = 210, Artwork = SampleDarkArtwork() };
                UpdateIncomingCall(new IncomingCall { Source = "WhatsApp", Caller = "Sam Taylor", Connected = true, ElapsedSeconds = 4 });
                if (callMediaPanel.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The media panel opened before hovering over the call.");
                UpdateCallPresentation(callPreviewUntil);
                BeginActiveCallHover();
                Render();
                if (player.Parent != callMediaHost || mediaTitle.Text != track.Title || !previous.IsEnabled || !toggle.IsEnabled
                    || !next.IsEnabled || !seek.IsEnabled || callMediaPanel.Visibility != Visibility.Visible
                    || alertCenter.Width.Value != PlayerWidth || alertLeftRow.Height != CallHeight || alertRightRow.Height != CallHeight)
                    throw new InvalidOperationException("Call hover did not show the shared player with its controls and side bubbles.");
                if (UseSpotifyTransport) throw new InvalidOperationException("The call player routed general media to Spotify.");
                track.SourceAppId = "spotify.exe";
                if (!UseSpotifyTransport || RegularPlayerTrack != track)
                    throw new InvalidOperationException("The call player did not target its Spotify track.");
                track.SourceAppId = null;
                incomingCall.MicrophoneMuted = true;
                UpdateCallControls(incomingCall);
                if (callMicrophone.Visibility != Visibility.Visible || !callMicrophone.IsEnabled
                    || (string)callMicrophone.ToolTip != "Unmute microphone"
                    || WindowsDesktop.CallMicrophoneMuted("Mute microphone (Ctrl+Shift+M)") != false
                    || WindowsDesktop.CallMicrophoneMuted("Unmute") != true
                    || WindowsDesktop.CallMicrophoneMuted("Mute speakers").HasValue)
                    throw new InvalidOperationException("The active call did not expose the correct microphone action.");
                OpenLyrics();
                if (!callLyricsMode || lyricsPanel.Parent != callMediaHost || !lyricsOpen)
                    throw new InvalidOperationException("The call player did not open lyrics inside the hover panel.");
                BackFromLyrics();
                if (callLyricsMode || lyricsOpen || player.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The call player did not return from lyrics.");
                var playerRightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                    { RoutedEvent = Mouse.PreviewMouseUpEvent };
                toggle.RaiseEvent(playerRightClick);
                if (!playerRightClick.Handled || !ShowingCallTools || callToolsPanel.Child != details || ShowingCallMediaPlayer)
                    throw new InvalidOperationException("Right-clicking the call media player did not open the call tools.");
                Expand(false, page);
                BeginActiveCallHover();
                callHoverCloseAt = callPreviewUntil.AddMilliseconds(140);
                UpdateCallPresentation(callHoverCloseAt);
                if (callMediaPanel.Visibility != Visibility.Collapsed || player.Parent != floatingPlayerHost
                    || compactCallBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Leaving the call did not restore the compact pill and shared player.");
                BeginActiveCallHover();
            }
            else if (target == "Call Tools" || target == "Call Music Tools")
            {
                track = new MediaState { Title = "Sample song", Artist = "Sample artist", SourceAppId = "spotify.exe",
                    Playing = true, Duration = 210, CanNext = true, CanPrevious = true, CanSeek = true };
                countdown.Start(TimeSpan.FromSeconds(84));
                UpdateIncomingCall(new IncomingCall { Source = "WhatsApp", Caller = "Sam Taylor", Connected = true });
                UpdateCallPresentation(callPreviewUntil);
                var rightClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                    { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent };
                compactCallBanner.RaiseEvent(rightClick);
                if (!rightClick.Handled || !ShowingCallTools || !callExpanded || callToolsPanel.Child != details
                    || callMediaPanel.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Right-clicking the active call did not open the usual tools beneath it.");
                UpdateCallPresentation(callPreviewUntil.AddMinutes(1));
                if (!ShowingCallTools || levelCoverBubble.Visibility != Visibility.Visible
                    || levelBarsBubble.Visibility != Visibility.Visible || levelTimerBubble.Visibility != Visibility.Visible
                    || alertLeftRow.Height != CallHeight || alertRightRow.Height != CallHeight)
                    throw new InvalidOperationException("The open call tools did not retain the call and side bubbles.");
                Expand(true, "Music");
                OpenLyrics();
                if (!ShowingCallMediaPlayer || !lyricsOpen || ShowingCallTools)
                    throw new InvalidOperationException("Lyrics did not open from the call tools.");
                BackFromLyrics();
                if (!ShowingCallTools || !MusicPlayerOpen || player.Parent != musicPlayerHost)
                    throw new InvalidOperationException("Closing lyrics did not restore the call tools.");
                UpdateIncomingCall(null);
                AdvanceCallEndedNotice(callEndedUntil);
                if (expanded || callToolsOpen || ShowingCall || shell.Visibility != Visibility.Visible
                    || details.Parent != islandDetailsHost || compactActivities.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Ending the call did not restore the compact Island.");
                UpdateIncomingCall(new IncomingCall { Source = "WhatsApp", Caller = "Sam Taylor", Connected = true });
                callBanner.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                    { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
                Expand(true, target == "Call Music Tools" ? "Music" : "Timer");
            }
            else if (target == "Outgoing Call")
            {
                string recipient;
                if (WindowsDesktop.ReadOutgoingStatus("Calling…", out recipient) != "Calling…" || recipient != null
                    || WindowsDesktop.ReadOutgoingStatus("Calling John Doe", out recipient) != "Calling…"
                    || recipient != "John Doe"
                    || WindowsDesktop.ReadOutgoingStatus("Outgoing voice call to Jane Smith", out recipient) != "Calling…"
                    || recipient != "Jane Smith"
                    || WindowsDesktop.ReadOutgoingStatus("Outgoing voice call to Sam Taylor", out recipient) != "Calling…"
                    || recipient != "Sam Taylor" || WindowsDesktop.ReadOutgoingStatus("Ringing...", out recipient) != "Ringing…"
                    || WindowsDesktop.ReadOutgoingStatus("Incoming voice call from Sam Taylor", out recipient) != null
                    || WindowsDesktop.CallAction("Cancel call") != -2)
                    throw new InvalidOperationException("Outgoing call prompts or controls were not recognized.");
                var outgoing = new IncomingCall { Source = "WhatsApp", Caller = "Sam Taylor", OutgoingStatus = "Calling…" };
                UpdateIncomingCall(outgoing);
                bool cancelClickHandled = false;
                OnMessage(IntPtr.Zero, 0x0021, IntPtr.Zero, new IntPtr(0x02010001), ref cancelClickHandled);
                if (cancelClickHandled)
                    throw new InvalidOperationException("The idle click guard consumed an outgoing call's Cancel click.");
                UpdateCallPresentation(DateTime.UtcNow.AddMinutes(1));
                if (callBanner.Visibility != Visibility.Visible || callAnswer.Visibility != Visibility.Collapsed
                    || callSource.Text != "Calling…" || (string)callDecline.ToolTip != "Cancel call")
                    throw new InvalidOperationException("The outgoing call did not show its ringing state and cancel control.");
                if (callMicrophone.Visibility != Visibility.Visible || !callMicrophone.IsEnabled
                    || (string)callMicrophone.ToolTip != "Mute microphone")
                    throw new InvalidOperationException("The outgoing call did not show its microphone control.");
                outgoing.MicrophoneMuted = true;
                UpdateCallControls(outgoing);
                if ((string)callMicrophone.ToolTip != "Unmute microphone" || compactCallMicrophone.Visibility == Visibility.Visible)
                    throw new InvalidOperationException("The ringing call did not update its microphone control correctly.");
                outgoing.MicrophoneMuted = false;
                track = new MediaState { Title = "Sample song", Playing = true, Duration = 210, CanSeek = true };
                callBanner.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
                if (!ShowingCallMediaPlayer || player.Parent != callMediaHost)
                    throw new InvalidOperationException("Hovering while the outgoing call rings did not open the media player.");
                callStack.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
                UpdateCallPresentation(callHoverCloseAt);
                if (ShowingCallMediaPlayer || callBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Leaving the media panel did not restore the ringing-only card.");
                callBanner.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                    { RoutedEvent = UIElement.PreviewMouseRightButtonUpEvent });
                if (!ShowingCallTools || ShowingCallMediaPlayer || callToolsPanel.Child != details)
                    throw new InvalidOperationException("Right-clicking the ringing card did not open the tools panel.");
                var connected = new IncomingCall { Source = outgoing.Source, Caller = outgoing.Caller, Connected = true, ElapsedSeconds = 3 };
                if (!WindowsDesktop.CanRespondToDetectedCall(outgoing, outgoing, false)
                    || !WindowsDesktop.CanRespondToDetectedCall(outgoing, connected, false)
                    || WindowsDesktop.CanRespondToDetectedCall(outgoing, connected, true)
                    || WindowsDesktop.CanRespondToDetectedCall(outgoing,
                        new IncomingCall { Source = outgoing.Source, Caller = "Another contact", Connected = true }, false))
                    throw new InvalidOperationException("The outgoing hang-up did not stay scoped to the same call across pickup.");
                var popup = new IncomingCall { Source = "WhatsApp", Caller = outgoing.Caller, Window = new IntPtr(1) };
                var unrelated = new IncomingCall { Source = "WhatsApp", Caller = "Another contact", Connected = true };
                if (!WindowsDesktop.CanRespondToDetectedCall(popup, connected, false)
                    || WindowsDesktop.CanRespondToDetectedCall(popup, connected, true)
                    || WindowsDesktop.CanRespondToDetectedCall(popup, unrelated, false)
                    || WindowsDesktop.CallAction("NewEndCallButton") != -2)
                    throw new InvalidOperationException("A call picked up in the popup did not resolve to its Hang up control.");
                UpdateIncomingCall(connected);
                if (!ShowingCallTools || callSource.Text != "0:03" || (string)callDecline.ToolTip != "Hang up")
                    throw new InvalidOperationException("The outgoing call did not switch to the connected timer.");
                UpdateIncomingCall(null);
                AdvanceCallEndedNotice(callEndedUntil);
                if (ShowingCall || shell.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Ending an outgoing call did not restore the Island.");
                track = null;
                UpdateIncomingCall(outgoing);
            }
            else if (target == "Active Call" || target == "Compact Call")
            {
                var caller = "Sam Taylor";
                var photo = SampleDarkArtwork();
                UpdateIncomingCall(new IncomingCall { Source = "WhatsApp", Caller = caller, Avatar = photo });
                UpdateIncomingCall(new IncomingCall { Source = "WhatsApp", Caller = caller, Avatar = photo,
                    Connected = true, ElapsedSeconds = 3 });
                if (callAnswer.Visibility != Visibility.Collapsed || callDecline.Visibility != Visibility.Visible
                    || callSource.Text != "0:03" || callCaller.Text != caller
                    || WindowsDesktop.CallAction("Hang up") != -2 || WindowsDesktop.ReadCallDuration("1:02:03") != 3723
                    || WindowsDesktop.ReadCallDuration("0:75").HasValue
                    || !WindowsDesktop.IsWhatsAppCallLayout(new Rect(450, 366, 1120, 600),
                        new Rect(912, 388, 200, 24), new Rect(980, 653, 67, 28))
                    || !WindowsDesktop.IsCenteredCallTimer(new Rect(450, 366, 1120, 600), new Rect(980, 653, 67, 28))
                    || WindowsDesktop.IsWhatsAppCallLayout(new Rect(450, 366, 1120, 600),
                        new Rect(912, 388, 200, 24), new Rect(570, 653, 67, 28))
                    || !WindowsDesktop.IsWhatsAppHangUpPosition(new Rect(450, 366, 1120, 600), new Rect(1450, 894, 105, 60)))
                    throw new InvalidOperationException("The answered call did not show its timer and single hang-up control.");
                connectedCallStart -= Stopwatch.Frequency * 2;
                RenderCallTimer();
                if (callSource.Text != "0:05" || callAnswer.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The active call timer did not advance.");
                var previewUntil = callPreviewUntil;
                UpdateCallPresentation(previewUntil.AddMilliseconds(-1));
                if (callBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The active call collapsed before its two-second preview expired.");
                UpdateCallPresentation(previewUntil);
                if (compactCallBanner.Visibility != Visibility.Visible || targetWidth != CompactCallWidth
                    || compactCallTime.Text != callSource.Text || callBanner.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The call did not shrink to the icon, timer, and visualizer.");
                incomingCall.MicrophoneMuted = true;
                UpdateCallControls(incomingCall);
                if (compactCallMicrophone.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The compact call did not show the muted microphone.");
                UpdateIncomingCall(new IncomingCall { Source = "WhatsApp", Caller = caller, Connected = true, Avatar = photo });
                if (incomingCall.MicrophoneMuted != true || compactCallMicrophone.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("A minimized call with unavailable controls lost its confirmed mute state.");
                incomingCall.MicrophoneMuted = false;
                UpdateCallControls(incomingCall);
                if (compactCallMicrophone.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The compact call kept the muted microphone after unmuting.");
                BeginActiveCallHover();
                if (callBanner.Visibility != Visibility.Visible || targetWidth != CallWidth
                    || callAnswer.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Hover did not restore the active call card.");
                callHoverCloseAt = previewUntil.AddMilliseconds(140);
                UpdateCallPresentation(callHoverCloseAt);
                if (compactCallBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The call card remained expanded after hover ended.");
                if (target == "Active Call") BeginActiveCallHover();
                else
                {
                    incomingCall.MicrophoneMuted = true;
                    UpdateCallControls(incomingCall);
                    callBars.Advance(new[] { .17, .42, .70, .45, .28, .12 }, .1);
                }
            }
            else if (target == "Incoming Call")
            {
                var now = DateTime.UtcNow;
                var ringing = new IncomingCall { Source = "WhatsApp", Caller = "Sam Taylor" };
                UpdateIncomingCall(ringing);
                if (callBanner.Visibility != Visibility.Visible || shell.Visibility != Visibility.Collapsed
                    || callCaller.Text != ringing.Caller || !callAnswer.IsEnabled || !callDecline.IsEnabled
                    || targetWidth != CallWidth || WindowsDesktop.CallAction("Answer video call") != 1
                    || WindowsDesktop.CallAction("accept-call") != 1 || !WindowsDesktop.IsCallPrompt("Voice call")
                    || WindowsDesktop.IsCallPrompt("Missed voice call") || WindowsDesktop.CallAction("Decline") != -1
                    || WindowsDesktop.CallAction("Dismiss") != 0
                    || !WindowsDesktop.IsBesideAnswer(new Rect(100, 400, 260, 40), new Rect(370, 400, 55, 40))
                    || WindowsDesktop.IsBesideAnswer(new Rect(100, 400, 260, 40), new Rect(36, 400, 55, 40))
                    || !WindowsDesktop.IsCallAvatar(new Rect(184, 170, 60, 60), new Rect(170, 242, 88, 20)))
                    throw new InvalidOperationException("The incoming call UI did not expose the expected actions.");
                var avatar = SampleDarkArtwork();
                UpdateIncomingCall(new IncomingCall { Source = ringing.Source, Caller = ringing.Caller, Avatar = avatar });
                var photo = callAvatar.Background as ImageBrush;
                if (photo == null || photo.ImageSource != avatar || callAvatarPlaceholder.Visibility != Visibility.Collapsed
                    || callBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("A profile photo received after ringing began did not replace the placeholder.");
                ShowChargingNotice(23, now);
                if (callBanner.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The call obscured the charging priority alert.");
                FinishChargingNotice();
                if (callBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The ongoing call did not return after the charging alert.");
                track = new MediaState { Title = "Sample media", Playing = true };
                BeginActiveCallHover();
                if (callMediaPanel.Visibility != Visibility.Collapsed || alertCenter.Width.Value != CallWidth)
                    throw new InvalidOperationException("Hovering a ringing incoming call exposed the media player.");
                UpdateIncomingCall(new IncomingCall { Source = ringing.Source, Caller = ringing.Caller, Connected = true });
                if (!ShowingCallMediaPlayer || callMediaPanel.Visibility != Visibility.Visible || player.Parent != callMediaHost)
                    throw new InvalidOperationException("The hover player did not become available after answering the call.");
                UpdateIncomingCall(null);
                AdvanceCallEndedNotice(callEndedUntil);
                if (callBanner.Visibility != Visibility.Collapsed || shell.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The Island did not restore when the call ended.");
                track = null;
                UpdateIncomingCall(ringing);
            }
            else if (target == "Call Ended")
            {
                fullScreen = true;
                track = new MediaState { Title = "Sample video", Playing = true, Video = true };
                countdown.Start(TimeSpan.FromMinutes(1));
                var call = new IncomingCall { Caller = "Sample caller", Source = "WhatsApp", Connected = true };
                UpdateIncomingCall(call);
                UpdateIncomingCall(null);
                var expires = callEndedUntil;
                ShowLevelBanner(LevelKind.Volume, 50, expires.AddMilliseconds(-1));
                AdvanceCallEndedNotice(expires.AddMilliseconds(-1));
                if (!ShowingPriorityAlert || !ShowingCallEnded || callEndedBanner.Visibility != Visibility.Visible
                    || callBanner.Visibility != Visibility.Collapsed || callMediaPanel.Visibility != Visibility.Collapsed
                    || levelCoverBubble.Visibility != Visibility.Collapsed || levelTimerBubble.Visibility != Visibility.Collapsed
                    || levelBannerShown || alertCenter.Width.Value != CallEndedWidth
                    || ((TextBlock)callEndedBanner.Child).Text != "Call Ended")
                    throw new InvalidOperationException("The fullscreen call-ended notice did not take priority for its full duration.");
                AdvanceCallEndedNotice(expires);
                if (ShowingCallEnded || callEndedBanner.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The call-ended notice did not dismiss after one second.");
                var ringing = new IncomingCall { Caller = call.Caller, Source = call.Source };
                UpdateIncomingCall(ringing);
                UpdateIncomingCall(null, confirmedDecline: true);
                if (!ShowingCallEnded)
                    throw new InvalidOperationException("Declining an incoming call did not show Call Ended.");
                AdvanceCallEndedNotice(callEndedUntil);
                ShowChargingNotice(50, expires);
                UpdateIncomingCall(call);
                UpdateIncomingCall(null);
                if (ShowingCallEnded || !callEndedPending)
                    throw new InvalidOperationException("The call-ended notice did not wait for the charging alert.");
                FinishChargingNotice();
                AdvanceCallEndedNotice(expires.AddSeconds(3));
                if (!ShowingCallEnded || callEndedUntil != expires.AddSeconds(4))
                    throw new InvalidOperationException("The queued call-ended notice did not receive its full second.");
            }
            else if (target == "Fullscreen Call Hover")
            {
                fullScreen = true;
                track = new MediaState { Title = "Sample video", Playing = true, Video = true };
                countdown.Start(TimeSpan.FromMinutes(1));
                ProcessVolumeLevel(0, false, DateTime.UtcNow);
                UpdateIncomingCall(new IncomingCall { Caller = "Sample caller", Source = "WhatsApp", Connected = true });
                var previewUntil = callPreviewUntil;
                UpdateCallPresentation(previewUntil);
                if (compactCallBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("A fullscreen call did not start in its compact pill after the preview.");
                BeginActiveCallHover();
                if (callBanner.Visibility != Visibility.Visible || compactCallBanner.Visibility != Visibility.Collapsed
                    || callMediaPanel.Visibility != Visibility.Collapsed || callToolsPanel.Visibility != Visibility.Collapsed
                    || levelCoverBubble.Visibility != Visibility.Collapsed || levelBarsBubble.Visibility != Visibility.Collapsed
                    || levelTimerBubble.Visibility != Visibility.Collapsed || alertSilentBubble.Visibility != Visibility.Collapsed
                    || alertLeft.Width.Value != 0 || alertRight.Width.Value != 0 || targetWidth != CallWidth)
                    throw new InvalidOperationException("Hovering a fullscreen call did not isolate the expanded call card.");
                callHoverCloseAt = previewUntil.AddMilliseconds(210);
                UpdateCallPresentation(callHoverCloseAt);
                if (compactCallBanner.Visibility != Visibility.Visible || callBanner.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Leaving a fullscreen call did not restore its compact pill.");
                BeginActiveCallHover();
            }
            else if (target == "Priority Fullscreen")
            {
                var now = DateTime.UtcNow;
                fullScreen = true;
                track = new MediaState { Title = "Sample song", Playing = true };
                countdown.Start(TimeSpan.FromMinutes(1));
                PresentCompletion(new CompletionNotice { Label = "Sample alarm", Silent = true });
                ShowLevelBanner(LevelKind.Volume, 55, now);
                var call = new IncomingCall { Caller = "Sample caller", Source = "WhatsApp" };
                UpdateIncomingCall(call);
                ShowLevelBanner(LevelKind.Brightness, 35, now);
                if (!ShowingCall || levelBannerShown || pendingLevels.Count != 2)
                    throw new InvalidOperationException("Volume or brightness displaced a fullscreen call card.");

                ShowChargingNotice(23, now);
                ShowChargingNotice(19, now.AddMilliseconds(100), PowerNotice.Disconnected);
                ShowChargingNotice(19, now.AddMilliseconds(150), PowerNotice.LowBattery);
                bluetoothQueue.Enqueue(new BluetoothConnectionChange(new BluetoothAccessory {
                    Id = "sample-device", Name = "Sample device", Battery = 60
                }, true));
                RenderBluetooth(now);
                if (!chargingShown || currentPowerNotice != PowerNotice.Charging || ShowingCall || bluetoothShown)
                    throw new InvalidOperationException("An event displaced fullscreen charging.");
                AdvancePowerNotice(now.AddSeconds(3));
                if (currentPowerNotice != PowerNotice.Disconnected || !chargingShown)
                    throw new InvalidOperationException("An overlapping disconnect was not shown after charging.");
                AdvancePowerNotice(now.AddSeconds(6));
                if (!CanEnableEnergySaver || chargingPill.Visibility != Visibility.Visible || ShowingCall)
                    throw new InvalidOperationException("The low-battery alert did not follow the two power alerts.");
                AdvancePowerNotice(now.AddSeconds(9));
                RenderBluetooth(now.AddSeconds(9));
                ShowPendingLevel(now.AddSeconds(9));
                if (!ShowingCall || bluetoothShown || levelBannerShown || callMediaPanel.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The ringing call did not resume by itself after the power alerts.");

                UpdateIncomingCall(null);
                RenderBluetooth(now.AddSeconds(9));
                if (!bluetoothShown || bluetoothBanner.Visibility != Visibility.Visible || levelBannerShown)
                    throw new InvalidOperationException("The queued Bluetooth alert did not appear after the call.");
                RenderBluetooth(now.AddSeconds(12));
                ShowPendingLevel(now.AddSeconds(12));
                if (!levelBannerShown || levelKind != LevelKind.Volume || displayedLevelPercent != 55
                    || alertLeft.Width.Value != 0 || alertRight.Width.Value != 0
                    || completionBanner.Visibility != Visibility.Collapsed || shell.Visibility != Visibility.Collapsed
                    || levelCoverBubble.Visibility != Visibility.Collapsed || levelTimerBubble.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The queued fullscreen volume alert did not show by itself.");
                ExpireLevelBanner(now.AddSeconds(14));
                ShowPendingLevel(now.AddSeconds(14));
                if (!levelBannerShown || levelKind != LevelKind.Brightness || displayedLevelPercent != 35)
                    throw new InvalidOperationException("The queued brightness alert did not follow volume.");
            }
            else if (target == "Charging" || target == "Charging Fullscreen")
            {
                var now = DateTime.UtcNow;
                ProcessVolumeLevel(0, false, now);
                track = new MediaState { Title = "Sample song", Playing = true, Artwork = SampleDarkArtwork() };
                countdown.Start(TimeSpan.FromMinutes(1));
                Render();
                PresentCompletion(new CompletionNotice { Label = "Morning alarm", Silent = true });
                bool isolated = target == "Charging Fullscreen";
                fullScreen = isolated;
                ShowChargingNotice(23, now);
                bool hasBubbles = levelCoverBubble.Visibility == Visibility.Visible && levelBarsBubble.Visibility == Visibility.Visible
                    && levelTimerBubble.Visibility == Visibility.Visible && alertSilentBubble.Visibility == Visibility.Visible;
                if (!chargingShown || chargingUntil != now.AddSeconds(3) || chargingPercent.Text != "23%" || chargingBattery.Level != .23
                    || completionBanner.Visibility != Visibility.Collapsed || shell.Visibility != Visibility.Collapsed
                    || alertCenter.Width.Value != ChargingWidth || hasBubbles
                    || (isolated && (alertLeft.Width.Value != 0 || alertRight.Width.Value != 0)))
                    throw new InvalidOperationException("Charging did not take priority or isolate its fullscreen view.");
                if (!isolated) IsolateChargingNotice();
                fullScreen = false;
                RenderAlertActivities();
                if (!chargingIsolated || alertLeft.Width.Value != 0 || alertRight.Width.Value != 0
                    || levelCoverBubble.Visibility != Visibility.Collapsed || levelBarsBubble.Visibility != Visibility.Collapsed
                    || levelTimerBubble.Visibility != Visibility.Collapsed || alertSilentBubble.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Fullscreen charging exposed another activity after focus changed.");
                FinishChargingNotice();
                if (chargingShown || chargingIsolated || chargingPill.Visibility != Visibility.Collapsed || completionBanner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Charging did not restore the interrupted alarm.");
                DismissCompletion();
                fullScreen = isolated;
                ShowChargingNotice(23, now);
                levelBars.Advance(new[] { .24, .57, .86, .71, .48, .33 }, .1);
            }
            else if (target == "Low Battery Fullscreen")
            {
                var now = DateTime.UtcNow;
                fullScreen = true;
                track = new MediaState { Title = "Sample song", Playing = true };
                countdown.Start(TimeSpan.FromMinutes(1));
                ProcessPowerReading(true, Forms.PowerLineStatus.Offline, 21, now);
                if (chargingShown) throw new InvalidOperationException("Low battery appeared above 20%.");
                ProcessPowerReading(true, Forms.PowerLineStatus.Offline, 20, now);
                if (!chargingShown || !chargingIsolated || !CanEnableEnergySaver || chargingUntil != now.AddSeconds(3)
                    || chargingTitle.Text != "20% Battery" || chargingBattery.Level != .2
                    || alertLeft.Width.Value != 0 || alertRight.Width.Value != 0)
                    throw new InvalidOperationException("Low battery did not show the isolated priority pill at 20%.");
                FinishChargingNotice();
                ProcessPowerReading(true, Forms.PowerLineStatus.Offline, 19, now.AddSeconds(4));
                if (chargingShown) throw new InvalidOperationException("Low battery repeated below the threshold.");
                ProcessPowerReading(true, Forms.PowerLineStatus.Online, 19, now.AddSeconds(5));
                if (!chargingShown || CanEnableEnergySaver || chargingTitle.Text != "Charging" || chargingHint.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Plugging in did not restore the charging appearance.");
                FinishChargingNotice();
                ProcessPowerReading(true, Forms.PowerLineStatus.Online, 24, now.AddSeconds(9));
                ProcessPowerReading(true, Forms.PowerLineStatus.Offline, 18, now.AddSeconds(10));
                if (!chargingShown || chargingTitle.Text != "Charger Disconnected" || chargingPercent.Text != "18%"
                    || chargingPercent.Foreground != LowBatteryFill || lowBatteryAfterDisconnect != 18)
                    throw new InvalidOperationException("A low-charge disconnect did not display red or queue the warning.");
                AdvancePowerNotice(now.AddMilliseconds(12999));
                if (currentPowerNotice != PowerNotice.Disconnected)
                    throw new InvalidOperationException("The disconnect alert ended before three seconds.");
                AdvancePowerNotice(now.AddSeconds(13));
                if (!chargingShown || chargingTitle.Text != "18% Battery" || lowBatteryAfterDisconnect != null)
                    throw new InvalidOperationException("The low-battery alert did not follow the disconnect alert.");
            }
            else if (target == "Charging Disconnected")
            {
                var now = DateTime.UtcNow;
                ProcessPowerReading(true, Forms.PowerLineStatus.Online, 75, now);
                ProcessPowerReading(true, Forms.PowerLineStatus.Offline, 75, now);
                if (!chargingShown || CanEnableEnergySaver || chargingTitle.Text != "Charger Disconnected"
                    || chargingTitle.Foreground != ChargingDisconnectedRed || chargingPill.Height != ChargingDisconnectedHeight
                    || alertCenter.Width.Value != ChargingDisconnectedWidth
                    || chargingPercent.Text != "75%" || chargingPercent.Foreground != ChargingGreen || lowBatteryAfterDisconnect.HasValue)
                    throw new InvalidOperationException("The disconnect pill did not show green for a battery above 20%.");
            }
            else if (target == "Bluetooth" || target == "Bluetooth Activities")
            {
                bool withActivities = target == "Bluetooth Activities";
                if (withActivities)
                {
                    track = new MediaState { Title = "Sample song", Playing = true, Artwork = SampleDarkArtwork() };
                    countdown.Start(TimeSpan.FromMinutes(1));
                    Render();
                }
                double previousWidth = targetWidth;
                var now = DateTime.UtcNow;
                var device = new BluetoothAccessory { Id = "sample", Name = "Wireless Earbuds", Battery = 50 };
                var connection = new BluetoothConnectionChange(device, true);
                ShowBluetoothBanner(connection, now);
                RenderBluetooth(now.AddMilliseconds(2999));
                var expectedBubble = withActivities ? Visibility.Visible : Visibility.Collapsed;
                if (!bluetoothShown || bluetoothBattery.Fraction != .5
                    || levelCoverBubble.Visibility != expectedBubble || levelBarsBubble.Visibility != expectedBubble
                    || levelTimerBubble.Visibility != expectedBubble || alertLeft.Width != alertRight.Width)
                    throw new InvalidOperationException("Bluetooth banner did not retain its battery ring and activity bubbles.");
                UpdateBluetoothCharge(null);
                if (bluetoothBattery.Fraction != 0 || !Equals(bluetoothBatteryDisplay.ToolTip, "Battery level unavailable"))
                    throw new InvalidOperationException("Missing battery data must show a neutral ring.");
                UpdateBluetoothCharge(0);
                if (bluetoothBattery.Fraction != 0 || !Equals(bluetoothBatteryDisplay.ToolTip, "0% battery"))
                    throw new InvalidOperationException("The battery ring did not represent zero charge.");
                UpdateBluetoothCharge(73);
                if (bluetoothBattery.Fraction != .73 || !Equals(bluetoothBatteryDisplay.ToolTip, "73% battery"))
                    throw new InvalidOperationException("The battery ring did not represent the reported charge.");
                UpdateBluetoothCharge(100);
                if (bluetoothBattery.Fraction != 1)
                    throw new InvalidOperationException("The battery ring did not represent full charge.");
                RenderBluetooth(now.AddSeconds(3));
                if (bluetoothShown || shell.Visibility != Visibility.Visible || targetWidth != previousWidth)
                    throw new InvalidOperationException("Bluetooth banner did not restore the preceding island view.");
                ShowBluetoothBanner(connection, now);
                levelBars.Advance(new[] { .24, .57, .86, .71, .48, .33 }, .1);
            }
            else if (target == "Bluetooth Disconnected")
            {
                track = new MediaState { Title = "Sample song", Playing = true, Artwork = SampleDarkArtwork() };
                Render();
                var now = DateTime.UtcNow;
                var device = new BluetoothAccessory { Id = "sample", Name = "JBL Tune 770NC", Battery = 50 };
                var disconnected = new BluetoothConnectionChange(device, false);
                var connected = new BluetoothConnectionChange(device, true);
                ShowBluetoothBanner(disconnected, now);
                RenderBluetooth(now.AddMilliseconds(2999));
                if (!bluetoothShown || bluetoothName.Text != device.Name || bluetoothIcon.Stroke != BluetoothDisconnectedInk
                    || bluetoothCross.Visibility != Visibility.Visible || bluetoothStatus.Visibility != Visibility.Visible
                    || bluetoothBatteryDisplay.Visibility != Visibility.Collapsed || levelBarsBubble.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Bluetooth disconnect did not show its icon, label and activity bubbles.");
                RenderBluetooth(now.AddSeconds(3));
                if (bluetoothShown || shell.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Bluetooth disconnect did not restore the Island.");
                ShowBluetoothBanner(connected, now);
                if (bluetoothIcon.Stroke != BluetoothConnectedInk || bluetoothCross.Visibility != Visibility.Collapsed
                    || bluetoothStatus.Visibility != Visibility.Collapsed || bluetoothBatteryDisplay.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Bluetooth reconnect retained disconnect styling.");
                FinishBluetoothBanner();
                ShowBluetoothBanner(disconnected, now);
                levelBars.Advance(new[] { .24, .57, .86, .71, .48, .33 }, .1);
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
                    if (musicPane.Visibility != Visibility.Visible || player.Visibility != Visibility.Visible
                        || player.Parent != musicPlayerHost || !expanded || showingPlayer)
                        throw new InvalidOperationException("The Music tab did not mount the shared media player.");
                    DismissPanel();
                    ShowPlayer(false);
                    if (player.Parent != floatingPlayerHost || !showingPlayer)
                        throw new InvalidOperationException("The floating player did not reopen after leaving Music.");
                    Expand(true, "Music");
                    track = new MediaState { Title = "Sample browser video", Artist = "Sample media session", Playing = true, Video = true,
                        Duration = 210, Position = 63, CanPrevious = true, CanNext = true, CanSeek = true,
                        Artwork = SampleDarkArtwork() };
                    Render();
                    if (mediaTitle.Text == track.Title || seek.IsEnabled)
                        throw new InvalidOperationException("General browser media leaked into the Music tab.");
                    track = new MediaState { Identity = "browser-audio", Title = "Browser audio track", Artist = "Sample Artist",
                        SourceAppId = "Brave", Playing = true };
                    browserMusicIdentity = track.Identity;
                    Render();
                    if (mediaTitle.Text == track.Title || !toggle.IsEnabled || mediaTogglePlaying)
                        throw new InvalidOperationException("Unverified browser audio reached the Spotify player or disabled its Play button.");
                    track.SourceAppId = "msedgewebview2";
                    browserMusic = MusicSource.FromAddress("https://open.spotify.com/");
                    Render();
                    if (mediaTitle.Text != track.Title || !mediaTogglePlaying)
                        throw new InvalidOperationException("Built-in Spotify must show Pause while playback is active.");
                    track.Playing = false;
                    Render();
                    if (mediaTogglePlaying) throw new InvalidOperationException("Paused Spotify Web must show Play.");
                    track.Playing = true;
                    browserMusic = null;
                    nativeSpotifyTrack = new MediaState { Identity = "spotify-only", Title = "Spotify song",
                        SourceAppId = "Spotify", Playing = true, CanNext = true };
                    Render();
                    if (mediaTitle.Text != nativeSpotifyTrack.Title || !mediaTogglePlaying || !next.IsEnabled)
                        throw new InvalidOperationException("The Music tab did not display Spotify alongside other browser media.");
                    DismissPanel();
                    ShowPlayer(false);
                    Render();
                    if (mediaTitle.Text != track.Title) throw new InvalidOperationException("Spotify replaced the regular player session.");
                    nativeSpotifyTrack = null;
                    Expand(true, "Music");
                    musicHistory = Enumerable.Range(1, 3).Select(index => new MusicBookmark {
                        Title = "Recent song " + index, Artist = "Sample Artist", Provider = MusicSource.Spotify,
                        CoverImage = SampleDarkArtwork()
                    }).ToList();
                    RenderMusicBookmark();
                    for (int index = 0; index < musicRows.Count; index++)
                    {
                        var row = musicRows[index];
                        if (row.Song != musicHistory[index] || row.Panel.Visibility != Visibility.Visible
                            || DockPanel.GetDock(row.Play) != Dock.Right || ((TextBlock)row.Play.Content).Text != "Play")
                            throw new InvalidOperationException("A recent song is missing its right-side Play button.");
                    }
                    track = new MediaState { Title = "Recent song 1", Artist = "Sample Artist", SourceAppId = "Spotify", Playing = true,
                        Duration = 210, Position = 63, CanPrevious = true, CanNext = true, CanSeek = true,
                        Artwork = SampleDarkArtwork() };
                    Render();
                    if (player.Parent != musicPlayerHost || mediaTitle.Text != track.Title || !toggle.IsEnabled
                        || !previous.IsEnabled || !next.IsEnabled || !seek.IsEnabled || !mediaTogglePlaying)
                        throw new InvalidOperationException("The Music tab did not use the hover player's live playback controls.");
                    OpenLyrics();
                    if (!lyricsOpen || player.Parent != floatingPlayerHost)
                        throw new InvalidOperationException("The shared player did not open lyrics from Music.");
                    BackFromLyrics();
                    if (!MusicPlayerOpen || player.Parent != musicPlayerHost)
                        throw new InvalidOperationException("The player did not return to Music from lyrics.");
                }
                if (target == "Timer")
                {
                    timerHours.SetValueDirect(9);
                    timerMinutes.SetValueDirect(37);
                }
            }
            else if (target == "Search Glass")
            {
                Expand(true, "Search");
                using (var backdrop = new System.Drawing.Bitmap(456, 64))
                {
                    using (var brush = System.Drawing.Graphics.FromImage(backdrop))
                    {
                        brush.FillRectangle(System.Drawing.Brushes.DarkOrange, 0, 0, 228, 64);
                        brush.FillRectangle(System.Drawing.Brushes.SlateBlue, 228, 0, 228, 64);
                    }
                    var texture = BlurSearchGlass(backdrop);
                    if (!texture.IsFrozen || texture.PixelWidth >= backdrop.Width || texture.PixelHeight >= backdrop.Height)
                        throw new InvalidOperationException("The search glass did not make a softened backdrop texture.");
                    searchGlassBackdrop.Background = new ImageBrush(texture) { Stretch = Stretch.Fill };
                }
            }
            else if (target == "Fullscreen Search")
            {
                var now = DateTime.UtcNow;
                fullScreen = true;
                Expand(true, "Search");
                if (!SearchOpen || shell.Visibility != Visibility.Visible || alertLayout.Visibility != Visibility.Collapsed
                    || targetWidth != GlassSearchWidth || compactActivities.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Explicit fullscreen Search did not open by itself.");
                ShowChargingNotice(61, now);
                if (!SearchOpen || shell.Visibility != Visibility.Visible
                    || alertLayout.Visibility != Visibility.Collapsed || targetWidth != GlassSearchWidth)
                    throw new InvalidOperationException("Fullscreen Search was displaced by a charging alert.");
                AdvancePowerNotice(now.AddSeconds(3));
                if (!SearchOpen || shell.Visibility != Visibility.Visible || chargingShown || targetWidth != GlassSearchWidth)
                    throw new InvalidOperationException("Fullscreen Search did not return after charging.");
                bool handled = false;
                OnMessage(IntPtr.Zero, 0x0312, new IntPtr(1), IntPtr.Zero, ref handled);
                if (!handled || SearchOpen || shell.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("Closing fullscreen Search did not hide the Island.");
                Expand(true, "Search");
            }
            else if (target == "Search Results")
            {
                Expand(true, "Search");
                bool handled = false;
                OnMessage(IntPtr.Zero, 0x0312, new IntPtr(1), IntPtr.Zero, ref handled);
                if (!handled || expanded || details.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The Search shortcut did not close the open search panel.");
                Expand(true, "Search");
                if (shell.Background != Brushes.Transparent || tabs.Visibility != Visibility.Collapsed
                    || searchBelowField.Visibility != Visibility.Collapsed || searchPlaceholder.Visibility != Visibility.Visible
                    || searchPlaceholder.Text != "Search")
                    throw new InvalidOperationException("The glass search did not open as a standalone field.");
                apps = new List<AppEntry> {
                    new AppEntry { Name = "Control Panel" }, new AppEntry { Name = "Calculator" },
                    new AppEntry { Name = "Camera" }, new AppEntry { Name = "Calendar" },
                    new AppEntry { Name = "Call settings" }, new AppEntry { Name = "Care Center" },
                    new AppEntry { Name = "Cards" }
                };
                searchBox.Text = "ca";
                if (results.Items.Count != 6 || results.SelectedIndex != 0 || results.Height != 4 * SearchResultRowHeight
                    || searchPlaceholder.Visibility != Visibility.Collapsed || searchMatches.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The glass search did not reveal and select the matching apps.");
                searchBox.Text = "re";
                if (results.Items.Cast<IslandSearchResult>().Any(item => item.Command == "restart"))
                    throw new InvalidOperationException("A short prefix triggered a destructive power command.");
                searchBox.Text = "kill ca";
                if (!TryHandleKillCommand())
                    throw new InvalidOperationException("The kill command did not handle an unmatched app search safely.");
                Expand(true, "Search");
                searchBox.Text = "unavailable";
                if (searchMatches.Visibility != Visibility.Collapsed || searchStatus.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("The glass search did not show its empty result state.");
                searchBox.Text = "ca";
                everythingMatches = new List<IslandSearchResult> {
                    new IslandSearchResult { Name = "Camera Notes", Location = @"C:\Camera Notes", Folder = true },
                    new IslandSearchResult { Name = "Cards.txt", Location = @"C:\Cards.txt" }
                };
                ShowSearchResults("ca", true);
                if (results.Items.Count != 8 || results.Height != 4 * SearchResultRowHeight
                    || ((IslandSearchResult)results.SelectedItem).App == null
                    || !results.Items.Cast<IslandSearchResult>().Any(result => result.Folder))
                    throw new InvalidOperationException("Apps, files and folders did not appear together in the search results.");
                var glassSample = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr24, null,
                    new byte[] { 30, 110, 240, 215, 95, 40 }, 6);
                searchResultsBackdrop.Background = SearchBackdropBrush(glassSample);
            }
            else if (target != "Idle") Expand(true, target);
            overlayRoot.Width = targetWidth;
            overlayRoot.Measure(new Size(targetWidth, Double.PositiveInfinity));
            overlayRoot.Arrange(new Rect(overlayRoot.DesiredSize));
            if (target == "Call Tools" || target == "Call Music Tools")
            {
                double callBottom = callBanner.TranslatePoint(new Point(0, callBanner.ActualHeight), callStack).Y;
                double panelTop = callToolsPanel.TranslatePoint(new Point(), callStack).Y;
                if (Math.Abs(panelTop - callBottom - CallMediaGap) > 1)
                    throw new InvalidOperationException("The call and tools panels must have a visible gap.");
            }
            if (target == "Call Media" || target == "Call Music Tools")
            {
                double micRight = callMicrophone.TranslatePoint(new Point(callMicrophone.ActualWidth, 0), callBanner).X;
                double hangUpLeft = callDecline.TranslatePoint(new Point(), callBanner).X;
                if (micRight >= hangUpLeft)
                    throw new InvalidOperationException("Mute must sit to the left of Hang up.");
                foreach (var button in new[] { callMicrophone, toggle, previous, next })
                {
                    var point = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), overlayRoot);
                    var result = VisualTreeHelper.HitTest(overlayRoot, point);
                    var hit = result == null ? null : result.VisualHit as DependencyObject;
                    var initialHit = hit;
                    while (hit != null && hit != button) hit = VisualTreeHelper.GetParent(hit);
                    if (hit != button || !button.IsEnabled)
                        throw new InvalidOperationException("The active-call " + button.ToolTip
                            + " control could not receive clicks at " + point + " ("
                            + (initialHit == null ? "no hit" : initialHit.GetType().Name) + ").");
                }
            }
            if (target == "Call Media")
            {
                double callBottom = callBanner.TranslatePoint(new Point(0, callBanner.ActualHeight), callStack).Y;
                double playerTop = callMediaPanel.TranslatePoint(new Point(), callStack).Y;
                if (Math.Abs(playerTop - callBottom - CallMediaGap) > 1)
                    throw new InvalidOperationException("The call and media panels must have a visible gap.");
            }
            if (target == "Silent Compact")
            {
                var size = overlayRoot.DesiredSize;
                islandViewport.Width = size.Width;
                var origin = new Rect(-20, 7, 45, 26);
                BeginSilentBadgeMotion(origin, size.Width, size.Height);
                DrawSilentBadgeMotion(0);
                double start = Canvas.GetLeft(movingSilentBadge);
                DrawSilentBadgeMotion(.5);
                double midpoint = Canvas.GetLeft(movingSilentBadge);
                DrawSilentBadgeMotion(1);
                double end = Canvas.GetLeft(movingSilentBadge);
                if (midpoint <= Math.Min(start, end) || midpoint >= Math.Max(start, end)
                    || movingSilentBadge.Width != SilentBadgeSize || compactSilentBubble.Opacity != 0
                    || Math.Abs(end - compactSilentBubble.TranslatePoint(new Point(), overlayRoot).X) > .5)
                    throw new InvalidOperationException("The Silent badge did not travel to the compact bubble.");
                StopSilentBadgeMotion();
                islandViewport.ClearValue(WidthProperty);
                if (compactSilentBubble.Opacity != 1 || silentBadgeMotionLayer.Visibility != Visibility.Collapsed)
                    throw new InvalidOperationException("The Silent badge animation did not restore the compact bubble.");
            }
            if (bluetoothShown && Math.Abs(bluetoothBanner.ActualHeight - LevelBubbleWidth) > 0.5)
                throw new InvalidOperationException("The Bluetooth pill must match the height of the side bubbles.");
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
            if (target == "Player")
            {
                var timeline = seek.Template.FindName("PART_Track", seek) as Track;
                if (timeline == null || Math.Abs(TimelinePosition(timeline, timeline.ActualWidth / 2) - 105) > .1
                    || TimelinePosition(timeline, 0) != 0
                    || TimelinePosition(timeline, timeline.ActualWidth) != 210)
                    throw new InvalidOperationException("The hover timeline did not map clicks onto the song duration.");
            }
            if (target == "Search Results")
            {
                var scroll = results.Template.FindName("ResultScroller", results) as IslandListScrollViewer;
                Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => overlayRoot.UpdateLayout()));
                if (scroll == null || Math.Abs(scroll.ActualHeight - 4 * SearchResultRowHeight) > 1 || scroll.ScrollableHeight <= 0)
                    throw new InvalidOperationException("Search results did not make a four-row scrolling viewport: "
                        + (scroll == null ? "missing scroller" : scroll.ActualHeight + ", " + scroll.ViewportHeight
                            + ", " + scroll.ExtentHeight + ", " + scroll.ScrollableHeight));
                scroll.ScrollToEnd();
                Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => overlayRoot.UpdateLayout()));
                if (scroll.VerticalOffset <= 0)
                    throw new InvalidOperationException("Search results below the fourth row could not be reached.");
                scroll.ScrollToVerticalOffset(SearchResultRowHeight / 2);
                Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => overlayRoot.UpdateLayout()));
                if (Math.Abs(scroll.VerticalOffset - SearchResultRowHeight / 2) > 1)
                    throw new InvalidOperationException("Search result scrolling still snaps to whole rows.");
                scroll.ScrollToTop();
                overlayRoot.UpdateLayout();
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
            if (target == "Search Results")
            {
                var blankClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseUpEvent };
                results.RaiseEvent(blankClick);
                if (!SearchOpen || blankClick.Handled)
                    throw new InvalidOperationException("Clicking the search results area outside a row launched a result.");
                var resultRow = results.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
                if (resultRow == null) throw new InvalidOperationException("The first search result was not available for clicking.");
                var resultClick = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = Mouse.PreviewMouseUpEvent };
                resultRow.RaiseEvent(resultClick);
                if (SearchOpen || !resultClick.Handled)
                    throw new InvalidOperationException("A single left click did not launch the search result.");
                Expand(true, "Search");
                if (searchBox.Text.Length != 0 || searchPlaceholder.Visibility != Visibility.Visible
                    || searchBelowField.Visibility != Visibility.Collapsed || results.Items.Count != 0)
                    throw new InvalidOperationException("Search did not reopen empty after launching a result.");
            }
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
            tray.Visible = true;
            new WindowInteropHelper(this).EnsureHandle();
            UpdateVisibility();
            Task.Run(() => { try { IslandStartup.MigrateLegacy(); } catch (Exception) { } });
        }
    }

    static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            if (args.Length == 2 && args[0] == "--self-test") return SelfTest(args[1]);
            if (args.Length == 2 && args[0] == "--desktop-test") return DesktopTest(args[1]).GetAwaiter().GetResult();
            if (args.Length == 1 && args[0] == "--enable-startup")
            {
                try { IslandStartup.SetStartup(true); return 0; }
                catch (Exception) { return 1; }
            }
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
                    || !WindowsDesktop.HasDesktopFrame(true, 0x15070000)
                    || !WindowsDesktop.HasDesktopFrame(true, 0x17CF0000)
                    || WindowsDesktop.HasDesktopFrame(true, 0x11030000)
                    || !WindowsDesktop.HasDesktopFrame(false, 0x14C70000))
                    throw new InvalidOperationException("Full-screen display bounds check failed.");
                report.Add("Full-screen bounds and maximized custom-title-bar checks passed.");
                int chord = 0;
                bool fullscreenOverride = false;
                if (FullscreenShortcut.UpdateModifiers(ref chord, 0xA3, true)
                    || FullscreenShortcut.UpdateModifiers(ref chord, 0xA0, true)
                    || !FullscreenShortcut.UpdateModifiers(ref chord, 0xA4, true)
                    || FullscreenShortcut.UpdateModifiers(ref chord, 0xA4, true)
                    || FullscreenShortcut.UpdateModifiers(ref chord, 0xA4, false)
                    || !FullscreenShortcut.UpdateModifiers(ref chord, 0xA5, true)
                    || IslandWindow.ApplyFullscreenOverride(false, true, ref fullscreenOverride)
                    || !IslandWindow.ApplyFullscreenOverride(true, false, ref fullscreenOverride)
                    || IslandWindow.ApplyFullscreenOverride(true, true, ref fullscreenOverride)
                    || IslandWindow.ApplyFullscreenOverride(true, false, ref fullscreenOverride)
                    || !IslandWindow.ApplyFullscreenOverride(true, true, ref fullscreenOverride)
                    || !IslandWindow.ApplyFullscreenOverride(true, false, ref fullscreenOverride)
                    || IslandWindow.ApplyFullscreenOverride(true, true, ref fullscreenOverride)
                    || IslandWindow.ApplyFullscreenOverride(false, false, ref fullscreenOverride)
                    || !IslandWindow.ApplyFullscreenOverride(true, false, ref fullscreenOverride))
                    throw new InvalidOperationException("The fullscreen shortcut did not stay scoped to a single fullscreen session.");
                report.Add("Ctrl+Shift+Alt toggles the fullscreen override once per press and resets after leaving fullscreen.");
                if (WindowsDesktop.MediaTabScore("City Lights – Spotify - Audio playing", "", "City Lights") != 3
                    || WindowsDesktop.MediaTabScore("City Lights – video", "", "City Lights") != 2
                    || WindowsDesktop.MediaTabScore("Spotify", "Playing audio", "City Lights") != 1
                    || WindowsDesktop.MediaTabScore("City Lightspeed – Spotify", "", "City Lights") != 0)
                    throw new InvalidOperationException("Media source tab matching failed.");
                report.Add("Media source tab matching passed for track titles and audio indicators.");
                IslandWindow.TestMusicBookmark(path, report);
                if (!SpotifyEmbeddedPlayer.SameSpotifyPath("https://open.spotify.com/intl-fr/track/abc123", "https://open.spotify.com/track/abc123/")
                    || SpotifyEmbeddedPlayer.SameSpotifyPath("https://open.spotify.com/track/abc123", "https://open.spotify.com/track/xyz789"))
                    throw new InvalidOperationException("Spotify track path comparison failed.");
                RunToolsSelfTest(path, report);
                var artworkCache = new MediaArtworkCache();
                var originalCover = IslandWindow.SampleDarkArtwork();
                var repeatedCover = IslandWindow.SampleDarkArtwork();
                var nextCover = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 60, 120, 220, 255 }, 4);
                var coverTime = DateTime.UtcNow;
                if (artworkCache.ReadAsync("first", "Brave", "First album", coverTime, () => Task.FromResult<ImageSource>(originalCover)).GetAwaiter().GetResult() != originalCover
                    || artworkCache.ReadAsync("second", "Brave", "Second album", coverTime.AddSeconds(1), () => Task.FromResult<ImageSource>(repeatedCover)).GetAwaiter().GetResult() != null
                    || artworkCache.ReadAsync("second", "Brave", "Second album", coverTime.AddSeconds(1.7), () => Task.FromResult<ImageSource>(nextCover)).GetAwaiter().GetResult() != nextCover)
                    throw new InvalidOperationException("The artwork cache did not wait for the new track's thumbnail.");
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
                var baseline = connectionHistory.Update(new[] { accessory });
                var disconnectedDevices = connectionHistory.Update(new BluetoothAccessory[0]);
                var stillDisconnected = connectionHistory.Update(new BluetoothAccessory[0]);
                var reconnected = connectionHistory.Update(new[] { accessory, accessory });
                if (baseline.Count != 0 || disconnectedDevices.Count != 1 || disconnectedDevices[0].Connected
                    || disconnectedDevices[0].Device.Name != accessory.Name || stillDisconnected.Count != 0
                    || reconnected.Count != 1 || !reconnected[0].Connected
                    || !accessory.Earbuds || BluetoothDevices.BatteryPercent(255).HasValue
                    || BluetoothDevices.BatteryPercent((byte)0) != 0
                    || BluetoothDevices.NormalizeAddress("00:11:22:33:44:55") != "001122334455")
                    throw new InvalidOperationException("Bluetooth transition or battery validation failed.");
                report.Add("Bluetooth initial baseline, disconnect, reconnect, duplicate suppression, and battery validation passed.");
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
                if (timedLyrics == null || timedLyrics.CurrentLine(2) != 0 || restrictedLyrics != null
                    || LyricsProvider.ReadResponse("{}", "lyrics") != null
                    || LyricsProvider.ReadPublicLyrics("null") != null
                    || LyricsProvider.BestPublicMatch("null", "Track", "Artist", "", 100) != 0)
                    throw new InvalidOperationException("The lyrics provider response parser failed.");
                uint parsedMods, parsedKey;
                if (!IslandWindow.TryParseShortcut("Ctrl+Alt+1", out parsedMods, out parsedKey) || parsedKey != (uint)Forms.Keys.D1
                    || !IslandWindow.TryParseShortcut("Ctrl+Plus", out parsedMods, out parsedKey) || parsedKey != (uint)Forms.Keys.Oemplus
                    || !IslandWindow.TryParseShortcut("Alt+Esc", out parsedMods, out parsedKey) || parsedKey != (uint)Forms.Keys.Escape
                    || IslandWindow.TryParseShortcut("Ctrl+LButton", out parsedMods, out parsedKey)
                    || IslandWindow.TryParseShortcut("Space", out parsedMods, out parsedKey))
                    throw new InvalidOperationException("Shortcut parsing accepted an invalid key or rejected a valid shortcut.");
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
                double shortMotion = IslandWindow.IslandTransitionDuration(50, false, false, false);
                double lyricsMotion = IslandWindow.IslandTransitionDuration(500, false, true, false);
                double interruptedMotion = IslandWindow.IslandTransitionDuration(500, true, true, false);
                if (shortMotion >= lyricsMotion || interruptedMotion >= lyricsMotion || interruptedMotion > 280
                    || IslandWindow.TransitionEase(0, 0, 1) != 0 || IslandWindow.TransitionEase(1, 0, 1) != 1)
                    throw new InvalidOperationException("Island motion did not settle or adapt to an interrupted transition.");
                report.Add("Transition durations and interrupted-motion endpoints passed.");
                foreach (var page in new[] { "Idle", "Compact", "Paused", "Dual Activity", "Player", "Timer Peek", "Timer Detail", "Bluetooth", "Bluetooth Activities", "Bluetooth Disconnected",
                    "Live", "Search", "Search Glass", "Search Results", "Fullscreen Search", "Settings", "Clipboard", "Notes", "Note Editor", "Timer", "Timer Running", "Alarms", "Alarm Editor", "Music",
                    "Timer Complete", "Alarm Ringing", "Lyrics", "Brightness Level", "Volume Level", "Silent Alert", "Silent Compact",
                    "Charging", "Charging Fullscreen", "Charging Disconnected", "Low Battery Fullscreen", "Priority Fullscreen", "Incoming Call", "Outgoing Call", "Active Call", "Compact Call", "Call Media", "Call Tools", "Call Music Tools", "Fullscreen Call Hover", "Call Ended" })
                {
                    var window = new IslandWindow(new IslandSettings(), null, true);
                    var size = window.TestLayout(page, path + "." + page + ".png");
                    var compact = page == "Idle" || page == "Compact" || page == "Paused" || page == "Dual Activity"
                        || page == "Silent Compact" || page == "Compact Call";
                    var shortPanel = page == "Search" || page == "Search Glass" || page == "Fullscreen Search" || page == "Timer Peek" || page.StartsWith("Bluetooth", StringComparison.Ordinal) || page == "Timer Complete" || page == "Alarm Ringing"
                        || page == "Brightness Level" || page == "Volume Level" || page == "Silent Alert"
                        || page.StartsWith("Charging", StringComparison.Ordinal) || page == "Low Battery Fullscreen"
                        || page == "Priority Fullscreen" || page == "Incoming Call" || page == "Outgoing Call" || page == "Active Call"
                        || page == "Fullscreen Call Hover" || page == "Call Ended";
                    if (compact ? size.Width < 60 || size.Width > (page == "Silent Compact" ? 230 : 190) || size.Height > 35
                        : size.Width < 200 || size.Width > (page == "Lyrics" ? 766 : page == "Call Tools" || page == "Call Music Tools" ? 640 : page == "Bluetooth Activities" ? 480 : 460)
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
                File.AppendAllText(notesLibrary, Environment.NewLine + "corrupt-line-without-tab");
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
