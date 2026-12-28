using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace DockIsland
{
    static class PortableDockLauncher
    {
        const string DockProgram = "Dock_64.original.exe";

        [STAThread]
        public static int Main(string[] args)
        {
            string folder = Application.StartupPath;
            string dock = Path.Combine(folder, DockProgram);
            string island = Path.Combine(folder, "Dynamic Island", "Dynamic Island.exe");
            try
            {
                StartProgram(dock, folder, String.Join(" ", args.Select(QuoteArgument)));
            }
            catch (Exception ex)
            {
                MessageBox.Show("MyDockFinder could not start.\n\n" + ex.GetBaseException().Message, "MyDockFinder",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            try
            {
                StartProgram(island, Path.GetDirectoryName(island), "--follow-dock");
            }
            catch (Exception ex)
            {
                MessageBox.Show("MyDockFinder started, but Dynamic Island could not start.\n\n" + ex.GetBaseException().Message,
                    "MyDockFinder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }
            return 0;
        }

        static void StartProgram(string executable, string folder, string arguments)
        {
            if (!File.Exists(executable)) throw new FileNotFoundException("Missing " + Path.GetFileName(executable) + ".");
            var start = new ProcessStartInfo(executable, arguments) { WorkingDirectory = folder, UseShellExecute = false };
            try { using (Process.Start(start)) { } }
            catch (Win32Exception ex)
            {
                const int elevationRequired = 740;
                if (ex.NativeErrorCode != elevationRequired) throw;
                start.UseShellExecute = true;
                using (Process.Start(start)) { }
            }
        }

        static string QuoteArgument(string argument)
        {
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\') { slashes++; continue; }
                if (character == '"') quoted.Append('\\', slashes + 1);
                quoted.Append('\\', slashes).Append(character);
                slashes = 0;
            }
            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
