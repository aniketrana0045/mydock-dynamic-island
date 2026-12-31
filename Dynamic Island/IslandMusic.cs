using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DockIsland
{
    sealed class MusicSource
    {
        public const string Spotify = "Spotify", Apple = "Apple Music", YouTube = "YouTube Music";
        const string SpotifyHost = "open.spotify.com", AppleHost = "music.apple.com", YouTubeHost = "music.youtube.com";
        public static readonly MusicSource RegularYouTube = new MusicSource("");
        public readonly string Name, TrackUrl;

        MusicSource(string name, string url = "") { Name = name; TrackUrl = url; }

        public static bool IsKnown(string name) { return name == Spotify || name == Apple || name == YouTube; }

        public static MusicSource FromApp(string id)
        {
            if (String.IsNullOrWhiteSpace(id)) return null;
            string app = (id.Split('!')[0]).Replace('/', '\\').Split('\\').Last().ToLowerInvariant();
            if (app == "spotify" || app == "spotify.exe" || app.StartsWith("spotifyab.spotifymusic_", StringComparison.Ordinal))
                return new MusicSource(Spotify);
            if (app == "applemusic" || app == "applemusic.exe" || app.StartsWith("appleinc.applemusicwin_", StringComparison.Ordinal))
                return new MusicSource(Apple);
            return null;
        }

        public static MusicSource FromTabTitle(string title)
        {
            string name = WithoutAudioIndicator(title);
            if (HasBrand(name, YouTube)) return new MusicSource(YouTube);
            if (HasBrand(name, "YouTube")) return null;
            if (HasBrand(name, Apple)) return new MusicSource(Apple);
            if (HasBrand(name, Spotify) || name.StartsWith("Spotify – Web Player", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Spotify - Web Player", StringComparison.OrdinalIgnoreCase)) return new MusicSource(Spotify);
            return null;
        }

        static string WithoutAudioIndicator(string title)
        {
            return Regex.Replace((title ?? "").Trim(),
                @"\s*[-–—]\s*(?:audio playing|playing audio|audio muted|sound playing)\s*$", "", RegexOptions.IgnoreCase);
        }

        public static bool IsRegularYouTube(string address, string title)
        {
            if (!String.IsNullOrWhiteSpace(address))
            {
                Uri uri;
                address = address.Trim();
                if (!address.Contains("://")) address = "https://" + address;
                if (Uri.TryCreate(address, UriKind.Absolute, out uri))
                    return uri.Host == "youtu.be" || uri.Host == "youtube.com"
                        || (uri.Host != YouTubeHost && uri.Host.EndsWith(".youtube.com", StringComparison.Ordinal));
            }
            return HasBrand(WithoutAudioIndicator(title), "YouTube");
        }

        static bool HasBrand(string title, string brand)
        {
            return Regex.IsMatch(title, @"(?:^|[-–—|·]\s*|\s+on\s+)" + Regex.Escape(brand) + @"\s*$", RegexOptions.IgnoreCase);
        }

        public static MusicSource FromAddress(string address)
        {
            if (String.IsNullOrWhiteSpace(address)) return null;
            Uri uri;
            address = address.Trim();
            if (!address.Contains("://")) address = "https://" + address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps
                || !uri.IsDefaultPort || uri.UserInfo.Length > 0) return null;
            string route = uri.AbsolutePath;
            switch (uri.Host)
            {
                case SpotifyHost:
                    if (Regex.IsMatch(route, @"^/(?:intl-[\w-]+/)?(?:episode|show|audiobook|chapter)(?:/|$)")) return null;
                    var track = Regex.Match(route, @"^/(?:intl-[\w-]+/)?track/([a-zA-Z0-9]+)/*$");
                    return new MusicSource(Spotify, track.Success ? "https://" + SpotifyHost + "/track/" + track.Groups[1].Value : "");
                case AppleHost:
                    if (Regex.IsMatch(route, @"^/(?:[a-z]{2}/)?(?:music-video|podcast)(?:/|$)")) return null;
                    if (Regex.IsMatch(route, @"^/(?:[a-z]{2}/)?song/[^/]+/\d+/*$"))
                        return new MusicSource(Apple, "https://" + AppleHost + route);
                    string song = QueryValue(uri, "i");
                    if (Regex.IsMatch(route, @"^/(?:[a-z]{2}/)?album/[^/]+/\d+/*$") && Regex.IsMatch(song, @"^\d+$"))
                        return new MusicSource(Apple, "https://" + AppleHost + route + "?i=" + song);
                    return new MusicSource(Apple);
                case YouTubeHost:
                    if (Regex.IsMatch(route, @"^/(?:podcast|episode)(?:/|$)")) return null;
                    string video = QueryValue(uri, "v");
                    return new MusicSource(YouTube, route == "/watch" && Regex.IsMatch(video, @"^[a-zA-Z0-9_-]{11}$")
                        ? "https://" + YouTubeHost + "/watch?v=" + video : "");
                default: return null;
            }
        }

        static string QueryValue(Uri uri, string name)
        {
            string pair = uri.Query.TrimStart('?').Split('&').FirstOrDefault(field => field.StartsWith(name + "=", StringComparison.Ordinal));
            return pair == null ? "" : pair.Substring(name.Length + 1);
        }

        public static string SearchUrl(string provider, string title, string artist)
        {
            string query = Uri.EscapeDataString((title + " " + artist).Trim());
            if (provider == Spotify) return "https://" + SpotifyHost + "/search/" + query;
            if (provider == Apple) return "https://" + AppleHost + "/search?term=" + query;
            if (provider == YouTube) return "https://" + YouTubeHost + "/search?q=" + query;
            return "";
        }
    }

    sealed class MusicBookmark
    {
        public const int HistoryLimit = 3;
        public string Title { get; set; }
        public string Artist { get; set; }
        public string Provider { get; set; }
        public string SourceAppId { get; set; }
        public string TrackUrl { get; set; }
        public string Artwork { get; set; }
        public double Position { get; set; }
        public double Duration { get; set; }
        [ScriptIgnore] public ImageSource CoverImage { get; set; }

        public bool Matches(MediaState candidate)
        {
            return candidate != null && !String.IsNullOrWhiteSpace(candidate.Title)
                && String.Equals(candidate.Title.Trim(), Title.Trim(), StringComparison.OrdinalIgnoreCase)
                && (String.IsNullOrWhiteSpace(Artist) || String.IsNullOrWhiteSpace(candidate.Artist)
                    || String.Equals(candidate.Artist.Trim(), Artist.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public bool Matches(MediaState candidate, MusicSource source)
        {
            return Provider == source.Name && Matches(candidate)
                && (Provider == MusicSource.Spotify || String.IsNullOrEmpty(TrackUrl)
                    || source.TrackUrl.Length == 0 || TrackUrl == source.TrackUrl);
        }

        public static List<MusicBookmark> ReadHistory(string path)
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 3 * 1024 * 1024) return new List<MusicBookmark>();
            string text = File.ReadAllText(path);
            var json = new JavaScriptSerializer { MaxJsonLength = 3 * 1024 * 1024 };
            // Older builds stored a single object in this file.
            var items = text.TrimStart().StartsWith("[", StringComparison.Ordinal)
                ? json.Deserialize<List<MusicBookmark>>(text)
                : new List<MusicBookmark> { json.Deserialize<MusicBookmark>(text) };
            var history = new List<MusicBookmark>();
            if (items == null) return history;
            foreach (var saved in items)
            {
                if (saved == null || !MusicSource.IsKnown(saved.Provider) || String.IsNullOrWhiteSpace(saved.Title)) continue;
                var source = MusicSource.FromAddress(saved.TrackUrl);
                saved.TrackUrl = source != null && source.Name == saved.Provider ? source.TrackUrl : "";
                var identity = new MediaState { Title = saved.Title, Artist = saved.Artist };
                if (history.Any(item => item.Provider == saved.Provider && item.Matches(identity)
                    && (saved.Provider == MusicSource.Spotify || String.IsNullOrEmpty(item.TrackUrl)
                        || saved.TrackUrl.Length == 0 || item.TrackUrl == saved.TrackUrl))) continue;
                if (Double.IsNaN(saved.Position) || Double.IsInfinity(saved.Position) || saved.Position < 0
                    || saved.Position >= TimeSpan.MaxValue.TotalSeconds) saved.Position = 0;
                saved.CoverImage = saved.DecodeArtwork();
                history.Add(saved);
                if (history.Count == HistoryLimit) break;
            }
            return history;
        }

        public static void WriteHistory(string path, List<MusicBookmark> history)
        {
            IslandData.Write(path, new JavaScriptSerializer { MaxJsonLength = 3 * 1024 * 1024 }.Serialize(history));
        }

        public static bool RecordPlay(List<MusicBookmark> history, MediaState state, MusicSource source)
        {
            int index = history.FindIndex(item => item.Matches(state, source));
            if (index == 0 || !state.Playing) return false;
            var itemToMove = index >= 0 ? history[index] :
                new MusicBookmark { Title = state.Title.Trim(), Artist = state.Artist ?? "", Provider = source.Name };
            if (index >= 0) history.RemoveAt(index);
            history.Insert(0, itemToMove);
            if (history.Count > HistoryLimit) history.RemoveAt(HistoryLimit);
            return true;
        }

        public static string EncodeArtwork(ImageSource artwork)
        {
            var bitmap = artwork as BitmapSource;
            if (bitmap == null) return "";
            using (var stream = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(stream);
                return Convert.ToBase64String(stream.ToArray());
            }
        }

        public ImageSource DecodeArtwork()
        {
            if (String.IsNullOrEmpty(Artwork)) return null;
            try
            {
                using (var stream = new MemoryStream(Convert.FromBase64String(Artwork)))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 128;
                    bitmap.StreamSource = stream;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception) { return null; }
        }
    }

    sealed partial class IslandWindow
    {
        sealed class MusicRow
        {
            public DockPanel Panel;
            public TextBlock Title, Detail, CoverGlyph;
            public Border Cover;
            public Button Play;
            public MusicBookmark Song;
        }

        const string BackNavGlyph = "M 12.5,3.5 L 6.5,10 L 12.5,16.5";
        const string HomeNavGlyph = "M 2.5,9.5 L 10,3 L 17.5,9.5 M 4.8,8.5 V 16.5 H 8.4 V 11.8 H 11.6 V 16.5 H 15.2 V 8.5";
        const string ReloadNavGlyph = "M 15.8,7.2 A 6.2,6.2 0 1 0 16.2,11.8 M 15.8,3.2 V 7.2 H 11.8";
        static readonly Brush PitchBorder = Paint("#242428"), ActivePitchFill = Paint("#101014"), ActivePitchBorder = Paint("#3A3A42");
        static readonly Brush SpotifyActiveFill = Paint("#091E12"), SpotifyActiveBorder = Paint("#1D6B3C");
        static readonly string LastMusicPath = IslandData.FilePath("last-music.json");
        const double SpotifyMusicWidth = 980;
        readonly StackPanel musicPane = new StackPanel();
        readonly Grid musicPlayerHost = new Grid();
        readonly StackPanel recentSongsPanel = new StackPanel();
        readonly StackPanel spotifyWebPanel = new StackPanel();
        readonly Border spotifyWebSlot = new Border();
        readonly List<MusicRow> musicRows = new List<MusicRow>();
        List<MusicBookmark> musicHistory = new List<MusicBookmark>();
        TextBlock musicEmpty, musicStatus, spotifyOverlayStatus;
        Button spotifyModeBtn, recentModeBtn, spotifyBackBtn, spotifyHomeBtn, spotifyReloadBtn, spotifyAuthBtn, spotifyRuntimeBtn;
        MusicSource browserMusic;
        string browserMusicIdentity;
        SpotifyEmbeddedPlayer.PlayingTrack lastSpotifyTrack;
        DateTime nextMusicWrite;
        bool continuingMusic, musicWasPlaying, spotifyWebViewOpen;
        string cachedSpotifyArtUrl;
        ImageSource cachedSpotifyArt;
        bool fetchingSpotifyArt;
        readonly System.Threading.SemaphoreSlim musicWriteGate = new System.Threading.SemaphoreSlim(1, 1);
        static readonly System.Net.Http.HttpClient ArtworkHttp = new System.Net.Http.HttpClient {
            MaxResponseContentBufferSize = 2 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(6)
        };

        UIElement BuildMusicPane()
        {
            musicPane.Margin = new Thickness(5, 4, 5, 5);
            spotifyWebViewOpen = !testing;

            var modeBar = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            spotifyModeBtn = MusicHeaderPill("Spotify", "Show built-in Spotify player", () => SetSpotifyWebMode(true));
            recentModeBtn = MusicHeaderPill("Recent", "Show recent songs and player controls", () => SetSpotifyWebMode(false));
            spotifyModeBtn.Margin = new Thickness(0, 0, 6, 0);
            var modeTabs = Row(spotifyModeBtn, recentModeBtn);
            DockPanel.SetDock(modeTabs, Dock.Left);
            modeBar.Children.Add(modeTabs);

            spotifyBackBtn = MusicGlyphButton(BackNavGlyph, false, 14, "Back in Spotify", () => { if (spotifyEmbeddedPlayer != null) spotifyEmbeddedPlayer.GoBack(); });
            spotifyHomeBtn = MusicGlyphButton(HomeNavGlyph, false, 15, "Spotify Home", () => { if (spotifyEmbeddedPlayer != null) spotifyEmbeddedPlayer.NavigateHome(); });
            spotifyReloadBtn = MusicGlyphButton(ReloadNavGlyph, false, 15, "Reload Spotify", () => { if (spotifyEmbeddedPlayer != null) spotifyEmbeddedPlayer.Reload(); });
            spotifyAuthBtn = MusicHeaderPill("Log in", "Sign in to your Spotify account", () => {
                if (spotifyEmbeddedPlayer == null) return;
                if (spotifyEmbeddedPlayer.IsLoggedIn) spotifyEmbeddedPlayer.SignOut();
                else spotifyEmbeddedPlayer.OpenLogin();
            });
            spotifyAuthBtn.Margin = new Thickness(6, 0, 0, 0);
            var webControls = Row(spotifyBackBtn, spotifyHomeBtn, spotifyReloadBtn, spotifyAuthBtn);
            webControls.HorizontalAlignment = HorizontalAlignment.Right;
            DockPanel.SetDock(webControls, Dock.Right);
            modeBar.Children.Add(webControls);
            musicPane.Children.Add(modeBar);

            spotifyOverlayStatus = Label("Loading Spotify…", 13, Muted);
            spotifyOverlayStatus.TextWrapping = TextWrapping.Wrap;
            spotifyOverlayStatus.TextAlignment = TextAlignment.Center;
            spotifyOverlayStatus.HorizontalAlignment = HorizontalAlignment.Center;
            spotifyRuntimeBtn = MusicHeaderPill("Install WebView2 Runtime", "Download Microsoft Edge WebView2 Runtime", () => {
                try { WindowsDesktop.Open("https://go.microsoft.com/fwlink/p/?LinkId=2124703"); }
                catch (Exception) { }
            });
            spotifyRuntimeBtn.Margin = new Thickness(0, 8, 0, 0);
            spotifyRuntimeBtn.HorizontalAlignment = HorizontalAlignment.Center;
            spotifyRuntimeBtn.Visibility = Visibility.Collapsed;
            var overlayCenter = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16) };
            overlayCenter.Children.Add(spotifyOverlayStatus);
            overlayCenter.Children.Add(spotifyRuntimeBtn);

            spotifyWebSlot.Width = SpotifyMusicWidth - 36;
            spotifyWebSlot.Height = 520;
            spotifyWebSlot.Background = Brushes.Black;
            spotifyWebSlot.BorderBrush = Paint("#28282C");
            spotifyWebSlot.BorderThickness = new Thickness(1);
            spotifyWebSlot.CornerRadius = new CornerRadius(14);
            spotifyWebSlot.Child = overlayCenter;
            spotifyWebPanel.Children.Add(spotifyWebSlot);
            musicPane.Children.Add(spotifyWebPanel);

            recentSongsPanel.Children.Add(musicPlayerHost);
            musicEmpty = Label("Your recent Spotify songs will appear here.", 13, Muted);
            musicEmpty.TextWrapping = TextWrapping.Wrap;
            recentSongsPanel.Children.Add(musicEmpty);
            for (int index = 0; index < MusicBookmark.HistoryLimit; index++)
            {
                var row = BuildMusicRow();
                musicRows.Add(row);
                recentSongsPanel.Children.Add(row.Panel);
            }
            musicPane.Children.Add(recentSongsPanel);

            musicStatus = ToolStatus();
            musicPane.Children.Add(musicStatus);
            if (!testing)
            {
                try { musicHistory = MusicBookmark.ReadHistory(LastMusicPath).Where(song => song.Provider == MusicSource.Spotify).ToList(); }
                catch (Exception) { musicStatus.Text = "The recent songs couldn’t be read."; }
                spotifyEmbeddedPlayer = new SpotifyEmbeddedPlayer(Dispatcher);
                spotifyEmbeddedPlayer.StateChanged += () => Dispatcher.BeginInvoke(new Action(OnSpotifyEmbeddedStateChanged));
                spotifyEmbeddedPlayer.FocusLostOutside += OnSpotifyFocusLostOutside;
            }
            RenderMusicBookmark();
            return musicPane;
        }

        static Button MusicHeaderPill(string text, string accessibleName, Action action)
        {
            var button = ActionButton(text, accessibleName, action);
            button.Template = MusicPillSkin;
            button.Height = 27;
            button.MinHeight = 27;
            button.Padding = new Thickness(13, 0, 13, 0);
            button.Background = Surface;
            button.BorderBrush = PitchBorder;
            button.Content = Label(text, 12, White);
            ((TextBlock)button.Content).FontWeight = FontWeights.SemiBold;
            return button;
        }

        static readonly ControlTemplate MusicPillSkin = BuildMusicPillSkin();

        static ControlTemplate BuildMusicPillSkin()
        {
            const string markup = @"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""Face"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
          BorderThickness=""1"" CornerRadius=""13.5"" Padding=""{TemplateBinding Padding}"">
    <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" />
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Face"" Property=""BorderBrush"" Value=""#A8B8C5"" /></Trigger>
    <Trigger Property=""IsKeyboardFocused"" Value=""True""><Setter TargetName=""Face"" Property=""BorderBrush"" Value=""#F3F7FA"" /></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup);
        }

        Button MusicGlyphButton(string glyph, bool filled, double size, string accessibleName, Action action)
        {
            var button = PlayerSideButton(ActivityIcon(glyph, Brushes.White, filled, size), accessibleName, action);
            button.Width = button.Height = 29;
            button.MinHeight = 29;
            button.Padding = new Thickness(0);
            button.Margin = new Thickness(2, 0, 2, 0);
            button.Background = Surface;
            return button;
        }

        internal void SetSpotifyWebMode(bool open)
        {
            if (spotifyWebViewOpen == open) return;
            if (expanded && page == "Music") PrepareIslandTransition();
            spotifyWebViewOpen = open;
            if (open && !testing && spotifyEmbeddedPlayer != null)
                spotifyEmbeddedPlayer.EnsureStarted();
            RenderMusicBookmark();
            if (expanded && page == "Music")
            {
                ResizeIsland(ToolsWidthFor("Music"));
                SyncSpotifyHost();
            }
        }

        void OnSpotifyEmbeddedStateChanged()
        {
            if (!testing)
            {
                var current = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
                if (current != null && !String.IsNullOrWhiteSpace(current.ArtworkUrl)
                    && current.ArtworkUrl != cachedSpotifyArtUrl && !fetchingSpotifyArt)
                    FetchSpotifyArtworkAsync(current.ArtworkUrl);
                ObserveMusic(track);
                Render();
                SyncSpotifyHost();
            }
            else RenderMusicBookmark();
        }

        async void FetchSpotifyArtworkAsync(string url)
        {
            fetchingSpotifyArt = true;
            try
            {
                var bytes = await ArtworkHttp.GetByteArrayAsync(url);
                var image = await Task.Run(() => {
                    using (var stream = new MemoryStream(bytes, false))
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.DecodePixelWidth = 128;
                        bmp.StreamSource = stream;
                        bmp.EndInit();
                        bmp.Freeze();
                        return (ImageSource)bmp;
                    }
                });
                cachedSpotifyArtUrl = url;
                cachedSpotifyArt = image;
                Render();
            }
            catch (Exception) { }
            finally { fetchingSpotifyArt = false; }
        }

        MusicRow BuildMusicRow()
        {
            var row = new MusicRow();
            row.Panel = new DockPanel { Margin = new Thickness(0, 2, 0, 8), MinHeight = 44 };
            row.Cover = Cover(44, out row.CoverGlyph);
            row.Cover.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(row.Cover, Dock.Left);
            row.Panel.Children.Add(row.Cover);
            row.Play = MusicHeaderPill("Play", "Play song", () => ContinueMusic(row.Song));
            row.Play.Width = 72;
            row.Play.Height = 30;
            row.Play.Margin = new Thickness(10, 0, 0, 0);
            row.Play.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(row.Play, Dock.Right);
            row.Panel.Children.Add(row.Play);
            var openSource = new MenuItem { Header = "Open in Spotify" };
            openSource.Click += delegate { OpenMusicSource(row.Song); };
            row.Panel.ContextMenu = new ContextMenu { Items = { openSource } };
            row.Title = Label("", 15, White);
            row.Title.FontWeight = FontWeights.SemiBold;
            row.Title.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Detail = Label("", 12, Muted);
            row.Detail.TextTrimming = TextTrimming.CharacterEllipsis;
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(row.Title);
            info.Children.Add(row.Detail);
            row.Panel.Children.Add(info);
            return row;
        }

        void RenderMusicBookmark()
        {
            bool showWeb = !testing && spotifyWebViewOpen;
            spotifyWebPanel.Visibility = showWeb ? Visibility.Visible : Visibility.Collapsed;
            recentSongsPanel.Visibility = showWeb ? Visibility.Collapsed : Visibility.Visible;
            if (spotifyModeBtn != null && recentModeBtn != null)
            {
                spotifyModeBtn.Background = showWeb ? SpotifyActiveFill : Surface;
                spotifyModeBtn.BorderBrush = showWeb ? SpotifyActiveBorder : PitchBorder;
                ((TextBlock)spotifyModeBtn.Content).Foreground = showWeb ? Paint("#5EE48B") : White;
                recentModeBtn.Background = !showWeb ? ActivePitchFill : Surface;
                recentModeBtn.BorderBrush = !showWeb ? ActivePitchBorder : PitchBorder;
                ((TextBlock)recentModeBtn.Content).Foreground = White;
                spotifyBackBtn.Visibility = spotifyHomeBtn.Visibility = spotifyReloadBtn.Visibility = spotifyAuthBtn.Visibility
                    = showWeb ? Visibility.Visible : Visibility.Collapsed;
            }
            if (spotifyEmbeddedPlayer != null && spotifyAuthBtn != null)
            {
                spotifyBackBtn.IsEnabled = spotifyEmbeddedPlayer.CanGoBack;
                spotifyBackBtn.Opacity = spotifyEmbeddedPlayer.CanGoBack ? 1 : .35;
                bool signedIn = spotifyEmbeddedPlayer.IsLoggedIn;
                ((TextBlock)spotifyAuthBtn.Content).Text = signedIn ? "Sign out" : "Log in";
                spotifyAuthBtn.ToolTip = signedIn ? "Sign out of your Spotify account" : "Sign in to your Spotify account";
                if (spotifyEmbeddedPlayer.RuntimeMissing)
                {
                    spotifyOverlayStatus.Text = spotifyEmbeddedPlayer.StatusError ?? "Microsoft Edge WebView2 Runtime is required.";
                    spotifyRuntimeBtn.Visibility = Visibility.Visible;
                }
                else if (!String.IsNullOrEmpty(spotifyEmbeddedPlayer.StatusError))
                {
                    spotifyOverlayStatus.Text = spotifyEmbeddedPlayer.StatusError;
                    spotifyRuntimeBtn.Visibility = Visibility.Collapsed;
                }
                else
                {
                    spotifyOverlayStatus.Text = spotifyEmbeddedPlayer.IsReady ? "" : "Loading Spotify…";
                    spotifyRuntimeBtn.Visibility = Visibility.Collapsed;
                }
            }
            var songs = musicHistory;
            if (MusicPlayerOpen && !showWeb)
            {
                PlaceMusicPlayer(musicPlayerHost);
                player.Visibility = Visibility.Visible;
                RenderRegularPlayer();
            }
            else if (MusicPlayerOpen && showWeb && player.Parent == musicPlayerHost)
            {
                player.Visibility = Visibility.Collapsed;
            }
            musicEmpty.Visibility = songs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int index = 0; index < musicRows.Count; index++)
            {
                var row = musicRows[index];
                var song = index < songs.Count ? songs[index] : null;
                row.Song = song;
                row.Panel.Visibility = song == null ? Visibility.Collapsed : Visibility.Visible;
                if (song == null) continue;
                row.Title.Text = song.Title;
                row.Detail.Text = String.IsNullOrWhiteSpace(song.Artist) ? song.Provider : song.Artist + " · " + song.Provider;
                AutomationName(row.Play, "Play " + song.Title);
                row.Play.IsEnabled = !continuingMusic;
                var cover = row.Cover.Background as ImageBrush;
                if (song.CoverImage != (cover == null ? null : cover.ImageSource))
                    SetCover(row.Cover, row.CoverGlyph, song.CoverImage == null ? null : new MediaState { Artwork = song.CoverImage });
            }
        }

        MusicSource MusicSourceFor(MediaState state)
        {
            if (state == null || String.IsNullOrWhiteSpace(state.Title)) return null;
            var native = MusicSource.FromApp(state.SourceAppId);
            if (native != null) return state.Video ? null : native;
            return state.Identity == browserMusicIdentity ? browserMusic : null;
        }

        void ObserveMusic(MediaState current)
        {
            if (testing || continuingMusic) return;
            var spotify = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            if (spotify != null)
            {
                var spotifySource = MusicSource.FromAddress(spotify.Url) ?? MusicSource.FromAddress("https://open.spotify.com/");
                bool sameTrack = IsEmbeddedSpotifyTrack(current, spotify);
                if (sameTrack)
                {
                    browserMusicIdentity = current.Identity;
                    browserMusic = spotifySource;
                }
                var currentSource = MusicSourceFor(current);
                bool windowsAlreadyReportsSpotify = current != null && current.Playing && currentSource != null
                    && currentSource.Name == MusicSource.Spotify;
                if ((spotify.Playing == true && (lastSpotifyTrack == null || lastSpotifyTrack.Playing != true
                    || spotify.Title != lastSpotifyTrack.Title || spotify.Artist != lastSpotifyTrack.Artist
                    || spotify.Url != lastSpotifyTrack.Url)) && !windowsAlreadyReportsSpotify
                    || (!String.IsNullOrEmpty(spotify.Url) && lastSpotifyTrack != null && lastSpotifyTrack.Url != spotify.Url))
                    RememberMusic(new MediaState {
                        Title = spotify.Title, Artist = spotify.Artist, SourceAppId = "msedgewebview2",
                        Artwork = spotify.ArtworkUrl == cachedSpotifyArtUrl ? cachedSpotifyArt : null,
                        Duration = spotify.Duration, Position = spotify.Position,
                        PositionSampledAt = spotify.SampledAt, PositionRate = 1, Playing = spotify.Playing == true
                    }, spotifySource);
                lastSpotifyTrack = spotify;
            }
            else lastSpotifyTrack = null;
            if (current == null)
            {
                RenderMusicBookmark();
                return;
            }
            var source = MusicSourceFor(current);
            if (source != null) RememberMusic(current, source);
            else RenderMusicBookmark();
        }

        void RememberMusic(MediaState current, MusicSource source)
        {
            if (source.Name != MusicSource.Spotify) return;
            bool changed = MusicBookmark.RecordPlay(musicHistory, current, source);
            var currentSong = musicHistory.FirstOrDefault();
            if (currentSong == null || !currentSong.Matches(current, source)) return;
            bool linkChanged = source.TrackUrl.Length > 0 && currentSong.TrackUrl != source.TrackUrl;
            bool artChanged = current.Artwork != null && currentSong.CoverImage != current.Artwork;
            if (artChanged) currentSong.CoverImage = current.Artwork;
            if (linkChanged) currentSong.TrackUrl = source.TrackUrl;
            currentSong.SourceAppId = current.SourceAppId;
            if (current.Duration > 0)
            {
                currentSong.Duration = current.Duration;
                currentSong.Position = Math.Max(0, current.PositionAt(Stopwatch.GetTimestamp()));
            }
            bool paused = musicWasPlaying && !current.Playing;
            musicWasPlaying = current.Playing;
            if (changed || linkChanged || artChanged || paused || (current.Playing && DateTime.UtcNow >= nextMusicWrite))
            {
                if (artChanged)
                {
                    try { currentSong.Artwork = MusicBookmark.EncodeArtwork(currentSong.CoverImage); }
                    catch (Exception) { }
                }
                PersistMusicHistory();
                nextMusicWrite = DateTime.UtcNow.AddSeconds(5);
            }
            RenderMusicBookmark();
        }

        void PersistMusicHistory()
        {
            var snapshot = musicHistory.Select(item => new MusicBookmark {
                Title = item.Title, Artist = item.Artist, Provider = item.Provider,
                SourceAppId = item.SourceAppId, TrackUrl = item.TrackUrl, Artwork = item.Artwork,
                Position = item.Position, Duration = item.Duration
            }).ToList();
            WriteMusicHistoryAsync(snapshot);
        }

        async void WriteMusicHistoryAsync(List<MusicBookmark> snapshot)
        {
            await musicWriteGate.WaitAsync();
            try
            {
                await Task.Run(() => MusicBookmark.WriteHistory(LastMusicPath, snapshot));
            }
            catch (Exception) { musicStatus.Text = "The island couldn’t save your listening position."; }
            finally { musicWriteGate.Release(); }
        }

        void OpenMusicSource(MusicBookmark saved)
        {
            if (saved == null || continuingMusic || testing || spotifyEmbeddedPlayer == null) return;
            SetSpotifyWebMode(true);
            spotifyEmbeddedPlayer.OpenTrack(saved);
        }

        async void ContinueMusic(MusicBookmark saved, bool keepOrder = false)
        {
            if (testing || continuingMusic || saved == null) return;
            if (!keepOrder || !savedPlayerOrder.Contains(saved))
            {
                savedPlayerOrder.Clear();
                savedPlayerOrder.AddRange(musicHistory);
            }
            continuingMusic = true;
            int request = ++savedPlaybackRequest;
            musicStatus.Text = "";
            RenderMusicBookmark();
            try
            {
                await StartSavedMusicAsync(saved, request);
            }
            catch (InvalidOperationException error) { musicStatus.Text = error.Message; }
            catch (Exception) { musicStatus.Text = "Spotify couldn’t start playback."; }
            finally
            {
                continuingMusic = false;
                nextMedia = DateTime.MinValue;
                RenderMusicBookmark();
            }
        }

        internal static void TestMusicBookmark(string reportPath, List<string> report)
        {
            var spotify = MusicSource.FromAddress("https://open.spotify.com/track/test?si=tracking");
            var apple = MusicSource.FromAddress("https://music.apple.com/us/album/example/123?i=456&itsct=tracking");
            var youtube = MusicSource.FromAddress("https://music.youtube.com/watch?v=dQw4w9WgXcQ&si=tracking");
            if (spotify == null || spotify.TrackUrl != "https://open.spotify.com/track/test" || apple == null
                || !apple.TrackUrl.EndsWith("?i=456") || youtube == null || youtube.TrackUrl.Contains("&")
                || MusicSource.FromAddress("https://www.youtube.com/watch?v=dQw4w9WgXcQ") != null
                || MusicSource.FromAddress("https://open.spotify.com/episode/test") != null
                || MusicSource.FromTabTitle("Spotify tutorial - YouTube - Audio playing") != null
                || MusicSource.FromTabTitle("Test song - YouTube Music - Audio playing").Name != MusicSource.YouTube
                || MusicSource.FromApp("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify").Name != MusicSource.Spotify
                || MusicSource.FromApp("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App").Name != MusicSource.Apple
                || !SpotifyEmbeddedPlayer.SameSpotifyPath("https://open.spotify.com/intl-en/track/abc123", "https://open.spotify.com/track/abc123/"))
                throw new InvalidOperationException("Music service recognition failed.");
            var saved = new MusicBookmark {
                Title = "Test song", Artist = "Test artist", Provider = apple.Name, TrackUrl = apple.TrackUrl,
                Position = 66, Duration = 200, Artwork = MusicBookmark.EncodeArtwork(SampleDarkArtwork())
            };
            var liveSpotify = new MediaState { Title = "Test song", Artist = "Test artist, Second artist", Playing = true };
            string path = reportPath + ".music.json";
            try
            {
                IslandData.Write(path, new JavaScriptSerializer().Serialize(saved));
                var history = MusicBookmark.ReadHistory(path);
                var restored = history.Single();
                if (restored == null || restored.Position != 66 || restored.TrackUrl != apple.TrackUrl || restored.DecodeArtwork() == null
                    || !restored.Matches(new MediaState { Title = "Test song", Artist = "Test artist" })
                    || restored.Matches(new MediaState { Title = "Different song", Artist = "Test artist" }))
                    throw new InvalidOperationException("The previous single-song bookmark did not migrate to history.");
                foreach (string title in new[] { "Second song", "Third song", "Fourth song" })
                    MusicBookmark.RecordPlay(history, new MediaState { Title = title, Artist = "Test artist", Playing = true }, spotify);
                if (!history.Select(song => song.Title).SequenceEqual(new[] { "Fourth song", "Third song", "Second song" }))
                    throw new InvalidOperationException("Music history did not keep the three newest songs.");
                MusicBookmark.RecordPlay(history, new MediaState { Title = "Second song", Artist = "Test artist", Playing = true }, spotify);
                MusicBookmark.RecordPlay(history, new MediaState { Title = "Unplayed song" }, spotify);
                MusicBookmark.WriteHistory(path, history);
                history = MusicBookmark.ReadHistory(path);
                if (!history.Select(song => song.Title).SequenceEqual(new[] { "Second song", "Fourth song", "Third song" }))
                    throw new InvalidOperationException("Music history did not move a replay to the top or persist the order.");
                history.Insert(1, new MusicBookmark {
                    Title = "Second song", Artist = "Test artist", Provider = MusicSource.Spotify,
                    TrackUrl = "https://open.spotify.com/track/stale"
                });
                MusicBookmark.WriteHistory(path, history);
                history = MusicBookmark.ReadHistory(path);
                if (!history.Select(song => song.Title).SequenceEqual(new[] { "Second song", "Fourth song", "Third song" })
                    || MusicBookmark.RecordPlay(history, new MediaState {
                        Title = "Second song", Artist = "Test artist", Playing = true
                    }, spotify))
                    throw new InvalidOperationException("A stale Spotify link duplicated the recent song.");
                MusicBookmark.RecordPlay(history, liveSpotify, spotify);
                if (!history.Select(song => song.Title).SequenceEqual(new[] { "Test song", "Second song", "Fourth song" }))
                    throw new InvalidOperationException("A newly playing song from Spotify did not refresh history.");
            }
            finally { File.Delete(path); }
            report.Add("Three-song history preserves newest-first order, moves replays to the top and migrates the previous bookmark.");
        }
    }
}
