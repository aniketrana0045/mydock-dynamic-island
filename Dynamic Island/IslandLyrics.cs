using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DockIsland
{
    sealed class LyricsDocument
    {
        public const int TextLimit = 128 * 1024;
        static readonly Regex Timestamp = new Regex(@"\[(\d{1,4}):([0-5]\d(?:[.:]\d{1,3})?)\]");
        static readonly Regex Offset = new Regex(@"\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase);

        public sealed class Line
        {
            public double Time;
            public string Text;
        }

        public readonly List<Line> Lines = new List<Line>();
        public bool Timed;
        public string Credit;

        public static LyricsDocument Parse(string text)
        {
            var document = new LyricsDocument();
            int offset;
            Int32.TryParse(Offset.Match(text).Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset);
            var plain = new List<Line>();
            foreach (string row in text.Split('\n'))
            {
                string content = row.Trim();
                if (content.Length == 0) continue;
                var tags = Timestamp.Matches(content);
                if (tags.Count == 0)
                {
                    if (!content.StartsWith("[", StringComparison.Ordinal))
                        plain.Add(new Line { Text = content });
                    continue;
                }
                string line = content.Substring(tags[tags.Count - 1].Index + tags[tags.Count - 1].Length).Trim();
                foreach (Match tag in tags)
                {
                    double time = Int32.Parse(tag.Groups[1].Value, CultureInfo.InvariantCulture) * 60.0
                        + Double.Parse(tag.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture) + offset / 1000.0;
                    document.Lines.Add(new Line { Time = Math.Max(0, time), Text = line });
                }
            }
            document.Timed = document.Lines.Any(line => line.Text.Length > 0);
            var sorted = document.Timed ? document.Lines.OrderBy(line => line.Time).ToList() : plain;
            document.Lines.Clear();
            document.Lines.AddRange(sorted);
            return document;
        }

        public int CurrentLine(double position)
        {
            if (!Timed) return -1;
            int low = 0, high = Lines.Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (Lines[mid].Time <= position) low = mid + 1;
                else high = mid;
            }
            return low - 1;
        }
    }

    static class LyricsProvider
    {
        static readonly Regex BrowserTitle = new Regex(@"^(?<artist>.+?)\s+[-–—]\s+(?<song>.+)$");
        static readonly Regex VideoSuffix = new Regex(@"\s*[\[(](?:(?:official\s+)?(?:music\s+)?(?:video|audio)|lyric(?:s| video)?|visuali[sz]er)[\])]\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ArtistSeparator = new Regex(@"\s+(?:&|and)\s+|[,;]", RegexOptions.IgnoreCase);
        static readonly SemaphoreSlim PublicLyricsGate = new SemaphoreSlim(1, 1);
        static readonly Random RetryJitter = new Random();
        static DateTimeOffset nextPublicRequest;
        static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            MaxResponseContentBufferSize = LyricsDocument.TextLimit,
            Timeout = TimeSpan.FromSeconds(8)
        };
        static string KeyPath { get { return IslandData.FilePath("lyrics-provider-key.dat"); } }

        public static string LoadKey()
        {
            if (!File.Exists(KeyPath)) return "";
            byte[] encrypted = Convert.FromBase64String(File.ReadAllText(KeyPath));
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
        }

        public static void SaveKey(string key)
        {
            if (key.Length == 0)
            {
                if (File.Exists(KeyPath)) File.Delete(KeyPath);
                return;
            }
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
            IslandData.Write(KeyPath, Convert.ToBase64String(encrypted));
        }

        public static IEnumerable<KeyValuePair<string, string>> SongMatches(MediaState track)
        {
            string title = (track.Title ?? "").Trim();
            string artist = (track.Artist ?? "").Trim();
            if (title.Length == 0) yield break;
            string cleanedTitle = VideoSuffix.Replace(title, "").Trim();
            var match = BrowserTitle.Match(cleanedTitle);
            bool useMetadataFirst = !track.Video && artist.Length > 0;
            if (useMetadataFirst) yield return new KeyValuePair<string, string>(title, artist);
            if (match.Success)
                yield return new KeyValuePair<string, string>(match.Groups["song"].Value.Trim(), match.Groups["artist"].Value.Trim());
            if (!useMetadataFirst && cleanedTitle.Length > 0 && artist.Length > 0)
                yield return new KeyValuePair<string, string>(cleanedTitle, artist);
        }

        public static async Task<LyricsDocument> FindAsync(MediaState track, CancellationToken token)
        {
            var matches = SongMatches(track).Distinct().ToList();
            foreach (var match in matches)
            {
                try
                {
                    var result = await FindPublicAsync(track, match.Key, match.Value, token);
                    if (result != null) return result;
                }
                catch (HttpRequestException)
                {
                    if (String.IsNullOrWhiteSpace(LoadKey())) throw;
                    break;
                }
            }
            string key = LoadKey();
            if (String.IsNullOrWhiteSpace(key)) return null;
            foreach (var match in matches)
            {
                token.ThrowIfCancellationRequested();
                var result = await FindMatchAsync(match.Key, match.Value, track.Duration, key, token);
                if (result != null) return result;
            }
            return null;
        }

        static async Task<LyricsDocument> FindPublicAsync(MediaState track, string title, string artist, CancellationToken token)
        {
            string primaryArtist = ArtistSeparator.Split(artist, 2)[0].Trim();
            string query = "?track_name=" + Uri.EscapeDataString(title) + "&artist_name=" + Uri.EscapeDataString(primaryArtist);
            string search = await ReadPublicAsync("/api/v2/search" + query, token);
            if (search == null)
            {
                string duration = track.Duration >= 1 && track.Duration <= 3600
                    ? "&duration=" + Math.Round(track.Duration).ToString(CultureInfo.InvariantCulture) : "";
                return ReadPublicLyrics(await ReadPublicAsync("/api/get" + query + duration, token));
            }
            int id = BestPublicMatch(search, title, artist, track.Album, track.Duration);
            return id == 0 ? null : ReadPublicLyrics(await ReadPublicAsync("/api/get/" + id.ToString(CultureInfo.InvariantCulture), token));
        }

        static async Task<string> ReadPublicAsync(string path, CancellationToken token)
        {
            await PublicLyricsGate.WaitAsync(token);
            try
            {
                var delay = nextPublicRequest - DateTimeOffset.UtcNow;
                if (delay > TimeSpan.Zero) await Task.Delay(delay, token);
                using (var request = new HttpRequestMessage(HttpMethod.Get, "https://lrclib.net" + path))
                {
                    request.Headers.UserAgent.ParseAdd("MyDockDynamicIsland/1.0 (https://www.mydockfinder.com/)");
                    using (var response = await Client.SendAsync(request, token))
                    {
                        if (response.StatusCode == HttpStatusCode.NotFound) return null;
                        if ((int)response.StatusCode == 429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                        {
                            var retry = response.Headers.RetryAfter;
                            var now = DateTimeOffset.UtcNow;
                            var waitUntil = retry == null ? now.AddSeconds(30) : retry.Date ?? now.Add(retry.Delta ?? TimeSpan.FromSeconds(30));
                            nextPublicRequest = waitUntil.AddMilliseconds(250 + RetryJitter.Next(751));
                            throw new HttpRequestException("The lyrics service requested a cooldown.");
                        }
                        response.EnsureSuccessStatusCode();
                        return await response.Content.ReadAsStringAsync();
                    }
                }
            }
            finally
            {
                var earliest = DateTimeOffset.UtcNow.AddMilliseconds(300);
                if (nextPublicRequest < earliest) nextPublicRequest = earliest;
                PublicLyricsGate.Release();
            }
        }

        public sealed class PublicRecord
        {
            public int id { get; set; }
            public string trackName { get; set; }
            public string artistName { get; set; }
            public string albumName { get; set; }
            public double? duration { get; set; }
            public bool instrumental { get; set; }
            public bool hasSyncedLyrics { get; set; }
            public bool hasPlainLyrics { get; set; }
            public string syncedLyrics { get; set; }
            public string plainLyrics { get; set; }
        }

        internal static int BestPublicMatch(string json, string title, string artist, string album, double seconds)
        {
            if (String.IsNullOrWhiteSpace(json)) return 0;
            var records = new JavaScriptSerializer { MaxJsonLength = LyricsDocument.TextLimit }.Deserialize<PublicRecord[]>(json);
            if (records == null || records.Length == 0) return 0;
            var names = ArtistSeparator.Split(artist).Select(name => name.Trim()).Where(name => name.Length > 0).ToArray();
            return records.Where(record => record != null && !record.instrumental && (record.hasSyncedLyrics || record.hasPlainLyrics)
                    && String.Equals(record.trackName, title, StringComparison.OrdinalIgnoreCase)
                    && ArtistSeparator.Split(record.artistName ?? "").Select(name => name.Trim()).Intersect(names, StringComparer.OrdinalIgnoreCase).Any()
                    && (seconds <= 0 || !record.duration.HasValue || Math.Abs(record.duration.Value - seconds) <= 8))
                .OrderByDescending(record => !String.IsNullOrWhiteSpace(album) && String.Equals(record.albumName, album, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(record => record.hasSyncedLyrics)
                .ThenBy(record => seconds > 0 && record.duration.HasValue ? Math.Abs(record.duration.Value - seconds) : Double.MaxValue)
                .Select(record => record.id).FirstOrDefault();
        }

        internal static LyricsDocument ReadPublicLyrics(string json)
        {
            if (String.IsNullOrWhiteSpace(json)) return null;
            var record = new JavaScriptSerializer { MaxJsonLength = LyricsDocument.TextLimit }.Deserialize<PublicRecord>(json);
            if (record == null || record.instrumental) return null;
            var document = LyricsDocument.Parse(record.syncedLyrics ?? "");
            if (!document.Timed) document = LyricsDocument.Parse(record.plainLyrics ?? "");
            return document.Lines.Count > 0 ? document : null;
        }

        static async Task<LyricsDocument> FindMatchAsync(string title, string artist, double seconds, string key, CancellationToken token)
        {
            string query = "?format=json&q_track=" + Uri.EscapeDataString(title)
                + "&q_artist=" + Uri.EscapeDataString(artist) + "&apikey=" + Uri.EscapeDataString(key);
            string duration = seconds > 0 ? "&f_subtitle_length=" + Math.Round(seconds).ToString(CultureInfo.InvariantCulture)
                + "&f_subtitle_length_max_deviation=5" : "";
            const string endpoint = "https://api.musixmatch.com/ws/1.1/";
            foreach (string kind in new[] { "subtitle", "lyrics" })
            {
                string options = kind == "subtitle" ? "&subtitle_format=lrc" + duration : "";
                using (var response = await Client.GetAsync(endpoint + "matcher." + kind + ".get" + query + options, token))
                {
                    response.EnsureSuccessStatusCode();
                    string json = await response.Content.ReadAsStringAsync();
                    var result = ReadResponse(json, kind);
                    if (result != null && (kind == "lyrics" || result.Timed)) return result;
                }
            }
            return null;
        }

        internal static LyricsDocument ReadResponse(string json, string kind)
        {
            if (String.IsNullOrWhiteSpace(json)) return null;
            var serializer = new JavaScriptSerializer { MaxJsonLength = LyricsDocument.TextLimit };
            var root = serializer.Deserialize<Dictionary<string, object>>(json);
            object messageObj, headerObj, statusObj, bodyObj;
            if (root == null || !root.TryGetValue("message", out messageObj)) return null;
            var message = messageObj as Dictionary<string, object>;
            if (message == null || !message.TryGetValue("header", out headerObj)) return null;
            var header = headerObj as Dictionary<string, object>;
            if (header == null || !header.TryGetValue("status_code", out statusObj)) return null;
            int status = Convert.ToInt32(statusObj, CultureInfo.InvariantCulture);
            if (status == 404) return null;
            if (status != 200) throw new InvalidDataException("The lyrics provider declined the request.");
            var body = message.TryGetValue("body", out bodyObj) ? bodyObj as Dictionary<string, object> : null;
            object entry, text, credit, restricted;
            if (body == null || !body.TryGetValue(kind, out entry)) return null;
            var lyrics = entry as Dictionary<string, object>;
            if (lyrics == null || !lyrics.TryGetValue(kind + "_body", out text) || !(text is string)
                || (lyrics.TryGetValue("restricted", out restricted) && Convert.ToInt32(restricted, CultureInfo.InvariantCulture) != 0))
                return null;
            var document = LyricsDocument.Parse((string)text);
            var notice = lyrics.TryGetValue(kind + "_copyright", out credit) ? credit as string : null;
            document.Credit = String.IsNullOrWhiteSpace(notice) ? "Lyrics by Musixmatch" : "Lyrics by Musixmatch · " + notice;
            return document.Lines.Count > 0 ? document : null;
        }
    }

    sealed partial class IslandWindow
    {
        const double LyricsWidth = 764, LyricsVisualSize = 144, LyricsControlsWidth = 224, LyricsCornerRadius = 25;
        const double LyricsPlayGlyphSize = 31, LyricsSpeakerGlyphSize = 19;
        const string LyricsIcon = "M 9,6.5 A 4,4 0 1 1 13.1,10.5 L 5,17 H 2.5 L 2.5,14.5 L 9,6.5 Z M 8.7,7.1 L 12.5,10.9";
        const string SpeakerGlyph = "M 2,7 H 5 L 9,4 V 14 L 5,11 H 2 Z M 12,6 Q 15,9 12,12 M 14,4 Q 19,9 14,14";
        const string MutedSpeakerGlyph = "M 2,7 H 5 L 9,4 V 14 L 5,11 H 2 Z M 12,7 L 16,11 M 16,7 L 12,11";
        readonly AudioBars lyricsBars = new AudioBars(LyricsVisualSize - 10, LyricsVisualSize - 21, true);
        readonly List<TextBlock> lyricRows = new List<TextBlock>();
        readonly Brush inactiveLyric = Paint("#B9C0CA");
        Border lyricsPanel, lyricsVisual, lyricsArtworkLayer, lyricsArtworkShade;
        TextBlock lyricsTitle, lyricsArtist, lyricsStatus, lyricsCredit, lyricsElapsed, lyricsRemaining;
        Button lyricsButton, lyricsPrevious, lyricsPlay, lyricsNext, lyricsMute;
        Slider lyricsSeek, lyricsVolume;
        StackPanel lyricsLines, lyricsKeyEditor, lyricsActions;
        ScrollViewer lyricsScroll;
        PasswordBox lyricsKeyBox;
        CancellationTokenSource lyricsRequest;
        LyricsDocument lyricDocument;
        string lyricsIdentity;
        bool lyricsOpen, lyricsReturnToMusic, lyricsFileDialog, lyricsShowingPause, lyricsShowingMuted;
        int activeLyric = -1;
        long lyricFollowAfter, lyricScrollFrame, lastLyricHighlightCheck;
        double lyricScrollPosition, lyricScrollTarget, lyricScrollVelocity;
        bool lyricScrollByUser;

        Border BuildLyrics()
        {
            var layout = new Grid { Margin = new Thickness(17, 12, 17, 12) };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LyricsControlsWidth + 17) });
            layout.ColumnDefinitions.Add(new ColumnDefinition());

            var left = new StackPanel { Width = LyricsControlsWidth, HorizontalAlignment = HorizontalAlignment.Left };
            var back = PlayerSideButton(Label("‹", 25, White), "Back to player", BackFromLyrics);
            back.Background = Brushes.Transparent;
            back.Width = 33;
            back.Height = 27;
            back.Margin = new Thickness(-3, 0, 0, 5);
            back.HorizontalAlignment = HorizontalAlignment.Left;
            left.Children.Add(back);
            lyricsVisual = new Border { Width = LyricsVisualSize, Height = LyricsVisualSize, HorizontalAlignment = HorizontalAlignment.Center,
                CornerRadius = new CornerRadius(12), Child = lyricsBars };
            AutomationName(lyricsBars, "Music visualizer");
            left.Children.Add(lyricsVisual);
            lyricsTitle = Label("", 16, White);
            lyricsTitle.FontWeight = FontWeights.SemiBold;
            lyricsTitle.Margin = new Thickness(1, 8, 8, 0);
            lyricsTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            lyricsArtist = Label("", 13, inactiveLyric);
            lyricsArtist.Margin = new Thickness(1, 2, 8, 0);
            lyricsArtist.TextTrimming = TextTrimming.CharacterEllipsis;
            left.Children.Add(lyricsTitle);
            left.Children.Add(lyricsArtist);
            left.Children.Add(BuildLyricsPlaybackControls());
            layout.Children.Add(left);

            var right = new DockPanel { Margin = new Thickness(34, 9, 1, 0) };
            Grid.SetColumn(right, 1);
            layout.Children.Add(right);
            var footer = new Grid { MinHeight = 32 };
            DockPanel.SetDock(footer, Dock.Bottom);
            var footerContent = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            footer.Children.Add(footerContent);
            lyricsActions = Row(LyricsActionButton("Open lyrics file", "Open timed LRC or plain text lyrics", OpenLyricsFile),
                LyricsActionButton("Provider key", "Use an optional Musixmatch API key", ToggleLyricsKeyEditor));
            footerContent.Children.Add(lyricsActions);
            lyricsKeyBox = new PasswordBox { Width = 205, MaxLength = 128, Background = Surface, Foreground = White };
            AutomationName(lyricsKeyBox, "Musixmatch API key");
            lyricsKeyEditor = new StackPanel { Visibility = Visibility.Collapsed };
            lyricsKeyEditor.Children.Add(Label("Musixmatch API key", 11, White));
            lyricsKeyEditor.Children.Add(Row(lyricsKeyBox, LyricsActionButton("Save", "Save the API key or leave it blank to remove it", SaveLyricsKey)));
            footerContent.Children.Add(lyricsKeyEditor);
            lyricsCredit = Label("", 10, inactiveLyric);
            lyricsCredit.TextTrimming = TextTrimming.CharacterEllipsis;
            footerContent.Children.Add(lyricsCredit);
            right.Children.Add(footer);

            var center = new Grid { Height = 300 };
            lyricsLines = new StackPanel { Margin = new Thickness(0, 4, 8, 0) };
            lyricsScroll = new ScrollViewer { Content = lyricsLines, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed,
                Background = Brushes.Transparent, PanningMode = PanningMode.VerticalOnly, Focusable = true, UseLayoutRounding = false,
                OpacityMask = new LinearGradientBrush(new GradientStopCollection {
                    new GradientStop(Colors.Transparent, 0), new GradientStop(Colors.Black, .055),
                    new GradientStop(Colors.Black, .86), new GradientStop(Colors.Transparent, 1)
                }, new Point(0, 0), new Point(0, 1)) };
            AutomationName(lyricsScroll, "Song lyrics");
            lyricsScroll.PreviewMouseWheel += (sender, e) => {
                ScrollLyricsBy(-e.Delta * .46);
                e.Handled = true;
            };
            lyricsScroll.PreviewKeyDown += ScrollLyricsWithKey;
            lyricsScroll.PreviewTouchDown += delegate { HoldLyricsForTouch(); };
            lyricsScroll.PreviewTouchMove += delegate { HoldLyricsForTouch(); };
            lyricsScroll.PreviewTouchUp += delegate { HoldLyricsForTouch(); };
            lyricsStatus = Label("", 15, inactiveLyric);
            lyricsStatus.TextWrapping = TextWrapping.Wrap;
            center.Children.Add(lyricsScroll);
            center.Children.Add(lyricsStatus);
            right.Children.Add(center);
            lyricsPanel = new Border { CornerRadius = new CornerRadius(LyricsCornerRadius), Visibility = Visibility.Collapsed };
            var artworkLayers = BuildLyricsArtwork();
            var layers = new Grid();
            layers.Children.Add(artworkLayers);
            layers.Children.Add(layout);
            lyricsPanel.Child = layers;
            ApplyLyricsPalette(ArtworkPalette.For(null, SpectrumAnalyzer.BandCount), null);
            return lyricsPanel;
        }

        Grid BuildLyricsArtwork()
        {
            var backdrop = new Grid { IsHitTestVisible = false };
            backdrop.SizeChanged += (sender, e) => {
                backdrop.Clip = new RectangleGeometry(new Rect(e.NewSize), LyricsCornerRadius, LyricsCornerRadius);
            };
            lyricsArtworkLayer = new Border { Margin = new Thickness(-32), Opacity = .82,
                CacheMode = new BitmapCache(.15),
                Effect = new BlurEffect { Radius = 16, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance } };
            lyricsArtworkShade = new Border {
                Background = new LinearGradientBrush(
                    new GradientStopCollection {
                        new GradientStop(Color.FromArgb(83, 8, 8, 11), 0),
                        new GradientStop(Color.FromArgb(136, 8, 8, 11), .46),
                        new GradientStop(Color.FromArgb(151, 8, 8, 11), 1)
                    }, new Point(0, .12), new Point(1, .92))
            };
            backdrop.Children.Add(lyricsArtworkLayer);
            backdrop.Children.Add(lyricsArtworkShade);
            return backdrop;
        }

        StackPanel BuildLyricsPlaybackControls()
        {
            var controls = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
            lyricsSeek = CreatePlaybackSlider(true);
            controls.Children.Add(lyricsSeek);
            var times = new DockPanel();
            lyricsElapsed = Label("–", 13, inactiveLyric);
            lyricsRemaining = Label("–", 13, inactiveLyric);
            DockPanel.SetDock(lyricsRemaining, Dock.Right);
            times.Children.Add(lyricsRemaining);
            times.Children.Add(lyricsElapsed);
            controls.Children.Add(times);

            lyricsPrevious = LyricsGlyphButton(ActivityIcon(PreviousGlyph, White, true, 28), "Previous track",
                async () => await MediaCommand("TrySkipPreviousAsync", 0));
            lyricsPlay = LyricsGlyphButton(ActivityIcon(PlayGlyph, White, true, LyricsPlayGlyphSize), "Play or pause", async () => await ToggleMediaPlayback());
            lyricsNext = LyricsGlyphButton(ActivityIcon(NextGlyph, White, true, 28), "Next track",
                async () => await MediaCommand("TrySkipNextAsync", 0));
            var transport = Row(lyricsPrevious, lyricsPlay, lyricsNext);
            transport.HorizontalAlignment = HorizontalAlignment.Center;
            controls.Children.Add(transport);

            var sound = new DockPanel();
            lyricsMute = LyricsGlyphButton(ActivityIcon(SpeakerGlyph, White, false, LyricsSpeakerGlyphSize), "Toggle Windows output mute", ToggleMute);
            lyricsMute.Width = 29;
            lyricsMute.Height = 29;
            DockPanel.SetDock(lyricsMute, Dock.Left);
            sound.Children.Add(lyricsMute);
            lyricsVolume = new Slider { Maximum = 100, SmallChange = 2, LargeChange = 10, IsMoveToPointEnabled = true,
                IsEnabled = false, FocusVisualStyle = null, VerticalAlignment = VerticalAlignment.Center, Template = BuildTimelineSkin(true) };
            AutomationName(lyricsVolume, "Windows output volume");
            lyricsVolume.ValueChanged += delegate {
                if (!syncingControls) pendingVolume = (float)(lyricsVolume.Value / 100);
                lyricsVolume.ToolTip = Math.Round(lyricsVolume.Value) + "%";
            };
            sound.Children.Add(lyricsVolume);
            controls.Children.Add(sound);
            return controls;
        }

        Button LyricsGlyphButton(FrameworkElement glyph, string name, Action action)
        {
            var button = PlayerSideButton(glyph, name, action);
            button.Background = Brushes.Transparent;
            button.Padding = new Thickness(0);
            button.MinHeight = 0;
            button.Width = 54;
            button.Height = 40;
            button.Margin = new Thickness(0);
            return button;
        }

        static Button LyricsActionButton(string text, string name, Action action)
        {
            var button = TransportButton(text, name, action);
            button.Background = Paint("#17171B");
            button.FontSize = 12;
            button.Padding = new Thickness(8, 0, 8, 0);
            button.MinWidth = 68;
            button.Height = 28;
            return button;
        }

        void ApplyLyricsPalette(Color[] palette, ImageSource artwork)
        {
            var warm = palette[0];
            var cool = palette[palette.Length - 1];
            lyricsPanel.Background = new LinearGradientBrush(
                new GradientStopCollection {
                    new GradientStop(LyricsShade(warm, .32), 0),
                    new GradientStop(LyricsShade(warm, .15), .45),
                    new GradientStop(LyricsShade(cool, .24), 1)
                }, new Point(0, 0), new Point(1, .75));
            var poster = artwork == null ? null : new ImageBrush(artwork) { Stretch = Stretch.Fill };
            if (poster != null && poster.CanFreeze) poster.Freeze();
            lyricsArtworkLayer.Background = poster;
            lyricsArtworkLayer.Visibility = lyricsArtworkShade.Visibility = poster == null ? Visibility.Collapsed : Visibility.Visible;
        }

        static Color LyricsShade(Color color, double brightness)
        {
            return Color.FromRgb((byte)(color.R * brightness), (byte)(color.G * brightness), (byte)(color.B * brightness));
        }

        void OpenLyrics()
        {
            if (track == null) return;
            if (ShowingCallMediaPlayer || ShowingCallTools)
            {
                OpenCallLyrics();
                return;
            }
            lyricsReturnToMusic = expanded && page == "Music";
            ShowPlayer(true, true);
        }

        void BackFromLyrics()
        {
            if (callLyricsMode)
            {
                PrepareIslandTransition();
                EndCallLyrics();
                RenderAlertActivities();
                return;
            }
            if (lyricsReturnToMusic) Expand(true, "Music");
            else ShowPlayer(true);
        }

        void CloseLyrics()
        {
            if (!lyricsOpen) return;
            lyricsOpen = false;
            CompositionTarget.Rendering -= AnimateLyricMotion;
            ResetLyricMotion();
            lyricsPanel.Visibility = Visibility.Collapsed;
            lyricsKeyEditor.Visibility = Visibility.Collapsed;
            lyricsKeyBox.Clear();
        }

        void CancelLyricsRequest()
        {
            if (lyricsRequest == null) return;
            lyricsRequest.Cancel();
            lyricsRequest = null;
        }

        void UpdateLyrics()
        {
            lyricsButton.IsEnabled = track != null;
            if (lyricsIdentity != null && (track == null || track.Identity != lyricsIdentity))
            {
                bool sameSong = track != null
                    && String.Equals((track.Title ?? "").Trim(), (lyricsTitle.Text ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                    && String.Equals((track.Artist ?? "").Trim(), (lyricsArtist.Text ?? "").Trim(), StringComparison.OrdinalIgnoreCase)
                    && (lyricDocument != null || lyricsRequest != null);
                if (sameSong)
                {
                    lyricsIdentity = track.Identity;
                }
                else
                {
                    CancelLyricsRequest();
                    lyricsIdentity = null;
                    SetLyrics(null, "");
                }
            }
            if (track == null)
            {
                if (!lyricsOpen) return;
                lyricsBars.Paused = true;
                SetLyricsControlAvailable(lyricsPlay, false);
                SetLyricsControlAvailable(lyricsPrevious, false);
                SetLyricsControlAvailable(lyricsNext, false);
                UpdatePlaybackSlider(lyricsSeek, lyricsElapsed, lyricsRemaining);
                return;
            }
            if (lyricsIdentity == null && !testing && (track.Playing || lyricsOpen)) LookUpLyrics();
            if (!lyricsOpen) return;
            lyricsTitle.Text = track.Title;
            lyricsArtist.Text = track.Artist;
            lyricsBars.Paused = !track.Playing;
            if (lyricsShowingPause != track.Playing)
            {
                lyricsShowingPause = track.Playing;
                lyricsPlay.Content = ActivityIcon(track.Playing ? PauseGlyph : PlayGlyph, White, true, LyricsPlayGlyphSize);
                if (track.Playing) FollowCurrentLyric();
                else if (!lyricScrollByUser)
                {
                    lyricScrollFrame = 0;
                    lyricScrollVelocity = 0;
                }
            }
            SetLyricsControlAvailable(lyricsPlay, true);
            SetLyricsControlAvailable(lyricsPrevious, track.CanPrevious);
            SetLyricsControlAvailable(lyricsNext, track.CanNext);
            UpdatePlaybackSlider(lyricsSeek, lyricsElapsed, lyricsRemaining);
            UpdateLyricHighlight();
        }

        static void SetLyricsControlAvailable(Button button, bool available)
        {
            button.IsEnabled = available;
            button.Opacity = available ? 1 : .42;
        }

        void SyncLyricsVolume()
        {
            lyricsVolume.IsEnabled = volumeState >= 0;
            SetLyricsControlAvailable(lyricsMute, volumeState >= 0);
            if (lyricsShowingMuted != muted)
            {
                lyricsShowingMuted = muted;
                lyricsMute.Content = ActivityIcon(muted ? MutedSpeakerGlyph : SpeakerGlyph, White, false, LyricsSpeakerGlyphSize);
            }
            if (volumeState < 0 || pendingVolume.HasValue || lyricsVolume.IsMouseCaptureWithin) return;
            syncingControls = true;
            lyricsVolume.Value = volumeState;
            syncingControls = false;
        }

        async void LookUpLyrics()
        {
            CancelLyricsRequest();
            var song = track;
            if (song == null) return;
            lyricsIdentity = song.Identity;
            SetLyrics(null, "Looking up lyrics…");
            CancellationTokenSource request = null;
            try
            {
                if (!LyricsProvider.SongMatches(song).Any())
                {
                    SetLyrics(null, "A song title and artist are needed for online lookup.");
                    return;
                }
                request = new CancellationTokenSource();
                lyricsRequest = request;
                var result = await LyricsProvider.FindAsync(song, request.Token);
                while (resizingIsland && lyricsRequest == request && !request.Token.IsCancellationRequested)
                    await Task.Delay(25, request.Token);
                if (lyricsRequest == request)
                    SetLyrics(result, "Lyrics unavailable for this track.");
            }
            catch (Exception)
            {
                if (request == null || lyricsRequest == request)
                    SetLyrics(null, "Couldn’t reach the lyrics service. Try the next track or open a lyrics file.");
            }
            finally
            {
                if (lyricsRequest == request) lyricsRequest = null;
                if (request != null) request.Dispose();
            }
        }

        void ToggleLyricsKeyEditor()
        {
            PrepareIslandTransition();
            bool opening = lyricsKeyEditor.Visibility != Visibility.Visible;
            lyricsKeyEditor.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            lyricsKeyBox.Clear();
            if (opening) lyricsKeyBox.Focus();
            ResizeIsland(requestedWidth);
        }

        void SaveLyricsKey()
        {
            try
            {
                LyricsProvider.SaveKey(lyricsKeyBox.Password.Trim());
                ToggleLyricsKeyEditor();
                LookUpLyrics();
            }
            catch (Exception) { SetLyrics(null, "The lyrics API key could not be saved."); }
        }

        void OpenLyricsFile()
        {
            if (track == null) return;
            string identity = track.Identity;
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Lyrics files (*.lrc;*.txt)|*.lrc;*.txt" };
            lyricsFileDialog = true;
            try
            {
                if (dialog.ShowDialog(this) != true || !lyricsOpen || track == null || track.Identity != identity) return;
                string text;
                using (var file = File.OpenRead(dialog.FileName))
                {
                    if (file.Length > LyricsDocument.TextLimit) throw new InvalidDataException();
                    using (var reader = new StreamReader(file)) text = reader.ReadToEnd();
                }
                CancelLyricsRequest();
                lyricsIdentity = identity;
                var document = LyricsDocument.Parse(text);
                SetLyrics(document, "The file contained no lyrics.");
            }
            catch (Exception) { SetLyrics(null, "The lyrics file could not be read."); }
            finally { lyricsFileDialog = false; }
        }

        void SetLyrics(LyricsDocument document, string message)
        {
            bool hasLines = document != null && document.Lines.Count > 0;
            var actionsVisible = hasLines || message == "Looking up lyrics…" ? Visibility.Collapsed : Visibility.Visible;
            var creditVisible = hasLines && !String.IsNullOrEmpty(document.Credit) ? Visibility.Visible : Visibility.Collapsed;
            bool footerChanges = lyricsOpen && hasLines && lyricsKeyEditor.Visibility == Visibility.Visible;
            if (footerChanges) PrepareIslandTransition();
            lyricDocument = document;
            activeLyric = -1;
            lyricRows.Clear();
            lyricsLines.Children.Clear();
            ResetLyricMotion();
            lyricsScroll.ScrollToTop();
            lyricsActions.Visibility = actionsVisible;
            if (hasLines)
            {
                lyricsKeyEditor.Visibility = Visibility.Collapsed;
                lyricsKeyBox.Clear();
            }
            lyricsStatus.Text = hasLines ? "" : message;
            lyricsStatus.Visibility = hasLines ? Visibility.Collapsed : Visibility.Visible;
            lyricsScroll.Visibility = hasLines ? Visibility.Visible : Visibility.Collapsed;
            lyricsCredit.Text = hasLines ? document.Credit ?? "" : "";
            lyricsCredit.ToolTip = lyricsCredit.Text;
            lyricsCredit.Visibility = creditVisible;
            if (footerChanges) ResizeIsland(requestedWidth);
            if (!hasLines) return;
            lyricsLines.Margin = new Thickness(0, 4, 8, document.Timed ? 150 : 0);
            foreach (var line in document.Lines)
            {
                var row = Label(line.Text, 20, document.Timed ? inactiveLyric : White);
                row.TextWrapping = TextWrapping.Wrap;
                row.FontWeight = FontWeights.SemiBold;
                row.Margin = new Thickness(0, 0, 0, 8);
                lyricRows.Add(row);
                lyricsLines.Children.Add(row);
            }
            UpdateLyricHighlight(true);
        }

        void UpdateLyricHighlight(bool allowPausedFollow = false)
        {
            if (!lyricsOpen || lyricDocument == null || track == null) return;
            int index = lyricDocument.CurrentLine(track.PositionAt(Stopwatch.GetTimestamp()));
            if (index == activeLyric) return;
            if (activeLyric >= 0) FadeLyric(lyricRows[activeLyric], ((SolidColorBrush)inactiveLyric).Color);
            activeLyric = index;
            if (index >= 0) FadeLyric(lyricRows[index], Colors.White);
            FollowCurrentLyric(allowPausedFollow);
        }

        bool AnimateLyrics
        {
            get { return !testing && settings.Animation && SystemParameters.ClientAreaAnimation; }
        }

        void FadeLyric(TextBlock row, Color color)
        {
            var before = ((SolidColorBrush)row.Foreground).Color;
            var ink = new SolidColorBrush(color);
            row.Foreground = ink;
            if (AnimateLyrics)
                ink.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(before, color, TimeSpan.FromMilliseconds(180))
                    { FillBehavior = FillBehavior.Stop });
        }

        void FollowCurrentLyric(bool allowPaused = false)
        {
            if (lyricFollowAfter != 0 || lyricDocument == null || !lyricDocument.Timed || track == null || (!track.Playing && !allowPaused)) return;
            var document = lyricDocument;
            Dispatcher.BeginInvoke(new Action(() => {
                if (!lyricsOpen || lyricDocument != document || lyricFollowAfter != 0 || track == null || (!track.Playing && !allowPaused)) return;
                if (lyricsScroll.ViewportHeight <= 0) return;
                double offset = 0;
                if (activeLyric >= 0)
                {
                    var current = lyricRows[activeLyric];
                    double center = current.TranslatePoint(new Point(0, current.ActualHeight / 2), lyricsLines).Y;
                    offset = center - lyricsScroll.ViewportHeight * .4;
                }
                StartLyricScroll(offset, false);
            }), DispatcherPriority.Loaded);
        }

        void ResetLyricMotion()
        {
            lyricFollowAfter = lyricScrollFrame = 0;
            lyricScrollVelocity = 0;
        }

        void HoldLyricsForTouch()
        {
            lyricFollowAfter = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency;
            lyricScrollFrame = 0;
            lyricScrollVelocity = 0;
        }

        void ScrollLyricsBy(double delta)
        {
            double offset = lyricScrollFrame != 0 && lyricScrollByUser ? lyricScrollTarget : lyricsScroll.VerticalOffset;
            lyricFollowAfter = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency;
            StartLyricScroll(offset + delta, true);
        }

        void ScrollLyricsWithKey(object sender, KeyEventArgs e)
        {
            double delta;
            switch (e.Key)
            {
                case Key.Up: delta = -34; break;
                case Key.Down: delta = 34; break;
                case Key.PageUp: delta = -lyricsScroll.ViewportHeight * .85; break;
                case Key.PageDown: delta = lyricsScroll.ViewportHeight * .85; break;
                case Key.Home: delta = -lyricsScroll.ExtentHeight; break;
                case Key.End: delta = lyricsScroll.ExtentHeight; break;
                default: return;
            }
            ScrollLyricsBy(delta);
            e.Handled = true;
        }

        void StartLyricScroll(double offset, bool manual)
        {
            if (lyricScrollFrame == 0)
            {
                lyricScrollPosition = lyricsScroll.VerticalOffset;
                lyricScrollVelocity = 0;
            }
            lyricScrollTarget = Math.Max(0, Math.Min(manual ? offset : Math.Round(offset), lyricsScroll.ScrollableHeight));
            if (!AnimateLyrics || (Math.Abs(lyricScrollPosition - lyricScrollTarget) < .25 && Math.Abs(lyricScrollVelocity) < 2))
            {
                lyricScrollFrame = 0;
                lyricsScroll.ScrollToVerticalOffset(lyricScrollTarget);
                return;
            }
            lyricScrollByUser = manual;
            if (lyricScrollFrame == 0) lyricScrollFrame = Stopwatch.GetTimestamp();
        }

        void AnimateLyricMotion(object sender, EventArgs e)
        {
            AdvanceLyricMotion(Stopwatch.GetTimestamp());
        }

        void AdvanceLyricMotion(long now)
        {
            if (lyricScrollFrame != 0 || now - lastLyricHighlightCheck >= Stopwatch.Frequency / 12)
            {
                lastLyricHighlightCheck = now;
                UpdateLyricHighlight();
            }
            if (lyricFollowAfter != 0 && now >= lyricFollowAfter && !lyricsScroll.AreAnyTouchesCapturedWithin)
            {
                lyricFollowAfter = 0;
                FollowCurrentLyric();
            }
            if (lyricScrollFrame == 0 || now <= lyricScrollFrame) return;
            double elapsed = Math.Min(.05, (double)(now - lyricScrollFrame) / Stopwatch.Frequency);
            lyricScrollFrame = now;
            lyricScrollTarget = Math.Min(lyricScrollTarget, lyricsScroll.ScrollableHeight);
            double before = lyricScrollPosition - lyricScrollTarget;
            StepScrollMotion(ref lyricScrollPosition, ref lyricScrollVelocity, lyricScrollTarget, lyricScrollByUser ? 16 : 11, elapsed);
            double remaining = lyricScrollPosition - lyricScrollTarget;
            if (before * remaining < 0 || (Math.Abs(remaining) < .25 && Math.Abs(lyricScrollVelocity) < 2))
            {
                lyricScrollPosition = lyricScrollTarget;
                lyricScrollFrame = 0;
            }
            lyricsScroll.ScrollToVerticalOffset(Math.Max(0, Math.Min(lyricScrollPosition, lyricsScroll.ScrollableHeight)));
        }

        internal static void StepScrollMotion(ref double position, ref double velocity, double target, double response, double elapsed)
        {
            // Critically damped motion keeps both position and speed continuous when the target changes.
            double distance = position - target;
            double drift = velocity + response * distance;
            double decay = Math.Exp(-response * elapsed);
            position = target + (distance + drift * elapsed) * decay;
            velocity = (velocity - response * drift * elapsed) * decay;
        }
    }
}
