using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DockIsland
{
    sealed class SpotifyTabBridge : IDisposable
    {
        internal sealed class PlayingTrack
        {
            public string Title { get; set; }
            public string Artist { get; set; }
            public string Url { get; set; }
            public bool? Playing { get; set; }
            public bool CanPrevious { get; set; }
            public bool CanNext { get; set; }
            public bool CanSeek { get; set; }
            public double Position { get; set; }
            public double Duration { get; set; }
            internal string Browser;
            internal long SampledAt;
        }

        sealed class Playback
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public readonly TaskCompletionSource<string> Result = new TaskCompletionSource<string>();
            public string Browser, Url, Title, Artist, Action;
            public double Position;
            public bool OpenTab;
            public bool Sent;
        }

        readonly object gate = new object();
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 43838);
        readonly string token;
        readonly Dictionary<string, DateTime> browsers = new Dictionary<string, DateTime>();
        readonly Dictionary<string, DateTime> openTabs = new Dictionary<string, DateTime>();
        Playback pending;
        PlayingTrack playingTrack;
        DateTime lastPlayingReport;

        public PlayingTrack CurrentTrack
        {
            get { lock (gate) return Recent(lastPlayingReport) ? playingTrack : null; }
        }

        SpotifyTabBridge(string token)
        {
            this.token = token;
            listener.Start();
            Task.Run(() => Listen());
        }

        public static SpotifyTabBridge Start()
        {
            string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "Spotify Tab Extension");
            string config = Path.Combine(directory, "bridge-config.json");
            if (!Directory.Exists(directory))
                throw new InvalidOperationException("The MyDock Spotify Tab extension folder is missing.");

            var serializer = new JavaScriptSerializer();
            if (!File.Exists(config))
            {
                var key = new byte[32];
                using (var random = RandomNumberGenerator.Create()) random.GetBytes(key);
                File.WriteAllText(config, serializer.Serialize(new { token = Convert.ToBase64String(key) }));
            }
            var settings = serializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(config));
            string token;
            if (settings == null || !settings.TryGetValue("token", out token)
                || Convert.FromBase64String(token).Length != 32)
                throw new InvalidOperationException("The MyDock Spotify Tab extension configuration is invalid.");
            return new SpotifyTabBridge(token);
        }

        public Task<string> PlayAsync(MusicBookmark song, bool openingBrowser = false)
        {
            var source = MusicSource.FromAddress(song.TrackUrl);
            var playback = new Playback {
                Browser = WindowsDesktop.BrowserProcess(song.SourceAppId),
                Url = source != null && source.Name == MusicSource.Spotify ? source.TrackUrl : "",
                Title = song.Title,
                Artist = song.Artist,
                OpenTab = true
            };
            return SendAsync(playback, openingBrowser);
        }

        public Task<string> ControlAsync(string action, bool openingBrowser = false, bool existingTabOnly = false)
        {
            var current = CurrentTrack;
            return SendAsync(new Playback {
                Action = action, Browser = current == null ? null : current.Browser,
                OpenTab = action == "resume" && !existingTabOnly
            }, openingBrowser);
        }

        public Task<string> SeekAsync(MediaState active, PlayingTrack knownTab, double seconds)
        {
            return SendAsync(new Playback {
                Action = "seek",
                Browser = knownTab == null ? WindowsDesktop.BrowserProcess(active.SourceAppId) : knownTab.Browser,
                Url = knownTab == null ? "" : knownTab.Url,
                Title = knownTab == null ? active.Title : knownTab.Title,
                Artist = knownTab == null ? active.Artist : knownTab.Artist,
                Position = seconds
            }, false);
        }

        async Task<string> SendAsync(Playback playback, bool openingBrowser)
        {
            lock (gate) pending = playback;
            try
            {
                if (await Task.WhenAny(playback.Result.Task, Task.Delay(openingBrowser ? 16000 : 4500)) == playback.Result.Task)
                    return await playback.Result.Task;

                lock (gate)
                {
                    if (!playback.Sent)
                    {
                        return browsers.Values.Any(Recent) && !openTabs.Values.Any(Recent) ? "closed" : "disconnected";
                    }
                }
                if (await Task.WhenAny(playback.Result.Task, Task.Delay(22000)) == playback.Result.Task)
                    return await playback.Result.Task;
                return "unavailable";
            }
            finally
            {
                lock (gate) if (pending == playback) pending = null;
            }
        }

        static bool Recent(DateTime seen) { return DateTime.UtcNow - seen < TimeSpan.FromSeconds(4); }

        async Task Listen()
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }
                var handling = Task.Run(() => Handle(client));
            }
        }

        void Handle(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = client.SendTimeout = 1800;
                    var stream = client.GetStream();
                    var head = new StringBuilder();
                    while (head.Length < 8192)
                    {
                        int next = stream.ReadByte();
                        if (next == -1) return;
                        head.Append((char)next);
                        int end = head.Length;
                        if (end >= 4 && head[end - 4] == '\r' && head[end - 3] == '\n'
                            && head[end - 2] == '\r' && head[end - 1] == '\n')
                        {
                            Respond(stream, head.ToString().Split(new[] { "\r\n" }, StringSplitOptions.None));
                            return;
                        }
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
            }
        }

        void Respond(NetworkStream stream, string[] headers)
        {
            if (!headers.Skip(1).Any(header => header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)
                && header.Substring("Authorization:".Length).Trim() == "Bearer " + token))
            {
                Write(stream, "401 Unauthorized");
                return;
            }
            string[] request = headers[0].Split(' ');
            if (request.Length != 3) { Write(stream, "400 Bad Request"); return; }
            string[] route = request[1].Split('/');
            string json = null;
            Playback completed = null;
            lock (gate)
            {
                if (request[0] == "GET" && route.Length == 4 && route[1] == "next"
                    && (route[2] == "brave" || route[2] == "chrome" || route[2] == "msedge"))
                {
                    string browser = route[2];
                    bool open = route[3] == "open";
                    browsers[browser] = DateTime.UtcNow;
                    if (open) openTabs[browser] = DateTime.UtcNow;
                    else openTabs.Remove(browser);
                    if (open) UpdatePlayingTrack(browser, headers);
                    else if (playingTrack != null && playingTrack.Browser == browser) playingTrack = null;
                    DateTime preferred;
                    if (pending != null && !pending.Sent
                        && (open || (route[3] == "closed-v2" && pending.OpenTab && !openTabs.Values.Any(Recent)))
                        && (pending.Browser == browser || pending.Browser == null
                            || !(open ? openTabs : browsers).TryGetValue(pending.Browser, out preferred) || !Recent(preferred))
                        && (String.IsNullOrEmpty(pending.Action) || headers.Any(line =>
                            line.Equals("X-MyDock-Controls: 2", StringComparison.OrdinalIgnoreCase))))
                    {
                        pending.Sent = true;
                        json = new JavaScriptSerializer().Serialize(new {
                            id = pending.Id, url = pending.Url, title = pending.Title, artist = pending.Artist,
                            action = pending.Action, position = pending.Position
                        });
                    }
                }
                if (request[0] == "POST" && route.Length == 4 && route[1] == "result"
                    && pending != null && pending.Sent && pending.Id == route[2]
                    && (route[3] == "played" || route[3] == "playing" || route[3] == "tab" || route[3] == "unavailable" || route[3] == "controlled"))
                    completed = pending;
            }
            Write(stream, json == null ? "204 No Content" : "200 OK", json);
            if (completed != null) completed.Result.TrySetResult(route[3]);
        }

        void UpdatePlayingTrack(string browser, string[] headers)
        {
            const string name = "X-MyDock-Playing:";
            var header = headers.FirstOrDefault(line => line.StartsWith(name, StringComparison.OrdinalIgnoreCase));
            if (header == null) return;
            string value = header.Substring(name.Length).Trim();
            if (value == "-" && playingTrack != null && playingTrack.Browser == browser)
            {
                playingTrack = null;
                return;
            }
            if (value.Length > 4096) return;
            PlayingTrack observation;
            try { observation = new JavaScriptSerializer().Deserialize<PlayingTrack>(Uri.UnescapeDataString(value)); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            if (observation == null || String.IsNullOrWhiteSpace(observation.Title) || String.IsNullOrWhiteSpace(observation.Artist)
                || observation.Title.Length > 256 || observation.Artist.Length > 256) return;
            var source = MusicSource.FromAddress(observation.Url);
            observation.Url = source != null && source.Name == MusicSource.Spotify ? source.TrackUrl : "";
            // Older extensions reported only playing tracks and omitted the playback flag.
            if (!observation.Playing.HasValue) observation.Playing = true;
            observation.Browser = browser;
            observation.SampledAt = System.Diagnostics.Stopwatch.GetTimestamp();
            if (playingTrack != null && playingTrack.Browser != browser && playingTrack.Playing == true
                && observation.Playing != true && Recent(lastPlayingReport)) return;
            playingTrack = observation;
            lastPlayingReport = DateTime.UtcNow;
        }

        static void Write(NetworkStream stream, string status, string json = null)
        {
            var body = Encoding.UTF8.GetBytes(json ?? "");
            var header = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nConnection: close\r\n"
                + "Content-Type: application/json\r\nContent-Length: " + body.Length + "\r\n\r\n");
            stream.Write(header, 0, header.Length);
            if (body.Length > 0) stream.Write(body, 0, body.Length);
        }

        public void Dispose() { listener.Stop(); }
    }
}
