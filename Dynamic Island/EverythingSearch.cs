using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Media;

namespace DockIsland
{
    sealed class IslandSearchResult
    {
        public string Name { get; set; }
        public string Location { get; set; }
        public string Command { get; set; }
        public string KillTarget { get; set; }
        public AppEntry App;
        public bool Folder;
        public Task<ImageSource> Icon;
    }

    // Uses the local Everything 1.4.1+ QUERY2W interface.
    sealed class EverythingSearch : IDisposable
    {
        const int CopyDataMessage = 0x004A, QueryUnicode = 18, FullPath = 4, NameAscending = 1;
        const int MaxResults = 100, ListHeaderSize = 20, ItemSize = 8, MaxReplyBytes = 8 * 1024 * 1024;
        const uint MessageFilterAllow = 1;
        const int ErrorAccessDenied = 5;
        HwndSource receiver;
        TaskCompletionSource<List<IslandSearchResult>> pending;
        int replyId;
        uint serverProcess;
        public bool BlockedByElevation { get; private set; }

        public async Task<List<IslandSearchResult>> Query(string term)
        {
            BlockedByElevation = false;
            var server = FindWindow("EVERYTHING_TASKBAR_NOTIFICATION", null);
            if (server == IntPtr.Zero) server = FindWindow("EVERYTHING_TASKBAR_NOTIFICATION_(1.5a)", null);
            if (server == IntPtr.Zero) return null;

            if (receiver == null)
            {
                receiver = new HwndSource(new HwndSourceParameters("MyDock Everything Search") { WindowStyle = 0 });
                receiver.AddHook(ReceiveReply);
                try
                {
                    var filter = new ChangeFilterStruct { Size = Marshal.SizeOf(typeof(ChangeFilterStruct)) };
                    ChangeWindowMessageFilterEx(receiver.Handle, CopyDataMessage, MessageFilterAllow, ref filter);
                }
                catch (EntryPointNotFoundException) { }
            }
            var window = receiver.Handle;
            GetWindowThreadProcessId(server, out serverProcess);
            replyId = BitConverter.ToInt32(Guid.NewGuid().ToByteArray(), 0) & Int32.MaxValue;
            var payload = EncodeQuery(window, replyId, term);
            if (pending != null) pending.TrySetResult(null);
            var request = new TaskCompletionSource<List<IslandSearchResult>>();
            pending = request;
            try
            {
                int error = 0;
                if (!await Task.Run(() => SendQuery(server, window, payload, out error)))
                {
                    BlockedByElevation = error == ErrorAccessDenied;
                    return null;
                }
                var finished = await Task.WhenAny(request.Task, Task.Delay(1800));
                return finished == request.Task ? request.Task.Result : null;
            }
            finally
            {
                if (pending == request) pending = null;
            }
        }

        static byte[] EncodeQuery(IntPtr window, int id, string term)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(unchecked((uint)window.ToInt64()));
                writer.Write(id);
                writer.Write(0); // Default search flags.
                writer.Write(0); // Start at the first result.
                writer.Write(MaxResults);
                writer.Write(FullPath);
                writer.Write(NameAscending);
                writer.Write(Encoding.Unicode.GetBytes(term + "\0"));
                return stream.ToArray();
            }
        }

        static bool SendQuery(IntPtr server, IntPtr window, byte[] payload, out int error)
        {
            error = 0;
            var pinned = GCHandle.Alloc(payload, GCHandleType.Pinned);
            try
            {
                var data = new CopyData { Id = new IntPtr(QueryUnicode), Size = payload.Length, Buffer = pinned.AddrOfPinnedObject() };
                IntPtr accepted;
                if (SendMessageTimeout(server, CopyDataMessage, window, ref data, 2, 500, out accepted) == IntPtr.Zero)
                {
                    error = Marshal.GetLastWin32Error();
                    return false;
                }
                return accepted != IntPtr.Zero;
            }
            finally { pinned.Free(); }
        }

        IntPtr ReceiveReply(IntPtr window, int message, IntPtr sender, IntPtr parameter, ref bool handled)
        {
            if (message != CopyDataMessage || pending == null || parameter == IntPtr.Zero) return IntPtr.Zero;
            var data = (CopyData)Marshal.PtrToStructure(parameter, typeof(CopyData));
            if (data.Id != new IntPtr(replyId)) return IntPtr.Zero;
            if (sender != IntPtr.Zero)
            {
                uint process;
                GetWindowThreadProcessId(sender, out process);
                if (process != serverProcess) return IntPtr.Zero;
            }
            if (data.Buffer == IntPtr.Zero || data.Size < ListHeaderSize || data.Size > MaxReplyBytes) return IntPtr.Zero;
            var bytes = new byte[data.Size];
            Marshal.Copy(data.Buffer, bytes, 0, bytes.Length);
            var request = pending;
            var matches = DecodeReply(bytes);
            handled = true;
            // Complete after returning to Everything so it can finish sending the reply.
            receiver.Dispatcher.BeginInvoke(new Action(() => request.TrySetResult(matches)));
            return new IntPtr(1);
        }

        internal static List<IslandSearchResult> DecodeReply(byte[] bytes)
        {
            if (bytes.Length < ListHeaderSize) return null;
            int count = BitConverter.ToInt32(bytes, 4);
            if (count < 0 || count > MaxResults || (count > 0 && BitConverter.ToInt32(bytes, 12) != FullPath)) return null;
            int dataStart = ListHeaderSize + ItemSize * count;
            if (dataStart > bytes.Length) return null;
            var results = new List<IslandSearchResult>(count);
            for (int item = ListHeaderSize; item < dataStart; item += ItemSize)
            {
                int offset = BitConverter.ToInt32(bytes, item + 4);
                if (offset < dataStart || offset > bytes.Length - 6) return null;
                int length = BitConverter.ToInt32(bytes, offset);
                if (length < 1 || length > (bytes.Length - offset - 6) / 2) return null;
                int terminator = offset + 4 + length * 2;
                if (bytes[terminator] != 0 || bytes[terminator + 1] != 0) return null;
                string path = Encoding.Unicode.GetString(bytes, offset + 4, length * 2);
                bool absolute = path.StartsWith(@"\\", StringComparison.Ordinal)
                    || (path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\');
                if (!absolute || path.IndexOf('\0') >= 0) continue;
                string trimmed = path.TrimEnd('\\');
                string name = trimmed.Substring(trimmed.LastIndexOf('\\') + 1);
                results.Add(new IslandSearchResult {
                    Name = name, Location = path, Folder = (bytes[item] & 7) != 0
                });
            }
            return results;
        }

        public void Dispose()
        {
            if (pending != null) pending.TrySetResult(null);
            if (receiver != null) receiver.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CopyData
        {
            public IntPtr Id;
            public int Size;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ChangeFilterStruct
        {
            public int Size;
            public uint ExtStatus;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr sender, ref CopyData data,
            uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool ChangeWindowMessageFilterEx(IntPtr window, uint message, uint action, ref ChangeFilterStruct info);
    }
}
