using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DockIsland
{
    sealed class IncomingCall
    {
        public IntPtr Window;
        public uint ProcessId;
        public string Source, Caller, OutgoingStatus;
        public bool Outgoing { get { return OutgoingStatus != null; } }
        public bool InProgress { get { return Connected || Outgoing; } }
        public AutomationElement Answer, Decline, HangUp;
        public AutomationElement Microphone;
        public bool? MicrophoneMuted;
        public bool CompactSurface;
        public bool VideoSurfaceWithoutCaller;
        public IntPtr MainCallWindow;
        public System.Windows.Rect CompactExpandBounds = System.Windows.Rect.Empty;
        public bool Connected;
        public int? ElapsedSeconds;
        public System.Windows.Rect AvatarBounds;
        public System.Windows.Rect HangUpBounds = System.Windows.Rect.Empty;
        public System.Windows.Rect DeclineBounds = System.Windows.Rect.Empty;
        public ImageSource Avatar;
        public byte[] AvatarFrame;

        public bool IsSameCall(IncomingCall other)
        {
            if (other == null || Source != other.Source) return false;
            if (Caller == other.Caller && Window == other.Window) return true;
            if (Source != "WhatsApp" || !Connected || !other.Connected || !(CompactSurface || other.CompactSurface))
                return false;
            return (Caller == other.Caller && Caller != "Incoming call")
                || (ProcessId != 0 && ProcessId == other.ProcessId
                    && (VideoSurfaceWithoutCaller || other.VideoSurfaceWithoutCaller));
        }
    }

    static partial class WindowsDesktop
    {
        internal static bool HasCallCaptureSession(string source)
        {
            // Session metadata confirms that a known calling app is using an input stream.
            // The Island does not open a microphone stream or read capturing audio.
            foreach (int role in new[] { 2, 1 })
            {
                try
                {
                    if (AudioVolume.WithDefaultDevice(device => {
                        object manager = null;
                        CallSessionEnumerator sessions = null;
                        try
                        {
                            var id = typeof(CallSessionManager).GUID;
                            device.Activate(ref id, 23, IntPtr.Zero, out manager);
                            ((CallSessionManager)manager).GetSessionEnumerator(out sessions);
                            int count;
                            sessions.GetCount(out count);
                            for (int index = 0; index < count; index++)
                            {
                                object session = null;
                                try
                                {
                                    sessions.GetSession(index, out session);
                                    var control = session as CallSessionControl;
                                    if (control == null) continue;
                                    int state;
                                    control.GetState(out state);
                                    if (state != 1) continue;
                                    uint owner;
                                    if (control.GetProcessId(out owner) >= 0 && IsCallProcess(owner, source)) return true;
                                    string identifier;
                                    control.GetSessionIdentifier(out identifier);
                                    var package = source == "WhatsApp" ? "5319275A.WhatsAppDesktop" : "Microsoft.YourPhone";
                                    if (identifier != null && identifier.IndexOf(package, StringComparison.OrdinalIgnoreCase) >= 0)
                                        return true;
                                }
                                finally { if (session != null) Marshal.ReleaseComObject(session); }
                            }
                            return false;
                        }
                        finally
                        {
                            if (sessions != null) Marshal.ReleaseComObject(sessions);
                            if (manager != null) Marshal.ReleaseComObject(manager);
                        }
                    }, flow: 1, role: role)) return true;
                }
                catch (COMException) { }
            }
            return false;
        }

        // Read the peak level of the calling app's own Windows audio session.
        // This keeps the call visualizer independent from music playback.
        internal static double CallAudioLevel(string source)
        {
            if (String.IsNullOrWhiteSpace(source)) return 0;
            foreach (int role in new[] { 2, 1 })
            {
                try
                {
                    var peak = AudioVolume.WithDefaultDevice(device =>
                    {
                        object manager = null;
                        CallSessionEnumerator sessions = null;
                        double value = 0;
                        try
                        {
                            var id = typeof(CallSessionManager).GUID;
                            device.Activate(ref id, 23, IntPtr.Zero, out manager);
                            ((CallSessionManager)manager).GetSessionEnumerator(out sessions);
                            int count;
                            sessions.GetCount(out count);
                            for (int index = 0; index < count; index++)
                            {
                                object session = null;
                                try
                                {
                                    sessions.GetSession(index, out session);
                                    var control = session as CallSessionControl;
                                    if (control == null) continue;
                                    uint owner;
                                    bool belongsToCall = control.GetProcessId(out owner) >= 0 && IsCallProcess(owner, source);
                                    if (!belongsToCall)
                                    {
                                        string identifier;
                                        control.GetSessionIdentifier(out identifier);
                                        var package = source == "WhatsApp" ? "5319275A.WhatsAppDesktop" : "Microsoft.YourPhone";
                                        belongsToCall = identifier != null
                                            && identifier.IndexOf(package, StringComparison.OrdinalIgnoreCase) >= 0;
                                    }
                                    if (!belongsToCall) continue;
                                    var meter = session as AudioMeterInformation;
                                    if (meter == null) continue;
                                    float sample;
                                    if (meter.GetPeakValue(out sample) >= 0) value = Math.Max(value, sample);
                                }
                                finally { if (session != null) Marshal.ReleaseComObject(session); }
                            }
                            return value;
                        }
                        finally
                        {
                            if (sessions != null) Marshal.ReleaseComObject(sessions);
                            if (manager != null) Marshal.ReleaseComObject(manager);
                        }
                    }, flow: 1, role: role);
                    if (peak > 0.002) return peak;
                }
                catch (COMException) { }
                catch (InvalidCastException) { }
                catch (InvalidOperationException) { }
            }
            return 0;
        }

        static bool IsCallProcess(uint pid, string source)
        {
            if (pid == 0) return false;
            try
            {
                using (var process = Process.GetProcessById((int)pid))
                    if (CallSource(process.ProcessName) == source) return true;
                using (var process = OpenProcess(0x1000, false, pid))
                {
                    uint length = 256;
                    var id = new StringBuilder((int)length);
                    return !process.IsInvalid && GetApplicationUserModelId(process, ref length, id) == 0
                        && id.ToString().StartsWith(source == "WhatsApp" ? "5319275A.WhatsAppDesktop_" : "Microsoft.YourPhone_",
                            StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface CallSessionManager
        {
            void GetAudioSessionControl(IntPtr session, uint flags, out IntPtr control);
            void GetSimpleAudioVolume(IntPtr session, uint flags, out IntPtr volume);
            void GetSessionEnumerator(out CallSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface CallSessionEnumerator
        {
            void GetCount(out int count);
            void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface CallSessionControl
        {
            void GetState(out int state);
            void GetDisplayName(out IntPtr name);
            void SetDisplayName(IntPtr name, IntPtr context);
            void GetIconPath(out IntPtr path);
            void SetIconPath(IntPtr path, IntPtr context);
            void GetGroupingParam(out Guid group);
            void SetGroupingParam(ref Guid group, IntPtr context);
            void RegisterAudioSessionNotification(IntPtr events);
            void UnregisterAudioSessionNotification(IntPtr events);
            void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string identifier);
            void GetSessionInstanceIdentifier(out IntPtr identifier);
            [PreserveSig] int GetProcessId(out uint pid);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface AudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float value);
        }

        static string CallSource(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return null;
            switch (name.Trim().ToLowerInvariant())
            {
                case "whatsapp": case "whatsapp.root": case "whatsapp beta": case "whatsappbeta": return "WhatsApp";
                case "phone link": case "phoneexperiencehost": case "yourphone": return "Phone Link";
                default: return null;
            }
        }

        internal static int CallAction(string name)
        {
            var label = (name ?? "").Trim().TrimEnd('.').ToLowerInvariant().Replace("-", " ").Replace("_", " ");
            switch (label)
            {
                case "answer": case "accept": case "answer call": case "accept call":
                case "pick up": case "pick up call":
                case "answer audio call": case "accept audio call": case "answer video call": case "accept video call":
                case "answer voice call": case "accept voice call":
                    return 1;
                case "decline": case "reject": case "decline call": case "reject call":
                case "decline audio call": case "decline video call": case "reject audio call": case "reject video call":
                case "decline voice call": case "reject voice call":
                    return -1;
                case "end call": case "end voice call": case "end video call": case "hang up": case "hangup":
                case "hang up call": case "disconnect call": case "cancel call":
                case "cancel voice call": case "cancel video call": case "end call button": case "hang up button":
                case "hangupbutton": case "endcallbutton": case "newendcallbutton": case "leave call":
                    return -2;
                default: return 0;
            }
        }

        internal static int? ReadCallDuration(string text)
        {
            if (!Regex.IsMatch(text ?? "", @"^\d{1,3}:[0-5]\d(?::[0-5]\d)?$")) return null;
            var parts = text.Split(':');
            int seconds = 0;
            foreach (string part in parts) seconds = seconds * 60 + Int32.Parse(part);
            return seconds;
        }

        internal static bool? CallMicrophoneMuted(string label)
        {
            string action = Regex.Replace((label ?? "").Trim(), @"\s*\([^)]*\)\s*$", "").ToLowerInvariant();
            switch (action)
            {
                case "mute": case "mute mic": case "mute microphone": case "mute your microphone":
                case "mute audio": case "turn off microphone": return false;
                case "unmute": case "unmute mic": case "unmute microphone": case "unmute your microphone":
                case "unmute audio": case "turn on microphone": return true;
                default: return null;
            }
        }

        internal static bool IsWhatsAppMicrophoneId(string id)
        {
            return !String.IsNullOrEmpty(id) && id.EndsWith("MicMuteButton", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsCallPrompt(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return false;
            return Regex.IsMatch(text.Trim(), @"^(?:(?:incoming )?(?:voice|audio|video) call|incoming call)(?: from .+)?$",
                RegexOptions.IgnoreCase) || text.EndsWith(" is calling", StringComparison.OrdinalIgnoreCase);
        }

        static readonly Regex outgoingPrompt = new Regex(
            @"^(?<status>Calling|Dialing|Dialling|Ringing|Connecting)(?:[.…]+|\s+(?<recipient>\S.*?))?$|^Outgoing (?:(?:voice|audio|video) )?call(?: to (?<recipient>\S.*))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string ReadOutgoingStatus(string text, out string recipient)
        {
            recipient = null;
            var match = outgoingPrompt.Match((text ?? "").Trim());
            if (!match.Success) return null;
            string person = match.Groups["recipient"].Value.Trim().TrimEnd('…').TrimEnd('.').Trim();
            if (person.Length > 0) recipient = person;
            switch (match.Groups["status"].Value.ToLowerInvariant())
            {
                case "ringing": return "Ringing…";
                case "connecting": return "Connecting…";
                default: return "Calling…";
            }
        }

        static string IncomingCaller(string text)
        {
            foreach (var prefix in new[] { "Incoming voice call from ", "Incoming audio call from ",
                "Incoming video call from ", "Incoming call from ", "Call from " })
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return text.Substring(prefix.Length).Trim();
            const string calling = " is calling";
            if (text.EndsWith(calling, StringComparison.OrdinalIgnoreCase))
                return text.Substring(0, text.Length - calling.Length).Trim();
            return null;
        }

        internal static IncomingCall ReadIncomingCall()
        {
            return ReadCallForIsland(null);
        }

        internal static IncomingCall ReadCallForIsland(IncomingCall tracked)
        {
            var windows = new List<IntPtr>();
            EnumWindows((window, unused) => {
                if (IsWindowVisible(window) && (!IsIconic(window) || (tracked != null && tracked.InProgress && window == tracked.Window)))
                    windows.Add(window);
                return true;
            }, IntPtr.Zero);
            IncomingCall ringing = null;
            bool awaitingWhatsAppPickup = tracked != null && tracked.Source == "WhatsApp" && !tracked.InProgress;
            foreach (var window in windows)
            {
                var call = InspectCallWindow(window, tracked);
                if (call == null) continue;
                if (!awaitingWhatsAppPickup || (call.Connected && CanRespondToDetectedCall(tracked, call, false))) return call;
                if (ringing == null || tracked.IsSameCall(call)) ringing = call;
            }
            return ringing;
        }

        static IncomingCall InspectCallWindow(IntPtr window, IncomingCall tracked = null)
        {
            try
            {
                if (!IsWindowVisible(window)) return null;
                uint owner;
                GetWindowThreadProcessId(window, out owner);
                string processName;
                using (var process = Process.GetProcessById((int)owner)) processName = process.ProcessName;
                var source = CallSource(processName);
                if (source == null)
                {
                    if (processName != "ShellExperienceHost" && processName != "explorer") return null;
                    var className = new StringBuilder(128);
                    GetClassName(window, className, className.Capacity);
                    if (className.ToString() != "Windows.UI.Core.CoreWindow" && className.ToString() != "ToastWnd")
                        return null;
                }
                bool nativeCallWindow = source != null;
                var call = InspectCallSurface(window, window, source, nativeCallWindow, false, tracked);
                if (!nativeCallWindow || (call != null && (call.InProgress
                    ? call.Microphone != null && call.HangUp != null
                    : call.Decline != null || !call.DeclineBounds.IsEmpty))) return call;
                Rect inspectRect;
                bool compactWindow = GetWindowRect(window, out inspectRect)
                    && (inspectRect.Right - inspectRect.Left <= 720 || inspectRect.Bottom - inspectRect.Top <= 600);
                if (source == "WhatsApp" && (call != null || tracked != null || compactWindow || HasCallCaptureSession(source)))
                {
                    var rawCall = InspectCallSurface(window, window, source, true, true, tracked);
                    if (rawCall != null)
                    {
                        if (call == null) return rawCall;
                        if (call.InProgress && rawCall.InProgress)
                        {
                            if (call.HangUp == null && rawCall.HangUp != null)
                            {
                                call.HangUp = rawCall.HangUp;
                                call.HangUpBounds = rawCall.HangUpBounds;
                            }
                            if (call.Microphone == null)
                            {
                                call.Microphone = rawCall.Microphone;
                                call.MicrophoneMuted = rawCall.MicrophoneMuted;
                            }
                        }
                        else if (!call.InProgress && !rawCall.InProgress && call.Decline == null)
                        {
                            call.Decline = rawCall.Decline;
                            call.DeclineBounds = rawCall.DeclineBounds;
                        }
                    }
                }
                if (call != null) return call;
                // The call controls can live in an embedded WebView2 child window.
                EnumChildWindows(window, (child, unused) => {
                    var name = new StringBuilder(96);
                    GetClassName(child, name, name.Capacity);
                    if (IsWindowVisible(child) && name.ToString() == "Chrome_RenderWidgetHostHWND")
                        call = InspectCallSurface(window, child, source, true, true, tracked);
                    return call == null;
                }, IntPtr.Zero);
                return call;
            }
            catch (ElementNotAvailableException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (COMException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        [DllImport("user32.dll")]
        static extern bool EnumChildWindows(IntPtr parent, EnumWindowsCallback callback, IntPtr data);

        static IncomingCall InspectCallSurface(IntPtr window, IntPtr surface, string source, bool nativeCallWindow, bool useRawView,
            IncomingCall tracked)
        {
            var root = AutomationElement.FromHandle(surface);
            if (root == null) return null;
            var pending = new Queue<AutomationElement>();
            pending.Enqueue(root);
            var texts = new List<string>();
            var textBounds = new Dictionary<string, System.Windows.Rect>();
            var images = new List<System.Windows.Rect>();
            var unclassifiedButtons = new List<AutomationElement>();
            var walker = useRawView ? TreeWalker.RawViewWalker : TreeWalker.ControlViewWalker;
            AutomationElement answer = null, decline = null, hangUp = null;
            var microphones = new List<Tuple<AutomationElement, bool>>();
            Tuple<AutomationElement, bool> whatsappMic = null;
            AutomationElement whatsappEndCallButton = null;
            bool ambiguousHangUp = false;
            string whatsappCaller = null;
            bool whatsappCallEnded = false;
            bool whatsappParticipants = false;
            bool compactWhatsAppCamera = false;
            for (int visited = 0; pending.Count > 0 && visited < 480; visited++)
            {
                var element = pending.Dequeue();
                var properties = element.Current;
                if (!nativeCallWindow && properties.ControlType == ControlType.Document) continue;
                string name = (properties.Name ?? "").Trim();
                string id = properties.AutomationId;
                bool dedicatedWhatsAppMic = source == "WhatsApp" && IsWhatsAppMicrophoneId(id);
                if (source == "WhatsApp" && properties.ControlType == ControlType.Button && id == "VideoMuteButton")
                    compactWhatsAppCamera = true;
                // The floating WhatsApp window exposes its mic as an offscreen checkbox until hover.
                if (dedicatedWhatsAppMic && properties.IsEnabled
                    && (properties.ControlType == ControlType.Button || properties.ControlType == ControlType.CheckBox))
                {
                    var muted = ReadWhatsAppMicrophoneState(element);
                    if (muted.HasValue) whatsappMic = Tuple.Create(element, muted.Value);
                }
                if (!properties.IsOffscreen)
                {
                    if (source == "WhatsApp" && id == "ParticipantList" && properties.ControlType == ControlType.List)
                        whatsappParticipants = true;
                    if (source == "WhatsApp" && properties.ControlType == ControlType.Text)
                    {
                        if (id == "CallerTextBlock" && name.Length > 0 && name.Length <= 140) whatsappCaller = name;
                        if (id == "CallStatusText" && Regex.IsMatch(name,
                            @"^(?:Call ended|Call failed|Disconnected|No answer|Unavailable|Busy)[.!…]*$", RegexOptions.IgnoreCase))
                            whatsappCallEnded = true;
                    }
                    bool encryptedLabel = CallEncryptionLabel(name);
                    if (name.Length > 0 && name.Length <= 140 && (properties.ControlType == ControlType.Text || element == root
                        || ReadCallDuration(name).HasValue || encryptedLabel))
                    {
                        if (source == null) source = CallSource(name);
                        texts.Add(name);
                        textBounds[name] = properties.BoundingRectangle;
                    }
                    if (properties.ControlType == ControlType.Image) images.Add(properties.BoundingRectangle);
                    if (properties.IsEnabled && (properties.ControlType == ControlType.Button
                        || properties.ControlType == ControlType.Hyperlink
                        || (nativeCallWindow && properties.ControlType == ControlType.Custom && properties.IsKeyboardFocusable)))
                    {
                        int action = CallAction(name);
                        if (action == 0) action = CallAction(properties.HelpText);
                        if (action == 0) action = CallAction(properties.AutomationId);
                        if (action == 1)
                        {
                            if (answer != null) return null;
                            answer = element;
                        }
                        else if (action == -1)
                        {
                            if (decline != null) return null;
                            decline = element;
                        }
                        else if (action == -2)
                        {
                            if (id == "NewEndCallButton") whatsappEndCallButton = element;
                            else
                            {
                                ambiguousHangUp |= hangUp != null;
                                hangUp = element;
                            }
                        }
                        else
                        {
                            var muted = CallMicrophoneMuted(name) ?? CallMicrophoneMuted(properties.HelpText);
                            object pattern;
                            if (!dedicatedWhatsAppMic && muted.HasValue && (element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)
                                || element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern)))
                                microphones.Add(Tuple.Create(element, muted.Value));
                            else if (!dedicatedWhatsAppMic && properties.ControlType == ControlType.Button)
                                unclassifiedButtons.Add(element);
                        }
                    }
                }
                for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
                    pending.Enqueue(child);
            }
            if (source == null) return null;
            hangUp = whatsappEndCallButton ?? (ambiguousHangUp ? null : hangUp);
            string durationText = texts.FirstOrDefault(text => ReadCallDuration(text).HasValue);
            int? duration = ReadCallDuration(durationText);
            Rect nativeBounds;
            var windowBounds = GetWindowRect(window, out nativeBounds)
                ? new System.Windows.Rect(nativeBounds.Left, nativeBounds.Top, Math.Max(0, nativeBounds.Right - nativeBounds.Left),
                    Math.Max(0, nativeBounds.Bottom - nativeBounds.Top))
                : System.Windows.Rect.Empty;
            var elapsedBounds = durationText == null ? System.Windows.Rect.Empty : textBounds[durationText];
            var encryptionText = texts.FirstOrDefault(CallEncryptionLabel);
            bool whatsappCallLayout = nativeCallWindow && source == "WhatsApp" && encryptionText != null
                && IsWhatsAppCallLayout(windowBounds, textBounds[encryptionText], elapsedBounds);
            bool followsRingingCall = nativeCallWindow && tracked != null && tracked.Source == source
                && (tracked.Window == window || texts.Any(text => text.Equals(tracked.Caller, StringComparison.OrdinalIgnoreCase)))
                && IsCenteredCallTimer(windowBounds, elapsedBounds);
            string outgoingStatus = null, outgoingRecipient = null;
            var outgoingBounds = System.Windows.Rect.Empty;
            if (nativeCallWindow && answer == null)
            {
                foreach (var text in texts)
                {
                    var status = ReadOutgoingStatus(text, out outgoingRecipient);
                    if (status == null) continue;
                    var bounds = textBounds[text];
                    if (hangUp == null && decline == null
                        && !(source == "WhatsApp" && IsCenteredCallTimer(windowBounds, bounds))) continue;
                    outgoingStatus = status;
                    outgoingBounds = bounds;
                    break;
                }
            }
            bool outgoing = outgoingStatus != null;
            // WhatsApp's call toolbar can remain accessible when the timer is absent from the tree.
            bool whatsappCallControls = source == "WhatsApp" && whatsappEndCallButton != null && whatsappMic != null
                && encryptionText != null;
            bool whatsappVideoSurface = source == "WhatsApp" && nativeCallWindow && compactWhatsAppCamera
                && whatsappMic != null && String.Equals(whatsappMic.Item1.Current.AutomationId, "MicMuteButton",
                    StringComparison.OrdinalIgnoreCase);
            bool whatsappCompactCall = source == "WhatsApp" && whatsappMic != null && decline == null
                && nativeCallWindow && answer == null && !outgoing
                && (whatsappEndCallButton != null || (whatsappParticipants && whatsappCaller != null) || whatsappVideoSurface)
                && (!duration.HasValue || hangUp == null);
            bool connected = !outgoing && !whatsappCallEnded && nativeCallWindow && answer == null
                && ((duration.HasValue && (hangUp != null || whatsappCallLayout || followsRingingCall || texts.Any(IsCallPrompt)))
                    || whatsappCallControls || whatsappCompactCall
                    || (hangUp != null && texts.Any(text => text.Equals("Call connected", StringComparison.OrdinalIgnoreCase)
                        || text.Equals("In call", StringComparison.OrdinalIgnoreCase))));
            if (!connected && !outgoing && (answer == null || !texts.Any(IsCallPrompt))) return null;
            var caller = outgoingRecipient ?? whatsappCaller;
            uint processId;
            GetWindowThreadProcessId(window, out processId);
            bool videoSurfaceWithoutCaller = whatsappVideoSurface && connected && caller == null;
            if (videoSurfaceWithoutCaller)
                caller = tracked != null && tracked.Connected && tracked.Source == source && processId != 0
                    && tracked.ProcessId == processId ? tracked.Caller : "WhatsApp video call";
            if (caller == null && !outgoing)
                caller = texts.Select(IncomingCaller).FirstOrDefault(name => !String.IsNullOrWhiteSpace(name));
            if (caller == null && (followsRingingCall || ((whatsappCallControls || whatsappCompactCall) && tracked != null && tracked.Window == window
                && tracked.Source == source && tracked.Connected))) caller = tracked.Caller;
            var statusBounds = outgoing ? outgoingBounds : elapsedBounds;
            if ((connected || outgoing) && caller == null && !statusBounds.IsEmpty)
            {
                caller = texts.Where(text => CallSource(text) == null && text != encryptionText && !ReadCallDuration(text).HasValue
                    && !IsCallPrompt(text) && textBounds[text].Height > 0 && textBounds[text].Bottom <= statusBounds.Top
                    && statusBounds.Top - textBounds[text].Bottom < windowBounds.Height * .22
                    && Math.Abs(CenterX(textBounds[text]) - CenterX(statusBounds)) <= windowBounds.Width * .09)
                    .OrderByDescending(text => textBounds[text].Bottom).FirstOrDefault();
            }
            if (caller == null)
                caller = texts.FirstOrDefault(text => Regex.IsMatch(text, @"^\+?[0-9][0-9 ()-]{5,}$"));
            if (caller == null)
                caller = texts.FirstOrDefault(text => CallSource(text) == null && text != encryptionText
                    && CallAction(text) == 0
                    && !ReadCallDuration(text).HasValue && !outgoingPrompt.IsMatch(text)
                    && text.IndexOf("call", StringComparison.OrdinalIgnoreCase) < 0
                    && text.IndexOf("notification", StringComparison.OrdinalIgnoreCase) < 0);
            if (!connected && !outgoing && decline == null) decline = hangUp;
            var renderedDecline = System.Windows.Rect.Empty;
            if (answer != null && decline == null && nativeCallWindow && source == "WhatsApp")
            {
                var answerBounds = answer.Current.BoundingRectangle;
                var matches = unclassifiedButtons.Where(button => {
                    var bounds = button.Current.BoundingRectangle;
                    return IsBesideAnswer(answerBounds, bounds) && IsWhatsAppHangUpPosition(windowBounds, bounds);
                }).ToList();
                if (matches.Count == 1) decline = matches[0];
                else
                {
                    var red = FindRenderedHangUp(window, windowBounds);
                    if (IsBesideAnswer(answerBounds, red)) renderedDecline = red;
                }
            }
            if (outgoing && hangUp == null) hangUp = decline;
            if ((outgoing || connected && (whatsappCallLayout || followsRingingCall)) && hangUp == null && source == "WhatsApp")
            {
                var matches = unclassifiedButtons.Where(button => {
                    var bounds = button.Current.BoundingRectangle;
                    return IsWhatsAppHangUpPosition(windowBounds, bounds)
                        || (outgoing && IsCenteredOutgoingHangUp(windowBounds, bounds));
                }).Where(button => HasRedButtonFill(window, windowBounds, button.Current.BoundingRectangle)).ToList();
                if (matches.Count == 1) hangUp = matches[0];
            }
            if (outgoing && hangUp == null && encryptionText == null
                && outgoingStatus == "Connecting…" && (tracked == null || !tracked.Outgoing || tracked.Window != window))
                return null;
            System.Windows.Rect callerBounds;
            if (caller == null || !textBounds.TryGetValue(caller, out callerBounds))
            {
                var prompt = texts.FirstOrDefault(IsCallPrompt);
                callerBounds = outgoing ? outgoingBounds : prompt == null ? System.Windows.Rect.Empty : textBounds[prompt];
            }
            var avatar = images.Where(bounds => IsCallAvatar(bounds, callerBounds))
                .OrderBy(bounds => callerBounds.Top - bounds.Bottom).FirstOrDefault();
            var mic = connected || outgoing ? whatsappMic ?? (microphones.Count == 1 ? microphones[0] : null) : null;
            return new IncomingCall { Window = window, ProcessId = processId, Source = source,
                Caller = caller ?? (outgoing ? "Outgoing call" : "Incoming call"),
                Answer = answer, Decline = decline, HangUp = hangUp, Connected = connected, ElapsedSeconds = duration,
                CompactSurface = whatsappCompactCall,
                VideoSurfaceWithoutCaller = videoSurfaceWithoutCaller,
                MainCallWindow = hangUp != null ? window : IntPtr.Zero,
                DeclineBounds = decline == null ? renderedDecline : decline.Current.BoundingRectangle,
                CompactExpandBounds = whatsappCompactCall && whatsappCaller != null && textBounds.ContainsKey(whatsappCaller)
                    ? textBounds[whatsappCaller] : System.Windows.Rect.Empty,
                Microphone = mic == null ? null : mic.Item1, MicrophoneMuted = mic == null ? (bool?)null : mic.Item2,
                OutgoingStatus = outgoingStatus,
                HangUpBounds = hangUp != null ? hangUp.Current.BoundingRectangle
                    : outgoing && source == "WhatsApp" && encryptionText != null
                        ? FindRenderedHangUp(window, windowBounds) : System.Windows.Rect.Empty,
                AvatarBounds = avatar };
        }

        static bool CallEncryptionLabel(string text)
        {
            return text.TrimStart().TrimStart('\uE594').TrimStart().Equals("End-to-end encrypted",
                StringComparison.OrdinalIgnoreCase);
        }

        static double CenterX(System.Windows.Rect bounds) { return bounds.Left + bounds.Width / 2; }

        internal static bool IsWhatsAppCallLayout(System.Windows.Rect window, System.Windows.Rect header, System.Windows.Rect timer)
        {
            return IsCenteredCallTimer(window, timer) && !header.IsEmpty && header.Height > 0 && window.Contains(header)
                && header.Top <= window.Top + window.Height * .2 && Math.Abs(CenterX(header) - CenterX(window)) <= window.Width * .16;
        }

        internal static bool IsCenteredCallTimer(System.Windows.Rect window, System.Windows.Rect timer)
        {
            return !window.IsEmpty && window.Width > 180 && window.Height > 150 && !timer.IsEmpty && timer.Height > 0
                && window.Contains(timer) && timer.Top >= window.Top + window.Height * .27
                && timer.Bottom <= window.Top + window.Height * .9 && Math.Abs(CenterX(timer) - CenterX(window)) <= window.Width * .1;
        }

        internal static bool IsWhatsAppHangUpPosition(System.Windows.Rect window, System.Windows.Rect button)
        {
            return !window.IsEmpty && !button.IsEmpty && window.Contains(button) && button.Height >= 16
                && button.Width >= button.Height && button.Width <= button.Height * 2.7
                && button.Top >= window.Top + window.Height * .78 && button.Right >= window.Right - window.Width * .12;
        }

        static bool IsCenteredOutgoingHangUp(System.Windows.Rect window, System.Windows.Rect button)
        {
            return !window.IsEmpty && !button.IsEmpty && window.Contains(button) && button.Height >= 16
                && button.Width >= button.Height && button.Width <= button.Height * 2.7
                && button.Top >= window.Top + window.Height * .7
                && Math.Abs(CenterX(button) - CenterX(window)) <= window.Width * .14;
        }

        static System.Windows.Rect FindRenderedHangUp(IntPtr handle, System.Windows.Rect window)
        {
            if (window.IsEmpty || window.Width < 180 || window.Height < 150 || window.Width > 7680 || window.Height > 4320)
                return System.Windows.Rect.Empty;
            try
            {
                using (var bitmap = new System.Drawing.Bitmap((int)window.Width, (int)window.Height))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        var dc = graphics.GetHdc();
                        try { if (!PrintWindow(handle, dc, 2)) return System.Windows.Rect.Empty; }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    var strip = System.Windows.Rect.Empty;
                    int left = (int)(bitmap.Width * .75), top = (int)(bitmap.Height * .78);
                    for (int y = top; y < bitmap.Height; y += 2)
                        for (int x = left; x < bitmap.Width; x += 2)
                            if (IsHangUpRed(bitmap.GetPixel(x, y)))
                                strip.Union(new System.Windows.Rect(window.Left + x, window.Top + y, 1, 1));
                    if (IsWhatsAppHangUpPosition(window, strip) && IsHangUpRed(bitmap.GetPixel(
                        (int)(CenterX(strip) - window.Left + strip.Width * .3), (int)(strip.Top - window.Top + strip.Height / 2))))
                        return strip;
                }
            }
            catch (ArgumentException) { }
            catch (ExternalException) { }
            return System.Windows.Rect.Empty;
        }

        static bool IsHangUpRed(System.Drawing.Color color)
        {
            return color.R >= 100 && color.R >= color.G + 45 && color.R >= color.B + 35;
        }

        static bool HasRedButtonFill(IntPtr handle, System.Windows.Rect window, System.Windows.Rect button)
        {
            if (window.Width > 7680 || window.Height > 4320) return false;
            try
            {
                using (var bitmap = new System.Drawing.Bitmap((int)window.Width, (int)window.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        var dc = graphics.GetHdc();
                        try { if (!PrintWindow(handle, dc, 2)) return false; }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    int y = (int)(button.Top - window.Top + button.Height * .5);
                    foreach (double offset in new[] { .17, .83 })
                    {
                        var color = bitmap.GetPixel((int)(button.Left - window.Left + button.Width * offset), y);
                        if (!IsHangUpRed(color)) return false;
                    }
                    return true;
                }
            }
            catch (ArgumentException) { return false; }
            catch (ExternalException) { return false; }
        }

        internal static bool IsBesideAnswer(System.Windows.Rect answer, System.Windows.Rect candidate)
        {
            return !answer.IsEmpty && !candidate.IsEmpty && answer.Height > 0 && candidate.Width >= answer.Height * .6
                && candidate.Left >= answer.Right - 2 && candidate.Left - answer.Right <= answer.Height
                && Math.Abs(candidate.Top - answer.Top) <= answer.Height * .25
                && Math.Abs(candidate.Height - answer.Height) <= answer.Height * .35
                && candidate.Width <= Math.Min(answer.Width, answer.Height * 2.3);
        }

        internal static bool IsCallAvatar(System.Windows.Rect image, System.Windows.Rect caller)
        {
            return !image.IsEmpty && !caller.IsEmpty && image.Width >= 32 && image.Width <= 256
                && Math.Abs(image.Width - image.Height) <= image.Width * .25
                && image.Bottom <= caller.Top + 3 && caller.Top - image.Bottom <= image.Height
                && Math.Abs(image.Left + image.Width / 2 - caller.Left - caller.Width / 2) <= image.Width * .35;
        }

        internal static ImageSource CaptureCallAvatar(IncomingCall call, IncomingCall previous)
        {
            var bounds = call.AvatarBounds;
            if (bounds.IsEmpty || bounds.Width < 32) return null;
            Rect window;
            if (!GetWindowRect(call.Window, out window)) return null;
            int width = window.Right - window.Left, height = window.Bottom - window.Top;
            var crop = new System.Drawing.Rectangle((int)bounds.Left - window.Left, (int)bounds.Top - window.Top,
                (int)bounds.Width, (int)bounds.Height);
            if (width <= 0 || height <= 0 || width > 7680 || height > 4320
                || !new System.Drawing.Rectangle(0, 0, width, height).Contains(crop)) return null;
            try
            {
                using (var bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        var dc = graphics.GetHdc();
                        try { if (!PrintWindow(call.Window, dc, 2)) return null; }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    using (var avatar = bitmap.Clone(crop, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                    using (var bytes = new System.IO.MemoryStream())
                    {
                        // A WebView can return a blank frame while its surface is unavailable.
                        var center = avatar.GetPixel(crop.Width / 2, crop.Height / 2);
                        if (center.ToArgb() == avatar.GetPixel(0, 0).ToArgb()) return null;
                        avatar.Save(bytes, System.Drawing.Imaging.ImageFormat.Png);
                        call.AvatarFrame = bytes.ToArray();
                        if (previous != null && previous.AvatarFrame != null
                            && previous.AvatarFrame.SequenceEqual(call.AvatarFrame))
                            return previous.Avatar;
                        bytes.Position = 0;
                        var photo = BitmapFrame.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        photo.Freeze();
                        return photo;
                    }
                }
            }
            catch (ArgumentException) { return null; }
            catch (System.Runtime.InteropServices.ExternalException) { return null; }
        }

        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr window, IntPtr destination, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct CallPoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        struct CallMouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CallInput
        {
            public uint Type;
            public CallMouseInput Mouse;
        }

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(CallPoint point);
        [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent, IntPtr window);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out CallPoint point);
        [DllImport("user32.dll")] static extern uint SendInput(uint count, CallInput[] inputs, int size);

        static bool IsPointInCallWindow(IntPtr window, CallPoint point)
        {
            var target = WindowFromPoint(point);
            return target != IntPtr.Zero && (target == window || IsChild(window, target));
        }

        static bool ClickVerifiedHangUp(IncomingCall call)
        {
            return call.Source == "WhatsApp" && ClickCallControl(call.Window, call.HangUpBounds);
        }

        static bool ClickCallControl(IntPtr window, System.Windows.Rect bounds, bool doubleClick = false)
        {
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return false;
            var point = new CallPoint { X = (int)CenterX(bounds), Y = (int)(bounds.Top + bounds.Height / 2) };
            if (!IsPointInCallWindow(window, point)) return false;
            CallPoint previous;
            if (!GetCursorPos(out previous)) return false;
            var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
            var down = new CallInput { Mouse = new CallMouseInput { Flags = 0x0002 } };
            var up = new CallInput { Mouse = new CallMouseInput { Flags = 0x0004 } };
            var restore = MoveCallPointer(previous, desktop);
            var move = MoveCallPointer(point, desktop);
            var input = doubleClick ? new[] { move, down, up, down, up, restore } : new[] { move, down, up, restore };
            int size = Marshal.SizeOf(typeof(CallInput));
            uint sent = SendInput((uint)input.Length, input, size);
            if (sent > 0 && sent < input.Length)
            {
                if (sent % 2 == 0) SendInput(2, new[] { up, restore }, size);
                else SendInput(1, new[] { restore }, size);
            }
            return sent >= input.Length - 1;
        }

        static CallInput MoveCallPointer(CallPoint point, System.Drawing.Rectangle desktop)
        {
            const uint move = 0x0001, virtualDesktop = 0x4000, absolute = 0x8000;
            return new CallInput { Mouse = new CallMouseInput {
                X = (int)(((long)(point.X - desktop.Left) * 65536 + 32768) / desktop.Width),
                Y = (int)(((long)(point.Y - desktop.Top) * 65536 + 32768) / desktop.Height),
                Flags = move | virtualDesktop | absolute
            } };
        }

        internal static bool CanRespondToDetectedCall(IncomingCall expected, IncomingCall current, bool answer)
        {
            if (current == null || expected.Source != current.Source) return false;
            if (answer || !current.InProgress)
                return expected.IsSameCall(current) && !expected.InProgress && !current.InProgress;
            if (expected.IsSameCall(current)) return true;
            // WhatsApp can replace the incoming popup with a separate window after pickup.
            return expected.Source == "WhatsApp" && current.Connected
                && !String.IsNullOrWhiteSpace(expected.Caller)
                && expected.Caller != "Incoming call" && expected.Caller != "Outgoing call"
                && String.Equals(expected.Caller, current.Caller, StringComparison.OrdinalIgnoreCase);
        }

        internal static async Task<bool> RespondToCallAsync(IncomingCall expected, bool answer)
        {
            try
            {
                if (!answer && expected.Source == "WhatsApp")
                    return expected.InProgress ? await EndWhatsAppCallAsync(expected) : await DeclineWhatsAppCallAsync(expected);
                var current = InspectCallWindow(expected.Window, expected);
                if (!CanRespondToDetectedCall(expected, current, answer)) return false;
                var button = answer ? current.Answer : current.InProgress ? current.HangUp : current.Decline;
                return button != null && InvokeCallControl(button);
            }
            catch (ElementNotAvailableException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (COMException) { return false; }
        }

        static async Task<bool> DeclineWhatsAppCallAsync(IncomingCall expected)
        {
            var ringing = FindWhatsAppRinging(expected);
            if (ringing == null || ringing.InProgress || !expected.IsSameCall(ringing)) return false;
            if (ringing.Decline != null && InvokeCallControl(ringing.Decline)
                && await WaitForIncomingPopupToClose(expected)) return true;

            ringing = FindWhatsAppRinging(expected);
            if (ringing == null || ringing.InProgress || !expected.IsSameCall(ringing)) return false;
            if (!ClickCallControl(ringing.Window, ringing.DeclineBounds))
            {
                SetForegroundWindow(ringing.Window);
                await Task.Delay(130);
                ringing = FindWhatsAppRinging(expected);
                if (ringing == null || ringing.InProgress || !expected.IsSameCall(ringing)
                    || !ClickCallControl(ringing.Window, ringing.DeclineBounds)) return false;
            }
            return await WaitForIncomingPopupToClose(expected);
        }

        static IncomingCall FindWhatsAppRinging(IncomingCall expected)
        {
            var windows = new List<IntPtr>();
            if (expected.Window != IntPtr.Zero) windows.Add(expected.Window);
            if (expected.MainCallWindow != IntPtr.Zero && !windows.Contains(expected.MainCallWindow))
                windows.Add(expected.MainCallWindow);
            EnumWindows((window, unused) => {
                if (IsWindowVisible(window) && !IsIconic(window) && !windows.Contains(window) && IsWhatsAppWindow(window))
                    windows.Add(window);
                return true;
            }, IntPtr.Zero);
            foreach (var window in windows)
            {
                var call = InspectCallWindow(window, expected);
                if (call != null && !call.InProgress && expected.IsSameCall(call)) return call;
            }
            return null;
        }

        static async Task<bool> WaitForIncomingPopupToClose(IncomingCall expected)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(120);
                var current = InspectCallWindow(expected.Window, expected);
                if (current == null) return true;
                if (!expected.IsSameCall(current) || current.InProgress) return false;
            }
            return false;
        }

        static IncomingCall FindWhatsAppCall(IncomingCall expected, bool requireHangUp, bool requireMicrophone = false)
        {
            var windows = new List<IntPtr> { expected.Window };
            if (expected.MainCallWindow != IntPtr.Zero && expected.MainCallWindow != expected.Window)
                windows.Add(expected.MainCallWindow);
            EnumWindows((window, unused) => {
                if (IsWindowVisible(window) && !IsIconic(window) && !windows.Contains(window) && IsWhatsAppWindow(window))
                    windows.Add(window);
                return true;
            }, IntPtr.Zero);
            foreach (var window in windows)
            {
                if (IsIconic(window)) continue;
                var call = InspectCallWindow(window, expected);
                if (call != null && call.InProgress && CanRespondToDetectedCall(expected, call, false)
                    && (!requireMicrophone || (call.Microphone != null && call.MicrophoneMuted.HasValue))
                    && (!requireHangUp || call.HangUp != null || !call.HangUpBounds.IsEmpty)) return call;
            }
            return null;
        }

        static async Task<IncomingCall> WaitForWhatsAppHangUp(IncomingCall expected)
        {
            for (int attempt = 0; attempt < 7; attempt++)
            {
                var call = FindWhatsAppCall(expected, true);
                if (call != null) return call;
                await Task.Delay(140);
            }
            return null;
        }

        static async Task<bool> WaitForWhatsAppCallEnd(IncomingCall expected)
        {
            int missing = 0;
            for (int attempt = 0; attempt < 7; attempt++)
            {
                await Task.Delay(145);
                if (FindWhatsAppCall(expected, false) == null)
                {
                    if (++missing >= 3) return true;
                }
                else missing = 0;
            }
            return false;
        }

        static async Task<bool> EndWhatsAppCallAsync(IncomingCall expected)
        {
            var call = FindWhatsAppCall(expected, true);
            if (call == null)
            {
                var window = expected.MainCallWindow != IntPtr.Zero ? expected.MainCallWindow : expected.Window;
                if (IsWhatsAppWindow(window) && IsIconic(window))
                {
                    ShowWindowAsync(window, 9);
                    call = await WaitForWhatsAppHangUp(expected);
                }
            }
            if (call == null)
            {
                var compact = FindWhatsAppCall(expected, false);
                if (compact == null || !compact.CompactSurface || compact.CompactExpandBounds.IsEmpty) return false;
                SetForegroundWindow(compact.Window);
                await Task.Delay(120);
                call = FindWhatsAppCall(expected, true);
                if (call == null)
                {
                    compact = FindWhatsAppCall(expected, false);
                    if (compact == null || !compact.CompactSurface
                        || !ClickCallControl(compact.Window, compact.CompactExpandBounds, doubleClick: true)) return false;
                    call = await WaitForWhatsAppHangUp(expected);
                }
            }
            if (call == null) return false;
            if (call.HangUp != null && InvokeCallControl(call.HangUp)
                && await WaitForWhatsAppCallEnd(expected)) return true;

            call = FindWhatsAppCall(expected, true);
            if (call == null) return false;
            SetForegroundWindow(call.Window);
            await Task.Delay(120);
            call = FindWhatsAppCall(expected, true);
            return call != null && ClickVerifiedHangUp(call) && await WaitForWhatsAppCallEnd(expected);
        }

        internal static async Task<IncomingCall> SetCallMicrophoneAsync(IncomingCall expected)
        {
            const int showWithoutActivating = 4, minimizeWithoutActivating = 7;
            bool restoredWindow = false;
            try
            {
                var current = ReadCallMicrophone(expected);
                var window = expected.MainCallWindow != IntPtr.Zero ? expected.MainCallWindow : expected.Window;
                if (current == null && expected.Source == "WhatsApp" && IsIconic(window)
                    && IsWhatsAppWindow(window))
                {
                    restoredWindow = ShowWindowAsync(window, showWithoutActivating);
                    for (int attempt = 0; restoredWindow && current == null && attempt < 6; attempt++)
                    {
                        await Task.Delay(120);
                        current = ReadCallMicrophone(expected);
                    }
                }
                if (current == null) return null;
                bool muted = !current.MicrophoneMuted.Value;
                if (InvokeCallControl(current.Microphone))
                {
                    var confirmed = await ConfirmCallMicrophone(expected, muted);
                    if (confirmed != null) return confirmed;
                }

                if (expected.Source != "WhatsApp") return null;
                current = ReadCallMicrophone(expected);
                if (current == null) return null;
                if (current.MicrophoneMuted == muted) return current;
                if (!ClickWhatsAppMicrophone(current))
                {
                    if (IsIconic(current.Window)) return null;
                    SetForegroundWindow(current.Window);
                    await Task.Delay(150);
                    current = ReadCallMicrophone(expected);
                    if (current == null) return null;
                    if (current.MicrophoneMuted == muted) return current;
                    if (!ClickWhatsAppMicrophone(current)) return null;
                }
                return await ConfirmCallMicrophone(expected, muted);
            }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            finally
            {
                var window = expected.MainCallWindow != IntPtr.Zero ? expected.MainCallWindow : expected.Window;
                if (restoredWindow && IsWhatsAppWindow(window))
                    ShowWindowAsync(window, minimizeWithoutActivating);
            }
            return null;
        }

        static bool IsWhatsAppWindow(IntPtr window)
        {
            uint pid;
            GetWindowThreadProcessId(window, out pid);
            return IsCallProcess(pid, "WhatsApp");
        }

        static IncomingCall ReadCallMicrophone(IncomingCall expected)
        {
            if (expected.Source == "WhatsApp") return FindWhatsAppCall(expected, false, requireMicrophone: true);
            var current = InspectCallWindow(expected.Window, expected);
            return current != null && current.InProgress && current.Source == expected.Source
                && (current.Window == expected.Window || expected.IsSameCall(current))
                && current.Microphone != null && current.MicrophoneMuted.HasValue ? current : null;
        }

        static bool InvokeCallControl(AutomationElement control)
        {
            try
            {
                object pattern;
                if (control.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
                    ((TogglePattern)pattern).Toggle();
                else if (control.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
                    ((InvokePattern)pattern).Invoke();
                else return false;
                return true;
            }
            catch (ElementNotAvailableException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (COMException) { return false; }
        }

        static bool? ReadWhatsAppMicrophoneState(AutomationElement microphone)
        {
            var properties = microphone.Current;
            object pattern;
            if (properties.ControlType == ControlType.CheckBox
                && microphone.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
            {
                var state = ((TogglePattern)pattern).Current.ToggleState;
                if (state != ToggleState.Indeterminate) return state == ToggleState.On;
            }
            return CallMicrophoneMuted(properties.Name) ?? CallMicrophoneMuted(properties.HelpText);
        }

        static async Task<IncomingCall> ConfirmCallMicrophone(IncomingCall expected, bool muted)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                await Task.Delay(160);
                var current = ReadCallMicrophone(expected);
                if (current != null && current.MicrophoneMuted == muted) return current;
            }
            return null;
        }

        static bool ClickWhatsAppMicrophone(IncomingCall call)
        {
            var button = call.Microphone.Current;
            return IsWhatsAppMicrophoneId(button.AutomationId) && button.IsEnabled && !button.IsOffscreen
                && ReadWhatsAppMicrophoneState(call.Microphone) == call.MicrophoneMuted
                && ClickCallControl(call.Window, button.BoundingRectangle);
        }
    }

    sealed partial class IslandWindow
    {
        const double CallWidth = 290, CallHeight = 62, CompactCallWidth = 174, CompactCallHeight = 32, CallMediaGap = 8;
        const double CallEndedWidth = 310;
        static readonly Brush ConnectedCallInk = Paint("#8DE384");
        static readonly Brush MutedCallInk = Paint("#FF3B30");
        const string HandsetGlyph = "M 3,3 Q 11,-1 19,3 Q 21,4 21,8 Q 21,10 19,10 H 16 Q 14,10 14,8 V 6 Q 11,5 8,6 V 8 Q 8,10 6,10 H 3 Q 1,10 1,8 Q 1,4 3,3 Z";
        Border callBanner, compactCallBanner;
        Border callEndedBanner;
        DateTime callEndedUntil;
        bool callEndedPending;
        Border callMediaPanel, callToolsPanel;
        Panel islandDetailsHost;
        StackPanel callStack;
        readonly Grid callMediaHost = new Grid();
        Panel originalLyricsHost;
        TextBlock callCaller, callSource, compactCallTime;
        Border callAvatar;
        FrameworkElement callAvatarPlaceholder;
        FrameworkElement compactCallMicrophone;
        Button callAnswer, callDecline, callMicrophone;
        bool changingCallMicrophone;
        int callMicrophoneChange;
        bool callMicrophoneIconMuted;
        const string CallMicGlyph = "M 7,7 A 3,3 0 0 1 13,7 L 13,11 A 3,3 0 1 1 7,11 Z M 4,10 L 4,11 A 6,6 0 0 0 16,11 L 16,10 M 10,17 L 10,20 M 7,20 L 13,20";
        const string CallMicMutedGlyph = "M 2,2 L 18,19 M 7,6 A 3,3 0 0 1 13,7 L 13,10 M 7,11 A 3,3 0 0 0 10,14 M 4,10 L 4,11 A 6,6 0 0 0 11,17 M 16,11 L 16,10 M 10,17 L 10,20 M 7,20 L 13,20";
        IncomingCall incomingCall, handledCall;
        DateTime nextCallCheck, callPreviewUntil, callHoverCloseAt, pickupPendingUntil, lastCallEvidence, nextCallAudioPoll;
        readonly AudioBars callBars = new AudioBars(27, 15, compactMotion: true);
        double callVisualizerPhase;
        volatile float callAudioLevel;
        bool callAudioPolling;
        long connectedCallStart;
        bool callPolling, respondingToCall, callExpanded, callHoverExpanded, suppressCallHover;
        bool callLyricsMode, callLyricsWasOpen, callToolsOpen;
        bool pendingCallPanelTransition, resizingCallPanel;
        readonly TranslateTransform callPanelSlide = new TranslateTransform();
        readonly TranslateTransform callLeftSlide = new TranslateTransform(), callRightSlide = new TranslateTransform();
        bool ShowingCall { get { return incomingCall != null && !chargingShown && !bluetoothShown; } }
        bool ShowingCallEnded { get { return callEndedUntil != DateTime.MinValue && incomingCall == null && !chargingShown; } }
        bool ShowingCompactCall { get { return ShowingCall && incomingCall.Connected && !callExpanded; } }
        bool ShowingCallTools { get { return ShowingCall && !fullScreen && callToolsOpen && !callLyricsMode; } }
        bool ShowingCallMediaPlayer { get { return ShowingCall && !fullScreen && callExpanded
            && !SearchOpen
            && (callLyricsMode || (incomingCall.InProgress && callHoverExpanded && !callToolsOpen))
            && minimizedMediaIdentity == null
            && (track != null || CallSpotifyTrack() != null || (callMediaPanel != null && callMediaPanel.Visibility == Visibility.Visible
                && (callStack.IsMouseOver || mediaSessionMissingSince == DateTime.MinValue
                    || MediaSessionRecovering(DateTime.UtcNow)))); } }
        double ExpandedCallWidth { get { return ShowingCallTools ? requestedWidth
            : ShowingCallMediaPlayer ? (callLyricsMode ? LyricsWidth : PlayerWidth) : CallWidth; } }

        void BuildCallBanner()
        {
            var endedText = Label("Call Ended", 15, MutedCallInk);
            endedText.FontWeight = FontWeights.SemiBold;
            endedText.HorizontalAlignment = HorizontalAlignment.Center;
            endedText.VerticalAlignment = VerticalAlignment.Center;
            callEndedBanner = new Border { Child = endedText, Background = Brushes.Black, Height = 36,
                CornerRadius = new CornerRadius(18), Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            Grid.SetColumn(callEndedBanner, 1);
            alertLayout.Children.Add(callEndedBanner);

            callAvatarPlaceholder = ActivityIcon("M 11,2 A 4,4 0 1 1 10.99,2 Z M 3,18 Q 3,11 11,11 Q 19,11 19,18 Z",
                Paint("#A3A6AC"), true, 22);
            callAvatar = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(19),
                Background = Paint("#30323A"), Child = callAvatarPlaceholder, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0) };
            callSource = Label("", 10, Muted);
            callCaller = Label("", 15, Brushes.White);
            callCaller.FontWeight = FontWeights.SemiBold;
            callCaller.TextTrimming = TextTrimming.CharacterEllipsis;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(callSource);
            text.Children.Add(callCaller);
            callDecline = CompletionButton(HandsetGlyph, "Decline call", Brushes.White, Paint("#E2473F"), () => RespondToIncomingCall(false));
            callAnswer = CompletionButton(HandsetGlyph, "Answer call", Brushes.White, Paint("#47BB61"), () => RespondToIncomingCall(true));
            var answerIcon = ActivityIcon(HandsetGlyph, Brushes.White, true, 19);
            answerIcon.RenderTransformOrigin = new Point(.5, .5);
            answerIcon.RenderTransform = new RotateTransform(-135);
            callAnswer.Content = answerIcon;
            callDecline.Content = ActivityIcon(HandsetGlyph, Brushes.White, true, 19);
            callMicrophone = CompletionButton(CallMicGlyph, "Mute microphone", White, NeutralButtonFill, ToggleCallMicrophone);
            callMicrophone.Margin = new Thickness(0, 0, 7, 0);
            callMicrophone.Visibility = Visibility.Collapsed;
            callAnswer.Margin = new Thickness(7, 0, 0, 0);
            var buttons = Row(callMicrophone, callDecline, callAnswer);
            buttons.VerticalAlignment = VerticalAlignment.Center;
            var row = new DockPanel();
            DockPanel.SetDock(callAvatar, Dock.Left);
            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(callAvatar);
            row.Children.Add(buttons);
            row.Children.Add(text);
            callBanner = new Border { Child = row, Height = CallHeight, Background = Surface, CornerRadius = new CornerRadius(31),
                Width = CallWidth, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 0, 12, 0) };
            callMediaPanel = new Border { Child = callMediaHost, Background = Surface, CornerRadius = new CornerRadius(25),
                Margin = new Thickness(0, CallMediaGap, 0, 0), Visibility = Visibility.Collapsed };
            callToolsPanel = new Border { Background = Surface, CornerRadius = new CornerRadius(24),
                Margin = new Thickness(0, CallMediaGap, 0, 0), Visibility = Visibility.Collapsed };
            callBanner.MouseEnter += delegate { BeginActiveCallHover(); };
            callBanner.AddHandler(UIElement.PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(OnCallToolsRightClick), true);
            callMediaPanel.PreviewMouseUp += (sender, e) => {
                if (e.ChangedButton == MouseButton.Right) OnCallToolsRightClick(sender, e);
            };
            callStack = new StackPanel { Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
            callStack.Children.Add(callBanner);
            callStack.Children.Add(callMediaPanel);
            callStack.Children.Add(callToolsPanel);
            Grid.SetColumn(callStack, 1);
            alertLayout.Children.Add(callStack);
            callStack.MouseEnter += delegate { if (callHoverExpanded) callHoverCloseAt = DateTime.MaxValue; };
            callStack.MouseLeave += delegate {
                if (callHoverExpanded) callHoverCloseAt = DateTime.UtcNow.AddMilliseconds(210);
                suppressCallHover = false;
            };

            var phone = ActivityIcon(HandsetGlyph, ConnectedCallInk, true, 16);
            phone.RenderTransformOrigin = new Point(.5, .5);
            phone.RenderTransform = new RotateTransform(-135);
            compactCallTime = Label("", 12, ConnectedCallInk);
            compactCallTime.VerticalAlignment = VerticalAlignment.Center;
            compactCallTime.Margin = new Thickness(5, 0, 0, 0);
            var callInfo = Row(phone, compactCallTime);
            callInfo.VerticalAlignment = VerticalAlignment.Center;
            callBars.SetPalette(Enumerable.Range(0, SpectrumAnalyzer.BandCount).Select(index => {
                double fraction = index / (double)Math.Max(1, SpectrumAnalyzer.BandCount - 1);
                return Color.FromRgb(44, (byte)(231 - 85 * fraction), (byte)(155 + 82 * fraction));
            }).ToArray());
            callInfo.HorizontalAlignment = HorizontalAlignment.Left;
            callBars.HorizontalAlignment = HorizontalAlignment.Right;
            compactCallMicrophone = ActivityIcon(CallMicMutedGlyph, MutedCallInk, false, 15);
            compactCallMicrophone.HorizontalAlignment = HorizontalAlignment.Center;
            compactCallMicrophone.VerticalAlignment = VerticalAlignment.Center;
            compactCallMicrophone.IsHitTestVisible = false;
            compactCallMicrophone.Visibility = Visibility.Collapsed;
            var compactRow = new Grid();
            compactRow.Children.Add(callInfo);
            compactRow.Children.Add(compactCallMicrophone);
            compactRow.Children.Add(callBars);
            compactCallBanner = new Border { Child = compactRow, Height = CompactCallHeight, Background = Surface,
                CornerRadius = new CornerRadius(CompactCallHeight / 2), Padding = new Thickness(11, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            AutomationName(compactCallBanner, "Active call");
            compactCallBanner.MouseEnter += delegate { BeginActiveCallHover(); };
            compactCallBanner.AddHandler(UIElement.PreviewMouseRightButtonUpEvent,
                new MouseButtonEventHandler(OnCallToolsRightClick), true);
            compactCallBanner.MouseLeave += delegate { suppressCallHover = false; };
            Grid.SetColumn(compactCallBanner, 1);
            alertLayout.Children.Add(compactCallBanner);
        }

        async void PollIncomingCall(DateTime now)
        {
            if (callPolling || now < nextCallCheck || respondingToCall || changingCallMicrophone) return;
            nextCallCheck = now.AddMilliseconds(incomingCall != null ? 600 : 1800);
            callPolling = true;
            int microphoneChange = callMicrophoneChange;
            try
            {
                var previous = incomingCall;
                var call = await Task.Run(() => {
                    var found = WindowsDesktop.ReadCallForIsland(previous);
                    if (previous != null
                        && (found == null || previous.Connected && !found.Connected && previous.IsSameCall(found))
                        && WindowsDesktop.HasCallCaptureSession(previous.Source))
                    {
                        return new IncomingCall { Source = previous.Source, Caller = previous.Caller, Window = previous.Window,
                            ProcessId = previous.ProcessId, VideoSurfaceWithoutCaller = previous.VideoSurfaceWithoutCaller,
                            Connected = !previous.Outgoing, OutgoingStatus = previous.OutgoingStatus,
                            Avatar = previous.Avatar, AvatarFrame = previous.AvatarFrame,
                            CompactSurface = previous.CompactSurface, MicrophoneMuted = previous.MicrophoneMuted,
                            MainCallWindow = previous.MainCallWindow };
                    }
                    if (found != null)
                    {
                        var sameCall = found.IsSameCall(previous) ? previous : null;
                        found.Avatar = found.Connected && sameCall != null && sameCall.Avatar != null
                            ? sameCall.Avatar : WindowsDesktop.CaptureCallAvatar(found, sameCall);
                        if (found.Avatar == null && sameCall != null)
                        {
                            found.Avatar = sameCall.Avatar;
                            found.AvatarFrame = sameCall.AvatarFrame;
                        }
                    }
                    return found;
                });
                if (respondingToCall || microphoneChange != callMicrophoneChange) return;
                // Opening Search can temporarily move WhatsApp's call surface out
                // of the UI-automation tree.  Never turn that intentional overlay
                // gap into a completed outgoing call while Search owns the Island.
                if (SearchOpen && previous != null && call == null)
                {
                    lastCallEvidence = now;
                    return;
                }
                if (handledCall != null)
                {
                    if (handledCall.IsSameCall(call) && handledCall.Connected == call.Connected
                        && handledCall.Outgoing == call.Outgoing) return;
                    handledCall = null;
                }
                if (call != null && call.Connected)
                {
                    lastCallEvidence = now;
                    pickupPendingUntil = DateTime.MinValue;
                }
                const double callEvidenceGraceSeconds = 6;
                // WhatsApp rebuilds its call window while ringing and when switching
                // between the compact and full call surfaces.  During that refresh
                // UI Automation can return no window for a few polling cycles.  Do
                // not turn that short gap into a false "Call Ended" notice.
                if (previous != null && previous.Connected && (call == null || previous.IsSameCall(call))
                    && (now < pickupPendingUntil || now - lastCallEvidence < TimeSpan.FromSeconds(callEvidenceGraceSeconds)))
                    return;
                else if (call != null) lastCallEvidence = now;
                else if (previous != null && now - lastCallEvidence < TimeSpan.FromSeconds(callEvidenceGraceSeconds)) return;
                UpdateIncomingCall(call);
            }
            finally { callPolling = false; }
        }

        async void SampleCallAudioLevel(string source)
        {
            var now = DateTime.UtcNow;
            if (callAudioPolling || now < nextCallAudioPoll || String.IsNullOrWhiteSpace(source)) return;
            nextCallAudioPoll = now.AddMilliseconds(65);
            callAudioPolling = true;
            try
            {
                double peak = await Task.Run(() => WindowsDesktop.CallAudioLevel(source));
                callAudioLevel = ShowingCompactCall ? (float)peak : 0f;
            }
            catch (Exception) { callAudioLevel = 0f; }
            finally { callAudioPolling = false; }
        }

        void UpdateIncomingCall(IncomingCall call, bool announceEnd = true, bool confirmedDecline = false)
        {
            if (incomingCall == null && call == null) return;
            if (call == null) callAudioLevel = 0f;
            bool callEnded = announceEnd && !SearchOpen && call == null
                && (incomingCall.InProgress || confirmedDecline);
            bool sameCall = incomingCall != null && incomingCall.IsSameCall(call);
            if (sameCall)
            {
                if (!call.MicrophoneMuted.HasValue) call.MicrophoneMuted = incomingCall.MicrophoneMuted;
                if (call.MainCallWindow == IntPtr.Zero) call.MainCallWindow = incomingCall.MainCallWindow;
            }
            if (sameCall && incomingCall.Connected == call.Connected && incomingCall.Outgoing == call.Outgoing)
            {
                if (incomingCall.Avatar != call.Avatar) UpdateCallAvatar(call.Avatar);
                incomingCall = call;
                UpdateCallControls(call);
                return;
            }
            PrepareIslandTransition();
            if (call != null && call.Connected)
            {
                connectedCallStart = Stopwatch.GetTimestamp() - (call.ElapsedSeconds ?? 0) * Stopwatch.Frequency;
                callPreviewUntil = DateTime.UtcNow.AddSeconds(2);
            }
            callExpanded = call != null;
            if (!sameCall)
            {
                callHoverExpanded = call != null && call.Connected && incomingCall != null && !incomingCall.InProgress
                    && incomingCall.Source == call.Source && callBanner.IsMouseOver;
                if (callHoverExpanded) callHoverCloseAt = DateTime.MaxValue;
                suppressCallHover = false;
            }
            incomingCall = call;
            if (!sameCall && callToolsOpen) Expand(false, page);
            if (callEnded)
            {
                callEndedPending = true;
                AdvanceCallEndedNotice(DateTime.UtcNow);
            }
            if (call != null)
            {
                SuspendLevelNotice();
                if (!call.Connected) SuspendBluetoothNotice();
                callCaller.Text = call.Caller;
                UpdateCallControls(call);
                UpdateCallAvatar(call.Avatar);
            }
            shell.Visibility = ShowingAlertBubbles && !SearchOpen ? Visibility.Collapsed : Visibility.Visible;
            alertLayout.Visibility = ShowingAlertBubbles && !SearchOpen ? Visibility.Visible : Visibility.Collapsed;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
        }

        void AdvanceCallEndedNotice(DateTime now)
        {
            bool blocked = chargingShown || incomingCall != null;
            if (callEndedUntil != DateTime.MinValue && (blocked || now >= callEndedUntil))
            {
                PrepareIslandTransition();
                callEndedPending |= blocked && now < callEndedUntil;
                callEndedUntil = DateTime.MinValue;
                RenderAlertActivities();
                ResizeIsland(requestedWidth);
            }
            if (blocked || !callEndedPending) return;
            PrepareIslandTransition();
            callEndedPending = false;
            callEndedUntil = now.AddSeconds(1);
            SuspendBluetoothNotice();
            SuspendLevelNotice();
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
        }

        void UpdateCallControls(IncomingCall call)
        {
            callAnswer.Visibility = call.Connected || call.Outgoing ? Visibility.Collapsed : Visibility.Visible;
            callMicrophone.Visibility = call.InProgress ? Visibility.Visible : Visibility.Collapsed;
            callMicrophone.IsEnabled = call.InProgress && !respondingToCall && !changingCallMicrophone
                && (testing || (call.Microphone != null && call.MicrophoneMuted.HasValue)
                    || (call.Connected && call.Source == "WhatsApp" && call.Window != IntPtr.Zero));
            bool muted = call.MicrophoneMuted == true;
            compactCallMicrophone.Visibility = call.Connected && muted ? Visibility.Visible : Visibility.Collapsed;
            if (muted != callMicrophoneIconMuted)
            {
                callMicrophoneIconMuted = muted;
                callMicrophone.Content = ActivityIcon(muted ? CallMicMutedGlyph : CallMicGlyph,
                    muted ? MutedCallInk : White, false, 19);
                AutomationName(compactCallBanner, muted ? "Active call, microphone muted" : "Active call");
            }
            string micAction = muted ? "Unmute microphone" : "Mute microphone";
            AutomationName(callMicrophone, micAction);
            callMicrophone.ToolTip = callMicrophone.IsEnabled ? micAction : "Microphone control is unavailable from " + call.Source;
            callSource.Foreground = call.Connected ? ConnectedCallInk : Muted;
            bool canEnd = call.InProgress ? call.HangUp != null || !call.HangUpBounds.IsEmpty
                || (call.Source == "WhatsApp" && call.Window != IntPtr.Zero)
                : call.Decline != null || !call.DeclineBounds.IsEmpty;
            callDecline.IsEnabled = !respondingToCall && (testing || canEnd);
            string action = call.Connected ? "Hang up" : call.Outgoing ? "Cancel call" : "Decline call";
            AutomationName(callDecline, action);
            callDecline.ToolTip = callDecline.IsEnabled ? action : "Use " + call.Source + " to respond";
            if (call.Connected) RenderCallTimer();
            else callSource.Text = call.OutgoingStatus ?? call.Source;
        }

        void RenderCallTimer()
        {
            if (incomingCall == null || !incomingCall.Connected) return;
            double elapsed = (double)(Stopwatch.GetTimestamp() - connectedCallStart) / Stopwatch.Frequency;
            if (incomingCall.ElapsedSeconds.HasValue && incomingCall.ElapsedSeconds.Value > elapsed + 1)
            {
                elapsed = incomingCall.ElapsedSeconds.Value;
                connectedCallStart = Stopwatch.GetTimestamp() - (long)(elapsed * Stopwatch.Frequency);
            }
            string time = TimeLabel(TimeSpan.FromSeconds(Math.Max(0, elapsed)), false);
            callSource.Text = time;
            compactCallTime.Text = time;
        }

        void OnCallToolsRightClick(object sender, MouseButtonEventArgs e)
        {
            if (!ShowingCall || SearchOpen || fullScreen || temporarilyHidden) return;
            e.Handled = true;
            if (callToolsOpen)
            {
                DismissPanel();
                return;
            }
            PrepareCallPanelTransition();
            callExpanded = callToolsOpen = true;
            callHoverExpanded = false;
            islandDetailsHost.Children.Remove(details);
            callToolsPanel.Child = details;
            Expand(true, lastTool);
            if (!testing) Activate();
        }

        void RestoreCallTools()
        {
            if (!callToolsOpen) return;
            if (ShowingCall)
            {
                PrepareCallPanelTransition();
                callHoverExpanded = callBanner.IsMouseOver && track != null;
                callHoverCloseAt = DateTime.MaxValue;
            }
            callToolsOpen = false;
            callToolsPanel.Child = null;
            islandDetailsHost.Children.Add(details);
        }

        void PrepareCallPanelTransition()
        {
            PrepareIslandTransition();
            if (pendingIslandFrame != null && callBanner.IsVisible && callBanner.ActualHeight > 0)
                pendingCallPanelTransition = true;
        }

        void BeginActiveCallHover()
        {
            if (!ShowingCall || SearchOpen || callToolsOpen || suppressCallHover || temporarilyHidden) return;
            callHoverCloseAt = DateTime.MaxValue;
            if (callHoverExpanded) return;
            PrepareCallPanelTransition();
            callHoverExpanded = true;
            if (callExpanded) RenderAlertActivities();
            else SetCallExpanded(true);
        }

        void UpdateCallPresentation(DateTime now)
        {
            if (!ShowingCall || !callExpanded || callToolsOpen || changingCallMicrophone) return;
            if (callHoverExpanded && (now < callHoverCloseAt || resizingIsland || resizeQueued)) return;

            if (!incomingCall.Connected || now < callPreviewUntil)
            {
                // Ringing and the initial connected preview keep their call card after hover ends.
                if (!callHoverExpanded) return;
                PrepareCallPanelTransition();
                callHoverExpanded = false;
                RenderAlertActivities();
                return;
            }

            callHoverExpanded = false;
            suppressCallHover = callStack.IsMouseOver;
            SetCallExpanded(false);
        }

        void SetCallExpanded(bool expandedCall)
        {
            if (callExpanded == expandedCall) return;
            PrepareIslandTransition();
            callExpanded = expandedCall;
            RenderAlertActivities();
            ResizeIsland(requestedWidth);
        }

        void UpdateCallAvatar(ImageSource avatar)
        {
            callAvatar.Background = avatar == null ? Paint("#30323A") : new ImageBrush(avatar) { Stretch = Stretch.UniformToFill };
            callAvatarPlaceholder.Visibility = avatar == null ? Visibility.Visible : Visibility.Collapsed;
        }

        void RenderCallVisibility()
        {
            callEndedBanner.Visibility = ShowingCallEnded ? Visibility.Visible : Visibility.Collapsed;
            callStack.Visibility = ShowingCall && !ShowingCompactCall ? Visibility.Visible : Visibility.Collapsed;
            callBanner.Visibility = callStack.Visibility;
            callToolsPanel.Visibility = ShowingCallTools ? Visibility.Visible : Visibility.Collapsed;
            compactCallBanner.Visibility = ShowingCompactCall ? Visibility.Visible : Visibility.Collapsed;
            completionBanner.Visibility = currentCompletion != null && !fullScreen && !ShowingPriorityAlert
                ? Visibility.Visible : Visibility.Collapsed;
            RenderCallMedia();
        }

        void RenderCallMedia()
        {
            bool show = ShowingCallMediaPlayer;
            if (show != (callMediaPanel.Visibility == Visibility.Visible)) PrepareCallPanelTransition();
            if (!show) EndCallLyrics();
            callMediaPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                PlaceMusicPlayer(callMediaHost);
                player.Visibility = callLyricsMode ? Visibility.Collapsed : Visibility.Visible;
            }
            else if (player.Parent == callMediaHost)
            {
                PlaceMusicPlayer(MusicPlayerOpen ? musicPlayerHost : floatingPlayerHost);
                player.Visibility = MusicPlayerOpen || (showingPlayer && !lyricsOpen) ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        void OpenCallLyrics()
        {
            if (callLyricsMode) return;
            PrepareCallPanelTransition();
            callLyricsMode = true;
            callLyricsWasOpen = lyricsOpen;
            originalLyricsHost = (Panel)lyricsPanel.Parent;
            originalLyricsHost.Children.Remove(lyricsPanel);
            callMediaHost.Children.Add(lyricsPanel);
            lyricsPanel.Visibility = Visibility.Visible;
            if (!lyricsOpen)
            {
                lyricsOpen = true;
                if (!testing)
                {
                    CompositionTarget.Rendering -= AnimateLyricMotion;
                    CompositionTarget.Rendering += AnimateLyricMotion;
                }
                FollowCurrentLyric(true);
            }
            RenderAlertActivities();
            UpdateLyrics();
        }

        void EndCallLyrics()
        {
            if (!callLyricsMode) return;
            callLyricsMode = false;
            callMediaHost.Children.Remove(lyricsPanel);
            originalLyricsHost.Children.Add(lyricsPanel);
            originalLyricsHost = null;
            if (!callLyricsWasOpen) CloseLyrics();
        }

        async void RespondToIncomingCall(bool answer)
        {
            if (testing || !ShowingCall || respondingToCall) return;
            var call = incomingCall;
            respondingToCall = true;
            callAnswer.IsEnabled = callDecline.IsEnabled = callMicrophone.IsEnabled = false;
            bool completed = false;
            try
            {
                completed = await Task.Run(() => WindowsDesktop.RespondToCallAsync(call, answer));
                if (completed)
                {
                    if (answer)
                    {
                        pickupPendingUntil = DateTime.UtcNow.AddSeconds(7);
                        UpdateIncomingCall(new IncomingCall { Window = call.Window, ProcessId = call.ProcessId,
                            MainCallWindow = call.MainCallWindow, Source = call.Source, Caller = call.Caller,
                            Connected = true, Avatar = call.Avatar, AvatarFrame = call.AvatarFrame });
                    }
                    else
                    {
                        handledCall = call;
                        UpdateIncomingCall(null, confirmedDecline: !call.InProgress);
                    }
                }
            }
            finally
            {
                respondingToCall = false;
                callAnswer.IsEnabled = true;
                if (incomingCall != null)
                {
                    UpdateCallControls(incomingCall);
                    if (!completed && !answer) callDecline.ToolTip = "Couldn’t end the call in " + call.Source + ". Try again.";
                }
            }
        }

        async void ToggleCallMicrophone()
        {
            var call = incomingCall;
            if (testing || !ShowingCall || !call.InProgress || !callMicrophone.IsEnabled) return;
            changingCallMicrophone = true;
            callMicrophoneChange++;
            UpdateCallControls(call);
            IncomingCall confirmed = null;
            try { confirmed = await Task.Run(() => WindowsDesktop.SetCallMicrophoneAsync(call)); }
            finally
            {
                changingCallMicrophone = false;
                if (incomingCall != null && incomingCall.InProgress && incomingCall.Window == call.Window
                    && incomingCall.Source == call.Source)
                {
                    if (confirmed != null)
                    {
                        incomingCall.Microphone = confirmed.Microphone;
                        incomingCall.MicrophoneMuted = confirmed.MicrophoneMuted;
                    }
                    UpdateCallControls(incomingCall);
                    if (confirmed == null) callMicrophone.ToolTip = "Couldn’t change the microphone in " + call.Source + ".";
                }
            }
        }
    }
}
