using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace DockIsland
{
    sealed class MediaState
    {
        public string Title, Artist, Album;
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
        ImageSource artwork;
        string artworkKey;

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
            var current = Call(managerType, manager, "GetCurrentSession");
            if (current == null)
            {
                session = null;
                artworkKey = null;
                artwork = null;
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
            var source = Read(sessionType, current, "SourceAppUserModelId");
            var album = (string)Read(propertiesType, properties, "AlbumTitle");
            var key = source + "\n" + title + "\n" + artist + "\n" + album;
            if (artworkKey != key)
            {
                artworkKey = key;
                artwork = await ReadArtwork(properties);
            }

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
                Title = title,
                Artist = artist,
                Album = album,
                Artwork = artwork,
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

        public async Task<bool> SetPlaybackAsync(bool playing)
        {
            var current = session;
            if (current == null) return false;
            return await SetPlaybackAsync(playing, () => IsPlaying(current), action => TryPlaybackCommand(current, action), async () => {
                if (!Equals(current, Call(managerType, manager, "GetCurrentSession"))) return false;
                WindowsDesktop.PressMediaPlayPause();
                await Task.Delay(180);
                return true;
            });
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
        public string Name, Id;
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

    static class WindowsDesktop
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
                    if (folder != null)
                    {
                        foreach (dynamic item in folder.Items())
                        {
                            string name = item.Name;
                            string id = item.Path;
                            if (!String.IsNullOrWhiteSpace(name) && !String.IsNullOrWhiteSpace(id))
                                entries.Add(new AppEntry { Name = name, Id = id });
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

        public static void RaiseIsland(IntPtr window)
        {
            // Anchor above peer topmost windows without changing focus or input ownership.
            SetWindowPos(window, new IntPtr(-1), 0, 0, 0, 0, 0x0213);
        }

        public static bool IsFullScreenOn(IntPtr island, Forms.Screen screen)
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == island || IsIconic(foreground) || !IsWindowVisible(foreground))
                return false;

            var className = new System.Text.StringBuilder(128);
            GetClassName(foreground, className, className.Capacity);
            switch (className.ToString())
            {
                case "Progman":
                case "WorkerW":
                case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd":
                    return false;
            }

            int notificationState;
            if (SHQueryUserNotificationState(out notificationState) == 0 && notificationState == 3)
                return Forms.Screen.FromHandle(foreground).DeviceName == screen.DeviceName;

            // Custom title bar apps can retain a resizable frame when maximized.
            if (IsNormalMaximized(IsZoomed(foreground), GetWindowStyle(foreground, -16)))
                return false;

            Rect bounds;
            if (DwmGetWindowAttribute(foreground, 9, out bounds, Marshal.SizeOf(typeof(Rect))) != 0
                && !GetWindowRect(foreground, out bounds))
                return false;

            return CoversDisplay(System.Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom), screen.Bounds);
        }

        internal static bool CoversDisplay(System.Drawing.Rectangle window, System.Drawing.Rectangle display)
        {
            // Account for small rounding differences on mixed-DPI displays.
            const int tolerance = 2;
            return window.Left <= display.Left + tolerance && window.Top <= display.Top + tolerance
                && window.Right >= display.Right - tolerance && window.Bottom >= display.Bottom - tolerance;
        }

        internal static bool IsNormalMaximized(bool zoomed, int style)
        {
            const int caption = 0x00C00000;
            const int resizableFrame = 0x00040000;
            return zoomed && ((style & caption) == caption || (style & resizableFrame) != 0);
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
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowStyle(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowStyle(IntPtr window, int index, int style);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int length);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect bounds, int size);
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

        internal static T WithDefaultDevice<T>(Func<Device, T> action)
        {
            var enumerator = (DeviceEnumerator)new EnumeratorComObject();
            Device device = null;
            try
            {
                enumerator.GetDefaultAudioEndpoint(0, 1, out device);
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
