using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DockIsland
{
    internal struct TouchContact
    {
        public uint Id;
        public int X;
        public int Y;
        public bool Tip;
        public bool Confident;
    }

    internal sealed class ThreeFingerTapDetector
    {
        const long MaxTapDurationMs = 340;
        const long CooldownMs = 380;
        const long PacketGapResetMs = 1500;
        const double MoveThresholdFraction = 0.065;

        readonly Dictionary<uint, Tuple<int, int>> startPositions = new Dictionary<uint, Tuple<int, int>>();
        bool active, sawThree, disqualified;
        long gestureStartMs, lastPacketMs, lastTriggeredMs = -CooldownMs;
        int spanX = 4096, spanY = 4096;

        public void Reset()
        {
            active = false;
            sawThree = false;
            disqualified = false;
            startPositions.Clear();
        }

        public bool ProcessFrame(TouchContact[] contacts, int logicalSpanX, int logicalSpanY, bool physicalClick, long nowMs)
        {
            if (active && nowMs - lastPacketMs > PacketGapResetMs)
                Reset();
            lastPacketMs = nowMs;
            if (logicalSpanX > 0) spanX = logicalSpanX;
            if (logicalSpanY > 0) spanY = logicalSpanY;

            int totalTip = 0, confidentTip = 0;
            if (contacts != null)
            {
                for (int i = 0; i < contacts.Length; i++)
                {
                    if (!contacts[i].Tip) continue;
                    totalTip++;
                    if (contacts[i].Confident) confidentTip++;
                }
            }

            if (totalTip == 0)
            {
                if (!active) return false;
                bool matched = !disqualified && sawThree
                    && (nowMs - gestureStartMs) <= MaxTapDurationMs
                    && (nowMs - lastTriggeredMs) >= CooldownMs;
                Reset();
                if (matched)
                {
                    lastTriggeredMs = nowMs;
                    return true;
                }
                return false;
            }

            if (!active)
            {
                active = true;
                sawThree = false;
                disqualified = false;
                gestureStartMs = nowMs;
                startPositions.Clear();
            }

            if (physicalClick || totalTip > 3 || totalTip > confidentTip || (nowMs - gestureStartMs) > MaxTapDurationMs)
            {
                disqualified = true;
                return false;
            }

            for (int i = 0; i < contacts.Length; i++)
            {
                var c = contacts[i];
                if (!c.Tip) continue;
                Tuple<int, int> origin;
                if (!startPositions.TryGetValue(c.Id, out origin))
                {
                    startPositions[c.Id] = Tuple.Create(c.X, c.Y);
                }
                else
                {
                    double dx = (double)Math.Abs(c.X - origin.Item1) / spanX;
                    double dy = (double)Math.Abs(c.Y - origin.Item2) / spanY;
                    if (dx > MoveThresholdFraction || dy > MoveThresholdFraction)
                    {
                        disqualified = true;
                        return false;
                    }
                }
            }

            if (confidentTip == 3)
                sawThree = true;
            return false;
        }
    }

    internal sealed class PrecisionTouchpadMonitor : IDisposable
    {
        const int WmInput = 0x00FF;
        const uint RidInput = 0x10000003;
        const uint RidiPreparsedData = 0x20000005;
        const uint RidiDeviceInfo = 0x2000000b;
        const uint RidevInputSink = 0x00000100;
        const uint RidevRemove = 0x00000001;
        const int HidpInput = 0;
        const int HidpStatusSuccess = 0x00110000;

        const ushort PageGenericDesktop = 0x01;
        const ushort PageButton = 0x09;
        const ushort PageDigitizer = 0x0D;
        const ushort UsageTouchPad = 0x05;
        const ushort UsageX = 0x30;
        const ushort UsageY = 0x31;
        const ushort UsageTipSwitch = 0x42;
        const ushort UsageConfidence = 0x47;
        const ushort UsageContactId = 0x51;
        const ushort UsageContactCount = 0x54;

        sealed class ContactSlot
        {
            public ushort LinkCollection;
            public bool HasConfidence;
            public int XMin, XSpan = 4096;
            public int YMin, YSpan = 4096;
        }

        sealed class DeviceLayout
        {
            public bool IsPrecisionTouchpad;
            public IntPtr PreparsedData;
            public int ReportByteLength;
            public ushort CountLinkCollection;
            public bool HasPhysicalButton;
            public ushort ButtonLinkCollection;
            public List<ContactSlot> Slots = new List<ContactSlot>();
            public ushort[] UsageScratch = new ushort[16];
        }

        readonly ThreeFingerTapDetector detector = new ThreeFingerTapDetector();
        readonly Dictionary<IntPtr, DeviceLayout> devices = new Dictionary<IntPtr, DeviceLayout>();
        readonly List<TouchContact> pendingContacts = new List<TouchContact>();
        readonly Stopwatch clock = Stopwatch.StartNew();

        byte[] rawBuffer = new byte[512];
        byte[] reportBuffer = new byte[128];
        int pendingExpected;
        long pendingStartedMs;
        bool pendingPhysicalClick;
        int pendingSpanX = 4096, pendingSpanY = 4096;
        bool registered, disposed;

        public event Action ThreeFingerTap;

        public bool Start(IntPtr hwnd)
        {
            if (disposed || hwnd == IntPtr.Zero) return false;
            var rid = new[] {
                new RawInputDevice {
                    usUsagePage = PageDigitizer,
                    usUsage = UsageTouchPad,
                    dwFlags = RidevInputSink,
                    hwndTarget = hwnd
                }
            };
            registered = RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice)));
            return registered;
        }

        public void Stop()
        {
            if (!registered) return;
            registered = false;
            var rid = new[] {
                new RawInputDevice {
                    usUsagePage = PageDigitizer,
                    usUsage = UsageTouchPad,
                    dwFlags = RidevRemove,
                    hwndTarget = IntPtr.Zero
                }
            };
            try { RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf(typeof(RawInputDevice))); }
            catch (Exception) { }
            detector.Reset();
            pendingExpected = 0;
            pendingContacts.Clear();
        }

        public bool HandleMessage(int message, IntPtr lParam)
        {
            if (disposed || !registered || message != WmInput || lParam == IntPtr.Zero) return false;
            uint hdrSize = (uint)Marshal.SizeOf(typeof(RawInputHeader));
            uint size = 0;
            if (GetRawInputData(lParam, RidInput, null, ref size, hdrSize) != 0 || size < hdrSize + 8)
                return false;
            if (size > rawBuffer.Length)
                rawBuffer = new byte[Math.Max((int)size, rawBuffer.Length * 2)];
            uint copied = size;
            if (GetRawInputData(lParam, RidInput, rawBuffer, ref copied, hdrSize) != size)
                return false;

            uint dwType = BitConverter.ToUInt32(rawBuffer, 0);
            if (dwType != 2) return false;
            IntPtr hDevice = IntPtr.Size == 8
                ? new IntPtr(BitConverter.ToInt64(rawBuffer, 8))
                : new IntPtr(BitConverter.ToInt32(rawBuffer, 8));
            var layout = GetOrLoadDeviceLayout(hDevice);
            if (layout == null || !layout.IsPrecisionTouchpad || layout.Slots.Count == 0)
                return false;

            int hidOffset = (int)hdrSize;
            uint reportSize = BitConverter.ToUInt32(rawBuffer, hidOffset);
            uint reportCount = BitConverter.ToUInt32(rawBuffer, hidOffset + 4);
            int dataOffset = hidOffset + 8;
            if (reportSize == 0 || reportCount == 0 || dataOffset + (long)reportSize * reportCount > copied)
                return false;

            if (reportSize > reportBuffer.Length)
                reportBuffer = new byte[reportSize];

            for (uint r = 0; r < reportCount; r++)
            {
                Buffer.BlockCopy(rawBuffer, dataOffset + (int)(r * reportSize), reportBuffer, 0, (int)reportSize);
                ProcessSingleReport(layout, reportBuffer, reportSize);
            }
            return true;
        }

        void ProcessSingleReport(DeviceLayout layout, byte[] report, uint reportLen)
        {
            long nowMs = clock.ElapsedMilliseconds;
            if (pendingExpected > 0 && nowMs - pendingStartedMs > 40)
            {
                pendingExpected = 0;
                pendingContacts.Clear();
            }

            uint rawCount = 0;
            bool hasCount = HidP_GetUsageValue(HidpInput, PageDigitizer, layout.CountLinkCollection, UsageContactCount,
                out rawCount, layout.PreparsedData, report, reportLen) == HidpStatusSuccess;
            int count = hasCount ? (int)rawCount : -1;

            bool physicalClick = false;
            if (layout.HasPhysicalButton)
            {
                uint usageLen = (uint)layout.UsageScratch.Length;
                if (HidP_GetUsages(HidpInput, PageButton, layout.ButtonLinkCollection, layout.UsageScratch,
                    ref usageLen, layout.PreparsedData, report, reportLen) == HidpStatusSuccess)
                {
                    for (uint i = 0; i < usageLen; i++)
                        if (layout.UsageScratch[i] == 1) { physicalClick = true; break; }
                }
            }

            int spanX = layout.Slots[0].XSpan;
            int spanY = layout.Slots[0].YSpan;

            if (count > 0)
            {
                pendingContacts.Clear();
                pendingExpected = count;
                pendingStartedMs = nowMs;
                pendingPhysicalClick = physicalClick;
                pendingSpanX = spanX;
                pendingSpanY = spanY;
            }
            else if (count == 0 && pendingExpected == 0)
            {
                if (detector.ProcessFrame(null, spanX, spanY, physicalClick, nowMs) && ThreeFingerTap != null)
                    ThreeFingerTap();
                return;
            }
            else
            {
                pendingPhysicalClick |= physicalClick;
            }

            int maxToRead = pendingExpected > 0 ? Math.Max(0, pendingExpected - pendingContacts.Count) : layout.Slots.Count;
            for (int i = 0; i < layout.Slots.Count && i < maxToRead; i++)
            {
                var slot = layout.Slots[i];
                uint usageLen = (uint)layout.UsageScratch.Length;
                bool tip = false, confident = !slot.HasConfidence;
                if (HidP_GetUsages(HidpInput, PageDigitizer, slot.LinkCollection, layout.UsageScratch,
                    ref usageLen, layout.PreparsedData, report, reportLen) == HidpStatusSuccess)
                {
                    for (uint u = 0; u < usageLen; u++)
                    {
                        if (layout.UsageScratch[u] == UsageTipSwitch) tip = true;
                        else if (layout.UsageScratch[u] == UsageConfidence) confident = true;
                    }
                }

                uint id = (uint)i, ux = 0, uy = 0;
                HidP_GetUsageValue(HidpInput, PageDigitizer, slot.LinkCollection, UsageContactId, out id, layout.PreparsedData, report, reportLen);
                HidP_GetUsageValue(HidpInput, PageGenericDesktop, slot.LinkCollection, UsageX, out ux, layout.PreparsedData, report, reportLen);
                HidP_GetUsageValue(HidpInput, PageGenericDesktop, slot.LinkCollection, UsageY, out uy, layout.PreparsedData, report, reportLen);
                pendingContacts.Add(new TouchContact {
                    Id = id,
                    X = (int)ux - slot.XMin,
                    Y = (int)uy - slot.YMin,
                    Tip = tip,
                    Confident = confident
                });
            }

            if (pendingExpected <= 0 || pendingContacts.Count >= pendingExpected)
            {
                var frame = pendingContacts.ToArray();
                bool click = pendingPhysicalClick;
                int sx = pendingSpanX, sy = pendingSpanY;
                pendingExpected = 0;
                pendingContacts.Clear();
                if (detector.ProcessFrame(frame, sx, sy, click, nowMs) && ThreeFingerTap != null)
                    ThreeFingerTap();
            }
        }

        DeviceLayout GetOrLoadDeviceLayout(IntPtr hDevice)
        {
            DeviceLayout layout;
            if (devices.TryGetValue(hDevice, out layout)) return layout;
            layout = BuildDeviceLayout(hDevice);
            devices[hDevice] = layout;
            return layout;
        }

        static DeviceLayout BuildDeviceLayout(IntPtr hDevice)
        {
            var layout = new DeviceLayout();
            uint infoSize = 0;
            GetRawInputDeviceInfo(hDevice, RidiDeviceInfo, IntPtr.Zero, ref infoSize);
            if (infoSize < 24) return layout;
            IntPtr pInfo = Marshal.AllocHGlobal((int)infoSize);
            ushort page = 0, usage = 0;
            try
            {
                Marshal.WriteInt32(pInfo, 0, (int)infoSize);
                if (GetRawInputDeviceInfo(hDevice, RidiDeviceInfo, pInfo, ref infoSize) == uint.MaxValue)
                    return layout;
                uint dwType = (uint)Marshal.ReadInt32(pInfo, 4);
                if (dwType != 2) return layout;
                page = (ushort)Marshal.ReadInt16(pInfo, 20);
                usage = (ushort)Marshal.ReadInt16(pInfo, 22);
            }
            finally { Marshal.FreeHGlobal(pInfo); }

            if (page != PageDigitizer || usage != UsageTouchPad) return layout;

            uint ppSize = 0;
            GetRawInputDeviceInfo(hDevice, RidiPreparsedData, IntPtr.Zero, ref ppSize);
            if (ppSize == 0) return layout;
            IntPtr preparsed = Marshal.AllocHGlobal((int)ppSize);
            if (GetRawInputDeviceInfo(hDevice, RidiPreparsedData, preparsed, ref ppSize) == uint.MaxValue)
            {
                Marshal.FreeHGlobal(preparsed);
                return layout;
            }

            HidpCaps caps;
            if (HidP_GetCaps(preparsed, out caps) != HidpStatusSuccess)
            {
                Marshal.FreeHGlobal(preparsed);
                return layout;
            }

            layout.IsPrecisionTouchpad = true;
            layout.PreparsedData = preparsed;
            layout.ReportByteLength = caps.InputReportByteLength;

            ushort maxBtns = (ushort)Math.Max((int)caps.NumberInputButtonCaps, 1);
            var btnCaps = new HidpValueCaps[maxBtns];
            ushort bLen = caps.NumberInputButtonCaps;
            var slots = new SortedDictionary<ushort, ContactSlot>();
            Func<ushort, ContactSlot> getSlot = col => {
                ContactSlot s;
                if (!slots.TryGetValue(col, out s)) slots[col] = s = new ContactSlot { LinkCollection = col };
                return s;
            };

            if (bLen > 0 && HidP_GetButtonCaps(HidpInput, btnCaps, ref bLen, preparsed) == HidpStatusSuccess)
            {
                for (int i = 0; i < bLen; i++)
                {
                    var cap = btnCaps[i];
                    ushort uMin = cap.UsageMin, uMax = cap.IsRange != 0 ? cap.UsageMax : cap.UsageMin;
                    if (cap.UsagePage == PageButton && uMin <= 1 && uMax >= 1)
                    {
                        layout.HasPhysicalButton = true;
                        layout.ButtonLinkCollection = cap.LinkCollection;
                    }
                    else if (cap.UsagePage == PageDigitizer && cap.LinkCollection > 0)
                    {
                        if (uMin <= UsageTipSwitch && uMax >= UsageTipSwitch) getSlot(cap.LinkCollection);
                        if (uMin <= UsageConfidence && uMax >= UsageConfidence) getSlot(cap.LinkCollection).HasConfidence = true;
                    }
                }
            }

            ushort vLen = caps.NumberInputValueCaps;
            if (vLen > 0)
            {
                var valCaps = new HidpValueCaps[vLen];
                if (HidP_GetValueCaps(HidpInput, valCaps, ref vLen, preparsed) == HidpStatusSuccess)
                {
                    for (int i = 0; i < vLen; i++)
                    {
                        var cap = valCaps[i];
                        if (cap.UsagePage == PageDigitizer && cap.UsageMin == UsageContactCount)
                            layout.CountLinkCollection = cap.LinkCollection;
                        else if (cap.UsagePage == PageGenericDesktop && cap.LinkCollection > 0)
                        {
                            ContactSlot slot;
                            if (slots.TryGetValue(cap.LinkCollection, out slot))
                            {
                                int span = Math.Max(1, cap.LogicalMax - cap.LogicalMin);
                                if (cap.UsageMin == UsageX) { slot.XMin = cap.LogicalMin; slot.XSpan = span; }
                                else if (cap.UsageMin == UsageY) { slot.YMin = cap.LogicalMin; slot.YSpan = span; }
                            }
                        }
                    }
                }
            }

            foreach (var slot in slots.Values) layout.Slots.Add(slot);
            uint scratchLen = Math.Max(16u, HidP_MaxUsageListLength(HidpInput, PageDigitizer, preparsed));
            layout.UsageScratch = new ushort[scratchLen];
            return layout;
        }

        public static bool HasPrecisionTouchpad()
        {
            uint count = 0;
            uint itemSize = (uint)Marshal.SizeOf(typeof(RawInputDeviceList));
            if (GetRawInputDeviceList(IntPtr.Zero, ref count, itemSize) == 0 && count > 0)
            {
                IntPtr list = Marshal.AllocHGlobal((int)(count * itemSize));
                try
                {
                    if (GetRawInputDeviceList(list, ref count, itemSize) != uint.MaxValue)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var item = (RawInputDeviceList)Marshal.PtrToStructure(IntPtr.Add(list, i * (int)itemSize), typeof(RawInputDeviceList));
                            if (item.dwType != 2) continue;
                            uint infoSize = 0;
                            GetRawInputDeviceInfo(item.hDevice, RidiDeviceInfo, IntPtr.Zero, ref infoSize);
                            if (infoSize < 24) continue;
                            IntPtr pInfo = Marshal.AllocHGlobal((int)infoSize);
                            try
                            {
                                Marshal.WriteInt32(pInfo, 0, (int)infoSize);
                                if (GetRawInputDeviceInfo(item.hDevice, RidiDeviceInfo, pInfo, ref infoSize) != uint.MaxValue)
                                {
                                    ushort page = (ushort)Marshal.ReadInt16(pInfo, 20);
                                    ushort usage = (ushort)Marshal.ReadInt16(pInfo, 22);
                                    if (page == PageDigitizer && usage == UsageTouchPad) return true;
                                }
                            }
                            finally { Marshal.FreeHGlobal(pInfo); }
                        }
                    }
                }
                finally { Marshal.FreeHGlobal(list); }
            }
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status"))
                {
                    object val = key == null ? null : key.GetValue("Enabled");
                    return val is int && (int)val != 0;
                }
            }
            catch (Exception) { return false; }
        }

        public static string DescribeThreeFingerTapConflict()
        {
            if (!HasPrecisionTouchpad()) return null;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad"))
                {
                    object raw = key == null ? null : key.GetValue("ThreeFingerTapEnabled");
                    int? value = raw == null ? (int?)null : Convert.ToInt32(raw);
                    return DescribeThreeFingerTapAction(value);
                }
            }
            catch (Exception) { return null; }
        }

        internal static string DescribeThreeFingerTapAction(int? threeFingerTapEnabled)
        {
            if (!threeFingerTapEnabled.HasValue) return "Windows Search";
            switch (threeFingerTapEnabled.Value)
            {
                case 0: return null;
                case 1: return "Windows Search";
                case 2: return "Notification Center";
                case 3: return "Play / Pause";
                case 4: return "Middle mouse button";
                case 65535: return "a custom Windows shortcut";
                default: return "another Windows gesture";
            }
        }

        public static void OpenWindowsTouchpadSettings()
        {
            WindowsDesktop.Open("ms-settings:devices-touchpad");
        }

        public static void TestSelf(List<string> report)
        {
            var d = new ThreeFingerTapDetector();
            Func<int, int, int, TouchContact> mk = (id, x, y) => new TouchContact { Id = (uint)id, X = x, Y = y, Tip = true, Confident = true };

            // 1. Staggered 3-finger tap -> triggers on lift
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000) }, 4000, 3000, false, 100)
                || d.ProcessFrame(new[] { mk(1, 1010, 1005), mk(2, 1500, 1020) }, 4000, 3000, false, 130)
                || d.ProcessFrame(new[] { mk(1, 1015, 1010), mk(2, 1510, 1025), mk(3, 2000, 1040) }, 4000, 3000, false, 160)
                || !d.ProcessFrame(null, 4000, 3000, false, 230))
                throw new InvalidOperationException("Three-finger tap failed to fire on valid tap.");

            // 2. Cooldown blocks double-trigger bounce within 380ms
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000), mk(2, 1500, 1000), mk(3, 2000, 1000) }, 4000, 3000, false, 300)
                || d.ProcessFrame(null, 4000, 3000, false, 360))
                throw new InvalidOperationException("Three-finger tap cooldown did not suppress immediate bounce.");

            // 3. 3-finger swipe (> 6.5% movement) -> ignored
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000), mk(2, 1500, 1000), mk(3, 2000, 1000) }, 4000, 3000, false, 1000)
                || d.ProcessFrame(new[] { mk(1, 1450, 1000), mk(2, 1950, 1000), mk(3, 2450, 1000) }, 4000, 3000, false, 1080)
                || d.ProcessFrame(null, 4000, 3000, false, 1140))
                throw new InvalidOperationException("Three-finger swipe falsely triggered tap.");

            // 4. 4-finger tap -> ignored
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000), mk(2, 1400, 1000), mk(3, 1800, 1000), mk(4, 2200, 1000) }, 4000, 3000, false, 2000)
                || d.ProcessFrame(null, 4000, 3000, false, 2070))
                throw new InvalidOperationException("Four-finger tap falsely triggered three-finger tap.");

            // 5. Physical click -> ignored
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000), mk(2, 1400, 1000), mk(3, 1800, 1000) }, 4000, 3000, true, 3000)
                || d.ProcessFrame(null, 4000, 3000, false, 3080))
                throw new InvalidOperationException("Physical three-finger click falsely triggered tap.");

            // 6. Long hold (> 340ms) -> ignored
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000), mk(2, 1400, 1000), mk(3, 1800, 1000) }, 4000, 3000, false, 4000)
                || d.ProcessFrame(null, 4000, 3000, false, 4420))
                throw new InvalidOperationException("Long three-finger hold falsely triggered tap.");

            // 7. Palm contact (Confident=false) -> ignored
            var palm = new TouchContact { Id = 3, X = 1800, Y = 1000, Tip = true, Confident = false };
            if (d.ProcessFrame(new[] { mk(1, 1000, 1000), mk(2, 1400, 1000), palm }, 4000, 3000, false, 5000)
                || d.ProcessFrame(null, 4000, 3000, false, 5070))
                throw new InvalidOperationException("Unconfident palm contact falsely triggered tap.");

            // 8. Registry conflict classification
            if (DescribeThreeFingerTapAction(0) != null
                || DescribeThreeFingerTapAction(null) != "Windows Search"
                || DescribeThreeFingerTapAction(1) != "Windows Search"
                || DescribeThreeFingerTapAction(2) != "Notification Center"
                || DescribeThreeFingerTapAction(3) != "Play / Pause"
                || DescribeThreeFingerTapAction(4) != "Middle mouse button"
                || DescribeThreeFingerTapAction(65535) != "a custom Windows shortcut")
                throw new InvalidOperationException("Windows 3-finger gesture conflict mapping failed.");

            report.Add("Three-finger touchpad tap recognizer, gesture rejection, palm filter, and conflict detection passed.");
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Stop();
            foreach (var layout in devices.Values)
            {
                if (layout.PreparsedData != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(layout.PreparsedData);
                    layout.PreparsedData = IntPtr.Zero;
                }
            }
            devices.Clear();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RawInputDevice
        {
            public ushort usUsagePage, usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RawInputHeader
        {
            public uint dwType, dwSize;
            public IntPtr hDevice, wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RawInputDeviceList
        {
            public IntPtr hDevice;
            public uint dwType;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HidpCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct HidpValueCaps
        {
            public ushort UsagePage;
            public byte ReportID, IsAlias;
            public ushort BitField, LinkCollection, LinkUsage, LinkUsagePage;
            public byte IsRange, IsStringRange, IsDesignatorRange, IsAbsolute, HasNull, Reserved;
            public ushort BitSize, ReportCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ushort[] Reserved2;
            public uint UnitsExp, Units;
            public int LogicalMin, LogicalMax, PhysicalMin, PhysicalMax;
            public ushort UsageMin, UsageMax, StringMin, StringMax, DesignatorMin, DesignatorMax, DataIndexMin, DataIndexMax;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint numDevices, uint cbSize);
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, [Out] byte[] pData, ref uint pcbSize, uint cbSizeHeader);
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetRawInputDeviceList(IntPtr list, ref uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint cmd, IntPtr data, ref uint size);
        [DllImport("hid.dll")]
        static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps caps);
        [DllImport("hid.dll")]
        static extern int HidP_GetValueCaps(int reportType, [Out] HidpValueCaps[] caps, ref ushort len, IntPtr preparsedData);
        [DllImport("hid.dll")]
        static extern int HidP_GetButtonCaps(int reportType, [Out] HidpValueCaps[] caps, ref ushort len, IntPtr preparsedData);
        [DllImport("hid.dll")]
        static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage,
            out uint usageValue, IntPtr preparsedData, byte[] report, uint reportLength);
        [DllImport("hid.dll")]
        static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
            [Out] ushort[] usageList, ref uint usageLength, IntPtr preparsedData, byte[] report, uint reportLength);
        [DllImport("hid.dll")]
        static extern uint HidP_MaxUsageListLength(int reportType, ushort usagePage, IntPtr preparsedData);
    }
}
