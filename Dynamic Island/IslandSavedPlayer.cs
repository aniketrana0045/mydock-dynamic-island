using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;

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
        SpotifyEmbeddedPlayer spotifyEmbeddedPlayer;
        MediaSessions nativeSpotifySessions;
        MediaState nativeSpotifyTrack;

        static bool IsNativeSpotify(MediaState state)
        {
            var source = state == null || state.Video ? null : MusicSource.FromApp(state.SourceAppId);
            return source != null && source.Name == MusicSource.Spotify;
        }

        static bool IsEmbeddedSourceApp(string id)
        {
            return String.Equals(id, "msedgewebview2", StringComparison.OrdinalIgnoreCase)
                || String.Equals(id, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsEmbeddedSpotifyTrack(MediaState state, SpotifyEmbeddedPlayer.PlayingTrack spotify)
        {
            return state != null && !state.Video && spotify != null
                && String.Equals((state.Title ?? "").Trim(), spotify.Title.Trim(), StringComparison.OrdinalIgnoreCase)
                && (String.IsNullOrWhiteSpace(state.Artist) || String.IsNullOrWhiteSpace(spotify.Artist)
                    || String.Equals(state.Artist.Trim(), spotify.Artist.Trim(), StringComparison.OrdinalIgnoreCase));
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
            var spotify = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            if (spotify == null)
            {
                var source = MusicSourceFor(track);
                var embeddedFallback = track != null && !track.Video && IsEmbeddedSourceApp(track.SourceAppId)
                    && source != null && source.Name == MusicSource.Spotify ? track : null;
                return embeddedFallback != null && (embeddedFallback.Playing || native == null || !native.Playing)
                    ? embeddedFallback : native;
            }
            if (spotify.Playing != true && native != null && native.Playing) return native;
            var matching = IsEmbeddedSpotifyTrack(track, spotify) ? track : null;
            var saved = musicHistory.FirstOrDefault(song =>
                String.Equals((song.Title ?? "").Trim(), spotify.Title.Trim(), StringComparison.OrdinalIgnoreCase)
                && String.Equals((song.Artist ?? "").Trim(), spotify.Artist.Trim(), StringComparison.OrdinalIgnoreCase));
            ImageSource cover = matching != null && matching.Artwork != null ? matching.Artwork
                : (!String.IsNullOrEmpty(spotify.ArtworkUrl) && spotify.ArtworkUrl == cachedSpotifyArtUrl ? cachedSpotifyArt
                : (saved == null ? null : saved.CoverImage));
            return new MediaState {
                Title = spotify.Title, Artist = spotify.Artist, SourceAppId = "msedgewebview2",
                Identity = matching == null ? spotify.Url : matching.Identity,
                Artwork = cover,
                Playing = spotify.Playing == true, CanPrevious = spotify.CanPrevious || (matching != null && matching.CanPrevious),
                CanNext = spotify.CanNext || (matching != null && matching.CanNext),
                CanSeek = spotify.CanSeek || (matching != null && CanSeekPlayer(matching)),
                Duration = spotify.Duration > 0 ? spotify.Duration : matching == null ? 0 : matching.Duration,
                Position = spotify.Duration > 0 ? spotify.Position : matching == null ? 0 : matching.Position,
                PositionSampledAt = spotify.SampledAt, PositionRate = 1
            };
        }

        bool IsSpotifyWebTrack(MediaState state, SpotifyEmbeddedPlayer.PlayingTrack spotify)
        {
            if (IsEmbeddedSpotifyTrack(state, spotify)) return true;
            var source = MusicSourceFor(state);
            return state != null && !state.Video && source != null && source.Name == MusicSource.Spotify
                && (IsEmbeddedSourceApp(state.SourceAppId) || state.Identity == browserMusicIdentity);
        }

        MediaState CallSpotifyTrack()
        {
            if (incomingCall == null || !incomingCall.Connected || !settings.Media) return null;
            if (IsNativeSpotify(track)) return track;
            var embedded = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            if (IsEmbeddedSpotifyTrack(track, embedded) || (track == null && embedded != null)) return SpotifyMusicTrack();
            return IsSpotifyWebTrack(track, embedded) ? track : null;
        }

        bool CanSeekPlayer(MediaState active)
        {
            var spotify = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            return active != null && active.Duration > 0 && (active.CanSeek
                || IsSpotifyWebTrack(active, spotify));
        }

        async Task SeekPlayerAsync(bool lyricsStyle, double seconds)
        {
            bool music = !lyricsStyle && UseSpotifyTransport;
            var active = music ? RegularPlayerTrack : track;
            if (testing || !CanSeekPlayer(active) || (music && continuingMusic)) return;
            seconds = Math.Max(0, Math.Min(active.Duration, seconds));
            var spotify = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            bool embeddedSession = IsEmbeddedSpotifyTrack(active, spotify) || IsEmbeddedSourceApp(active.SourceAppId);
            if (!music && !embeddedSession)
            {
                await MediaCommand("TryChangePlaybackPositionAsync", seconds);
                return;
            }
            try
            {
                if (embeddedSession && spotifyEmbeddedPlayer != null
                    && await spotifyEmbeddedPlayer.ControlAsync("seek", seconds) == "controlled") return;

                var controls = new MediaSessions();
                var confirmed = await controls.FindSessionAsync(state => state.Identity == active.Identity
                    && (!music || IsNativeSpotify(state) || IsEmbeddedSourceApp(state.SourceAppId)));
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
            var spotify = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            bool native = IsNativeSpotify(active);
            bool embedded = !native && (IsEmbeddedSpotifyTrack(active, spotify)
                || (active != null && IsEmbeddedSourceApp(active.SourceAppId)));
            bool duringCall = incomingCall != null && incomingCall.Connected;
            continuingMusic = true;
            musicStatus.Text = "";
            RenderMusicBookmark();
            try
            {
                if (embedded && spotifyEmbeddedPlayer != null
                    && await spotifyEmbeddedPlayer.ControlAsync(action) == "controlled") return;
                if (native)
                {
                    bool playback = action == "resume" || action == "pause";
                    bool play = action == "resume";
                    var controls = new MediaSessions();
                    var confirmed = await controls.FindSessionAsync(IsNativeSpotify);
                    if (confirmed != null)
                    {
                        bool accepted = playback
                            ? confirmed.Playing != play && await controls.SetPlaybackConfirmedAsync(play, false)
                            : await controls.ControlAsync(action == "previous" ? "TrySkipPreviousAsync" : "TrySkipNextAsync", 0);
                        if (accepted) return;
                    }
                    if (!playback || confirmed == null || confirmed.Playing != play)
                        musicStatus.Text = "Spotify couldn’t change playback.";
                    return;
                }
                if (duringCall && embedded)
                {
                    musicStatus.Text = "Spotify couldn’t change playback.";
                    return;
                }
                if (spotifyEmbeddedPlayer == null)
                {
                    musicStatus.Text = "Open the Music tab to sign in to Spotify.";
                    return;
                }
                spotifyEmbeddedPlayer.EnsureStarted();
                var result = await spotifyEmbeddedPlayer.ControlAsync(action);
                if (result != "controlled")
                {
                    if (!spotifyEmbeddedPlayer.IsLoggedIn)
                    {
                        SetSpotifyWebMode(true);
                        musicStatus.Text = "Log in to your Spotify account above to play music.";
                    }
                    else
                    {
                        musicStatus.Text = action == "resume" ? "Choose a song in Spotify above to start playback." : "Spotify couldn’t change playback.";
                    }
                }
            }
            catch (InvalidOperationException error) { musicStatus.Text = error.Message; }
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
            await StartSavedSpotifyAsync(song, request);
        }

        async Task StartSavedSpotifyAsync(MusicBookmark song, int request)
        {
            var embedded = spotifyEmbeddedPlayer == null ? null : spotifyEmbeddedPlayer.CurrentTrack;
            if (incomingCall != null && incomingCall.Connected && embedded != null
                && song.Matches(SpotifyMusicTrack(), MusicSource.FromAddress(embedded.Url) ?? MusicSource.FromAddress("https://open.spotify.com/"))
                && (embedded.Playing == true || await spotifyEmbeddedPlayer.ControlAsync("resume") == "controlled"))
            {
                if (request == savedPlaybackRequest) savedPlayerSong = song;
                return;
            }
            if (nativeSpotifyTrack != null || IsNativeSpotify(track) || spotifyEmbeddedPlayer == null || !spotifyEmbeddedPlayer.IsReady)
            {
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
            }

            if (spotifyEmbeddedPlayer == null)
            {
                musicStatus.Text = "Built-in Spotify player is unavailable.";
                return;
            }
            spotifyEmbeddedPlayer.EnsureStarted();
            if (spotifyEmbeddedPlayer.RuntimeMissing)
            {
                SetSpotifyWebMode(true);
                musicStatus.Text = spotifyEmbeddedPlayer.StatusError;
                return;
            }
            var result = await spotifyEmbeddedPlayer.PlayAsync(song);
            if (request != savedPlaybackRequest) return;
            if (result != null && (result.Status == "playing" || result.Status == "clicked"))
            {
                savedPlayerSong = song;
                if (!String.IsNullOrEmpty(result.TrackUrl) && song.TrackUrl != result.TrackUrl)
                {
                    song.TrackUrl = result.TrackUrl;
                    PersistMusicHistory();
                }
                return;
            }
            if (!spotifyEmbeddedPlayer.IsLoggedIn)
            {
                SetSpotifyWebMode(true);
                spotifyEmbeddedPlayer.OpenLogin();
                musicStatus.Text = "Log in to your Spotify account to play songs here.";
            }
            else
            {
                SetSpotifyWebMode(true);
                musicStatus.Text = "Press Play in Spotify above if playback did not start automatically.";
            }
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
