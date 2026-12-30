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

        static readonly string LastMusicPath = IslandData.FilePath("last-music.json");
        readonly StackPanel musicPane = new StackPanel();
        readonly Grid musicPlayerHost = new Grid();
        readonly List<MusicRow> musicRows = new List<MusicRow>();
        List<MusicBookmark> musicHistory = new List<MusicBookmark>();
        TextBlock musicEmpty, musicStatus;
        MusicSource browserMusic;
        string browserMusicIdentity;
        SpotifyTabBridge.PlayingTrack lastSpotifyTrack;
        DateTime nextMusicProbe, nextMusicWrite;
        bool musicProbeBusy, continuingMusic, musicWasPlaying;

        UIElement BuildMusicPane()
        {
            musicPane.Margin = new Thickness(5, 4, 5, 5);
            musicPane.Children.Add(musicPlayerHost);
            musicEmpty = Label("Your recent Spotify songs will appear here.", 13, Muted);
            musicEmpty.TextWrapping = TextWrapping.Wrap;
            musicPane.Children.Add(musicEmpty);
            for (int index = 0; index < MusicBookmark.HistoryLimit; index++)
            {
                var row = BuildMusicRow();
                musicRows.Add(row);
                musicPane.Children.Add(row.Panel);
            }
            musicStatus = ToolStatus();
            musicPane.Children.Add(musicStatus);
            if (!testing)
            {
                try { musicHistory = MusicBookmark.ReadHistory(LastMusicPath).Where(song => song.Provider == MusicSource.Spotify).ToList(); }
                catch (Exception) { musicStatus.Text = "The recent songs couldn’t be read."; }
                try { spotifyTabBridge = SpotifyTabBridge.Start(); }
                catch (Exception) { }
            }
            RenderMusicBookmark();
            return musicPane;
        }

        MusicRow BuildMusicRow()
        {
            var row = new MusicRow();
            row.Panel = new DockPanel { Margin = new Thickness(0, 2, 0, 8), MinHeight = 44 };
            row.Cover = Cover(44, out row.CoverGlyph);
            row.Cover.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(row.Cover, Dock.Left);
            row.Panel.Children.Add(row.Cover);
            row.Play = PillActionButton("Play", "Play song", NeutralButtonFill, White, () => ContinueMusic(row.Song));
            row.Play.Width = 72;
            row.Play.Margin = new Thickness(10, 0, 0, 0);
            row.Play.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(row.Play, Dock.Right);
            row.Panel.Children.Add(row.Play);
            var openSource = new MenuItem { Header = "Open source" };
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
            var songs = musicHistory;
            if (MusicPlayerOpen)
            {
                PlaceMusicPlayer(musicPlayerHost);
                player.Visibility = Visibility.Visible;
                RenderRegularPlayer();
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

        async void ObserveMusic(MediaState current)
        {
            if (testing || continuingMusic) return;
            var spotify = spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack;
            if (spotify != null)
            {
                var spotifySource = MusicSource.FromAddress(spotify.Url) ?? MusicSource.FromAddress("https://open.spotify.com/");
                bool sameTrack = current != null && !current.Video
                    && WindowsDesktop.BrowserProcess(current.SourceAppId) == spotify.Browser
                    && String.Equals((current.Title ?? "").Trim(), spotify.Title.Trim(), StringComparison.OrdinalIgnoreCase)
                    && (String.IsNullOrWhiteSpace(current.Artist)
                        || String.Equals(current.Artist.Trim(), spotify.Artist.Trim(), StringComparison.OrdinalIgnoreCase));
                if (sameTrack)
                {
                    browserMusicIdentity = current.Identity;
                    browserMusic = spotifySource;
                }
                var currentSource = MusicSourceFor(current);
                bool windowsAlreadyReportsSpotify = current != null && current.Playing && currentSource != null
                    && currentSource.Name == MusicSource.Spotify
                    && WindowsDesktop.BrowserProcess(current.SourceAppId) == spotify.Browser;
                if (spotify.Playing == true && (lastSpotifyTrack == null || lastSpotifyTrack.Playing != true
                    || spotify.Title != lastSpotifyTrack.Title || spotify.Artist != lastSpotifyTrack.Artist
                    || spotify.Url != lastSpotifyTrack.Url) && !windowsAlreadyReportsSpotify)
                    RememberMusic(new MediaState {
                        Title = spotify.Title, Artist = spotify.Artist, SourceAppId = spotify.Browser, Playing = true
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
            bool newBrowserTrack = current.Identity != browserMusicIdentity;
            if ((!current.Playing && !(expanded && page == "Music")) || WindowsDesktop.BrowserProcess(current.SourceAppId) == null || musicProbeBusy
                || (!newBrowserTrack && ((browserMusic != null && browserMusic.TrackUrl.Length > 0)
                    || DateTime.UtcNow < nextMusicProbe))) return;
            musicProbeBusy = true;
            browserMusicIdentity = current.Identity;
            if (newBrowserTrack) browserMusic = null;
            try
            {
                var detected = await WindowsDesktop.ReadMusicBrowserSourceAsync(current, true);
                if (track == null || current.Identity != track.Identity || continuingMusic) return;
                if (detected == MusicSource.RegularYouTube) browserMusic = null;
                else if (detected != null) browserMusic = detected;
                if (browserMusic != null) RememberMusic(track, browserMusic);
                else RenderMusicBookmark();
            }
            catch (Exception) { }
            finally
            {
                nextMusicProbe = DateTime.UtcNow.AddSeconds(5);
                musicProbeBusy = false;
            }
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
                try
                {
                    if (artChanged) currentSong.Artwork = MusicBookmark.EncodeArtwork(currentSong.CoverImage);
                    MusicBookmark.WriteHistory(LastMusicPath, musicHistory);
                }
                catch (Exception) { musicStatus.Text = "The island couldn’t save your listening position."; }
                nextMusicWrite = DateTime.UtcNow.AddSeconds(5);
            }
            RenderMusicBookmark();
        }

        async Task<bool> OpenSavedMusicAsync(MusicBookmark saved)
        {
            if (!String.IsNullOrEmpty(saved.TrackUrl))
            {
                string url = saved.TrackUrl;
                if (saved.Provider == MusicSource.YouTube && saved.Position > 1 && saved.Position < saved.Duration - 2)
                    url += "&t=" + (int)saved.Position + "s";
                WindowsDesktop.Open(url);
                return true;
            }
            if (MusicSource.FromApp(saved.SourceAppId) != null)
            {
                var installed = await WindowsDesktop.ListAppsAsync();
                var app = installed.FirstOrDefault(item =>
                    String.Equals(item.Id, saved.SourceAppId, StringComparison.OrdinalIgnoreCase)
                    || String.Equals(item.Name, saved.Provider, StringComparison.OrdinalIgnoreCase));
                if (app != null) { WindowsDesktop.LaunchApp(app); return true; }
            }
            string search = MusicSource.SearchUrl(saved.Provider, saved.Title, saved.Artist);
            if (search.Length > 0) WindowsDesktop.Open(search);
            return false;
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
            catch (Exception) { musicStatus.Text = "The music service couldn’t resume playback."; }
            finally
            {
                continuingMusic = false;
                nextMedia = DateTime.MinValue;
                RenderMusicBookmark();
            }
        }

        async Task RestorePreviousMusicAsync(MediaSessions controls, MediaState previous)
        {
            try
            {
                var state = await controls.ReadAsync();
                if (state != null && previous != null && state.Identity == previous.Identity && !state.Playing)
                    await controls.SetPlaybackAsync(true, false);
            }
            catch (Exception) { }
        }

        async void OpenMusicSource(MusicBookmark saved)
        {
            if (saved == null || continuingMusic || testing) return;
            try { await OpenSavedMusicAsync(saved); }
            catch (Exception) { musicStatus.Text = "The music source couldn’t be opened."; }
        }

        async Task<bool> MatchesMusicAsync(MusicBookmark saved, MediaState active)
        {
            if (!saved.Matches(active)) return false;
            var source = MusicSourceFor(active);
            if (source == null)
            {
                source = await WindowsDesktop.ReadMusicBrowserSourceAsync(active);
                if (source != null && track != null && track.Identity == active.Identity)
                {
                    browserMusicIdentity = active.Identity;
                    browserMusic = source;
                }
            }
            return source != null && saved.Matches(active, source);
        }

        async Task<bool> ResumeBookmarkedTrackAsync(MediaSessions controls, MediaState active, MusicBookmark saved)
        {
            bool seek = active.CanSeek && saved.Position > 1 && saved.Position < active.Duration - 2
                && Math.Abs(active.Position - saved.Position) > 2;
            if (seek) seek = !await controls.ControlAsync("TryChangePlaybackPositionAsync", saved.Position);
            bool playing = active.Playing || await controls.SetPlaybackConfirmedAsync(true, false);
            if (playing && seek)
            {
                await Task.Delay(300);
                await controls.ControlAsync("TryChangePlaybackPositionAsync", saved.Position);
            }
            musicStatus.Text = playing ? "" : "Press Play in your music service to continue.";
            return playing;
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
                || MusicSource.FromApp("AppleInc.AppleMusicWin_nzyj5cx40ttqa!App").Name != MusicSource.Apple)
                throw new InvalidOperationException("Music service recognition failed.");
            var saved = new MusicBookmark {
                Title = "Test song", Artist = "Test artist", Provider = apple.Name, TrackUrl = apple.TrackUrl,
                Position = 66, Duration = 200, Artwork = MusicBookmark.EncodeArtwork(SampleDarkArtwork())
            };
            if (!WindowsDesktop.MatchesSavedPlayLabel("Play Test song by Test artist", saved, false)
                || WindowsDesktop.MatchesSavedPlayLabel("Play Test song by Someone else", saved, false)
                || WindowsDesktop.MatchesSavedPlayLabel("Play Test song Remix", saved, true))
                throw new InvalidOperationException("Saved song playback controls did not identify the selected song.");
            var liveSpotify = new MediaState { Title = "Test song", Artist = "Test artist, Second artist", Playing = true };
            var backgroundSpotify = WindowsDesktop.SpotifyBackgroundSource(
                "Test song • Test artist, Second artist - Audio playing - Memory usage - 265 MB", liveSpotify);
            if (backgroundSpotify == null || backgroundSpotify.Name != MusicSource.Spotify
                || WindowsDesktop.SpotifyBackgroundSource("Test song - YouTube - Audio playing", liveSpotify) != null
                || WindowsDesktop.SpotifyBackgroundSource("Test song • Different artist - Audio playing", liveSpotify) != null)
                throw new InvalidOperationException("Spotify background tab recognition failed.");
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
                MusicBookmark.RecordPlay(history, liveSpotify, backgroundSpotify);
                if (!history.Select(song => song.Title).SequenceEqual(new[] { "Test song", "Second song", "Fourth song" }))
                    throw new InvalidOperationException("A newly playing song from a background Spotify tab did not refresh history.");
            }
            finally { File.Delete(path); }
            report.Add("Three-song history preserves newest-first order, moves replays to the top and migrates the previous bookmark.");
        }
    }
}
