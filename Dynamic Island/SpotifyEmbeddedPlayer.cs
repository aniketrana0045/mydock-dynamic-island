using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DockIsland
{
    sealed class SpotifyEmbeddedPlayer : IDisposable
    {
        internal sealed class PlayingTrack
        {
            public string Title { get; set; }
            public string Artist { get; set; }
            public string Url { get; set; }
            public string ArtworkUrl { get; set; }
            public bool? Playing { get; set; }
            public bool LoggedIn { get; set; }
            public bool CanPrevious { get; set; }
            public bool CanNext { get; set; }
            public bool CanSeek { get; set; }
            public bool CanGoBack { get; set; }
            public double Position { get; set; }
            public double Duration { get; set; }
            internal long SampledAt;
        }

        sealed class PendingPlay
        {
            public string Id;
            public string TargetUrl;
            public string Title;
            public string Artist;
            public TaskCompletionSource<string> Completion;
            public DateTime Deadline;
        }

        internal sealed class PlayResult
        {
            public string Status;
            public string TrackUrl;
        }

        const string SpotifyHomeUrl = "https://open.spotify.com/";
        const string SpotifyLoginUrl = "https://accounts.spotify.com/login?continue=https%3A%2F%2Fopen.spotify.com%2F";
        const string BrowserArgs = "--renderer-process-limit=1 --process-per-site --num-raster-threads=1 --js-flags=--max-old-space-size=128 --disk-cache-size=33554432 --autoplay-policy=no-user-gesture-required --disable-features=msSmartScreenProtection,BackForwardCache,Translate";
        const double SpotifyZoom = 0.80;

        static readonly string ProfileDirectory = Path.Combine(
            Path.GetDirectoryName(IslandSettings.FilePath), "SpotifyProfile");

        readonly Dispatcher ui;
        readonly DispatcherTimer idleSuspendTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        readonly DispatcherTimer idleUnloadTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        readonly Dictionary<string, TaskCompletionSource<string>> pendingScripts = new Dictionary<string, TaskCompletionSource<string>>();
        readonly List<PendingPlay> pendingPlays = new List<PendingPlay>();
        readonly List<SpotifyPopupWindow> popups = new List<SpotifyPopupWindow>();

        SpotifyHostWindow hostWindow;
        ICoreWebView2Environment environment;
        ICoreWebView2Controller controller;
        ICoreWebView2 webView;
        PlayingTrack currentTrack;
        DateTime lastReportedAt = DateTime.MinValue;
        bool initializing, initialized, disposed, loggedIn, canGoBack, hostVisible, isSuspended;
        uint suspendGeneration;
        string currentUrl = SpotifyHomeUrl;
        EventRegistrationToken navCompletedToken, sourceChangedToken, messageToken, newWindowToken, processFailedToken;
        uint browserProcessId;

        public bool RuntimeMissing { get; private set; }
        public string StatusError { get; private set; }
        public bool IsReady { get { return initialized && webView != null && !disposed; } }
        public bool IsLoggedIn { get { return loggedIn; } }
        public bool CanGoBack { get { return canGoBack; } }
        public string CurrentUrl { get { return currentUrl; } }
        public IntPtr HostHandle { get { return hostWindow == null ? IntPtr.Zero : hostWindow.Handle; } }

        public PlayingTrack CurrentTrack
        {
            get
            {
                if (currentTrack == null || DateTime.UtcNow - lastReportedAt > TimeSpan.FromSeconds(15))
                    return null;
                return currentTrack;
            }
        }

        public event Action StateChanged;
        public event Action FocusLostOutside;

        public SpotifyEmbeddedPlayer(Dispatcher dispatcher)
        {
            ui = dispatcher;
            idleSuspendTimer.Tick += delegate { idleSuspendTimer.Stop(); TrySuspendIfIdle(); };
            idleUnloadTimer.Tick += delegate { idleUnloadTimer.Stop(); UnloadIdleWebView(); };
        }

        public static string ProfilePathExists()
        {
            return Directory.Exists(ProfileDirectory) ? ProfileDirectory : null;
        }

        public void EnsureStarted()
        {
            if (disposed || initialized || initializing || RuntimeMissing) return;
            initializing = true;
            StatusError = null;
            try
            {
                string dllPath = FindEmbeddedWebViewDll();
                if (dllPath == null)
                {
                    RuntimeMissing = true;
                    StatusError = "Microsoft Edge WebView2 Runtime is required to run Spotify inside Dynamic Island.";
                    initializing = false;
                    NotifyStateChanged();
                    return;
                }
                IntPtr module = LoadLibrary(dllPath);
                if (module == IntPtr.Zero)
                {
                    StatusError = "Could not load Microsoft Edge WebView2.";
                    initializing = false;
                    NotifyStateChanged();
                    return;
                }
                IntPtr proc = GetProcAddress(module, "CreateWebViewEnvironmentWithOptionsInternal");
                if (proc == IntPtr.Zero)
                {
                    StatusError = "Installed WebView2 runtime is incompatible.";
                    initializing = false;
                    NotifyStateChanged();
                    return;
                }

                if (hostWindow == null)
                {
                    hostWindow = new SpotifyHostWindow(this);
                    hostWindow.EnsureHandle();
                }
                Directory.CreateDirectory(ProfileDirectory);
                if (environment != null)
                {
                    environment.CreateCoreWebView2Controller(hostWindow.Handle, new ControllerCreatedHandler(this));
                    return;
                }
                var create = (CreateWebViewEnvironmentDelegate)Marshal.GetDelegateForFunctionPointer(
                    proc, typeof(CreateWebViewEnvironmentDelegate));
                var handler = new EnvironmentCreatedHandler(this);
                string version = FileVersionInfo.GetVersionInfo(dllPath).ProductVersion ?? "";
                IntPtr optionsPtr = Marshal.GetComInterfaceForObject(new EnvOptions(BrowserArgs, version), typeof(ICoreWebView2EnvironmentOptions));
                int hr;
                try { hr = create(true, 0, ProfileDirectory, optionsPtr, handler); }
                finally { if (optionsPtr != IntPtr.Zero) Marshal.Release(optionsPtr); }
                if (hr < 0)
                {
                    StatusError = "Could not start embedded Spotify browser (0x" + hr.ToString("X8") + ").";
                    initializing = false;
                    NotifyStateChanged();
                }
            }
            catch (Exception ex)
            {
                StatusError = ex.GetBaseException().Message;
                initializing = false;
                NotifyStateChanged();
            }
        }

        internal void OnEnvironmentCreated(int errorCode, ICoreWebView2Environment env)
        {
            if (disposed) return;
            if (errorCode < 0 || env == null)
            {
                initializing = false;
                StatusError = "Could not initialize WebView2 environment (0x" + errorCode.ToString("X8") + ").";
                NotifyStateChanged();
                return;
            }
            environment = env;
            env.CreateCoreWebView2Controller(hostWindow.Handle, new ControllerCreatedHandler(this));
        }

        internal void OnControllerCreated(int errorCode, ICoreWebView2Controller ctrl)
        {
            if (disposed)
            {
                if (ctrl != null) ctrl.Close();
                return;
            }
            initializing = false;
            if (errorCode < 0 || ctrl == null)
            {
                StatusError = "Could not create Spotify view (0x" + errorCode.ToString("X8") + ").";
                NotifyStateChanged();
                return;
            }
            controller = ctrl;
            var ctrl2 = ctrl as ICoreWebView2Controller2;
            if (ctrl2 != null)
                ctrl2.set_DefaultBackgroundColor(new WebViewColor { A = 255, R = 0, G = 0, B = 0 });
            webView = ctrl.get_CoreWebView2();
            ConfigureWebView(webView);
            webView.add_NavigationCompleted(new NavigationCompletedHandler(this), out navCompletedToken);
            webView.add_SourceChanged(new SourceChangedHandler(this), out sourceChangedToken);
            webView.add_WebMessageReceived(new WebMessageReceivedHandler(this), out messageToken);
            webView.add_NewWindowRequested(new NewWindowRequestedHandler(this), out newWindowToken);
            webView.add_ProcessFailed(new ProcessFailedHandler(this), out processFailedToken);
            webView.AddScriptToExecuteOnDocumentCreated(PageObserverScript, null);
            try { browserProcessId = webView.get_BrowserProcessId(); }
            catch (Exception) { browserProcessId = 0; }
            initialized = true;
            ctrl.set_IsVisible(0);
            UpdateControllerBounds();
            webView.Navigate(SpotifyHomeUrl);
            NotifyStateChanged();
        }

        static void ConfigureWebView(ICoreWebView2 view)
        {
            try
            {
                var settings = view.get_Settings();
                settings.set_AreDefaultScriptDialogsEnabled(1);
                settings.set_IsStatusBarEnabled(0);
                settings.set_AreDevToolsEnabled(0);
                settings.set_IsZoomControlEnabled(0);
                settings.set_IsBuiltInErrorPageEnabled(1);
                var settings3 = settings as ICoreWebView2Settings3;
                if (settings3 != null) settings3.set_AreBrowserAcceleratorKeysEnabled(1);
            }
            catch (Exception) { }
        }

        internal void OnNavigationCompleted(ICoreWebView2 sender, ICoreWebView2NavigationCompletedEventArgs args)
        {
            if (disposed) return;
            try
            {
                currentUrl = sender.get_Source() ?? currentUrl;
                canGoBack = sender.get_CanGoBack() != 0;
            }
            catch (Exception) { }
            if (args != null && args.get_IsSuccess() == 0)
            {
                int err = args.get_WebErrorStatus();
                // Ignore benign canceled navigations (error 15 = OperationAborted / ConnectionAborted).
                if (err != 15 && err != 14)
                    StatusError = "Spotify page could not load cleanly (error " + err + ").";
            }
            else if (!RuntimeMissing)
            {
                StatusError = null;
            }
            ProcessPendingPlays();
            NotifyStateChanged();
        }

        internal void OnSourceChanged(ICoreWebView2 sender)
        {
            if (disposed) return;
            try
            {
                currentUrl = sender.get_Source() ?? currentUrl;
                canGoBack = sender.get_CanGoBack() != 0;
            }
            catch (Exception) { }
            NotifyStateChanged();
        }

        internal void OnProcessFailed()
        {
            if (disposed) return;
            ResetControllerOnly();
            StatusError = "Spotify player restarted after a browser process interruption.";
            EnsureStarted();
        }

        internal void OnWebMessage(string json)
        {
            if (disposed || String.IsNullOrWhiteSpace(json)) return;
            try
            {
                var payload = serializer.Deserialize<Dictionary<string, object>>(json);
                if (payload == null) return;
                object typeObj;
                string type = payload.TryGetValue("type", out typeObj) ? Convert.ToString(typeObj) : "";
                if (type == "state")
                {
                    ApplyTrackState(payload);
                    ProcessPendingPlays();
                }
                else if (type == "commandResult")
                {
                    object idObj, resultObj;
                    string id = payload.TryGetValue("id", out idObj) ? Convert.ToString(idObj) : "";
                    string result = payload.TryGetValue("result", out resultObj) ? Convert.ToString(resultObj) : "";
                    TaskCompletionSource<string> tcs;
                    if (pendingScripts.TryGetValue(id, out tcs))
                    {
                        pendingScripts.Remove(id);
                        tcs.TrySetResult(result);
                    }
                }
            }
            catch (Exception) { }
        }

        void ApplyTrackState(Dictionary<string, object> payload)
        {
            object val;
            loggedIn = payload.TryGetValue("loggedIn", out val) && val is bool && (bool)val;
            string title = payload.TryGetValue("title", out val) ? val as string : null;
            string artist = payload.TryGetValue("artist", out val) ? val as string : null;
            lastReportedAt = DateTime.UtcNow;
            if (String.IsNullOrWhiteSpace(title))
            {
                currentTrack = null;
                NotifyStateChanged();
                return;
            }
            string url = payload.TryGetValue("url", out val) ? val as string : "";
            var source = MusicSource.FromAddress(url);
            string artworkUrl = payload.TryGetValue("artworkUrl", out val) ? val as string : "";
            bool? playing = null;
            if (payload.TryGetValue("playing", out val) && val is bool) playing = (bool)val;
            currentTrack = new PlayingTrack {
                Title = title.Trim(),
                Artist = (artist ?? "").Trim(),
                Url = source != null && source.Name == MusicSource.Spotify ? source.TrackUrl : "",
                ArtworkUrl = artworkUrl ?? "",
                Playing = playing,
                LoggedIn = loggedIn,
                CanPrevious = payload.TryGetValue("canPrevious", out val) && val is bool && (bool)val,
                CanNext = payload.TryGetValue("canNext", out val) && val is bool && (bool)val,
                CanSeek = payload.TryGetValue("canSeek", out val) && val is bool && (bool)val,
                CanGoBack = canGoBack,
                Position = ReadDouble(payload, "position"),
                Duration = ReadDouble(payload, "duration"),
                SampledAt = Stopwatch.GetTimestamp()
            };
            if (playing == true)
            {
                idleSuspendTimer.Stop();
                idleUnloadTimer.Stop();
                suspendGeneration++;
                isSuspended = false;
            }
            else if (!hostVisible && popups.Count == 0)
                ScheduleIdleTimersIfEligible();
            NotifyStateChanged();
        }

        static double ReadDouble(Dictionary<string, object> payload, string key)
        {
            object val;
            if (!payload.TryGetValue(key, out val) || val == null) return 0;
            try { return Math.Max(0, Convert.ToDouble(val, System.Globalization.CultureInfo.InvariantCulture)); }
            catch (Exception) { return 0; }
        }

        internal void OnNewWindowRequested(ICoreWebView2 sender, ICoreWebView2NewWindowRequestedEventArgs args)
        {
            if (disposed || environment == null || args == null) return;
            WakeForInteraction();
            string uri = args.get_uri() ?? "";
            // Keep open.spotify.com links inside our embedded player, and open OAuth popups (Google/Apple/Facebook) in a popup WebView2 sharing our profile.
            if (uri.StartsWith("https://open.spotify.com/", StringComparison.OrdinalIgnoreCase))
            {
                args.set_Handled(1);
                webView.Navigate(uri);
                return;
            }
            var deferral = args.GetDeferral();
            var popup = new SpotifyPopupWindow(this, environment, args, deferral);
            popups.Add(popup);
            popup.Closed += delegate {
                popups.Remove(popup);
                ScheduleIdleTimersIfEligible();
            };
            popup.Show();
        }

        public void DockTo(FrameworkElement slot, Window owner)
        {
            if (disposed) return;
            if (slot == null || !slot.IsVisible || slot.ActualWidth < 32 || slot.ActualHeight < 32
                || owner == null || !owner.IsVisible)
            {
                HideHost();
                return;
            }
            WakeForInteraction();
            if (!initialized && !initializing && !RuntimeMissing) EnsureStarted();
            if (!IsReady || controller == null || hostWindow == null)
            {
                HideHost();
                return;
            }
            hostVisible = true;
            if (hostWindow.Owner != owner)
                hostWindow.Owner = owner;
            var dpi = VisualTreeHelper.GetDpi(slot);
            var topLeft = slot.PointToScreen(new Point(0, 0));
            double leftDip = topLeft.X / dpi.DpiScaleX + 1;
            double topDip = topLeft.Y / dpi.DpiScaleY + 1;
            double widthDip = Math.Max(30, slot.ActualWidth - 2);
            double heightDip = Math.Max(30, slot.ActualHeight - 2);
            bool changed = Math.Abs(hostWindow.Left - leftDip) > .5 || Math.Abs(hostWindow.Top - topDip) > .5
                || Math.Abs(hostWindow.Width - widthDip) > .5 || Math.Abs(hostWindow.Height - heightDip) > .5;
            if (changed)
            {
                hostWindow.Left = leftDip;
                hostWindow.Top = topDip;
                hostWindow.Width = widthDip;
                hostWindow.Height = heightDip;
            }
            if (hostWindow.Handle != IntPtr.Zero && IsWindowVisible(hostWindow.Handle) && !hostWindow.IsVisible)
                hostWindow.Hide();
            if (!hostWindow.IsVisible)
                hostWindow.Show();
            if (hostWindow.Handle != IntPtr.Zero && !IsWindowVisible(hostWindow.Handle))
                ShowWindow(hostWindow.Handle, 8);
            IntPtr ownerHandle = new WindowInteropHelper(owner).Handle;
            if (hostWindow.Handle != IntPtr.Zero && (ownerHandle == IntPtr.Zero || !IsWindowAbove(hostWindow.Handle, ownerHandle)))
            {
                WindowsDesktop.RaiseIsland(hostWindow.Handle);
                foreach (var popup in popups)
                {
                    if (popup.Handle != IntPtr.Zero && IsWindowVisible(popup.Handle))
                        WindowsDesktop.RaiseIsland(popup.Handle);
                }
            }
            controller.set_IsVisible(1);
            UpdateControllerBounds();
            if (changed)
            {
                try { controller.NotifyParentWindowPositionChanged(); }
                catch (Exception) { }
            }
        }

        public void HideHost()
        {
            hostVisible = false;
            if (controller != null)
            {
                try { controller.set_IsVisible(0); }
                catch (Exception) { }
            }
            if (hostWindow != null)
            {
                try
                {
                    if (hostWindow.IsVisible || hostWindow.Visibility == Visibility.Visible)
                        hostWindow.Hide();
                }
                catch (Exception) { }
                if (hostWindow.Handle != IntPtr.Zero && IsWindowVisible(hostWindow.Handle))
                    ShowWindow(hostWindow.Handle, 0);
            }
            ScheduleIdleTimersIfEligible();
        }

        internal void UpdateControllerBounds()
        {
            if (controller == null || hostWindow == null || hostWindow.Handle == IntPtr.Zero) return;
            var dpi = VisualTreeHelper.GetDpi(hostWindow);
            int width = Math.Max(1, (int)Math.Round(hostWindow.Width * dpi.DpiScaleX));
            int height = Math.Max(1, (int)Math.Round(hostWindow.Height * dpi.DpiScaleY));
            controller.SetBoundsAndZoomFactor(new WebViewRect { left = 0, top = 0, right = width, bottom = height }, SpotifyZoom);
        }

        static bool OwnsWindowOrChild(IntPtr window, IntPtr root)
        {
            return root != IntPtr.Zero && (window == root || IsChild(root, window) || GetAncestor(window, 2) == root);
        }

        static bool IsWindowAbove(IntPtr target, IntPtr reference)
        {
            if (target == IntPtr.Zero || reference == IntPtr.Zero || target == reference) return false;
            IntPtr current = reference;
            for (int step = 0; step < 200 && current != IntPtr.Zero; step++)
            {
                current = GetWindow(current, 3);
                if (current == target) return true;
            }
            return false;
        }

        public bool ContainsFocus()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (hostWindow != null && OwnsWindowOrChild(fg, hostWindow.Handle))
                return true;
            foreach (var popup in popups)
            {
                if (OwnsWindowOrChild(fg, popup.Handle))
                    return true;
            }
            if (browserProcessId != 0 && (popups.Count > 0 || (hostWindow != null && hostWindow.Handle != IntPtr.Zero && IsWindowVisible(hostWindow.Handle))))
            {
                uint fgPid;
                GetWindowThreadProcessId(fg, out fgPid);
                if (fgPid == browserProcessId) return true;
            }
            return false;
        }

        internal void NotifyHostDeactivated()
        {
            ui.BeginInvoke(new Action(() => {
                if (!disposed && !ContainsFocus() && FocusLostOutside != null)
                    FocusLostOutside();
            }), DispatcherPriority.Input);
        }

        public void NavigateHome()
        {
            WakeForInteraction();
            EnsureStarted();
            if (webView != null) webView.Navigate(SpotifyHomeUrl);
        }

        public void OpenTrack(MusicBookmark song)
        {
            WakeForInteraction();
            EnsureStarted();
            if (song == null || webView == null) return;
            var source = MusicSource.FromAddress(song.TrackUrl);
            string targetUrl = source != null && source.Name == MusicSource.Spotify && source.TrackUrl.Length > 0
                ? source.TrackUrl : MusicSource.SearchUrl(MusicSource.Spotify, song.Title, song.Artist);
            if (currentUrl.StartsWith(SpotifyHomeUrl, StringComparison.OrdinalIgnoreCase))
            {
                Uri uri;
                if (Uri.TryCreate(targetUrl, UriKind.Absolute, out uri))
                {
                    webView.ExecuteScript("try{window.__myDockNavigate(" + serializer.Serialize(uri.PathAndQuery) + ");}catch{}", null);
                    return;
                }
            }
            webView.Navigate(targetUrl);
        }

        public void OpenLogin()
        {
            WakeForInteraction();
            EnsureStarted();
            if (webView != null) webView.Navigate(SpotifyLoginUrl);
        }

        public void GoBack()
        {
            if (webView != null && canGoBack)
            {
                WakeForInteraction();
                webView.GoBack();
            }
        }

        public void Reload()
        {
            WakeForInteraction();
            EnsureStarted();
            if (webView != null) webView.Reload();
        }

        public void SignOut()
        {
            WakeForInteraction();
            if (webView == null) return;
            try
            {
                var view2 = webView as ICoreWebView2_2;
                if (view2 != null) view2.get_CookieManager().DeleteAllCookies();
                webView.ExecuteScript("try{localStorage.clear();sessionStorage.clear();}catch{}", null);
                loggedIn = false;
                currentTrack = null;
                webView.Navigate(SpotifyHomeUrl);
                NotifyStateChanged();
            }
            catch (Exception) { }
        }

        public async Task<string> ControlAsync(string action, double? position = null)
        {
            WakeForInteraction();
            bool cold = !initialized;
            EnsureStarted();
            if (!await WaitForReadyAsync(cold ? 8500 : 6000)) return "unavailable";
            WakeForInteraction();
            string id = Guid.NewGuid().ToString("N");
            var payload = serializer.Serialize(new {
                id = id,
                type = "control",
                action = action,
                position = position ?? 0
            });
            return await InvokePageCommandAsync(id, "window.__myDockRunCommand(" + payload + ");", 4500);
        }

        public async Task<PlayResult> PlayAsync(MusicBookmark song)
        {
            WakeForInteraction();
            bool cold = !initialized;
            EnsureStarted();
            if (!await WaitForReadyAsync(cold ? 8500 : 5000)) return new PlayResult { Status = "unavailable" };
            WakeForInteraction();
            var source = MusicSource.FromAddress(song.TrackUrl);
            string targetUrl = source != null && source.Name == MusicSource.Spotify && source.TrackUrl.Length > 0
                ? source.TrackUrl : MusicSource.SearchUrl(MusicSource.Spotify, song.Title, song.Artist);

            string id = Guid.NewGuid().ToString("N");
            var rawImmediate = await InvokePageCommandAsync(id, "window.__myDockRunCommand(" + serializer.Serialize(new {
                id = id,
                type = "playSaved",
                url = source != null ? source.TrackUrl : "",
                title = song.Title,
                artist = song.Artist,
                observe = true
            }) + ");", 4200);
            var immediate = ParsePlayResult(rawImmediate);
            if (immediate.Status == "playing" || immediate.Status == "clicked")
                return immediate;

            var pending = new PendingPlay {
                Id = Guid.NewGuid().ToString("N"),
                TargetUrl = targetUrl,
                Title = song.Title,
                Artist = song.Artist,
                Completion = new TaskCompletionSource<string>(),
                Deadline = DateTime.UtcNow.AddSeconds(7)
            };
            pendingPlays.Add(pending);
            if (!String.IsNullOrEmpty(targetUrl) && !SameSpotifyPath(currentUrl, targetUrl))
                webView.Navigate(targetUrl);
            else
                ProcessPendingPlays();

            if (await Task.WhenAny(pending.Completion.Task, Task.Delay(7200)) == pending.Completion.Task)
                return ParsePlayResult(await pending.Completion.Task);
            pendingPlays.Remove(pending);
            return new PlayResult { Status = "unavailable" };
        }

        PlayResult ParsePlayResult(string raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return new PlayResult { Status = "unavailable" };
            if (raw.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    var map = serializer.Deserialize<Dictionary<string, object>>(raw);
                    object stObj, urlObj;
                    string status = map != null && map.TryGetValue("status", out stObj) ? Convert.ToString(stObj) : "unavailable";
                    string url = map != null && map.TryGetValue("url", out urlObj) ? Convert.ToString(urlObj) : "";
                    var src = MusicSource.FromAddress(url);
                    return new PlayResult {
                        Status = status,
                        TrackUrl = src != null && src.Name == MusicSource.Spotify ? src.TrackUrl : ""
                    };
                }
                catch (Exception) { }
            }
            return new PlayResult { Status = raw };
        }

        async void ProcessPendingPlays()
        {
            if (disposed || webView == null || pendingPlays.Count == 0) return;
            var active = pendingPlays.ToArray();
            foreach (var item in active)
            {
                while (!disposed && webView != null && pendingPlays.Contains(item) && DateTime.UtcNow < item.Deadline)
                {
                    string id = Guid.NewGuid().ToString("N");
                    string raw = await InvokePageCommandAsync(id, "window.__myDockRunCommand(" + serializer.Serialize(new {
                        id = id,
                        type = "playSaved",
                        url = item.TargetUrl,
                        title = item.Title,
                        artist = item.Artist,
                        observe = false
                    }) + ");", 1200);
                    var parsed = ParsePlayResult(raw);
                    if (parsed.Status == "playing" || parsed.Status == "clicked")
                    {
                        pendingPlays.Remove(item);
                        item.Completion.TrySetResult(raw);
                        break;
                    }
                    await Task.Delay(100);
                }
                if (pendingPlays.Contains(item) && DateTime.UtcNow >= item.Deadline)
                {
                    pendingPlays.Remove(item);
                    item.Completion.TrySetResult("unavailable");
                }
            }
        }

        async Task<bool> WaitForReadyAsync(int timeoutMs)
        {
            var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!disposed && !IsReady && !RuntimeMissing && DateTime.UtcNow < end)
                await Task.Delay(100);
            return IsReady;
        }

        async Task<string> InvokePageCommandAsync(string id, string script, int timeoutMs)
        {
            if (!IsReady) return "unavailable";
            var tcs = new TaskCompletionSource<string>();
            pendingScripts[id] = tcs;
            try
            {
                webView.ExecuteScript(script, null);
                if (await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs)) == tcs.Task)
                    return await tcs.Task;
                return "unavailable";
            }
            catch (Exception) { return "unavailable"; }
            finally { pendingScripts.Remove(id); }
        }

        internal static bool SameSpotifyPath(string leftUrl, string rightUrl)
        {
            Uri a, b;
            if (!Uri.TryCreate(leftUrl, UriKind.Absolute, out a) || !Uri.TryCreate(rightUrl, UriKind.Absolute, out b))
                return false;
            if (!String.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)) return false;
            Func<string, string> clean = p => System.Text.RegularExpressions.Regex.Replace(
                Uri.UnescapeDataString(p), @"^/intl-[\w-]+(?=/)", "").TrimEnd('/');
            return String.Equals(clean(a.AbsolutePath), clean(b.AbsolutePath), StringComparison.OrdinalIgnoreCase);
        }

        void NotifyStateChanged()
        {
            if (StateChanged != null) StateChanged();
        }

        bool IsSpotifyPlaying()
        {
            var track = CurrentTrack;
            return track != null && track.Playing == true;
        }

        void WakeForInteraction()
        {
            if (disposed) return;
            idleSuspendTimer.Stop();
            idleUnloadTimer.Stop();
            suspendGeneration++;
            ResumeIfSuspended();
        }

        void ResumeIfSuspended()
        {
            var view3 = webView as ICoreWebView2_3;
            if (view3 != null && isSuspended)
            {
                try { view3.Resume(); }
                catch (Exception) { }
            }
            isSuspended = false;
            if (controller != null)
            {
                try { controller.set_IsVisible(1); }
                catch (Exception) { }
            }
        }

        void ScheduleIdleTimersIfEligible()
        {
            if (disposed || !initialized || hostVisible || popups.Count > 0 || IsSpotifyPlaying())
                return;
            if (!isSuspended && !idleSuspendTimer.IsEnabled)
                idleSuspendTimer.Start();
            if (!idleUnloadTimer.IsEnabled)
                idleUnloadTimer.Start();
        }

        void TrySuspendIfIdle()
        {
            if (disposed || !initialized || hostVisible || popups.Count > 0 || IsSpotifyPlaying() || isSuspended)
                return;
            var view3 = webView as ICoreWebView2_3;
            if (view3 == null || controller == null) return;
            try { controller.set_IsVisible(0); }
            catch (Exception) { }
            uint generation = suspendGeneration;
            try { view3.TrySuspend(new TrySuspendCompletedHandler(this, generation)); }
            catch (Exception) { }
        }

        internal void OnTrySuspendCompleted(uint generation, int errorCode, int isSuccessful)
        {
            if (disposed) return;
            ui.BeginInvoke(new Action(() => {
                if (disposed || webView == null) return;
                if (generation != suspendGeneration || hostVisible || popups.Count > 0 || IsSpotifyPlaying())
                {
                    if (errorCode >= 0 && isSuccessful != 0)
                    {
                        var view3 = webView as ICoreWebView2_3;
                        if (view3 != null)
                        {
                            try { view3.Resume(); }
                            catch (Exception) { }
                        }
                    }
                    isSuspended = false;
                    return;
                }
                if (errorCode >= 0 && isSuccessful != 0)
                {
                    isSuspended = true;
                    uint pid = browserProcessId;
                    if (pid != 0)
                    {
                        Task.Run(async () => {
                            WindowsDesktop.TrimProcessTree(pid);
                            WindowsDesktop.TrimCurrentWorkingSet();
                            await Task.Delay(1200);
                            if (!disposed && isSuspended && generation == suspendGeneration)
                            {
                                WindowsDesktop.TrimProcessTree(pid);
                                WindowsDesktop.TrimCurrentWorkingSet();
                            }
                        });
                    }
                    else
                        WindowsDesktop.TrimCurrentWorkingSet();
                    if (!idleUnloadTimer.IsEnabled)
                        idleUnloadTimer.Start();
                }
            }), DispatcherPriority.Background);
        }

        void UnloadIdleWebView()
        {
            if (disposed || !initialized || hostVisible || popups.Count > 0 || IsSpotifyPlaying())
                return;
            idleSuspendTimer.Stop();
            idleUnloadTimer.Stop();
            suspendGeneration++;
            ResetControllerOnly();
            environment = null;
            currentTrack = null;
            loggedIn = false;
            canGoBack = false;
            if (hostWindow != null)
            {
                try { hostWindow.Close(); }
                catch (Exception) { }
                hostWindow = null;
            }
            GC.Collect(1, GCCollectionMode.Optimized);
            WindowsDesktop.TrimCurrentWorkingSet();
            NotifyStateChanged();
        }

        void ResetControllerOnly()
        {
            if (controller != null)
            {
                try { controller.Close(); }
                catch (Exception) { }
                controller = null;
            }
            webView = null;
            initialized = false;
            isSuspended = false;
            hostVisible = false;
            browserProcessId = 0;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            idleSuspendTimer.Stop();
            idleUnloadTimer.Stop();
            foreach (var popup in popups.ToArray())
            {
                try { popup.Close(); }
                catch (Exception) { }
            }
            popups.Clear();
            ResetControllerOnly();
            environment = null;
            if (hostWindow != null)
            {
                try { hostWindow.Close(); }
                catch (Exception) { }
                hostWindow = null;
            }
        }

        internal static string FindEmbeddedWebViewDll()
        {
            string arch = IntPtr.Size == 8 ? "x64" : "x86";
            string[] clientGuids = {
                "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}", // WebView2 Evergreen Runtime
                "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}", // Edge Stable
                "{2CD8A007-E189-409D-A2C8-9AF4EF3C72AA}", // Edge Beta
                "{0D50BFEC-CD6A-4F9A-964C-C7416E3ACB10}"  // Edge Dev
            };
            var roots = new[] {
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry32),
                Tuple.Create(RegistryHive.LocalMachine, RegistryView.Registry64),
                Tuple.Create(RegistryHive.CurrentUser, RegistryView.Default)
            };
            foreach (string guid in clientGuids)
            {
                foreach (var root in roots)
                {
                    try
                    {
                        using (var baseKey = RegistryKey.OpenBaseKey(root.Item1, root.Item2))
                        using (var key = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients\" + guid))
                        {
                            if (key == null) continue;
                            string loc = key.GetValue("location") as string;
                            string pv = key.GetValue("pv") as string;
                            if (String.IsNullOrWhiteSpace(loc) || String.IsNullOrWhiteSpace(pv)) continue;
                            string candidate = Path.Combine(loc, pv, "EBWebView", arch, "EmbeddedBrowserWebView.dll");
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                    catch (Exception) { }
                }
            }
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string appRoot = Path.Combine(pf86, "Microsoft", "EdgeWebView", "Application");
            if (Directory.Exists(appRoot))
            {
                foreach (string dir in Directory.EnumerateDirectories(appRoot).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    string candidate = Path.Combine(dir, "EBWebView", arch, "EmbeddedBrowserWebView.dll");
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        const string PageObserverScript = @"
(() => {
  if (location.origin !== 'https://open.spotify.com' || window.__myDockEmbedded) return;
  window.__myDockEmbedded = true;

  const session = navigator.mediaSession;
  let seekToHandler = null;
  if (session && typeof session.setActionHandler === 'function') {
    const origSetAction = session.setActionHandler;
    session.setActionHandler = function (action, handler) {
      const res = origSetAction.call(this, action, handler);
      if (this === session && action === 'seekto') seekToHandler = handler;
      return res;
    };
  }

  function norm(v) {
    return String(v || '').normalize('NFKC').trim().replace(/\s+/g, ' ').toLocaleLowerCase();
  }
  function artistMatches(a, b) {
    const x = norm(a), y = norm(b);
    return !!y && (x === y || x.split(/\s*,\s*/)[0] === y.split(/\s*,\s*/)[0]);
  }
  function trackPath(link) {
    try {
      const u = new URL(link, location.href);
      if (u.origin !== 'https://open.spotify.com') return '';
      const hl = u.searchParams.get('highlight');
      if (hl && /^spotify:track:([A-Za-z0-9]+)$/i.test(hl)) return '/track/' + RegExp.$1;
      const clean = u.pathname.replace(/^\/intl-[\w-]+(?=\/track\/)/, '').replace(/\/$/, '');
      return /^\/track\/[A-Za-z0-9]+$/.test(clean) ? clean : '';
    } catch { return ''; }
  }
  let rememberedTrack = null;
  function rememberPlayed(path, title, artist) {
    if (path && title) rememberedTrack = { path, title: norm(title), artist: norm(artist || '') };
  }
  window.__myDockNavigate = function (path) {
    if (!path || location.origin !== 'https://open.spotify.com') return false;
    history.pushState({}, '', path);
    dispatchEvent(new PopStateEvent('popstate', { state: history.state }));
    return true;
  };
  function transport(action) {
    const s = action === 'previous' ? 'skip-back' : action === 'next' ? 'skip-forward' : 'playpause';
    const b = document.querySelector('[data-testid=""control-button-' + s + '""]');
    return b && !b.disabled && b.getAttribute('aria-disabled') !== 'true' ? b : null;
  }
  function isPlaying(btn) {
    const label = btn?.getAttribute('aria-label') || btn?.getAttribute('title') || '';
    if (/^pause\b/i.test(label)) return true;
    if (/^play\b/i.test(label)) return false;
    if (btn?.querySelector('[data-testid=""pause-icon""]')) return true;
    if (btn?.querySelector('[data-testid=""play-icon""]')) return false;
    const st = navigator.mediaSession?.playbackState;
    return st === 'playing' ? true : st === 'paused' ? false : null;
  }
  function progressSlider() {
    const el = document.querySelector(
      '[data-testid=""playback-progressbar""] input[type=""range""], input[type=""range""][data-testid=""playback-progressbar""], ' +
      '[data-testid=""playback-progressbar""] input, input[type=""range""][aria-label=""Change progress""]'
    );
    return el && !el.disabled && el.getAttribute('aria-disabled') !== 'true' && Number(el.max) > Number(el.min) ? el : null;
  }
  function readSec(testId) {
    const val = document.querySelector('[data-testid=""' + testId + '""]')?.textContent.trim();
    return /^\d+(?::\d{2}){1,2}$/.test(val ?? '')
      ? val.split(':').reduce((acc, p) => acc * 60 + Number(p), 0) : 0;
  }
  function snapshot() {
    const player = document.querySelector('[data-testid=""now-playing-widget""]');
    const loginBtn = document.querySelector('[data-testid=""login-button""]');
    const userWidget = document.querySelector('[data-testid=""user-widget-link""], [data-testid=""user-widget-avatar""]');
    const loggedIn = !!userWidget || (!!player && !loginBtn);
    const link = player?.querySelector('a[href*=""/track/""]');
    const artists = Array.from(player?.querySelectorAll('a[href*=""/artist/""]') ?? [], x => x.textContent.trim()).filter(Boolean);
    const meta = navigator.mediaSession?.metadata;
    const title = link?.textContent?.trim() || meta?.title?.trim() || '';
    const artist = artists.join(', ') || (norm(meta?.title) === norm(title) ? (meta?.artist?.trim() || '') : '');
    const metaArt = meta?.artwork?.length ? (meta.artwork[meta.artwork.length - 1]?.src || meta.artwork[0]?.src || '') : '';
    const img = player?.querySelector('img')?.src || metaArt || '';
    let path = link ? trackPath(link.href) : '';
    if (!path && player) {
      for (const a of player.querySelectorAll('a')) {
        const p = trackPath(a.href);
        if (p) { path = p; break; }
      }
    }
    if (!path && rememberedTrack && norm(title) && rememberedTrack.title === norm(title))
      path = rememberedTrack.path;
    if (!path && title) {
      const locPath = trackPath(location.href);
      const h1 = document.querySelector('main h1')?.textContent?.trim() || '';
      if (locPath && norm(h1) === norm(title)) path = locPath;
    }
    return {
      type: 'state',
      loggedIn,
      title,
      artist,
      url: path ? location.origin + path : '',
      artworkUrl: img,
      playing: isPlaying(transport('resume')),
      position: readSec('playback-position'),
      duration: readSec('playback-duration'),
      canPrevious: !!transport('previous'),
      canNext: !!transport('next'),
      canSeek: !!progressSlider()
    };
  }

  let lastSig = '';
  function pushState(force = false) {
    const s = snapshot();
    const sig = JSON.stringify([s.loggedIn, s.title, s.artist, s.url, s.playing, s.canPrevious, s.canNext, s.canSeek, Math.floor(s.position), Math.floor(s.duration)]);
    if (force || sig !== lastSig) {
      lastSig = sig;
      window.chrome.webview.postMessage(JSON.stringify(s));
    }
  }

  async function runSeek(pos) {
    const s = snapshot();
    if (!s.title || !Number.isFinite(pos) || s.duration <= 0) return 'unavailable';
    if (seekToHandler) {
      try {
        seekToHandler({ action: 'seekto', seekTime: pos, fastSeek: false });
        for (let i = 0; i < 6; i++) {
          await new Promise(r => setTimeout(r, 150));
          if (Math.abs(snapshot().position - pos) <= 2.5) { pushState(true); return 'controlled'; }
        }
      } catch {}
    }
    const input = progressSlider();
    if (!input) return 'unavailable';
    const ratio = Math.min(1, Math.max(0, pos / s.duration));
    const min = Number(input.min);
    const value = min + ratio * (Number(input.max) - min);
    const b = input.getBoundingClientRect();
    const pt = { bubbles: true, button: 0, clientX: b.left + b.width * ratio, clientY: b.top + b.height / 2 };
    input.dispatchEvent(new PointerEvent('pointerdown', { ...pt, pointerId: 1, pointerType: 'mouse', buttons: 1 }));
    input.dispatchEvent(new MouseEvent('mousedown', { ...pt, buttons: 1 }));
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, String(value));
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
    input.dispatchEvent(new PointerEvent('pointerup', { ...pt, pointerId: 1, pointerType: 'mouse' }));
    input.dispatchEvent(new MouseEvent('mouseup', pt));
    pushState(true);
    return 'controlled';
  }

  function findPlayBtnForLink(link) {
    let cur = link.parentElement;
    for (let d = 0; d < 6 && cur && cur.tagName !== 'MAIN' && cur !== document.body; d++) {
      const uniquePaths = new Set(Array.from(cur.querySelectorAll('a[href*=""/track/""]'), a => trackPath(a.href)).filter(Boolean));
      if (uniquePaths.size > 1) break;
      const btns = Array.from(cur.querySelectorAll('button[data-testid=""play-button""], button[aria-label]'))
        .filter(b => !b.disabled && /^play(?:\s|$)/i.test(b.getAttribute('aria-label') || ''));
      if (btns.length >= 1) return btns[0];
      cur = cur.parentElement;
    }
    return null;
  }

  function tryClickSavedNow(cmd) {
    const { url, title, artist } = cmd;
    const target = url ? trackPath(url) : '';
    const tp = transport('resume');
    const s = snapshot();
    const curMatch = (target && s.url && trackPath(s.url) === target)
      || (norm(s.title) === norm(title) && (!artist || !s.artist || artistMatches(s.artist, artist)));
    if (curMatch && s.title) {
      if (s.playing === true) return { status: 'playing', url: s.url || (target ? location.origin + target : '') };
      if (s.playing === false && tp) { tp.click(); return { status: 'clicked', url: s.url || (target ? location.origin + target : '') }; }
    }
    const main = document.querySelector('main');
    if (target && trackPath(location.href) === target && main) {
      const h1 = norm(main.querySelector('h1')?.textContent || '');
      const tNorm = norm(title);
      if (h1 && (h1 === tNorm || h1.startsWith(tNorm) || tNorm.startsWith(h1))) {
        const actionBarBtn = main.querySelector('[data-testid=""action-bar-row""] button[data-testid=""play-button""]');
        const header = actionBarBtn && !actionBarBtn.disabled ? actionBarBtn : Array.from(main.querySelectorAll('button[data-testid=""play-button""], button[aria-label=""Play""]'))
          .find(b => !b.disabled && !b.closest('[data-testid=""tracklist-row""], [role=""row""]'));
        if (header) {
          rememberPlayed(target, main.querySelector('h1')?.textContent || title, artist);
          header.click();
          return { status: 'clicked', url: location.origin + target };
        }
      }
    }
    if (main) {
      const candidates = Array.from(main.querySelectorAll('a[href*=""/track/""]'));
      for (const link of candidates) {
        const lp = trackPath(link.href);
        if (!lp) continue;
        const titleMatch = norm(link.textContent) === norm(title);
        if (target && lp !== target && !titleMatch) continue;
        if (!target && !titleMatch) continue;
        const row = link.closest('[data-testid=""tracklist-row""], [role=""row""]') || link.parentElement?.parentElement;
        if (!target && artist && row) {
          const rowArtists = Array.from(row.querySelectorAll('a[href*=""/artist/""]'), x => x.textContent.trim()).join(', ');
          if (rowArtists && !artistMatches(rowArtists, artist)) continue;
        }
        const btn = findPlayBtnForLink(link);
        if (btn) {
          rememberPlayed(lp, link.textContent || title, artist);
          btn.click();
          return { status: 'clicked', url: location.origin + lp };
        }
      }
      if (!target) {
        const topCard = main.querySelector('[data-testid=""top-result-card""]');
        const topTitle = topCard?.querySelector('a, div')?.textContent || '';
        if (topCard && norm(topTitle) === norm(title)) {
          const topBtn = topCard.querySelector('button[data-testid=""play-button""], button[aria-label^=""Play""]');
          const topLink = topCard.querySelector('a[href*=""/track/""]');
          const lp = topLink ? trackPath(topLink.href) : '';
          if (topBtn && !topBtn.disabled && lp) {
            rememberPlayed(lp, title, artist);
            topBtn.click();
            return { status: 'clicked', url: location.origin + lp };
          }
        }
      }
    }
    return null;
  }

  async function runPlaySaved(cmd) {
    const immediate = tryClickSavedNow(cmd);
    if (immediate) return JSON.stringify(immediate);
    if (!cmd.observe) return 'unavailable';
    if (location.origin !== 'https://open.spotify.com' || !document.querySelector('#main, main'))
      return 'reload_needed';

    const target = cmd.url ? trackPath(cmd.url) : '';
    const routePath = target || ('/search/' + encodeURIComponent(((cmd.title || '') + ' ' + (cmd.artist || '')).trim()));
    if (!routePath) return 'unavailable';
    window.__myDockNavigate(routePath);

    const deadline = performance.now() + (target ? 3400 : 3900);
    return await new Promise(resolve => {
      let done = false;
      const finish = val => {
        if (done) return;
        done = true;
        if (obs) obs.disconnect();
        clearInterval(iv);
        resolve(val);
      };
      const check = () => {
        if (target ? trackPath(location.href) !== target : !location.pathname.startsWith('/search/')) return;
        const hit = tryClickSavedNow(cmd);
        if (hit) finish(JSON.stringify(hit));
        else if (performance.now() >= deadline) finish('unavailable');
      };
      const obs = document.body ? new MutationObserver(check) : null;
      if (obs) obs.observe(document.body, { childList: true, subtree: true });
      const iv = setInterval(check, 40);
      setTimeout(check, 15);
    });
  }

  window.__myDockRunCommand = async function (cmd) {
    let result = 'unavailable';
    try {
      if (cmd.type === 'control') {
        if (cmd.action === 'seek') result = await runSeek(cmd.position);
        else {
          const btn = transport(cmd.action);
          if (btn) {
            if (cmd.action === 'previous' || cmd.action === 'next') {
              btn.click();
              result = 'controlled';
            } else {
              const p = isPlaying(btn);
              const want = cmd.action === 'resume';
              if (p === want) result = 'controlled';
              else if (p !== null) { btn.click(); result = 'controlled'; }
            }
          }
        }
      } else if (cmd.type === 'playSaved') {
        result = await runPlaySaved(cmd);
      }
    } catch {}
    pushState(true);
    window.chrome.webview.postMessage(JSON.stringify({ type: 'commandResult', id: cmd.id, result }));
  };

  let pushTimer = 0;
  function schedulePush() {
    if (pushTimer) return;
    pushTimer = setTimeout(() => { pushTimer = 0; pushState(false); }, 250);
  }
  setInterval(() => pushState(false), 1000);
  if (document.body) new MutationObserver(schedulePush).observe(document.body, { childList: true, subtree: true });
  setTimeout(() => pushState(true), 200);
})();
";

        sealed class SpotifyHostWindow : Window
        {
            readonly SpotifyEmbeddedPlayer owner;
            public IntPtr Handle { get; private set; }

            public SpotifyHostWindow(SpotifyEmbeddedPlayer owner)
            {
                this.owner = owner;
                WindowStyle = WindowStyle.None;
                AllowsTransparency = false;
                ShowInTaskbar = false;
                ShowActivated = false;
                ResizeMode = ResizeMode.NoResize;
                Background = Brushes.Black;
                Topmost = true;
                Width = 942;
                Height = 518;
                Left = -32000;
                Top = -32000;
                SourceInitialized += delegate {
                    Handle = new WindowInteropHelper(this).Handle;
                    WindowsDesktop.SetOverlayWindowStyle(Handle);
                    int round = 2; // DWMWCP_ROUND
                    DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
                };
                Deactivated += delegate { owner.NotifyHostDeactivated(); };
            }

            public void EnsureHandle()
            {
                if (Handle == IntPtr.Zero)
                    Handle = new WindowInteropHelper(this).EnsureHandle();
            }
        }

        sealed class SpotifyPopupWindow : Window, ICoreWebView2CreateCoreWebView2ControllerCompletedHandler, ICoreWebView2WindowCloseRequestedEventHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            readonly ICoreWebView2NewWindowRequestedEventArgs args;
            readonly ICoreWebView2Deferral deferral;
            ICoreWebView2Controller controller;
            ICoreWebView2 view;
            EventRegistrationToken closeToken;
            public IntPtr Handle { get; private set; }

            public SpotifyPopupWindow(SpotifyEmbeddedPlayer owner, ICoreWebView2Environment env,
                ICoreWebView2NewWindowRequestedEventArgs args, ICoreWebView2Deferral deferral)
            {
                this.owner = owner;
                this.args = args;
                this.deferral = deferral;
                Title = "Spotify Sign In";
                Width = 480;
                Height = 640;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
                Background = Brushes.Black;
                ShowInTaskbar = false;
                Topmost = true;
                SourceInitialized += delegate {
                    Handle = new WindowInteropHelper(this).Handle;
                    env.CreateCoreWebView2Controller(Handle, this);
                };
                SizeChanged += delegate { UpdateBounds(); };
                Closed += delegate {
                    if (controller != null)
                    {
                        try { controller.Close(); }
                        catch (Exception) { }
                        controller = null;
                    }
                    owner.NotifyHostDeactivated();
                };
            }

            public int Invoke(int errorCode, ICoreWebView2Controller ctrl)
            {
                try
                {
                    if (errorCode >= 0 && ctrl != null)
                    {
                        controller = ctrl;
                        var ctrl2 = ctrl as ICoreWebView2Controller2;
                        if (ctrl2 != null)
                            ctrl2.set_DefaultBackgroundColor(new WebViewColor { A = 255, R = 0, G = 0, B = 0 });
                        view = ctrl.get_CoreWebView2();
                        ConfigureWebView(view);
                        view.add_WindowCloseRequested(this, out closeToken);
                        args.set_NewWindow(view);
                        args.set_Handled(1);
                        ctrl.set_IsVisible(1);
                        UpdateBounds();
                    }
                }
                finally { deferral.Complete(); }
                return 0;
            }

            void UpdateBounds()
            {
                if (controller == null || Handle == IntPtr.Zero) return;
                var dpi = VisualTreeHelper.GetDpi(this);
                int w = Math.Max(1, (int)Math.Round(ActualWidth * dpi.DpiScaleX));
                int h = Math.Max(1, (int)Math.Round(ActualHeight * dpi.DpiScaleY));
                controller.set_Bounds(new WebViewRect { left = 0, top = 0, right = w, bottom = h });
            }

            public int Invoke(ICoreWebView2 sender, object unused)
            {
                Close();
                return 0;
            }
        }

        sealed class EnvironmentCreatedHandler : ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public EnvironmentCreatedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(int errorCode, ICoreWebView2Environment env) { owner.OnEnvironmentCreated(errorCode, env); return 0; }
        }

        sealed class ControllerCreatedHandler : ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public ControllerCreatedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(int errorCode, ICoreWebView2Controller ctrl) { owner.OnControllerCreated(errorCode, ctrl); return 0; }
        }

        sealed class NavigationCompletedHandler : ICoreWebView2NavigationCompletedEventHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public NavigationCompletedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(ICoreWebView2 sender, ICoreWebView2NavigationCompletedEventArgs args) { owner.OnNavigationCompleted(sender, args); return 0; }
        }

        sealed class SourceChangedHandler : ICoreWebView2SourceChangedEventHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public SourceChangedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(ICoreWebView2 sender, object args) { owner.OnSourceChanged(sender); return 0; }
        }

        sealed class WebMessageReceivedHandler : ICoreWebView2WebMessageReceivedEventHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public WebMessageReceivedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(ICoreWebView2 sender, ICoreWebView2WebMessageReceivedEventArgs args) { owner.OnWebMessage(args.TryGetWebMessageAsString()); return 0; }
        }

        sealed class NewWindowRequestedHandler : ICoreWebView2NewWindowRequestedEventHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public NewWindowRequestedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(ICoreWebView2 sender, ICoreWebView2NewWindowRequestedEventArgs args) { owner.OnNewWindowRequested(sender, args); return 0; }
        }

        sealed class ProcessFailedHandler : ICoreWebView2ProcessFailedEventHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            public ProcessFailedHandler(SpotifyEmbeddedPlayer owner) { this.owner = owner; }
            public int Invoke(ICoreWebView2 sender, object args) { owner.OnProcessFailed(); return 0; }
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class TrySuspendCompletedHandler : ICoreWebView2TrySuspendCompletedHandler
        {
            readonly SpotifyEmbeddedPlayer owner;
            readonly uint generation;
            public TrySuspendCompletedHandler(SpotifyEmbeddedPlayer owner, uint generation)
            {
                this.owner = owner;
                this.generation = generation;
            }
            public int Invoke(int errorCode, int isSuccessful)
            {
                owner.OnTrySuspendCompleted(generation, errorCode, isSuccessful);
                return 0;
            }
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class EnvOptions : ICoreWebView2EnvironmentOptions
        {
            string args, lang = "", ver;
            int sso;
            public EnvOptions(string browserArgs, string compatibleVersion)
            {
                args = browserArgs ?? "";
                ver = compatibleVersion ?? "";
            }
            public string get_AdditionalBrowserArguments() { return args; }
            public void set_AdditionalBrowserArguments(string value) { args = value ?? ""; }
            public string get_Language() { return lang; }
            public void set_Language(string value) { lang = value ?? ""; }
            public string get_TargetCompatibleBrowserVersion() { return ver; }
            public void set_TargetCompatibleBrowserVersion(string value) { ver = value ?? ""; }
            public int get_AllowSingleSignOnUsingOSPrimaryAccount() { return sso; }
            public void set_AllowSingleSignOnUsingOSPrimaryAccount(int allow) { sso = allow; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr window, int showCommand);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("user32.dll")]
        static extern bool IsChild(IntPtr parent, IntPtr window);
        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr window, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int CreateWebViewEnvironmentDelegate(
            [MarshalAs(UnmanagedType.Bool)] bool checkRunning,
            int runtimeType,
            [MarshalAs(UnmanagedType.LPWStr)] string userDataFolder,
            IntPtr environmentOptions,
            [MarshalAs(UnmanagedType.Interface)] ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler handler);

        [StructLayout(LayoutKind.Sequential)] internal struct WebViewRect { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct EventRegistrationToken { public long value; }
        [StructLayout(LayoutKind.Sequential)] internal struct WebViewColor { public byte A, R, G, B; }

        [ComImport, Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
        {
            [PreserveSig] int Invoke(int errorCode, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2Environment createdEnvironment);
        }

        [ComImport, Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
        {
            [PreserveSig] int Invoke(int errorCode, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2Controller createdController);
        }

        [ComImport, Guid("2fde08a8-1e9a-4766-8c05-95a9ceb9d1c5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2EnvironmentOptions
        {
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_AdditionalBrowserArguments();
            void set_AdditionalBrowserArguments([MarshalAs(UnmanagedType.LPWStr)] string value);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_Language();
            void set_Language([MarshalAs(UnmanagedType.LPWStr)] string value);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_TargetCompatibleBrowserVersion();
            void set_TargetCompatibleBrowserVersion([MarshalAs(UnmanagedType.LPWStr)] string value);
            int get_AllowSingleSignOnUsingOSPrimaryAccount();
            void set_AllowSingleSignOnUsingOSPrimaryAccount(int allow);
        }

        [ComImport, Guid("b96d755e-0319-4e92-a296-23436f46a1fc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2Environment
        {
            void CreateCoreWebView2Controller(IntPtr parentWindow, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2CreateCoreWebView2ControllerCompletedHandler handler);
            void CreateWebResourceResponse(IntPtr content, int statusCode, [MarshalAs(UnmanagedType.LPWStr)] string reasonPhrase, [MarshalAs(UnmanagedType.LPWStr)] string headers, [MarshalAs(UnmanagedType.Interface)] out object response);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_BrowserVersionString();
            void add_NewBrowserVersionAvailable([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_NewBrowserVersionAvailable(EventRegistrationToken token);
        }

        [ComImport, Guid("4d00c0d1-9434-4eb6-8078-8697a560334f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2Controller
        {
            int get_IsVisible();
            void set_IsVisible(int isVisible);
            WebViewRect get_Bounds();
            void set_Bounds(WebViewRect bounds);
            double get_ZoomFactor();
            void set_ZoomFactor(double zoomFactor);
            void add_ZoomFactorChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ZoomFactorChanged(EventRegistrationToken token);
            void SetBoundsAndZoomFactor(WebViewRect bounds, double zoomFactor);
            void MoveFocus(int reason);
            void add_MoveFocusRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_MoveFocusRequested(EventRegistrationToken token);
            void add_GotFocus([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_GotFocus(EventRegistrationToken token);
            void add_LostFocus([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_LostFocus(EventRegistrationToken token);
            void add_AcceleratorKeyPressed([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_AcceleratorKeyPressed(EventRegistrationToken token);
            IntPtr get_ParentWindow();
            void set_ParentWindow(IntPtr parentWindow);
            void NotifyParentWindowPositionChanged();
            void Close();
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2 get_CoreWebView2();
        }

        [ComImport, Guid("c979903e-d4ca-4228-92eb-47ee3fa96eab"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2Controller2
        {
            int get_IsVisible(); void set_IsVisible(int isVisible);
            WebViewRect get_Bounds(); void set_Bounds(WebViewRect bounds);
            double get_ZoomFactor(); void set_ZoomFactor(double zoomFactor);
            void add_ZoomFactorChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ZoomFactorChanged(EventRegistrationToken token);
            void SetBoundsAndZoomFactor(WebViewRect bounds, double zoomFactor);
            void MoveFocus(int reason);
            void add_MoveFocusRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_MoveFocusRequested(EventRegistrationToken token);
            void add_GotFocus([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_GotFocus(EventRegistrationToken token);
            void add_LostFocus([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_LostFocus(EventRegistrationToken token);
            void add_AcceleratorKeyPressed([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_AcceleratorKeyPressed(EventRegistrationToken token);
            IntPtr get_ParentWindow(); void set_ParentWindow(IntPtr parentWindow);
            void NotifyParentWindowPositionChanged();
            void Close();
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2 get_CoreWebView2();
            WebViewColor get_DefaultBackgroundColor();
            void set_DefaultBackgroundColor(WebViewColor value);
        }

        [ComImport, Guid("76eceacb-0462-4d94-ac83-423a6793775e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2
        {
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2Settings get_Settings();
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_Source();
            void Navigate([MarshalAs(UnmanagedType.LPWStr)] string uri);
            void NavigateToString([MarshalAs(UnmanagedType.LPWStr)] string htmlContent);
            void add_NavigationStarting([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_NavigationStarting(EventRegistrationToken token);
            void add_ContentLoading([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ContentLoading(EventRegistrationToken token);
            void add_SourceChanged([MarshalAs(UnmanagedType.Interface)] ICoreWebView2SourceChangedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_SourceChanged(EventRegistrationToken token);
            void add_HistoryChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_HistoryChanged(EventRegistrationToken token);
            void add_NavigationCompleted([MarshalAs(UnmanagedType.Interface)] ICoreWebView2NavigationCompletedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_NavigationCompleted(EventRegistrationToken token);
            void add_FrameNavigationStarting([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_FrameNavigationStarting(EventRegistrationToken token);
            void add_FrameNavigationCompleted([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_FrameNavigationCompleted(EventRegistrationToken token);
            void add_ScriptDialogOpening([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ScriptDialogOpening(EventRegistrationToken token);
            void add_PermissionRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_PermissionRequested(EventRegistrationToken token);
            void add_ProcessFailed([MarshalAs(UnmanagedType.Interface)] ICoreWebView2ProcessFailedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_ProcessFailed(EventRegistrationToken token);
            void AddScriptToExecuteOnDocumentCreated([MarshalAs(UnmanagedType.LPWStr)] string javaScript, [MarshalAs(UnmanagedType.Interface)] object handler);
            void RemoveScriptToExecuteOnDocumentCreated([MarshalAs(UnmanagedType.LPWStr)] string id);
            void ExecuteScript([MarshalAs(UnmanagedType.LPWStr)] string javaScript, [MarshalAs(UnmanagedType.Interface)] object handler);
            void CapturePreview(int imageFormat, IntPtr imageStream, [MarshalAs(UnmanagedType.Interface)] object handler);
            void Reload();
            void PostWebMessageAsJson([MarshalAs(UnmanagedType.LPWStr)] string webMessageAsJson);
            void PostWebMessageAsString([MarshalAs(UnmanagedType.LPWStr)] string webMessageAsString);
            void add_WebMessageReceived([MarshalAs(UnmanagedType.Interface)] ICoreWebView2WebMessageReceivedEventHandler handler, out EventRegistrationToken token);
            void remove_WebMessageReceived(EventRegistrationToken token);
            void CallDevToolsProtocolMethod([MarshalAs(UnmanagedType.LPWStr)] string methodName, [MarshalAs(UnmanagedType.LPWStr)] string parametersAsJson, [MarshalAs(UnmanagedType.Interface)] object handler);
            uint get_BrowserProcessId();
            int get_CanGoBack();
            int get_CanGoForward();
            void GoBack();
            void GoForward();
            [return: MarshalAs(UnmanagedType.Interface)] object GetDevToolsProtocolEventReceiver([MarshalAs(UnmanagedType.LPWStr)] string eventName);
            void Stop();
            void add_NewWindowRequested([MarshalAs(UnmanagedType.Interface)] ICoreWebView2NewWindowRequestedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_NewWindowRequested(EventRegistrationToken token);
            void add_DocumentTitleChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_DocumentTitleChanged(EventRegistrationToken token);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_DocumentTitle();
            void AddHostObjectToScript([MarshalAs(UnmanagedType.LPWStr)] string name, ref object obj);
            void RemoveHostObjectFromScript([MarshalAs(UnmanagedType.LPWStr)] string name);
            void OpenDevToolsWindow();
            void add_ContainsFullScreenElementChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ContainsFullScreenElementChanged(EventRegistrationToken token);
            int get_ContainsFullScreenElement();
            void add_WebResourceRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_WebResourceRequested(EventRegistrationToken token);
            void AddWebResourceRequestedFilter([MarshalAs(UnmanagedType.LPWStr)] string uri, int resourceContext);
            void RemoveWebResourceRequestedFilter([MarshalAs(UnmanagedType.LPWStr)] string uri, int resourceContext);
            void add_WindowCloseRequested([MarshalAs(UnmanagedType.Interface)] ICoreWebView2WindowCloseRequestedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_WindowCloseRequested(EventRegistrationToken token);
        }

        [ComImport, Guid("9e8f0cf8-e670-4b5e-b2bc-73e061e3184c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2_2
        {
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2Settings get_Settings();
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_Source();
            void Navigate([MarshalAs(UnmanagedType.LPWStr)] string uri);
            void NavigateToString([MarshalAs(UnmanagedType.LPWStr)] string htmlContent);
            void add_NavigationStarting([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_NavigationStarting(EventRegistrationToken token);
            void add_ContentLoading([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ContentLoading(EventRegistrationToken token);
            void add_SourceChanged([MarshalAs(UnmanagedType.Interface)] ICoreWebView2SourceChangedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_SourceChanged(EventRegistrationToken token);
            void add_HistoryChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_HistoryChanged(EventRegistrationToken token);
            void add_NavigationCompleted([MarshalAs(UnmanagedType.Interface)] ICoreWebView2NavigationCompletedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_NavigationCompleted(EventRegistrationToken token);
            void add_FrameNavigationStarting([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_FrameNavigationStarting(EventRegistrationToken token);
            void add_FrameNavigationCompleted([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_FrameNavigationCompleted(EventRegistrationToken token);
            void add_ScriptDialogOpening([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ScriptDialogOpening(EventRegistrationToken token);
            void add_PermissionRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_PermissionRequested(EventRegistrationToken token);
            void add_ProcessFailed([MarshalAs(UnmanagedType.Interface)] ICoreWebView2ProcessFailedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_ProcessFailed(EventRegistrationToken token);
            void AddScriptToExecuteOnDocumentCreated([MarshalAs(UnmanagedType.LPWStr)] string javaScript, [MarshalAs(UnmanagedType.Interface)] object handler);
            void RemoveScriptToExecuteOnDocumentCreated([MarshalAs(UnmanagedType.LPWStr)] string id);
            void ExecuteScript([MarshalAs(UnmanagedType.LPWStr)] string javaScript, [MarshalAs(UnmanagedType.Interface)] object handler);
            void CapturePreview(int imageFormat, IntPtr imageStream, [MarshalAs(UnmanagedType.Interface)] object handler);
            void Reload();
            void PostWebMessageAsJson([MarshalAs(UnmanagedType.LPWStr)] string webMessageAsJson);
            void PostWebMessageAsString([MarshalAs(UnmanagedType.LPWStr)] string webMessageAsString);
            void add_WebMessageReceived([MarshalAs(UnmanagedType.Interface)] ICoreWebView2WebMessageReceivedEventHandler handler, out EventRegistrationToken token);
            void remove_WebMessageReceived(EventRegistrationToken token);
            void CallDevToolsProtocolMethod([MarshalAs(UnmanagedType.LPWStr)] string methodName, [MarshalAs(UnmanagedType.LPWStr)] string parametersAsJson, [MarshalAs(UnmanagedType.Interface)] object handler);
            uint get_BrowserProcessId();
            int get_CanGoBack();
            int get_CanGoForward();
            void GoBack();
            void GoForward();
            [return: MarshalAs(UnmanagedType.Interface)] object GetDevToolsProtocolEventReceiver([MarshalAs(UnmanagedType.LPWStr)] string eventName);
            void Stop();
            void add_NewWindowRequested([MarshalAs(UnmanagedType.Interface)] ICoreWebView2NewWindowRequestedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_NewWindowRequested(EventRegistrationToken token);
            void add_DocumentTitleChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_DocumentTitleChanged(EventRegistrationToken token);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_DocumentTitle();
            void AddHostObjectToScript([MarshalAs(UnmanagedType.LPWStr)] string name, ref object obj);
            void RemoveHostObjectFromScript([MarshalAs(UnmanagedType.LPWStr)] string name);
            void OpenDevToolsWindow();
            void add_ContainsFullScreenElementChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ContainsFullScreenElementChanged(EventRegistrationToken token);
            int get_ContainsFullScreenElement();
            void add_WebResourceRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_WebResourceRequested(EventRegistrationToken token);
            void AddWebResourceRequestedFilter([MarshalAs(UnmanagedType.LPWStr)] string uri, int resourceContext);
            void RemoveWebResourceRequestedFilter([MarshalAs(UnmanagedType.LPWStr)] string uri, int resourceContext);
            void add_WindowCloseRequested([MarshalAs(UnmanagedType.Interface)] ICoreWebView2WindowCloseRequestedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_WindowCloseRequested(EventRegistrationToken token);
            void add_WebResourceResponseReceived([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_WebResourceResponseReceived(EventRegistrationToken token);
            void NavigateWithWebResourceRequest([MarshalAs(UnmanagedType.Interface)] object request);
            void add_DOMContentLoaded([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_DOMContentLoaded(EventRegistrationToken token);
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2CookieManager get_CookieManager();
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2Environment get_Environment();
        }

        [ComImport, Guid("00f206a7-9d17-4605-91f6-4e8e4de192e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2TrySuspendCompletedHandler
        {
            [PreserveSig] int Invoke(int errorCode, int isSuccessful);
        }

        [ComImport, Guid("a0d6df20-3b92-416d-aa0c-437a9c727857"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2_3
        {
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2Settings get_Settings();
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_Source();
            void Navigate([MarshalAs(UnmanagedType.LPWStr)] string uri);
            void NavigateToString([MarshalAs(UnmanagedType.LPWStr)] string htmlContent);
            void add_NavigationStarting([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_NavigationStarting(EventRegistrationToken token);
            void add_ContentLoading([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ContentLoading(EventRegistrationToken token);
            void add_SourceChanged([MarshalAs(UnmanagedType.Interface)] ICoreWebView2SourceChangedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_SourceChanged(EventRegistrationToken token);
            void add_HistoryChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_HistoryChanged(EventRegistrationToken token);
            void add_NavigationCompleted([MarshalAs(UnmanagedType.Interface)] ICoreWebView2NavigationCompletedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_NavigationCompleted(EventRegistrationToken token);
            void add_FrameNavigationStarting([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_FrameNavigationStarting(EventRegistrationToken token);
            void add_FrameNavigationCompleted([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_FrameNavigationCompleted(EventRegistrationToken token);
            void add_ScriptDialogOpening([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ScriptDialogOpening(EventRegistrationToken token);
            void add_PermissionRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_PermissionRequested(EventRegistrationToken token);
            void add_ProcessFailed([MarshalAs(UnmanagedType.Interface)] ICoreWebView2ProcessFailedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_ProcessFailed(EventRegistrationToken token);
            void AddScriptToExecuteOnDocumentCreated([MarshalAs(UnmanagedType.LPWStr)] string javaScript, [MarshalAs(UnmanagedType.Interface)] object handler);
            void RemoveScriptToExecuteOnDocumentCreated([MarshalAs(UnmanagedType.LPWStr)] string id);
            void ExecuteScript([MarshalAs(UnmanagedType.LPWStr)] string javaScript, [MarshalAs(UnmanagedType.Interface)] object handler);
            void CapturePreview(int imageFormat, IntPtr imageStream, [MarshalAs(UnmanagedType.Interface)] object handler);
            void Reload();
            void PostWebMessageAsJson([MarshalAs(UnmanagedType.LPWStr)] string webMessageAsJson);
            void PostWebMessageAsString([MarshalAs(UnmanagedType.LPWStr)] string webMessageAsString);
            void add_WebMessageReceived([MarshalAs(UnmanagedType.Interface)] ICoreWebView2WebMessageReceivedEventHandler handler, out EventRegistrationToken token);
            void remove_WebMessageReceived(EventRegistrationToken token);
            void CallDevToolsProtocolMethod([MarshalAs(UnmanagedType.LPWStr)] string methodName, [MarshalAs(UnmanagedType.LPWStr)] string parametersAsJson, [MarshalAs(UnmanagedType.Interface)] object handler);
            uint get_BrowserProcessId();
            int get_CanGoBack();
            int get_CanGoForward();
            void GoBack();
            void GoForward();
            [return: MarshalAs(UnmanagedType.Interface)] object GetDevToolsProtocolEventReceiver([MarshalAs(UnmanagedType.LPWStr)] string eventName);
            void Stop();
            void add_NewWindowRequested([MarshalAs(UnmanagedType.Interface)] ICoreWebView2NewWindowRequestedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_NewWindowRequested(EventRegistrationToken token);
            void add_DocumentTitleChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_DocumentTitleChanged(EventRegistrationToken token);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_DocumentTitle();
            void AddHostObjectToScript([MarshalAs(UnmanagedType.LPWStr)] string name, ref object obj);
            void RemoveHostObjectFromScript([MarshalAs(UnmanagedType.LPWStr)] string name);
            void OpenDevToolsWindow();
            void add_ContainsFullScreenElementChanged([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_ContainsFullScreenElementChanged(EventRegistrationToken token);
            int get_ContainsFullScreenElement();
            void add_WebResourceRequested([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_WebResourceRequested(EventRegistrationToken token);
            void AddWebResourceRequestedFilter([MarshalAs(UnmanagedType.LPWStr)] string uri, int resourceContext);
            void RemoveWebResourceRequestedFilter([MarshalAs(UnmanagedType.LPWStr)] string uri, int resourceContext);
            void add_WindowCloseRequested([MarshalAs(UnmanagedType.Interface)] ICoreWebView2WindowCloseRequestedEventHandler eventHandler, out EventRegistrationToken token);
            void remove_WindowCloseRequested(EventRegistrationToken token);
            void add_WebResourceResponseReceived([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_WebResourceResponseReceived(EventRegistrationToken token);
            void NavigateWithWebResourceRequest([MarshalAs(UnmanagedType.Interface)] object request);
            void add_DOMContentLoaded([MarshalAs(UnmanagedType.Interface)] object eventHandler, out EventRegistrationToken token);
            void remove_DOMContentLoaded(EventRegistrationToken token);
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2CookieManager get_CookieManager();
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2Environment get_Environment();
            void TrySuspend([MarshalAs(UnmanagedType.Interface)] ICoreWebView2TrySuspendCompletedHandler handler);
            void Resume();
            int get_IsSuspended();
        }

        [ComImport, Guid("177cd9e7-b6f5-451a-94a0-5d7a3a4c4141"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2CookieManager
        {
            [return: MarshalAs(UnmanagedType.Interface)] object CreateCookie([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string value, [MarshalAs(UnmanagedType.LPWStr)] string domain, [MarshalAs(UnmanagedType.LPWStr)] string path);
            [return: MarshalAs(UnmanagedType.Interface)] object CopyCookie([MarshalAs(UnmanagedType.Interface)] object cookie);
            void GetCookies([MarshalAs(UnmanagedType.LPWStr)] string uri, [MarshalAs(UnmanagedType.Interface)] object handler);
            void AddOrUpdateCookie([MarshalAs(UnmanagedType.Interface)] object cookie);
            void DeleteCookie([MarshalAs(UnmanagedType.Interface)] object cookie);
            void DeleteCookies([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string uri);
            void DeleteCookiesWithDomainAndPath([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string domain, [MarshalAs(UnmanagedType.LPWStr)] string path);
            void DeleteAllCookies();
        }

        [ComImport, Guid("e562e4f0-d7fa-43ac-8d71-c05150499f00"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2Settings
        {
            int get_IsScriptEnabled(); void set_IsScriptEnabled(int enabled);
            int get_IsWebMessageEnabled(); void set_IsWebMessageEnabled(int enabled);
            int get_AreDefaultScriptDialogsEnabled(); void set_AreDefaultScriptDialogsEnabled(int enabled);
            int get_IsStatusBarEnabled(); void set_IsStatusBarEnabled(int enabled);
            int get_AreDevToolsEnabled(); void set_AreDevToolsEnabled(int enabled);
            int get_AreDefaultContextMenusEnabled(); void set_AreDefaultContextMenusEnabled(int enabled);
            int get_AreHostObjectsAllowed(); void set_AreHostObjectsAllowed(int allowed);
            int get_IsZoomControlEnabled(); void set_IsZoomControlEnabled(int enabled);
            int get_IsBuiltInErrorPageEnabled(); void set_IsBuiltInErrorPageEnabled(int enabled);
        }

        [ComImport, Guid("fdb5ab74-af33-4854-84f0-0a631deb5eba"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2Settings3
        {
            int get_IsScriptEnabled(); void set_IsScriptEnabled(int enabled);
            int get_IsWebMessageEnabled(); void set_IsWebMessageEnabled(int enabled);
            int get_AreDefaultScriptDialogsEnabled(); void set_AreDefaultScriptDialogsEnabled(int enabled);
            int get_IsStatusBarEnabled(); void set_IsStatusBarEnabled(int enabled);
            int get_AreDevToolsEnabled(); void set_AreDevToolsEnabled(int enabled);
            int get_AreDefaultContextMenusEnabled(); void set_AreDefaultContextMenusEnabled(int enabled);
            int get_AreHostObjectsAllowed(); void set_AreHostObjectsAllowed(int allowed);
            int get_IsZoomControlEnabled(); void set_IsZoomControlEnabled(int enabled);
            int get_IsBuiltInErrorPageEnabled(); void set_IsBuiltInErrorPageEnabled(int enabled);
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_UserAgent();
            void set_UserAgent([MarshalAs(UnmanagedType.LPWStr)] string userAgent);
            int get_AreBrowserAcceleratorKeysEnabled();
            void set_AreBrowserAcceleratorKeysEnabled(int enabled);
        }

        [ComImport, Guid("d33a35bf-1c49-4f98-93ab-006e0533fe1c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2NavigationCompletedEventHandler
        {
            [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 sender, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2NavigationCompletedEventArgs args);
        }

        [ComImport, Guid("30d68b7d-20d9-4752-a9ca-ec8448fbb5c1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2NavigationCompletedEventArgs
        {
            int get_IsSuccess();
            int get_WebErrorStatus();
            ulong get_NavigationId();
        }

        [ComImport, Guid("3c067f9f-5388-4772-8b48-79f7ef1ab37c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2SourceChangedEventHandler
        {
            [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 sender, [MarshalAs(UnmanagedType.Interface)] object args);
        }

        [ComImport, Guid("57213f19-00e6-49fa-8e07-898ea01ecbd2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2WebMessageReceivedEventHandler
        {
            [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 sender, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2WebMessageReceivedEventArgs args);
        }

        [ComImport, Guid("0f99a40c-e962-4207-9e92-e3d542eff849"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2WebMessageReceivedEventArgs
        {
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_Source();
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_webMessageAsJson();
            [return: MarshalAs(UnmanagedType.LPWStr)] string TryGetWebMessageAsString();
        }

        [ComImport, Guid("d4c185fe-c81c-4989-97af-2d3fa7ab5651"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2NewWindowRequestedEventHandler
        {
            [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 sender, [MarshalAs(UnmanagedType.Interface)] ICoreWebView2NewWindowRequestedEventArgs args);
        }

        [ComImport, Guid("34acb11c-fc37-4418-9132-f9c21d1eafb9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2NewWindowRequestedEventArgs
        {
            [return: MarshalAs(UnmanagedType.LPWStr)] string get_uri();
            void set_NewWindow([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 newWindow);
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2 get_NewWindow();
            void set_Handled(int handled);
            int get_Handled();
            int get_IsUserInitiated();
            [return: MarshalAs(UnmanagedType.Interface)] ICoreWebView2Deferral GetDeferral();
            [return: MarshalAs(UnmanagedType.Interface)] object get_WindowFeatures();
        }

        [ComImport, Guid("c10e7f7b-b585-46f0-a623-8befbf3e4ee0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2Deferral
        {
            void Complete();
        }

        [ComImport, Guid("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2ProcessFailedEventHandler
        {
            [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 sender, [MarshalAs(UnmanagedType.Interface)] object args);
        }

        [ComImport, Guid("5c19e9e0-092f-486b-affa-ca8231913039"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICoreWebView2WindowCloseRequestedEventHandler
        {
            [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] ICoreWebView2 sender, [MarshalAs(UnmanagedType.Interface)] object args);
        }
    }
}
