using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace DockIsland
{
    sealed class FullscreenShortcut : IDisposable
    {
        readonly Action pressed;
        readonly KeyboardHook callback;
        IntPtr hook;
        int modifiers;

        public FullscreenShortcut(Action pressed)
        {
            this.pressed = pressed;
            callback = OnKey;
            const int lowLevelKeyboard = 13;
            hook = SetWindowsHookEx(lowLevelKeyboard, callback, GetModuleHandle(null), 0);
        }

        public bool IsRegistered { get { return hook != IntPtr.Zero; } }

        IntPtr OnKey(int code, IntPtr message, IntPtr data)
        {
            if (code == 0)
            {
                int key = Marshal.ReadInt32(data);
                int flags = Marshal.ReadInt32(data, 8);
                if (UpdateModifiers(ref modifiers, key, (flags & 0x80) == 0)) pressed();
            }
            return CallNextHookEx(hook, code, message, data);
        }

        internal static bool UpdateModifiers(ref int modifiers, int key, bool down)
        {
            const int leftShift = 0xA0, rightAlt = 0xA5;
            if (key < leftShift || key > rightAlt) return false;
            bool wasPressed = ChordPressed(modifiers);
            int mask = 1 << (key - leftShift);
            if (down) modifiers |= mask;
            else modifiers &= ~mask;
            return !wasPressed && ChordPressed(modifiers);
        }

        static bool ChordPressed(int modifiers)
        {
            const int shift = 0x03, control = 0x0C, alt = 0x30;
            return (modifiers & shift) != 0 && (modifiers & control) != 0 && (modifiers & alt) != 0;
        }

        public void Dispose()
        {
            if (hook == IntPtr.Zero) return;
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate IntPtr KeyboardHook(int code, IntPtr message, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SetWindowsHookEx(int type, KeyboardHook callback, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string moduleName);
    }

    sealed class MediaState
    {
        public string Title, Artist, Album, SourceAppId;
        public string Identity = "";
        public ImageSource Artwork;
        public bool Video;
        public bool Playing, CanPrevious, CanNext, CanSeek;
        public double Position, Duration, PositionRate;
        public long PositionSampledAt;

        public double PositionAt(long now)
        {
            double elapsed = Playing && PositionSampledAt > 0
                ? Math.Max(0, Math.Min(2, (double)(now - PositionSampledAt) / Stopwatch.Frequency)) : 0;
            double position = Position + elapsed * PositionRate;
            return Duration > 0 ? Math.Min(Duration, position) : position;
        }

        public void SetPlayback(bool playing, double position, long now)
        {
            Playing = playing;
            Position = position;
            PositionSampledAt = now;
            if (PositionRate <= 0 && Duration > 0) PositionRate = 1;
        }
    }

    sealed class MediaArtworkCache
    {
        string trackKey, lastSource, lastAlbum;
        ImageSource current, lastPoster, stalePoster;
        DateTime nextRead, settleUntil;

        public void ClearTrack()
        {
            trackKey = null;
            current = null;
        }

        public async Task<ImageSource> ReadAsync(string key, string source, string album, DateTime now, Func<Task<ImageSource>> load)
        {
            if (trackKey != key)
            {
                bool sameAlbum = !String.IsNullOrWhiteSpace(album)
                    && String.Equals(album, lastAlbum, StringComparison.OrdinalIgnoreCase);
                stalePoster = source == lastSource && !sameAlbum ? lastPoster : null;
                trackKey = key;
                current = null;
                nextRead = now;
                settleUntil = now.AddSeconds(5);
            }

            if (now < nextRead || (current != null && now > settleUntil)) return current;

            // Windows can announce a track change before replacing the previous thumbnail.
            nextRead = now.AddMilliseconds(now < settleUntil ? 600 : 2000);
            var poster = await load();
            if (poster != null && !SamePixels(poster, stalePoster) && !SamePixels(poster, current))
            {
                current = lastPoster = poster;
                lastSource = source;
                lastAlbum = album;
            }
            return current;
        }

        static bool SamePixels(ImageSource first, ImageSource second)
        {
            if (ReferenceEquals(first, second)) return true;
            var left = first as BitmapSource;
            var right = second as BitmapSource;
            if (left == null || right == null || left.PixelWidth != right.PixelWidth || left.PixelHeight != right.PixelHeight)
                return false;

            int stride = left.PixelWidth * 4;
            var firstPixels = new byte[stride * left.PixelHeight];
            var secondPixels = new byte[firstPixels.Length];
            if (left.Format != PixelFormats.Bgra32) left = new FormatConvertedBitmap(left, PixelFormats.Bgra32, null, 0);
            if (right.Format != PixelFormats.Bgra32) right = new FormatConvertedBitmap(right, PixelFormats.Bgra32, null, 0);
            left.CopyPixels(firstPixels, stride, 0);
            right.CopyPixels(secondPixels, stride, 0);
            return firstPixels.SequenceEqual(secondPixels);
        }
    }

    // .NET Framework resolves these WinRT types from the installed OS.
    sealed class MediaSessions
    {
        const string Prefix = "Windows.Media.Control.";
        readonly Type managerType = RuntimeType(Prefix + "GlobalSystemMediaTransportControlsSessionManager");
        readonly Type sessionType = RuntimeType(Prefix + "GlobalSystemMediaTransportControlsSession");
        readonly Type infoType = RuntimeType(Prefix + "GlobalSystemMediaTransportControlsSessionPlaybackInfo");
        readonly Type controlsType = RuntimeType(Prefix + "GlobalSystemMediaTransportControlsSessionPlaybackControls");
        readonly Type propertiesType = RuntimeType(Prefix + "GlobalSystemMediaTransportControlsSessionMediaProperties");
        readonly Type timelineType = RuntimeType(Prefix + "GlobalSystemMediaTransportControlsSessionTimelineProperties");
        static readonly MethodInfo asTask = typeof(WindowsRuntimeSystemExtensions).GetMethods()
            .Single(m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1
                && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
        object manager, session;
        readonly MediaArtworkCache artwork = new MediaArtworkCache();

        internal static Type RuntimeType(string name)
        {
            return Type.GetType(name + ", Windows, ContentType=WindowsRuntime", true);
        }

        static object Call(Type type, object target, string method, params object[] args)
        {
            return type.GetMethod(method).Invoke(target, args);
        }

        static object Read(Type type, object target, string property)
        {
            return type.GetProperty(property).GetValue(target);
        }

        internal static async Task<object> WaitFor(object operation, Type resultType)
        {
            var task = (Task)asTask.MakeGenericMethod(resultType).Invoke(null, new[] { operation });
            await task;
            return task.GetType().GetProperty("Result").GetValue(task);
        }

        async Task<ImageSource> ReadArtwork(object properties)
        {
            var thumbnail = Read(propertiesType, properties, "Thumbnail");
            if (thumbnail == null) return null;
            try
            {
                var referenceType = RuntimeType("Windows.Storage.Streams.IRandomAccessStreamReference");
                var contentType = RuntimeType("Windows.Storage.Streams.IRandomAccessStreamWithContentType");
                var randomAccessType = RuntimeType("Windows.Storage.Streams.IRandomAccessStream");
                var stream = await WaitFor(Call(referenceType, thumbnail, "OpenReadAsync"), contentType);
                var convert = typeof(System.IO.WindowsRuntimeStreamExtensions).GetMethod("AsStream", new[] { randomAccessType });
                using (var input = (System.IO.Stream)convert.Invoke(null, new[] { stream }))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 128;
                    image.StreamSource = input;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            // A missing or unreadable image must not interrupt media controls.
            catch (Exception) { return null; }
        }

        public async Task<MediaState> ReadAsync()
        {
            if (manager == null)
                manager = await WaitFor(Call(managerType, null, "RequestAsync"), managerType);
            return await ReadSessionAsync(Call(managerType, manager, "GetCurrentSession"));
        }

        public Task<MediaState> ReadAttachedAsync() { return ReadSessionAsync(session); }

        public Task<MediaState> FindSavedTrackAsync(MusicBookmark saved)
        {
            return FindSessionAsync(state => saved.Matches(state));
        }

        public async Task<MediaState> FindSessionAsync(Func<MediaState, bool> matches, bool includeVideo = false)
        {
            var current = await ReadAsync();
            if (current != null && (includeVideo || !current.Video) && matches(current)) return current;
            var sessions = Call(managerType, manager, "GetSessions") as System.Collections.IEnumerable;
            if (sessions == null) return null;
            var previous = session;
            foreach (object candidate in sessions)
            {
                if (candidate == null || Equals(previous, candidate)) continue;
                try
                {
                    var state = await ReadSessionAsync(candidate);
                    if (state != null && (includeVideo || !state.Video) && matches(state)) return state;
                }
                catch (Exception) { /* A browser tab can close while Windows is enumerating sessions. */ }
            }
            session = previous;
            return null;
        }

        async Task<MediaState> ReadSessionAsync(object current)
        {
            if (current == null)
            {
                session = null;
                artwork.ClearTrack();
                return null;
            }

            var properties = await WaitFor(Call(sessionType, current, "TryGetMediaPropertiesAsync"), propertiesType);
            if (properties == null)
            {
                session = null;
                return null;
            }

            var title = (string)Read(propertiesType, properties, "Title");
            var artist = (string)Read(propertiesType, properties, "Artist");
            var source = (string)Read(sessionType, current, "SourceAppUserModelId");
            var album = (string)Read(propertiesType, properties, "AlbumTitle");
            var key = source + "\n" + title + "\n" + artist + "\n" + album;
            var poster = await artwork.ReadAsync(key, source, album, DateTime.UtcNow, () => ReadArtwork(properties));

            var info = Call(sessionType, current, "GetPlaybackInfo");
            var controls = Read(infoType, info, "Controls");
            var timeline = Call(sessionType, current, "GetTimelineProperties");
            var playing = Read(infoType, info, "PlaybackStatus").ToString() == "Playing";
            var start = (TimeSpan)Read(timelineType, timeline, "StartTime");
            var end = (TimeSpan)Read(timelineType, timeline, "EndTime");
            var position = (TimeSpan)Read(timelineType, timeline, "Position") - start;
            var updated = (DateTimeOffset)Read(timelineType, timeline, "LastUpdatedTime");
            long sampledAt = Stopwatch.GetTimestamp();
            double positionRate = 0;
            if (playing && updated != DateTimeOffset.MinValue)
            {
                var rate = (double?)Read(infoType, info, "PlaybackRate") ?? 1;
                var elapsed = (DateTimeOffset.UtcNow - updated).TotalSeconds;
                if (elapsed >= 0 && elapsed < 86400 && rate > 0 && rate < 32)
                {
                    positionRate = rate;
                    position += TimeSpan.FromSeconds(elapsed * rate);
                }
            }
            var duration = Math.Max(0, (end - start).TotalSeconds);
            session = current;
            return new MediaState
            {
                Identity = key,
                SourceAppId = source,
                Title = title,
                Artist = artist,
                Album = album,
                Artwork = poster,
                Video = Convert.ToString(Read(propertiesType, properties, "PlaybackType")) == "Video",
                Playing = playing,
                CanPrevious = (bool)Read(controlsType, controls, "IsPreviousEnabled"),
                CanNext = (bool)Read(controlsType, controls, "IsNextEnabled"),
                CanSeek = duration > 0 && (bool)Read(controlsType, controls, "IsPlaybackPositionEnabled"),
                Position = Math.Max(0, Math.Min(position.TotalSeconds, duration)),
                PositionRate = duration > 0 ? positionRate : 0,
                PositionSampledAt = sampledAt,
                Duration = duration
            };
        }

        public async Task<bool> ControlAsync(string action, double seconds)
        {
            var current = session;
            if (current == null)
                return false;
            if (action == "TryChangePlaybackPositionAsync")
            {
                var timeline = Call(sessionType, current, "GetTimelineProperties");
                var start = (TimeSpan)Read(timelineType, timeline, "StartTime");
                return (bool)await WaitFor(Call(sessionType, current, action, (start + TimeSpan.FromSeconds(seconds)).Ticks), typeof(bool));
            }
            return (bool)await WaitFor(Call(sessionType, current, action), typeof(bool));
        }

        bool IsPlaying(object current)
        {
            var info = Call(sessionType, current, "GetPlaybackInfo");
            return Read(infoType, info, "PlaybackStatus").ToString() == "Playing";
        }

        async Task<bool> TryPlaybackCommand(object current, string action)
        {
            try { return (bool)await WaitFor(Call(sessionType, current, action), typeof(bool)); }
            catch (Exception ex)
            {
                var cause = ex.GetBaseException();
                if (cause is COMException || cause is NotSupportedException || cause is NotImplementedException) return false;
                throw;
            }
        }

        public async Task<bool> SetPlaybackAsync(bool playing, bool allowMediaKey = true)
        {
            var current = session;
            if (current == null) return false;
            return await SetPlaybackAsync(playing, () => IsPlaying(current), action => TryPlaybackCommand(current, action), async () => {
                if (!allowMediaKey || !Equals(current, Call(managerType, manager, "GetCurrentSession"))) return false;
                WindowsDesktop.PressMediaPlayPause();
                await Task.Delay(180);
                return true;
            });
        }

        public async Task<bool> SetPlaybackConfirmedAsync(bool playing, bool allowMediaKey)
        {
            var current = session;
            if (current == null) return false;
            if (IsPlaying(current) == playing) return true;
            await TryPlaybackCommand(current, playing ? "TryPlayAsync" : "TryPauseAsync");
            if (await WaitForPlaybackAsync(current, playing)) return true;
            await TryPlaybackCommand(current, "TryTogglePlayPauseAsync");
            if (await WaitForPlaybackAsync(current, playing)) return true;
            if (!allowMediaKey || !Equals(current, Call(managerType, manager, "GetCurrentSession"))) return false;
            WindowsDesktop.PressMediaPlayPause();
            return await WaitForPlaybackAsync(current, playing);
        }

        async Task<bool> WaitForPlaybackAsync(object current, bool playing)
        {
            for (int attempt = 0; attempt < 5 && IsPlaying(current) != playing; attempt++)
                await Task.Delay(100);
            return IsPlaying(current) == playing;
        }

        internal static async Task<bool> SetPlaybackAsync(bool playing, Func<bool> isPlaying, Func<string, Task<bool>> command,
            Func<Task<bool>> pressMediaKey)
        {
            string explicitCommand = playing ? "TryPlayAsync" : "TryPauseAsync";
            if (isPlaying() == playing) return await command(explicitCommand) || isPlaying() == playing;
            bool accepted = await command("TryTogglePlayPauseAsync");
            if (accepted)
            {
                for (int i = 0; i < 4 && isPlaying() != playing; i++) await Task.Delay(85);
            }
            if (isPlaying() == playing) return true;

            // The explicit command is safe if the original toggle was accepted but took time to arrive.
            bool explicitAccepted = await command(explicitCommand);
            if (explicitAccepted || accepted || isPlaying() == playing) return true;
            return await pressMediaKey() && isPlaying() == playing;
        }
    }

    sealed class AppEntry
    {
        public string Name { get; set; }
        public string Id;
        internal string ShortcutPath, TargetPath;
        internal Task<ImageSource> SearchIcon;
        public override string ToString() { return Name; }
    }

    sealed class DockSession
    {
        readonly string folder;
        readonly int sessionId;
        static readonly string[] ProcessNames = { "Dock_64.original", "Dock_64", "dock" };

        public DockSession(string folder)
        {
            this.folder = folder;
            using (var current = Process.GetCurrentProcess()) sessionId = current.SessionId;
        }

        public bool IsRunning()
        {
            foreach (var name in ProcessNames)
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        try
                        {
                            if (process.SessionId == sessionId && IsInstalledDock(folder, ImagePath(process.Id)))
                                return true;
                        }
                        catch (InvalidOperationException) { /* The Dock can exit between enumeration and inspection. */ }
                        catch (System.ComponentModel.Win32Exception) { /* Processes in other sessions may be inaccessible. */ }
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return false;
        }

        internal static bool IsInstalledDock(string folder, string image)
        {
            if (String.IsNullOrEmpty(image) || !String.Equals(folder, Path.GetDirectoryName(image), StringComparison.OrdinalIgnoreCase))
                return false;
            return ProcessNames.Contains(Path.GetFileNameWithoutExtension(image), StringComparer.OrdinalIgnoreCase)
                && String.Equals(Path.GetExtension(image), ".exe", StringComparison.OrdinalIgnoreCase);
        }

        static string ImagePath(int id)
        {
            using (var handle = OpenProcess(0x1000, false, id))
            {
                if (handle.IsInvalid) return null;
                var path = new System.Text.StringBuilder(32768);
                int count = path.Capacity;
                return QueryFullProcessImageName(handle, 0, path, ref count) ? path.ToString() : null;
            }
        }

        [DllImport("kernel32.dll")]
        static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
            int flags, System.Text.StringBuilder path, ref int size);
    }

    static partial class WindowsDesktop
    {
        public static void SetOverlayWindowStyle(IntPtr window)
        {
            const int extendedStyle = -20;
            const int toolWindow = 0x00000080;
            const int appWindow = 0x00040000;
            const uint refreshFrameWithoutMoving = 0x0037;
            var previous = GetWindowStyle(window, extendedStyle);
            var overlay = (previous | toolWindow) & ~appWindow;
            if (previous == overlay) return;
            SetWindowStyle(window, extendedStyle, overlay);
            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, refreshFrameWithoutMoving);
        }

        public static Task<List<AppEntry>> ListAppsAsync()
        {
            var result = new TaskCompletionSource<List<AppEntry>>();
            var thread = new Thread(() =>
            {
                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                    dynamic folder = shell.NameSpace("shell:AppsFolder");
                    var entries = new List<AppEntry>();
                    var shortcuts = IndexAppShortcuts();
                    if (folder != null)
                    {
                        foreach (dynamic item in folder.Items())
                        {
                            string name = item.Name;
                            string id = item.Path;
                            if (String.IsNullOrWhiteSpace(name) || String.IsNullOrWhiteSpace(id)) continue;
                            string shortcut;
                            shortcuts.TryGetValue(name, out shortcut);
                            string target = null;
                            try { target = item.ExtendedProperty("System.Link.TargetParsingPath") as string; }
                            catch (COMException) { }
                            entries.Add(new AppEntry { Name = name, Id = id, ShortcutPath = shortcut, TargetPath = target });
                        }
                    }
                    result.SetResult(entries.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToList());
                }
                catch (Exception ex) { result.SetException(ex); }
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }

        static Dictionary<string, string> IndexAppShortcuts()
        {
            var shortcuts = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                string path = Environment.GetFolderPath(folder);
                if (!Directory.Exists(path)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(path, "*.lnk", SearchOption.AllDirectories))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (!shortcuts.ContainsKey(name)) shortcuts.Add(name, file);
                        else if (!String.Equals(shortcuts[name], file, StringComparison.OrdinalIgnoreCase)) shortcuts[name] = null;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return shortcuts;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShellAppIcon
        {
            public IntPtr Handle;
            public int IconIndex;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint mode);
        [DllImport("ole32.dll")] static extern void CoUninitialize();
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr item, uint flags, IntPtr attributes);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
        static extern IntPtr GetShellAppIcon(IntPtr item, uint attributes, out ShellAppIcon icon, uint bytes, uint flags);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
        static extern IntPtr GetShellPathIcon(string path, uint attributes, out ShellAppIcon icon, uint bytes, uint flags);
        [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        const uint SystemIconIndex = 0x4000;

        public static ImageSource ReadSearchPathIcon(string path, bool folder)
        {
            const uint useFileAttributes = 0x10;
            int initialized = CoInitializeEx(IntPtr.Zero, 0);
            try
            {
                ShellAppIcon shellIcon;
                uint attributes = folder ? 0x10u : 0x80u;
                IntPtr images = GetShellPathIcon(path, attributes, out shellIcon,
                    (uint)Marshal.SizeOf(typeof(ShellAppIcon)), SystemIconIndex | useFileAttributes);
                return SearchIconImage(images, shellIcon.IconIndex);
            }
            catch (ExternalException) { return null; }
            catch (ArgumentException) { return null; }
            finally { if (initialized >= 0) CoUninitialize(); }
        }

        static ImageSource SearchIconImage(IntPtr imageList, int index)
        {
            if (imageList == IntPtr.Zero || index < 0) return null;
            // Read the base icon before Explorer composites the shortcut badge.
            IntPtr icon = ImageList_GetIcon(imageList, index, 0);
            if (icon == IntPtr.Zero) return null;
            try
            {
                var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon,
                    System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                image.Freeze();
                return image;
            }
            finally { DestroyIcon(icon); }
        }

        public static ImageSource ReadAppIcon(AppEntry app)
        {
            int initialized = CoInitializeEx(IntPtr.Zero, 0);
            try
            {
                // Desktop shortcuts can specify a custom icon that AppsFolder does not resolve.
                return ReadShellAppIcon(app.ShortcutPath) ?? ReadShellAppIcon(@"shell:AppsFolder\" + app.Id)
                    ?? ReadShellAppIcon(app.TargetPath);
            }
            finally { if (initialized >= 0) CoUninitialize(); }
        }

        static ImageSource ReadShellAppIcon(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            var item = IntPtr.Zero;
            try
            {
                const uint fromShellItem = 0x8;
                if (SHParseDisplayName(path, IntPtr.Zero, out item, 0, IntPtr.Zero) < 0) return null;
                ShellAppIcon icon;
                IntPtr images = GetShellAppIcon(item, 0, out icon,
                    (uint)Marshal.SizeOf(typeof(ShellAppIcon)), SystemIconIndex | fromShellItem);
                return SearchIconImage(images, icon.IconIndex);
            }
            catch (ExternalException) { return null; }
            catch (ArgumentException) { return null; }
            finally { if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item); }
        }

        public static void LaunchApp(AppEntry app)
        {
            Process.Start("explorer.exe", "\"shell:AppsFolder\\" + app.Id.Replace("\"", "") + "\"");
        }

        public static void Open(string target)
        {
            using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { }
        }

        public static void Shortcut(Forms.Keys key)
        {
            keybd_event(0x5B, 0, 0, UIntPtr.Zero);
            keybd_event((byte)key, 0, 0, UIntPtr.Zero);
            keybd_event((byte)key, 0, 2, UIntPtr.Zero);
            keybd_event(0x5B, 0, 2, UIntPtr.Zero);
        }

        public static async Task<bool> TryEnableEnergySaverAsync()
        {
            if (EnergySaverIsOn()) return true;
            Shortcut(Forms.Keys.A);
            return await Task.Run(async () => {
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    await Task.Delay(110);
                    var window = GetForegroundWindow();
                    if (window == IntPtr.Zero) continue;
                    var name = new System.Text.StringBuilder(128);
                    GetClassName(window, name, name.Capacity);
                    if (name.ToString() != "ControlCenterWindow") continue;
                    try
                    {
                        var panel = AutomationElement.FromHandle(window);
                        var tile = panel.FindFirst(TreeScope.Descendants, new OrCondition(
                            new PropertyCondition(AutomationElement.NameProperty, "Energy saver", PropertyConditionFlags.IgnoreCase),
                            new PropertyCondition(AutomationElement.NameProperty, "Battery saver", PropertyConditionFlags.IgnoreCase)));
                        if (tile == null || !tile.Current.IsEnabled || GetForegroundWindow() != window) continue;
                        object pattern;
                        if (tile.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
                        {
                            var toggle = (TogglePattern)pattern;
                            if (toggle.Current.ToggleState == ToggleState.Off && !EnergySaverIsOn()) toggle.Toggle();
                        }
                        else if (!EnergySaverIsOn() && tile.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                            ((InvokePattern)pattern).Invoke();
                        for (int wait = 0; wait < 6 && !EnergySaverIsOn(); wait++) await Task.Delay(100);
                        if (!EnergySaverIsOn()) return false;
                        if (GetForegroundWindow() == window)
                        {
                            keybd_event((byte)Forms.Keys.Escape, 0, 0, UIntPtr.Zero);
                            keybd_event((byte)Forms.Keys.Escape, 0, 2, UIntPtr.Zero);
                        }
                        return true;
                    }
                    catch (ElementNotAvailableException) { }
                    catch (InvalidOperationException) { }
                    catch (COMException) { }
                }
                return false;
            });
        }

        public static async Task EnableEnergySaverInSettingsAsync()
        {
            Open("ms-settings:powersleep");
            await Task.Run(async () => {
                for (int attempt = 0; attempt < 20 && !EnergySaverIsOn(); attempt++)
                {
                    await Task.Delay(150);
                    var window = GetForegroundWindow();
                    if (window == IntPtr.Zero) continue;
                    try
                    {
                        var panel = AutomationElement.FromHandle(window);
                        if (panel.Current.Name != "Settings") continue;
                        var options = panel.FindAll(TreeScope.Descendants, new OrCondition(
                            new PropertyCondition(AutomationElement.NameProperty, "Always use energy saver", PropertyConditionFlags.IgnoreCase),
                            new PropertyCondition(AutomationElement.NameProperty, "Energy saver", PropertyConditionFlags.IgnoreCase)));
                        foreach (AutomationElement option in options)
                        {
                            if (!option.Current.IsEnabled || GetForegroundWindow() != window) break;
                            object pattern;
                            if (option.Current.Name.Equals("Always use energy saver", StringComparison.OrdinalIgnoreCase)
                                && option.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
                            {
                                var toggle = (TogglePattern)pattern;
                                if (toggle.Current.ToggleState == ToggleState.Off && !EnergySaverIsOn()) toggle.Toggle();
                                return;
                            }
                            if (option.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
                            {
                                var expander = (ExpandCollapsePattern)pattern;
                                if (expander.Current.ExpandCollapseState == ExpandCollapseState.Collapsed) expander.Expand();
                            }
                        }
                    }
                    catch (ElementNotAvailableException) { }
                    catch (InvalidOperationException) { }
                    catch (COMException) { }
                }
            });
        }

        static bool EnergySaverIsOn()
        {
            SystemPowerStatus power;
            return GetSystemPowerStatus(out power) && power.SystemStatusFlag == 1;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SystemPowerStatus
        {
            public byte AcLineStatus, BatteryFlag, BatteryPercent, SystemStatusFlag;
            public uint BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SystemPowerStatus power);

        internal static void PressMediaPlayPause()
        {
            byte key = (byte)Forms.Keys.MediaPlayPause;
            keybd_event(key, 0, 1, UIntPtr.Zero);
            keybd_event(key, 0, 3, UIntPtr.Zero);
        }

        public static void RestoreForegroundWindow(IntPtr overlay, IntPtr previous)
        {
            if (previous != IntPtr.Zero && previous != overlay && GetForegroundWindow() == overlay
                && IsWindowVisible(previous) && !IsIconic(previous))
                SetForegroundWindow(previous);
        }

        public static async Task<bool> FocusMediaSourceAsync(MediaState media)
        {
            string browser = BrowserProcess(media.SourceAppId);
            var windows = MediaWindows(media.SourceAppId, browser);
            if (windows.Count == 0) return false;

            var target = windows[0];
            AutomationElement tab = null;
            if (browser != null)
            {
                var match = await Task.Run(() => FindMediaTab(windows, media));
                if (match != null)
                {
                    target = match.Item1;
                    tab = match.Item2;
                }
            }

            bool minimized = IsIconic(target);
            if (minimized) ShowWindowAsync(target, 9); // SW_RESTORE
            if (!SetForegroundWindow(target) && GetForegroundWindow() != target) return false;
            if (browser != null)
            {
                // Some browsers expose their tabs only after the window is restored.
                if (minimized && tab == null)
                {
                    await Task.Delay(120);
                    var match = await Task.Run(() => FindMediaTab(new[] { target }, media));
                    if (match != null) tab = match.Item2;
                }
                if (tab != null) await Task.Run(() => SelectMediaTab(tab));
            }
            return true;
        }

        internal static string BrowserProcess(string source)
        {
            if (String.IsNullOrWhiteSpace(source)) return null;
            string name = SessionProcessName(source);
            foreach (string browser in new[] { "chrome", "msedge", "firefox", "brave", "vivaldi", "opera" })
            {
                if (name == browser || name.StartsWith(browser + ".", StringComparison.Ordinal)
                    || (browser == "firefox" && name.StartsWith("firefox-", StringComparison.Ordinal))
                    || (browser == "opera" && name == "operastable"))
                    return browser;
            }
            return null;
        }

        public static Task<MusicSource> ReadMusicBrowserSourceAsync(MediaState media, bool identifyRegularYouTube = false)
        {
            return Task.Run(() => {
                string browser = BrowserProcess(media.SourceAppId);
                if (browser == null) return null;
                var match = FindMediaTab(MediaWindows(media.SourceAppId, browser), media);
                if (match == null) return null;
                try
                {
                    var tab = match.Item2;
                    object selection;
                    if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selection)
                        && ((SelectionItemPattern)selection).Current.IsSelected)
                    {
                        var root = AutomationElement.FromHandle(match.Item1);
                        string address = ReadBrowserAddress(root);
                        var source = address.Length > 0
                            ? MusicSource.FromAddress(address) : MusicSource.FromTabTitle(tab.Current.Name);
                        if (source == null) return identifyRegularYouTube && MusicSource.IsRegularYouTube(address, tab.Current.Name)
                            ? MusicSource.RegularYouTube : null;
                        var direct = ReadMusicPageLink(root, media.Title, source.Name);
                        return direct ?? (source.Name == MusicSource.Spotify
                            ? MusicSource.FromAddress("https://open.spotify.com/") : source);
                    }
                    string title = tab.Current.Name;
                    if (identifyRegularYouTube && MusicSource.IsRegularYouTube("", title)) return MusicSource.RegularYouTube;
                    return MusicSource.FromTabTitle(title) ?? SpotifyBackgroundSource(title, media);
                }
                catch (ElementNotAvailableException) { return null; }
                catch (InvalidOperationException) { return null; }
                catch (ArgumentException) { return null; }
                catch (COMException) { return null; }
            });
        }

        internal static MusicSource SpotifyBackgroundSource(string tabTitle, MediaState media)
        {
            if (media == null || media.Video || String.IsNullOrWhiteSpace(media.Title)
                || String.IsNullOrWhiteSpace(media.Artist) || String.IsNullOrWhiteSpace(tabTitle))
                return null;

            // Spotify's Web Player puts the playing title and artists on its tab. Chromium may
            // append audio, memory, or tab-state labels when the browser tab isn't selected.
            string label = tabTitle.Trim();
            string songAndArtist = media.Title.Trim() + " • " + media.Artist.Trim();
            if (label.Equals(songAndArtist, StringComparison.OrdinalIgnoreCase)
                || label.StartsWith(songAndArtist + " - ", StringComparison.OrdinalIgnoreCase))
                return MusicSource.FromAddress("https://open.spotify.com/");
            return null;
        }

        static MusicSource ReadMusicPageLink(AutomationElement root, string title, string provider)
        {
            if (root == null || String.IsNullOrWhiteSpace(title)) return null;
            // The now-playing title in a web music player can link to the song even while browsing an album or playlist.
            var links = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink));
            MusicSource result = null;
            MusicSource nowPlaying = null;
            bool titleConflict = false, nowPlayingConflict = false;
            foreach (AutomationElement link in links)
            {
                bool sameTitle = String.Equals(link.Current.Name.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase);
                if (!sameTitle) continue;
                var value = link.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string;
                var source = MusicSource.FromAddress(value);
                if (source == null || source.Name != provider || source.TrackUrl.Length == 0) continue;
                titleConflict |= result != null && result.TrackUrl != source.TrackUrl;
                result = source;
                if (provider == MusicSource.Spotify && IsInNowPlaying(link))
                {
                    nowPlayingConflict |= nowPlaying != null && nowPlaying.TrackUrl != source.TrackUrl;
                    nowPlaying = source;
                }
            }
            if (nowPlaying != null && !nowPlayingConflict) return nowPlaying;
            return titleConflict ? null : result;
        }

        static bool IsInNowPlaying(AutomationElement link)
        {
            var walker = TreeWalker.ControlViewWalker;
            var parent = walker.GetParent(link);
            for (int depth = 0; parent != null && depth < 7; depth++)
            {
                if ((parent.Current.Name ?? "").IndexOf("now playing", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                parent = walker.GetParent(parent);
            }
            return false;
        }

        static string ReadBrowserAddress(AutomationElement root)
        {
            var pending = new Queue<AutomationElement>();
            var walker = TreeWalker.ControlViewWalker;
            if (root != null) pending.Enqueue(root);
            while (pending.Count > 0)
            {
                var element = pending.Dequeue();
                var properties = element.Current;
                if (properties.ControlType == ControlType.Document || properties.ControlType == ControlType.TabItem) continue;
                if (properties.ControlType == ControlType.Edit && !properties.HasKeyboardFocus)
                {
                    string id = properties.AutomationId;
                    string name = properties.Name ?? "";
                    object pattern;
                    if ((id == "addressEditBox" || id == "urlbar-input"
                        || name.Equals("Address and search bar", StringComparison.OrdinalIgnoreCase)
                        || name.IndexOf("enter address", StringComparison.OrdinalIgnoreCase) >= 0)
                        && element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
                        return ((ValuePattern)pattern).Current.Value ?? "";
                }
                for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
                    pending.Enqueue(child);
            }
            return "";
        }

        public static Task<AutomationElement> FindSavedSongPlayAsync(MusicBookmark song)
        {
            return Task.Run(() => {
                foreach (var browser in new[] { "chrome", "msedge", "firefox", "brave", "vivaldi", "opera" })
                {
                    foreach (var window in MediaWindows(browser, browser))
                    {
                        try
                        {
                            var root = AutomationElement.FromHandle(window);
                            var page = MusicSource.FromAddress(ReadBrowserAddress(root));
                            if (page == null || page.Name != song.Provider) continue;
                            var button = FindPlayOnMusicPage(root, song, page);
                            if (button != null) return button;
                        }
                        catch (ElementNotAvailableException) { }
                        catch (InvalidOperationException) { }
                        catch (ArgumentException) { }
                        catch (COMException) { }
                    }
                }
                return null;
            });
        }

        static AutomationElement FindPlayOnMusicPage(AutomationElement root, MusicBookmark song, MusicSource page)
        {
            bool hasLink = !String.IsNullOrEmpty(song.TrackUrl);
            bool exactPage = hasLink && page.TrackUrl == song.TrackUrl;
            var named = new List<AutomationElement>();
            var primary = new List<AutomationElement>();
            var buttons = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement button in buttons)
            {
                var properties = button.Current;
                if (!properties.IsEnabled) continue;
                string name = TabWords(properties.Name);
                if (MatchesSavedPlayLabel(name, song, exactPage || hasLink))
                {
                    if (hasLink && ButtonSharesTrackLink(button, song.TrackUrl)) return button;
                    if (exactPage || !hasLink) named.Add(button);
                }
                else if (exactPage && !properties.IsOffscreen && (name == "play" || name == "play k")
                    && !IsInNowPlaying(button) && (song.Provider != MusicSource.Apple || !song.TrackUrl.Contains("?i=")))
                    primary.Add(button);
            }
            if (named.Count == 1) return named[0];
            return primary.Count == 1 ? primary[0] : null;
        }

        internal static bool MatchesSavedPlayLabel(string label, MusicBookmark song, bool allowTitleOnly)
        {
            string title = "play " + TabWords(song.Title);
            string artist = TabWords(song.Artist);
            string name = TabWords(label);
            return ((allowTitleOnly || artist.Length == 0) && name == title)
                || (artist.Length > 0 && (name == title + " " + artist || name == title + " by " + artist));
        }

        static bool ButtonSharesTrackLink(AutomationElement button, string url)
        {
            var walker = TreeWalker.ControlViewWalker;
            var row = walker.GetParent(button);
            for (int depth = 0; row != null && depth < 4; depth++, row = walker.GetParent(row))
            {
                var type = row.Current.ControlType;
                if (type != ControlType.DataItem && type != ControlType.TreeItem && type != ControlType.ListItem) continue;
                var links = row.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink));
                foreach (AutomationElement link in links)
                {
                    var target = MusicSource.FromAddress(link.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string);
                    if (target != null && target.TrackUrl == url) return true;
                }
                break;
            }
            return false;
        }

        public static Task<bool> InvokeSavedSongPlayAsync(AutomationElement button)
        {
            return Task.Run(() => {
                try
                {
                    object pattern;
                    if (!button.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) return false;
                    ((InvokePattern)pattern).Invoke();
                    return true;
                }
                catch (ElementNotAvailableException) { return false; }
                catch (InvalidOperationException) { return false; }
                catch (COMException) { return false; }
            });
        }

        public static Task<bool> TryControlBrowserPlaybackAsync(MediaState media, bool playing)
        {
            return TryControlBrowserPlayerAsync(media, playing ? "play" : "pause", false);
        }

        public static Task<bool> TryControlSpotifyWebAsync(MediaState media, string action)
        {
            return TryControlBrowserPlayerAsync(media, action == "resume" ? "play" : action, true);
        }

        static async Task<bool> TryControlBrowserPlayerAsync(MediaState media, string action, bool spotifyOnly)
        {
            var button = await Task.Run(() => {
                string browser = BrowserProcess(media.SourceAppId);
                if (browser == null) return null;
                var match = FindMediaTab(MediaWindows(media.SourceAppId, browser), media);
                if (match == null) return null;
                try
                {
                    object selection;
                    if (!match.Item2.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selection)
                        || !((SelectionItemPattern)selection).Current.IsSelected) return null;
                    var root = AutomationElement.FromHandle(match.Item1);
                    var source = MusicSource.FromAddress(ReadBrowserAddress(root));
                    if (source == null || (spotifyOnly && (source.Name != MusicSource.Spotify
                        || (MediaTabScore(match.Item2.Current.Name, match.Item2.Current.HelpText, media.Title) & 2) == 0))) return null;
                    var buttons = root.FindAll(TreeScope.Descendants, new PropertyCondition(
                        AutomationElement.ControlTypeProperty, ControlType.Button));
                    var matchingControls = new List<AutomationElement>();
                    foreach (AutomationElement item in buttons)
                    {
                        var properties = item.Current;
                        if (properties.IsOffscreen || !properties.IsEnabled) continue;
                        string name = TabWords(properties.Name);
                        if (name != action && name != action + " k" && name != action + " track") continue;
                        if (IsInNowPlaying(item)) return item;
                        matchingControls.Add(item);
                    }
                    return matchingControls.Count == 1 ? matchingControls[0] : null;
                }
                catch (ElementNotAvailableException) { return null; }
                catch (InvalidOperationException) { return null; }
                catch (COMException) { return null; }
            });
            return button != null && await InvokeSavedSongPlayAsync(button);
        }

        public static async Task<bool> TrySeekSpotifyWebAsync(MediaState media, double seconds)
        {
            string browser = BrowserProcess(media.SourceAppId);
            if (browser == null || media.Duration <= 0 || media.Video) return false;
            double ratio = Math.Max(0, Math.Min(1, seconds / media.Duration));
            var progress = await Task.Run(() => SetSpotifyProgress(media, browser, ratio));
            if (progress == null) return false;

            // Setting a browser range can succeed at the API level without moving playback.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(150);
                bool moved = await Task.Run(() => {
                    try
                    {
                        var range = progress.Current;
                        return Math.Abs(range.Value - (range.Minimum + ratio * (range.Maximum - range.Minimum)))
                            <= 2 * (range.Maximum - range.Minimum) / media.Duration;
                    }
                    catch (ElementNotAvailableException) { return false; }
                    catch (InvalidOperationException) { return false; }
                    catch (COMException) { return false; }
                });
                if (moved) return true;
            }
            return false;
        }

        static RangeValuePattern SetSpotifyProgress(MediaState media, string browser, double ratio)
        {
            foreach (var window in MediaWindows(media.SourceAppId, browser))
            {
                try
                {
                    var root = AutomationElement.FromHandle(window);
                    if (root == null) continue;
                    var documents = root.FindAll(TreeScope.Descendants, new PropertyCondition(
                        AutomationElement.ControlTypeProperty, ControlType.Document));
                    foreach (AutomationElement document in documents)
                    {
                        var source = MusicSource.FromAddress(document.GetCurrentPropertyValue(ValuePattern.ValueProperty, true) as string);
                        if (source == null || source.Name != MusicSource.Spotify
                            || SpotifyBackgroundSource(document.Current.Name, media) == null) continue;

                        var sliders = document.FindAll(TreeScope.Descendants, new PropertyCondition(
                            AutomationElement.ControlTypeProperty, ControlType.Slider));
                        foreach (AutomationElement slider in sliders)
                        {
                            var item = slider.Current;
                            string name = TabWords(item.Name);
                            if (!item.IsEnabled || (name != "change progress" && name != "playback position"
                                && name != "playback progress")) continue;
                            object pattern;
                            if (!slider.TryGetCurrentPattern(RangeValuePattern.Pattern, out pattern)) continue;
                            var range = (RangeValuePattern)pattern;
                            var info = range.Current;
                            if (info.IsReadOnly || info.Maximum <= info.Minimum) continue;
                            range.SetValue(info.Minimum + ratio * (info.Maximum - info.Minimum));
                            return range;
                        }
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
                catch (ArgumentException) { }
                catch (COMException) { }
            }
            return null;
        }

        static string SessionProcessName(string source)
        {
            string name = source.Trim().Replace('/', '\\');
            name = name.Substring(name.LastIndexOf('\\') + 1);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            return name.ToLowerInvariant();
        }

        static List<IntPtr> MediaWindows(string source, string browser)
        {
            var windows = new List<IntPtr>();
            string processName = browser ?? SessionProcessName(source);
            var matchedProcesses = new Dictionary<uint, bool>();
            EnumWindows((window, _) => {
                if (!IsWindowVisible(window) || GetWindow(window, 4) != IntPtr.Zero || GetWindowTextLength(window) == 0)
                    return true;
                uint pid;
                GetWindowThreadProcessId(window, out pid);
                bool matches;
                if (!matchedProcesses.TryGetValue(pid, out matches))
                {
                    matches = MatchesMediaProcess(pid, processName, source);
                    matchedProcesses.Add(pid, matches);
                }
                if (matches) windows.Add(window);
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        static bool MatchesMediaProcess(uint pid, string processName, string source)
        {
            try
            {
                using (var process = Process.GetProcessById((int)pid))
                {
                    if (String.Equals(process.ProcessName, processName, StringComparison.OrdinalIgnoreCase)) return true;
                }
                if (source.IndexOf('!') >= 0)
                {
                    using (var process = OpenProcess(0x1000, false, pid))
                    {
                        uint length = 256;
                        var id = new System.Text.StringBuilder((int)length);
                        return !process.IsInvalid && GetApplicationUserModelId(process, ref length, id) == 0
                            && String.Equals(id.ToString(), source, StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            return false;
        }

        static Tuple<IntPtr, AutomationElement> FindMediaTab(IEnumerable<IntPtr> windows, MediaState media)
        {
            Tuple<IntPtr, AutomationElement> match = null;
            int best = 0;
            foreach (var window in windows)
            {
                try
                {
                    var root = AutomationElement.FromHandle(window);
                    var pending = new Queue<AutomationElement>();
                    var walker = TreeWalker.ControlViewWalker;
                    if (root != null) pending.Enqueue(root);
                    for (int visited = 0; pending.Count > 0 && visited < 1024; visited++)
                    {
                        var element = pending.Dequeue();
                        var type = element.Current.ControlType;
                        if (type == ControlType.TabItem)
                        {
                            int score = MediaTabScore(element.Current.Name, element.Current.HelpText, media.Title);
                            if (score > best)
                            {
                                best = score;
                                match = Tuple.Create(window, element);
                            }
                            else if (score == best) match = null;
                            continue;
                        }
                        // The browser's tab strip lives outside its page content.
                        if (type == ControlType.Document) continue;
                        for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
                            pending.Enqueue(child);
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            }
            return match;
        }

        internal static int MediaTabScore(string name, string helpText, string title)
        {
            string label = TabWords(name), track = TabWords(title);
            string indicators = label + " " + TabWords(helpText);
            bool titleMatches = track.Length >= 3 && (" " + label + " ").Contains(" " + track + " ");
            bool audible = indicators.Contains("playing audio") || indicators.Contains("audio playing")
                || indicators.Contains("playing sound") || indicators.Contains("sound playing");
            return (titleMatches ? 2 : 0) + (audible ? 1 : 0);
        }

        static string TabWords(string text)
        {
            return System.Text.RegularExpressions.Regex.Replace((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{M}\p{N}]+", " ").Trim();
        }

        static void SelectMediaTab(AutomationElement tab)
        {
            try
            {
                object pattern;
                if (tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
                    ((SelectionItemPattern)pattern).Select();
                else if (tab.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                    ((InvokePattern)pattern).Invoke();
            }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }

        public static void RaiseIsland(IntPtr window)
        {
            // Anchor above peer topmost windows without changing focus or input ownership.
            SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, 0x0213);
        }

        public static bool IsFullScreenOn(IntPtr island, IntPtr foregroundBeforeIsland, Forms.Screen screen, IncomingCall call = null)
        {
            var foreground = GetForegroundWindow();
            // Use the window that gave focus to the Island, since the z-order may include
            // a borderless wallpaper or a window on a different virtual desktop.
            if (foreground == island) foreground = foregroundBeforeIsland;
            if (foreground == island || !IsPresentationWindow(foreground)) return false;

            int notificationState;
            if (SHQueryUserNotificationState(out notificationState) == 0 && notificationState == 3)
                return Forms.Screen.FromHandle(foreground).DeviceName == screen.DeviceName;

            System.Drawing.Rectangle bounds;
            if (TryGetPresentationBounds(foreground, out bounds) && IsBorderlessFullScreen(foreground, bounds, screen.Bounds))
                return true;
            if (call == null || (foreground != call.Window && foreground != call.MainCallWindow)) return false;

            // The call window can take focus while the video behind it stays fullscreen.
            bool reachedCall = false;
            bool fullScreenBehindCall = false;
            EnumWindows((candidate, unused) => {
                if (!reachedCall)
                {
                    reachedCall = candidate == foreground;
                    return true;
                }
                if (candidate == island || candidate == call.Window || candidate == call.MainCallWindow
                    || !IsPresentationWindow(candidate) || !TryGetPresentationBounds(candidate, out bounds)) return true;
                var visible = System.Drawing.Rectangle.Intersect(bounds, screen.Bounds);
                // Pass over smaller floating windows. Stop at the first window that fills most of the display.
                if (visible.Width < screen.Bounds.Width * .7 || visible.Height < screen.Bounds.Height * .7) return true;
                fullScreenBehindCall = IsBorderlessFullScreen(candidate, bounds, screen.Bounds);
                return false;
            }, IntPtr.Zero);
            return fullScreenBehindCall;
        }

        static bool IsPresentationWindow(IntPtr window)
        {
            if (window == IntPtr.Zero || window == GetShellWindow() || IsIconic(window) || !IsWindowVisible(window)) return false;
            int cloaked;
            if (DwmGetWindowAttribute(window, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
            var className = new System.Text.StringBuilder(128);
            GetClassName(window, className, className.Capacity);
            switch (className.ToString())
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                    return false;
                default:
                    return true;
            }
        }

        static bool TryGetPresentationBounds(IntPtr window, out System.Drawing.Rectangle rectangle)
        {
            Rect bounds;
            bool found = DwmGetWindowAttribute(window, 9, out bounds, Marshal.SizeOf(typeof(Rect))) == 0
                || GetWindowRect(window, out bounds);
            rectangle = found ? System.Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
                : System.Drawing.Rectangle.Empty;
            return found;
        }

        static bool IsBorderlessFullScreen(IntPtr window, System.Drawing.Rectangle bounds, System.Drawing.Rectangle display)
        {
            return CoversDisplay(bounds, display) && !HasDesktopFrame(IsZoomed(window), GetWindowStyle(window, -16));
        }

        internal static bool CoversDisplay(System.Drawing.Rectangle window, System.Drawing.Rectangle display)
        {
            // Account for small rounding differences on mixed-DPI displays.
            const int tolerance = 2;
            return window.Left <= display.Left + tolerance && window.Top <= display.Top + tolerance
                && window.Right >= display.Right - tolerance && window.Bottom >= display.Bottom - tolerance;
        }

        internal static bool HasDesktopFrame(bool zoomed, int style)
        {
            const int caption = 0x00C00000;
            const int resizableFrame = 0x00040000;
            return (style & caption) == caption || (zoomed && (style & resizableFrame) != 0);
        }

        public static void Position(IntPtr handle, Forms.Screen screen, int offset)
        {
            Rect rect;
            if (!GetWindowRect(handle, out rect))
                return;
            var bounds = screen.Bounds;
            var x = bounds.Left + (bounds.Width - (rect.Right - rect.Left)) / 2;
            var y = bounds.Top + (int)Math.Round(offset * GetDpiForWindow(handle) / 96.0);
            if (rect.Left != x || rect.Top != y)
                SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }
        delegate bool EnumWindowsCallback(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr data);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("kernel32.dll")] static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(
            Microsoft.Win32.SafeHandles.SafeProcessHandle process, ref uint length, System.Text.StringBuilder id);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowStyle(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowStyle(IntPtr window, int index, int style);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int length);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect bounds, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] public static extern bool AddClipboardFormatListener(IntPtr window);
        [DllImport("user32.dll")] public static extern bool RemoveClipboardFormatListener(IntPtr window);
        [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    }

    static class AudioVolume
    {
        public static T Use<T>(Func<Endpoint, T> action)
        {
            return UseEndpoint(action);
        }

        static T UseEndpoint<TInterface, T>(Func<TInterface, T> action)
        {
            return WithDefaultDevice(device => {
                object endpoint = null;
                var id = typeof(TInterface).GUID;
                try
                {
                    device.Activate(ref id, 23, IntPtr.Zero, out endpoint);
                    return action((TInterface)endpoint);
                }
                finally { if (endpoint != null) Marshal.ReleaseComObject(endpoint); }
            });
        }

        internal static T WithDefaultDevice<T>(Func<Device, T> action, int flow = 0, int role = 1)
        {
            var enumerator = (DeviceEnumerator)new EnumeratorComObject();
            Device device = null;
            try
            {
                enumerator.GetDefaultAudioEndpoint(flow, role, out device);
                return action(device);
            }
            finally
            {
                if (device != null) Marshal.ReleaseComObject(device);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class EnumeratorComObject { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface DeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, int flags, out IntPtr devices);
            void GetDefaultAudioEndpoint(int flow, int role, out Device device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface Device
        {
            void Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
            void OpenPropertyStore(int access, out IntPtr store);
            void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            void GetState(out uint state);
        }
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface Endpoint
        {
            void RegisterControlChangeNotify(IntPtr callback);
            void UnregisterControlChangeNotify(IntPtr callback);
            void GetChannelCount(out uint channels);
            void SetMasterVolumeLevel(float level, IntPtr context);
            void SetMasterVolumeLevelScalar(float level, IntPtr context);
            void GetMasterVolumeLevel(out float level);
            void GetMasterVolumeLevelScalar(out float level);
            void SetChannelVolumeLevel(uint channel, float level, IntPtr context);
            void SetChannelVolumeLevelScalar(uint channel, float level, IntPtr context);
            void GetChannelVolumeLevel(uint channel, out float level);
            void GetChannelVolumeLevelScalar(uint channel, out float level);
            void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
            void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
