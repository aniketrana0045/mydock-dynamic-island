using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DockIsland
{
    sealed class BluetoothAccessory
    {
        public string Id, Name, Address;
        public int? Battery;
        public bool Earbuds
        {
            get
            {
                var name = Name ?? "";
                return new[] { "airpod", "earbud", "ear bud", "buds", "beats fit", "beats studio", "powerbeats" }
                    .Any(part => name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
            }
        }
    }

    sealed class BluetoothConnectionChange
    {
        public readonly BluetoothAccessory Device;
        public readonly bool Connected;

        public BluetoothConnectionChange(BluetoothAccessory device, bool connected)
        {
            Device = device;
            Connected = connected;
        }
    }

    sealed class BluetoothConnections
    {
        Dictionary<string, BluetoothAccessory> previouslyConnected;

        public List<BluetoothConnectionChange> Update(IEnumerable<BluetoothAccessory> devices)
        {
            var snapshot = devices.GroupBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.OrderByDescending(device => device.Battery.HasValue).First(),
                    StringComparer.OrdinalIgnoreCase);
            var changes = new List<BluetoothConnectionChange>();
            if (previouslyConnected != null)
            {
                changes.AddRange(previouslyConnected.Values.Where(device => !snapshot.ContainsKey(device.Id))
                    .Select(device => new BluetoothConnectionChange(device, false)));
                changes.AddRange(snapshot.Values.Where(device => !previouslyConnected.ContainsKey(device.Id))
                    .Select(device => new BluetoothConnectionChange(device, true)));
            }
            previouslyConnected = snapshot;
            return changes;
        }

        public void Reset() { previouslyConnected = null; }
    }

    sealed class BluetoothDevices : IDisposable
    {
        const string Enumeration = "Windows.Devices.Enumeration.";
        const string ConnectedSelector = "System.Devices.Aep.IsConnected:=System.StructuredQueryType.Boolean#True AND "
            + "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" OR "
            + "System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\")";
        const string AddressProperty = "System.Devices.Aep.DeviceAddress";
        const string ContainerProperty = "System.Devices.Aep.ContainerId";
        const string BatteryProperty = "System.Devices.BatteryLife";
        const string DriverBatteryProperty = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
        static readonly string[] RequestedProperties = { AddressProperty, ContainerProperty, BatteryProperty, DriverBatteryProperty };
        static readonly Guid BatteryPropertySet = new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5");
        readonly Dictionary<string, BluetoothAccessory> endpoints = new Dictionary<string, BluetoothAccessory>();
        readonly List<Tuple<EventInfo, object>> subscriptions = new List<Tuple<EventInfo, object>>();
        object watcher;
        Type watcherType, deviceType, updateType;
        public bool WatcherStarted { get { return watcher != null; } }
        public string WatcherError { get; private set; }

        public BluetoothDevices()
        {
            try
            {
                deviceType = MediaSessions.RuntimeType(Enumeration + "DeviceInformation");
                updateType = MediaSessions.RuntimeType(Enumeration + "DeviceInformationUpdate");
                watcherType = MediaSessions.RuntimeType(Enumeration + "DeviceWatcher");
                var kindType = MediaSessions.RuntimeType(Enumeration + "DeviceInformationKind");
                var create = deviceType.GetMethod("CreateWatcher", new[] { typeof(string), typeof(IEnumerable<string>), kindType });
                watcher = create.Invoke(null, new object[] { ConnectedSelector, RequestedProperties, Enum.Parse(kindType, "AssociationEndpoint") });
                Subscribe("Added", AddDevice);
                Subscribe("Updated", UpdateDevice);
                Subscribe("Removed", RemoveDevice);
                watcherType.GetMethod("Start").Invoke(watcher, null);
            }
            catch (Exception ex) { WatcherError = ex.GetBaseException().Message; Dispose(); }
        }

        void Subscribe(string name, Action<object> onEvent)
        {
            var evt = watcherType.GetEvent(name);
            var parameters = evt.EventHandlerType.GetMethod("Invoke").GetParameters()
                .Select(info => Expression.Parameter(info.ParameterType)).ToArray();
            Action<object> callbackAction = args => { try { onEvent(args); } catch (Exception ex) { WatcherError = ex.GetBaseException().Message; } };
            var callback = Expression.Lambda(evt.EventHandlerType,
                Expression.Invoke(Expression.Constant(callbackAction), Expression.Convert(parameters[1], typeof(object))), parameters).Compile();
            var token = evt.GetAddMethod().Invoke(watcher, new object[] { callback });
            subscriptions.Add(Tuple.Create(evt, token ?? callback));
        }

        void AddDevice(object device)
        {
            var bag = (IReadOnlyDictionary<string, object>)deviceType.GetProperty("Properties").GetValue(device);
            var rawId = (string)deviceType.GetProperty("Id").GetValue(device);
            var address = NormalizeAddress(Property(bag, AddressProperty) as string)
                ?? NormalizeAddress(rawId.Split('-').LastOrDefault());
            var container = Property(bag, ContainerProperty);
            var name = (string)deviceType.GetProperty("Name").GetValue(device);
            lock (endpoints)
                endpoints[rawId] = new BluetoothAccessory {
                    Id = address ?? (container is Guid && (Guid)container != Guid.Empty ? container.ToString() : rawId),
                    Name = String.IsNullOrWhiteSpace(name) ? "Bluetooth device" : name,
                    Address = address,
                    Battery = ReadBattery(bag)
                };
        }

        void UpdateDevice(object update)
        {
            var id = (string)updateType.GetProperty("Id").GetValue(update);
            var bag = (IReadOnlyDictionary<string, object>)updateType.GetProperty("Properties").GetValue(update);
            int? battery = ReadBattery(bag);
            var address = NormalizeAddress(Property(bag, AddressProperty) as string);
            lock (endpoints)
            {
                BluetoothAccessory device;
                if ((battery.HasValue || address != null) && endpoints.TryGetValue(id, out device))
                {
                    string resolvedAddress = address ?? device.Address;
                    endpoints[id] = new BluetoothAccessory {
                        Id = resolvedAddress ?? device.Id,
                        Name = device.Name,
                        Address = resolvedAddress,
                        Battery = battery ?? device.Battery
                    };
                }
            }
        }

        void RemoveDevice(object update)
        {
            var id = (string)updateType.GetProperty("Id").GetValue(update);
            lock (endpoints) endpoints.Remove(id);
        }

        public Task<List<BluetoothAccessory>> ReadAsync()
        {
            List<BluetoothAccessory> snapshot;
            lock (endpoints)
                snapshot = endpoints.Values.Select(device => new BluetoothAccessory {
                    Id = device.Id, Name = device.Name, Address = device.Address, Battery = device.Battery
                }).ToList();
            return Task.Run(() => {
                ReadClassicConnections(snapshot);
                ReadDriverBatteries(snapshot);
                return snapshot;
            });
        }

        public void Dispose()
        {
            if (watcher == null) return;
            foreach (var subscription in subscriptions)
            {
                try { subscription.Item1.GetRemoveMethod().Invoke(watcher, new[] { subscription.Item2 }); }
                catch (Exception) { }
            }
            subscriptions.Clear();
            try { watcherType.GetMethod("Stop").Invoke(watcher, null); }
            catch (TargetInvocationException) { }
            watcher = null;
        }

        static int? ReadBattery(IReadOnlyDictionary<string, object> bag)
        {
            return BatteryPercent(Property(bag, BatteryProperty)) ?? BatteryPercent(Property(bag, DriverBatteryProperty));
        }

        static void ReadClassicConnections(List<BluetoothAccessory> connected)
        {
            var search = new DeviceSearch { Size = Marshal.SizeOf(typeof(DeviceSearch)), Connected = 1 };
            var device = new ClassicDevice { Size = Marshal.SizeOf(typeof(ClassicDevice)) };
            IntPtr enumeration = BluetoothFindFirstDevice(ref search, ref device);
            if (enumeration == IntPtr.Zero) return;
            try
            {
                do
                {
                    if (device.Connected == 0) continue;
                    string address = device.Address.ToString("X12", CultureInfo.InvariantCulture);
                    if (connected.Any(candidate => String.Equals(candidate.Address, address, StringComparison.OrdinalIgnoreCase))) continue;
                    connected.Add(new BluetoothAccessory {
                        Id = address, Address = address,
                        Name = String.IsNullOrWhiteSpace(device.Name) ? "Bluetooth device" : device.Name
                    });
                }
                while (BluetoothFindNextDevice(enumeration, ref device));
            }
            finally { BluetoothFindDeviceClose(enumeration); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DeviceSearch
        {
            public int Size, Authenticated, Remembered, Unknown, Connected, Inquire;
            public byte Timeout;
            public IntPtr Radio;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SystemTime
        {
            public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ClassicDevice
        {
            public int Size;
            public ulong Address;
            public int DeviceClass, Connected, Remembered, Authenticated;
            public SystemTime LastSeen, LastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        }

        [DllImport("bthprops.cpl", ExactSpelling = true)]
        static extern IntPtr BluetoothFindFirstDevice(ref DeviceSearch search, ref ClassicDevice device);
        [DllImport("bthprops.cpl", ExactSpelling = true)]
        static extern bool BluetoothFindNextDevice(IntPtr search, ref ClassicDevice device);
        [DllImport("bthprops.cpl", ExactSpelling = true)]
        static extern bool BluetoothFindDeviceClose(IntPtr search);

        static object Property(IReadOnlyDictionary<string, object> bag, string key)
        {
            object value;
            return bag.TryGetValue(key, out value) ? value : null;
        }

        internal static int? BatteryPercent(object value)
        {
            int level;
            if (value == null || !Int32.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out level)
                || level < 0 || level > 100) return null;
            return level;
        }

        internal static string NormalizeAddress(string value)
        {
            if (String.IsNullOrEmpty(value)) return null;
            var address = value.Replace(":", "").Replace("-", "");
            return address.Length == 12 && address.All(Uri.IsHexDigit) ? address : null;
        }

        static void ReadDriverBatteries(List<BluetoothAccessory> connected)
        {
            var missing = connected.Where(device => device.Address != null && !device.Battery.HasValue).ToList();
            if (missing.Count == 0) return;
            foreach (var enumerator in new[] { "BTHENUM", "BTHLE", "BTHHFENUM" })
            {
                uint length;
                const uint presentEnumerator = 0x101;
                if (CM_Get_Device_ID_List_SizeW(out length, enumerator, presentEnumerator) != 0 || length < 2) continue;
                var ids = new char[length];
                if (CM_Get_Device_ID_ListW(enumerator, ids, length, presentEnumerator) != 0) continue;
                foreach (var id in new string(ids).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var matches = missing.Where(device => !device.Battery.HasValue && ContainsAddress(id, device.Address)).ToList();
                    if (matches.Count == 0) continue;
                    uint node;
                    if (CM_Locate_DevNodeW(out node, id, 0) != 0) continue;
                    var key = new DevPropertyKey { Format = BatteryPropertySet, Id = 2 };
                    uint type, size = 1;
                    var bytes = new byte[1];
                    if (CM_Get_DevNode_PropertyW(node, ref key, out type, bytes, ref size, 0) == 0
                        && type == 3 && size == 1 && bytes[0] <= 100)
                        foreach (var device in matches) device.Battery = bytes[0];
                }
            }
        }

        static bool ContainsAddress(string id, string address)
        {
            int position = id.IndexOf(address, StringComparison.OrdinalIgnoreCase);
            if (position < 0) return false;
            int end = position + address.Length;
            return (position == 0 || !Uri.IsHexDigit(id[position - 1])) && (end == id.Length || !Uri.IsHexDigit(id[end]));
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DevPropertyKey { public Guid Format; public uint Id; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint CM_Get_DevNode_PropertyW(uint node, ref DevPropertyKey key, out uint type, [Out] byte[] buffer, ref uint size, uint flags);
    }
}
