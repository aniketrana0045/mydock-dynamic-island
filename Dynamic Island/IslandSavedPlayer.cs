using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace DockIsland
{
    sealed partial class IslandWindow
    {
        readonly List<MusicBookmark> savedPlayerOrder = new List<MusicBookmark>();
        MusicBookmark savedPlayerSong;
        int savedPlaybackRequest;
        MediaSessions savedControls;
        MediaState savedSessionTrack;
        MusicSource savedSessionSource;
        SpotifyTabBridge spotifyTabBridge;
        MediaSessions nativeSpotifySessions;
        MediaState nativeSpotifyTrack;

        static bool IsNativeSpotify(MediaState state)
        {
            var source = state == null || state.Video ? null : MusicSource.FromApp(state.SourceAppId);
            return source != null && source.Name == MusicSource.Spotify;
        }

        static bool IsSpotifyTabTrack(MediaState state, SpotifyTabBridge.PlayingTrack spotify)
        {
            return state != null && !state.Video && spotify != null
                && WindowsDesktop.BrowserProcess(state.SourceAppId) == spotify.Browser
                && String.Equals((state.Title ?? "").Trim(), spotify.Title.Trim(), StringComparison.OrdinalIgnoreCase)
                && !String.IsNullOrWhiteSpace(state.Artist)
                && String.Equals(state.Artist.Trim(), spotify.Artist.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        async Task RefreshNativeSpotifyAsync()
        {
            if (IsNativeSpotify(track)) { nativeSpotifyTrack = track; return; }
            try
            {
                if (nativeSpotifySessions == null) nativeSpotifySessions = new MediaSessions();
                nativeSpotifyTrack = await nativeSpotifySessions.FindSessionAsync(IsNativeSpotify);
            }
            catch (Exception) { nativeSpotifyTrack = null; }
        }

        MediaState SpotifyMusicTrack()
        {
            if (!settings.Media) return null;
            var native = IsNativeSpotify(track) ? track : nativeSpotifyTrack;
            var spotify = spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack;
            if (spotify == null)
            {
                var source = MusicSourceFor(track);
                var web = track != null && !track.Video && WindowsDesktop.BrowserProcess(track.SourceAppId) != null
                    && source != null && source.Name == MusicSource.Spotify ? track : null;
                return web != null && (web.Playing || native == null || !native.Playing) ? web : native;
            }
            if (spotify.Playing != true && native != null && native.Playing) return native;
            var matching = IsSpotifyTabTrack(track, spotify) ? track : null;
            var saved = musicHistory.FirstOrDefault(song => song.Title == spotify.Title && song.Artist == spotify.Artist);
            return new MediaState {
                Title = spotify.Title, Artist = spotify.Artist, SourceAppId = spotify.Browser,
                Identity = matching == null ? spotify.Url : matching.Identity,
                Artwork = matching != null && matching.Artwork != null ? matching.Artwork : saved == null ? null : saved.CoverImage,
                Playing = spotify.Playing == true, CanPrevious = spotify.CanPrevious || (matching != null && matching.CanPrevious),
                CanNext = spotify.CanNext || (matching != null && matching.CanNext),
                CanSeek = spotify.CanSeek || (matching != null && CanSeekPlayer(matching)),
                Duration = spotify.Duration > 0 ? spotify.Duration : matching == null ? 0 : matching.Duration,
                Position = spotify.Duration > 0 ? spotify.Position : matching == null ? 0 : matching.Position,
                PositionSampledAt = spotify.SampledAt, PositionRate = 1
            };
        }

        bool IsSpotifyWebTrack(MediaState state, SpotifyTabBridge.PlayingTrack spotify)
        {
            if (IsSpotifyTabTrack(state, spotify)) return true;
            var source = MusicSourceFor(state);
            return state != null && !state.Video && WindowsDesktop.BrowserProcess(state.SourceAppId) != null
                && source != null && source.Name == MusicSource.Spotify;
        }

        MediaState CallSpotifyTrack()
        {
            if (incomingCall == null || !incomingCall.Connected || !settings.Media) return null;
            if (IsNativeSpotify(track)) return track;
            var tab = spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack;
            if (IsSpotifyTabTrack(track, tab) || (track == null && tab != null)) return SpotifyMusicTrack();
            return IsSpotifyWebTrack(track, tab) ? track : null;
        }

        bool CanSeekPlayer(MediaState active)
        {
            return active != null && active.Duration > 0 && (active.CanSeek
                || IsSpotifyWebTrack(active, spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack)
                || (spotifyTabBridge != null && !active.Video && WindowsDesktop.BrowserProcess(active.SourceAppId) != null
                    && !String.IsNullOrWhiteSpace(active.Title) && !String.IsNullOrWhiteSpace(active.Artist)));
        }

        async Task SeekPlayerAsync(bool lyricsStyle, double seconds)
        {
            bool music = !lyricsStyle && UseSpotifyTransport;
            var active = music ? RegularPlayerTrack : track;
            if (testing || !CanSeekPlayer(active) || (music && continuingMusic)) return;
            seconds = Math.Max(0, Math.Min(active.Duration, seconds));
            var spotify = spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack;
            bool browserSession = WindowsDesktop.BrowserProcess(active.SourceAppId) != null && !active.Video;
            if (!music && !browserSession)
            {
                await MediaCommand("TryChangePlaybackPositionAsync", seconds);
                return;
            }
            try
            {
                if (browserSession && spotifyTabBridge != null
                    && await spotifyTabBridge.SeekAsync(active, IsSpotifyTabTrack(active, spotify) ? spotify : null, seconds) == "controlled") return;
                if (browserSession && await WindowsDesktop.TrySeekSpotifyWebAsync(active, seconds)) return;

                var controls = new MediaSessions();
                var confirmed = await controls.FindSessionAsync(state => state.Identity == active.Identity
                    && (!music || IsNativeSpotify(state) || IsSpotifyWebTrack(state, spotify)));
                if (confirmed != null && confirmed.CanSeek
                    && await controls.ControlAsync("TryChangePlaybackPositionAsync", seconds)) return;
                if (music) musicStatus.Text = "Spotify couldn’t change the playback position.";
            }
            catch (Exception)
            {
                if (music) musicStatus.Text = "Spotify couldn’t change the playback position.";
            }
            finally { nextMedia = DateTime.MinValue; }
        }

        async Task ControlSpotifyMusicAsync(string action)
        {
            if (testing || continuingMusic || !settings.Media) return;
            var active = RegularPlayerTrack;
            var spotify = spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack;
            bool native = IsNativeSpotify(active);
            bool reportedTab = spotify != null && active != null && !native
                && (active.Identity == spotify.Url || IsSpotifyTabTrack(active, spotify));
            bool browser = reportedTab || IsSpotifyWebTrack(active, spotify);
            bool duringCall = incomingCall != null && incomingCall.Connected;
            continuingMusic = true;
            musicStatus.Text = "";
            RenderMusicBookmark();
            try
            {
                if (duringCall && reportedTab
                    && await spotifyTabBridge.ControlAsync(action, existingTabOnly: true) == "controlled") return;
                if (native || browser)
                {
                    bool playback = action == "resume" || action == "pause";
                    bool play = action == "resume";
                    var controls = new MediaSessions();
                    var confirmed = await controls.FindSessionAsync(state => native ? IsNativeSpotify(state)
                        : state.Identity == active.Identity && IsSpotifyWebTrack(state, spotify));
                    if (confirmed != null)
                    {
                        // A verified Spotify session can handle the same commands used by the hover player.
                        // If Windows already sees the opposite state from the click, let Spotify's page confirm it.
                        bool accepted = playback
                            ? confirmed.Playing != play && await controls.SetPlaybackConfirmedAsync(play, false)
                            : await controls.ControlAsync(action == "previous" ? "TrySkipPreviousAsync" : "TrySkipNextAsync", 0);
                        if (accepted) return;
                    }
                    if (browser && await WindowsDesktop.TryControlSpotifyWebAsync(active, action)) return;
                    if (native)
                    {
                        if (!playback || confirmed == null || confirmed.Playing != play)
                            musicStatus.Text = "Spotify couldn’t change playback.";
                        return;
                    }
                }
                if (duringCall && reportedTab)
                {
                    musicStatus.Text = "Spotify couldn’t change playback.";
                    return;
                }
                if (spotifyTabBridge == null) spotifyTabBridge = SpotifyTabBridge.Start();
                bool existingTabOnly = duringCall && active != null;
                var result = await spotifyTabBridge.ControlAsync(action, existingTabOnly: existingTabOnly);
                if (!existingTabOnly && action == "resume" && result == "disconnected" && !HasBrowserWindow())
                {
                    WindowsDesktop.Open("https://open.spotify.com/");
                    result = await spotifyTabBridge.ControlAsync(action, true);
                }
                if (result == "disconnected" || result == "closed")
                    musicStatus.Text = "Enable or reload the MyDock Spotify Tab extension.";
                else if (result != "controlled")
                    musicStatus.Text = action == "resume" ? "Choose a song in Spotify Web to start playback." : "Spotify couldn’t change playback.";
            }
            catch (Exception) { musicStatus.Text = "Spotify playback is unavailable."; }
            finally
            {
                continuingMusic = false;
                nextMedia = DateTime.MinValue;
                RenderMusicBookmark();
            }
        }

        async Task StartSavedMusicAsync(MusicBookmark song, int request)
        {
            if (song.Provider == MusicSource.Spotify)
            {
                await StartSavedSpotifyAsync(song, request);
                return;
            }
            if (savedControls != null && savedSessionTrack != null && savedSessionSource != null
                && song.Matches(savedSessionTrack, savedSessionSource) && (track == null || !track.Playing))
            {
                var pinned = await savedControls.ReadAttachedAsync();
                if (pinned != null && song.Matches(pinned, savedSessionSource)
                    && (pinned.Playing || await ResumeBookmarkedTrackAsync(savedControls, pinned, song)))
                {
                    savedSessionTrack = await savedControls.ReadAttachedAsync() ?? pinned;
                    return;
                }
            }
            var controls = new MediaSessions();
            MediaState previous = null;
            try { previous = await controls.ReadAsync(); }
            catch (Exception) { }
            if (request != savedPlaybackRequest) return;
            if (await MatchesMusicAsync(song, previous))
            {
                if (previous.Playing || await ResumeBookmarkedTrackAsync(controls, previous, song))
                {
                    AttachSavedControls(controls, previous, MusicSourceFor(previous) ?? MusicSource.FromAddress(song.TrackUrl));
                    return;
                }
            }
            if (request != savedPlaybackRequest) return;
            var button = await WindowsDesktop.FindSavedSongPlayAsync(song);
            if (request != savedPlaybackRequest) return;
            if (button == null && String.IsNullOrEmpty(song.TrackUrl))
            {
                await OpenSavedMusicAsync(song);
                musicStatus.Text = "No direct link was saved. Choose the song in " + song.Provider + " to play it.";
                return;
            }
            // Recheck before stopping anything. A browser lookup can complete after the user changes tracks.
            MediaState current = null;
            try { current = await controls.ReadAsync(); }
            catch (Exception) { }
            if (request != savedPlaybackRequest) return;
            bool pausedPrevious = false;
            if (previous != null && current != null && current.Identity == previous.Identity && current.Playing)
            {
                try { pausedPrevious = await controls.ControlAsync("TryPauseAsync", 0); }
                catch (Exception) { }
            }

            savedPlayerSong = song;
            try
            {
                if (request != savedPlaybackRequest) return;
                bool sentPlay = button != null && await WindowsDesktop.InvokeSavedSongPlayAsync(button);
                if (request != savedPlaybackRequest) return;
                bool opened = false;
                if (!sentPlay) { await OpenSavedMusicAsync(song); opened = true; }
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    await Task.Delay(650);
                    if (request != savedPlaybackRequest) return;
                    var active = await controls.FindSavedTrackAsync(song);
                    if (await ConfirmStartedSongAsync(song, controls, active)) return;
                    if (!opened && attempt == 3)
                    {
                        await OpenSavedMusicAsync(song);
                        opened = true;
                        sentPlay = false;
                    }
                    if (sentPlay || String.IsNullOrEmpty(song.TrackUrl)) continue;
                    button = await WindowsDesktop.FindSavedSongPlayAsync(song);
                    if (request != savedPlaybackRequest) return;
                    if (button != null) sentPlay = await WindowsDesktop.InvokeSavedSongPlayAsync(button);
                }
                musicStatus.Text = "Couldn’t start the song. Press Play in " + song.Provider + ".";
            }
            catch (Exception) { musicStatus.Text = "Couldn’t start the saved song in " + song.Provider + "."; }
            if (pausedPrevious) await RestorePreviousMusicAsync(controls, previous);
        }

        async Task StartSavedSpotifyAsync(MusicBookmark song, int request)
        {
            var tab = spotifyTabBridge == null ? null : spotifyTabBridge.CurrentTrack;
            if (incomingCall != null && incomingCall.Connected && tab != null
                && song.Matches(SpotifyMusicTrack(), MusicSource.FromAddress(tab.Url) ?? MusicSource.FromAddress("https://open.spotify.com/"))
                && (tab.Playing == true || await spotifyTabBridge.ControlAsync("resume", existingTabOnly: true) == "controlled"))
            {
                if (request == savedPlaybackRequest) savedPlayerSong = song;
                return;
            }
            var controls = new MediaSessions();
            var active = await controls.FindSessionAsync(state => IsNativeSpotify(state) && song.Matches(state));
            if (request != savedPlaybackRequest) return;
            if (active != null)
            {
                if (active.Playing) return;
                if (await controls.SetPlaybackConfirmedAsync(true, false))
                {
                    savedPlayerSong = song;
                    AttachSavedControls(controls, await controls.ReadAttachedAsync() ?? active,
                        MusicSourceFor(active) ?? MusicSource.FromAddress("https://open.spotify.com/"));
                    return;
                }
            }

            if (spotifyTabBridge == null) spotifyTabBridge = SpotifyTabBridge.Start();
            var result = await spotifyTabBridge.PlayAsync(song);
            if (request != savedPlaybackRequest) return;
            if (result == "closed" || (result == "disconnected" && !HasBrowserWindow()))
            {
                string destination = String.IsNullOrWhiteSpace(song.Artist) && !String.IsNullOrEmpty(song.TrackUrl)
                    ? song.TrackUrl : MusicSource.SearchUrl(MusicSource.Spotify, song.Title, song.Artist);
                WindowsDesktop.Open(destination);
                result = await spotifyTabBridge.PlayAsync(song, true);
                if (request != savedPlaybackRequest) return;
            }
            if (result == "playing" || result == "played")
            {
                savedPlayerSong = song;
                var current = await controls.FindSavedTrackAsync(song);
                for (int attempt = 0; (current == null || !current.Playing) && attempt < 4; attempt++)
                {
                    await Task.Delay(250);
                    if (request != savedPlaybackRequest) return;
                    current = await controls.FindSavedTrackAsync(song);
                }
                if (current != null && current.Playing && !current.Video)
                {
                    var source = MusicSource.FromAddress("https://open.spotify.com/");
                    if (track != null && track.Identity == current.Identity)
                    {
                        browserMusicIdentity = current.Identity;
                        browserMusic = source;
                    }
                    AttachSavedControls(controls, current, source);
                    RememberMusic(current, source);
                }
                return;
            }
            if (result == "disconnected")
                musicStatus.Text = "Enable or reload the MyDock Spotify Tab extension.";
            else if (result == "tab" || result == "closed")
                musicStatus.Text = "Keep one Spotify Web tab open to play saved songs.";
            else
                musicStatus.Text = "Spotify couldn’t play this saved song.";
        }

        static bool HasBrowserWindow()
        {
            var processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (WindowsDesktop.BrowserProcess(process.ProcessName) != null
                            && process.MainWindowHandle != IntPtr.Zero) return true;
                    }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
            return false;
        }

        async Task<bool> ConfirmStartedSongAsync(MusicBookmark song, MediaSessions controls, MediaState active)
        {
            if (!song.Matches(active)) return false;
            var source = MusicSourceFor(active);
            if (source == null && !active.Video && WindowsDesktop.BrowserProcess(active.SourceAppId) != null)
            {
                // A direct link was dispatched to this source. Windows may report the new song
                // before its browser tab exposes updated accessibility metadata.
                source = MusicSource.FromAddress(song.TrackUrl);
            }
            if (source == null)
            {
                if (!await MatchesMusicAsync(song, active)) return false;
                source = MusicSourceFor(active) ?? MusicSource.FromAddress(song.TrackUrl);
            }
            if (source == null || !song.Matches(active, source)
                || !await ResumeBookmarkedTrackAsync(controls, active, song)) return false;
            var confirmed = await controls.ReadAttachedAsync() ?? active;
            AttachSavedControls(controls, confirmed, source);
            if (track != null && track.Identity == confirmed.Identity && WindowsDesktop.BrowserProcess(track.SourceAppId) != null)
            {
                browserMusicIdentity = track.Identity;
                browserMusic = source;
            }
            return true;
        }

        MusicBookmark NeighborSavedSong(MusicBookmark current, int offset)
        {
            var order = savedPlayerOrder.Contains(current) ? savedPlayerOrder : musicHistory;
            int index = order.IndexOf(current);
            return index < 0 || index + offset < 0 || index + offset >= order.Count ? null : order[index + offset];
        }

        void AttachSavedControls(MediaSessions controls, MediaState state, MusicSource source)
        {
            if (source == null) return;
            savedControls = controls;
            savedSessionTrack = state;
            savedSessionSource = source;
        }
    }
}
