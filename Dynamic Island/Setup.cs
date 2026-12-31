using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Dynamic Island Setup")]
[assembly: AssemblyProduct("Dynamic Island")]
[assembly: AssemblyDescription("Installer for MyDock Dynamic Island")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace DynamicIslandSetup
{
    static class Program
    {
        public const string AppName = "Dynamic Island";
        public const string ExeName = "Dynamic Island.exe";
        public const string UninstallExeName = "Uninstall.exe";
        public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MyDockDynamicIsland";
        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "MyDockDynamicIsland";

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool uninstall = false;
            bool silent = false;
            string customDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                if (a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) || a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase))
                    uninstall = true;
                else if (a.Equals("--silent", StringComparison.OrdinalIgnoreCase) || a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("/silent", StringComparison.OrdinalIgnoreCase))
                    silent = true;
                else if (a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase))
                    customDir = a.Substring(6).Trim('"');
            }

            if (uninstall)
            {
                if (silent)
                {
                    try
                    {
                        InstallerEngine.Uninstall(Path.GetDirectoryName(Application.ExecutablePath), null);
                        return 0;
                    }
                    catch { return 1; }
                }
                Application.Run(new UninstallForm());
                return 0;
            }

            if (silent)
            {
                try
                {
                    string dir = string.IsNullOrWhiteSpace(customDir) ? InstallerEngine.DefaultInstallDir : customDir;
                    InstallerEngine.Install(dir, true, true, false, false, null);
                    return 0;
                }
                catch { return 1; }
            }

            Application.Run(new SetupForm(customDir));
            return 0;
        }
    }

    static class InstallerEngine
    {
        public static string DefaultInstallDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs",
                    Program.AppName);
            }
        }

        public static string DesktopShortcutPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Program.AppName + ".lnk"); }
        }

        public static string StartMenuDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", Program.AppName); }
        }

        public static string StartMenuShortcutPath
        {
            get { return Path.Combine(StartMenuDir, Program.AppName + ".lnk"); }
        }

        public static string UninstallShortcutPath
        {
            get { return Path.Combine(StartMenuDir, "Uninstall " + Program.AppName + ".lnk"); }
        }

        public static void Install(
            string installDir,
            bool createDesktopShortcut,
            bool createStartMenuShortcut,
            bool enableStartup,
            bool launchAfter,
            Action<int, string> progress)
        {
            Action<int, string> report = (pct, msg) => { if (progress != null) progress(pct, msg); };

            report(5, "Checking running instances...");
            StopRunningIsland();

            report(15, "Creating installation directory...");
            Directory.CreateDirectory(installDir);

            string targetExe = Path.Combine(installDir, Program.ExeName);
            string uninstallExe = Path.Combine(installDir, Program.UninstallExeName);

            report(30, "Extracting Dynamic Island.exe...");
            ExtractEmbeddedExe(targetExe);

            report(55, "Installing uninstaller...");
            string selfPath = Application.ExecutablePath;
            if (!String.Equals(Path.GetFullPath(selfPath), Path.GetFullPath(uninstallExe), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(selfPath, uninstallExe, true);
            }

            if (createDesktopShortcut)
            {
                report(68, "Creating Desktop shortcut...");
                CreateShortcut(DesktopShortcutPath, targetExe, installDir, "MyDock Dynamic Island");
            }

            if (createStartMenuShortcut)
            {
                report(75, "Creating Start Menu shortcuts...");
                Directory.CreateDirectory(StartMenuDir);
                CreateShortcut(StartMenuShortcutPath, targetExe, installDir, "MyDock Dynamic Island");
                CreateShortcut(UninstallShortcutPath, uninstallExe, installDir, "Uninstall Dynamic Island", "--uninstall");
            }

            report(84, "Registering in Windows Apps & Features...");
            long sizeKb = new FileInfo(targetExe).Length / 1024;
            RegisterUninstallEntry(installDir, targetExe, uninstallExe, sizeKb);

            if (enableStartup)
            {
                report(92, "Configuring Start with Windows...");
                RunProcessWait(targetExe, "--enable-startup", installDir, 8000);
            }

            report(100, "Installation complete.");

            if (launchAfter)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = targetExe,
                    WorkingDirectory = installDir,
                    UseShellExecute = true
                });
            }
        }

        public static void Uninstall(string installDir, Action<int, string> progress)
        {
            Action<int, string> report = (pct, msg) => { if (progress != null) progress(pct, msg); };

            if (string.IsNullOrWhiteSpace(installDir))
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Program.UninstallKeyPath))
                {
                    if (key != null)
                        installDir = key.GetValue("InstallLocation") as string;
                }
            }

            report(15, "Stopping Dynamic Island...");
            StopRunningIsland();

            report(35, "Removing startup entries...");
            RemoveStartupEntries();

            report(55, "Removing shortcuts...");
            TryDeleteFile(DesktopShortcutPath);
            TryDeleteDirectory(StartMenuDir);

            report(75, "Removing registry entries...");
            Registry.CurrentUser.DeleteSubKeyTree(Program.UninstallKeyPath, false);

            report(90, "Removing application files...");
            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                TryDeleteFile(Path.Combine(installDir, Program.ExeName));
                ScheduleDirectoryCleanup(installDir);
            }

            report(100, "Uninstall complete.");
        }

        static void ExtractEmbeddedExe(string destinationPath)
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream("DynamicIsland.exe.gz"))
            {
                if (stream == null)
                    throw new InvalidOperationException("Embedded application payload not found.");

                using (var gz = new GZipStream(stream, CompressionMode.Decompress))
                using (var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    gz.CopyTo(fs);
                }
            }
        }

        static void StopRunningIsland()
        {
            foreach (var proc in Process.GetProcessesByName("Dynamic Island"))
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(1500))
                            proc.Kill();
                        proc.WaitForExit(2000);
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
            Thread.Sleep(200);
        }

        static void RegisterUninstallEntry(string installDir, string exePath, string uninstallExe, long sizeKb)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Program.UninstallKeyPath))
            {
                if (key == null) return;
                key.SetValue("DisplayName", Program.AppName);
                key.SetValue("DisplayVersion", "2.0.0");
                key.SetValue("Publisher", "MyDock Dynamic Island");
                key.SetValue("InstallLocation", installDir);
                key.SetValue("DisplayIcon", exePath + ",0");
                key.SetValue("UninstallString", "\"" + uninstallExe + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + uninstallExe + "\" --uninstall --silent");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)Math.Max(1, sizeKb), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        static void RemoveStartupEntries()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Program.RunKeyPath, true))
                {
                    if (key != null) key.DeleteValue(Program.RunValueName, false);
                }
            }
            catch { }

            try
            {
                string sid;
                using (var identity = WindowsIdentity.GetCurrent())
                    sid = identity.User.Value;
                string taskName = "MyDock Dynamic Island Sign-in " + sid;
                dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
                service.Connect();
                dynamic folder = service.GetFolder(@"\");
                folder.DeleteTask(taskName, 0);
            }
            catch { }
        }

        static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string description, string arguments = null)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDir;
            shortcut.Description = description;
            shortcut.IconLocation = targetPath + ",0";
            if (!string.IsNullOrEmpty(arguments))
                shortcut.Arguments = arguments;
            shortcut.Save();
            Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }

        static void RunProcessWait(string fileName, string arguments, string workingDir, int timeoutMs)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    WorkingDirectory = workingDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }))
                {
                    if (p != null) p.WaitForExit(timeoutMs);
                }
            }
            catch { }
        }

        static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        static void TryDeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }

        static void ScheduleDirectoryCleanup(string dir)
        {
            try
            {
                string cmd = "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + dir + "\"";
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = cmd,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                });
            }
            catch { }
        }
    }

    class SetupForm : Form
    {
        readonly TextBox txtDir;
        readonly CheckBox chkDesktop;
        readonly CheckBox chkStartMenu;
        readonly CheckBox chkStartup;
        readonly CheckBox chkLaunch;
        readonly Button btnBrowse;
        readonly Button btnInstall;
        readonly Button btnCancel;
        readonly ProgressBar progressBar;
        readonly Label lblStatus;
        bool isInstalling;
        bool isDone;

        public SetupForm(string initialDir)
        {
            Text = "Dynamic Island Setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(480, 380);
            BackColor = Color.FromArgb(16, 18, 24);
            ForeColor = Color.FromArgb(240, 242, 248);
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = 84,
                BackColor = Color.FromArgb(10, 11, 15)
            };
            header.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pillBrush = new SolidBrush(Color.Black))
                using (var borderPen = new Pen(Color.FromArgb(48, 54, 68), 1f))
                {
                    var pillRect = new Rectangle(24, 22, 132, 36);
                    using (var path = RoundedRect(pillRect, 18))
                    {
                        e.Graphics.FillPath(pillBrush, path);
                        e.Graphics.DrawPath(borderPen, path);
                    }
                }
                using (var dotBrush = new SolidBrush(Color.FromArgb(64, 200, 120)))
                    e.Graphics.FillEllipse(dotBrush, 40, 35, 10, 10);
                using (var barBrush = new SolidBrush(Color.FromArgb(235, 240, 250)))
                {
                    e.Graphics.FillRectangle(barBrush, 124, 34, 3, 12);
                    e.Graphics.FillRectangle(barBrush, 130, 30, 3, 20);
                    e.Graphics.FillRectangle(barBrush, 136, 35, 3, 10);
                }
            };

            var lblTitle = new Label
            {
                Text = "Dynamic Island",
                Font = new Font("Segoe UI Semibold", 15f),
                ForeColor = Color.White,
                Location = new Point(172, 18),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            var lblSub = new Label
            {
                Text = "Version 2.0.0  •  Windows Desktop Companion",
                Font = new Font("Segoe UI", 9f),
                ForeColor = Color.FromArgb(150, 158, 175),
                Location = new Point(174, 46),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            header.Controls.Add(lblTitle);
            header.Controls.Add(lblSub);
            Controls.Add(header);

            var lblDir = new Label
            {
                Text = "Install location",
                ForeColor = Color.FromArgb(185, 192, 208),
                Location = new Point(24, 102),
                AutoSize = true
            };
            Controls.Add(lblDir);

            txtDir = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(initialDir) ? InstallerEngine.DefaultInstallDir : initialDir,
                Location = new Point(24, 124),
                Size = new Size(344, 26),
                BackColor = Color.FromArgb(26, 29, 38),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            Controls.Add(txtDir);

            btnBrowse = new Button
            {
                Text = "Browse...",
                Location = new Point(376, 123),
                Size = new Size(80, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 49),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnBrowse.FlatAppearance.BorderColor = Color.FromArgb(58, 64, 80);
            btnBrowse.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = txtDir.Text;
                    dlg.Description = "Choose installation folder for Dynamic Island";
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                        txtDir.Text = Path.Combine(dlg.SelectedPath, Program.AppName);
                }
            };
            Controls.Add(btnBrowse);

            chkDesktop = MakeCheck("Create Desktop shortcut", 168, true);
            chkStartMenu = MakeCheck("Create Start Menu shortcuts", 196, true);
            chkStartup = MakeCheck("Start with Windows automatically", 224, true);
            chkLaunch = MakeCheck("Launch Dynamic Island after installation", 252, true);
            Controls.AddRange(new Control[] { chkDesktop, chkStartMenu, chkStartup, chkLaunch });

            lblStatus = new Label
            {
                Text = "Ready to install.",
                ForeColor = Color.FromArgb(150, 158, 175),
                Location = new Point(24, 292),
                Size = new Size(432, 20)
            };
            Controls.Add(lblStatus);

            progressBar = new ProgressBar
            {
                Location = new Point(24, 314),
                Size = new Size(432, 10),
                Minimum = 0,
                Maximum = 100,
                Style = ProgressBarStyle.Continuous
            };
            Controls.Add(progressBar);

            btnInstall = new Button
            {
                Text = "Install",
                Location = new Point(272, 336),
                Size = new Size(92, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 125, 246),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9.5f),
                Cursor = Cursors.Hand
            };
            btnInstall.FlatAppearance.BorderSize = 0;
            btnInstall.Click += OnInstallClick;
            Controls.Add(btnInstall);

            btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(372, 336),
                Size = new Size(84, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 49),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(58, 64, 80);
            btnCancel.Click += (s, e) => Close();
            Controls.Add(btnCancel);

            AcceptButton = btnInstall;
        }

        CheckBox MakeCheck(string text, int y, bool isChecked)
        {
            return new CheckBox
            {
                Text = text,
                Checked = isChecked,
                Location = new Point(24, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(228, 232, 240)
            };
        }

        async void OnInstallClick(object sender, EventArgs e)
        {
            if (isDone)
            {
                Close();
                return;
            }
            if (isInstalling) return;

            string dir = txtDir.Text.Trim();
            if (string.IsNullOrWhiteSpace(dir))
            {
                MessageBox.Show(this, "Please choose an installation folder.", "Dynamic Island Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            isInstalling = true;
            SetControlsEnabled(false);

            bool desktop = chkDesktop.Checked;
            bool startMenu = chkStartMenu.Checked;
            bool startup = chkStartup.Checked;
            bool launch = chkLaunch.Checked;

            try
            {
                await Task.Run(() => InstallerEngine.Install(dir, desktop, startMenu, startup, launch, (pct, msg) =>
                {
                    if (!IsDisposed)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            progressBar.Value = Math.Min(100, Math.Max(0, pct));
                            lblStatus.Text = msg;
                        }));
                    }
                }));

                isDone = true;
                lblStatus.ForeColor = Color.FromArgb(90, 215, 140);
                btnInstall.Text = "Finish";
                btnInstall.Enabled = true;
                btnCancel.Enabled = false;
            }
            catch (Exception ex)
            {
                isInstalling = false;
                SetControlsEnabled(true);
                lblStatus.ForeColor = Color.FromArgb(245, 100, 100);
                lblStatus.Text = "Installation failed.";
                MessageBox.Show(this, "Installation failed:\n" + ex.Message, "Dynamic Island Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        void SetControlsEnabled(bool enabled)
        {
            txtDir.Enabled = enabled;
            btnBrowse.Enabled = enabled;
            chkDesktop.Enabled = enabled;
            chkStartMenu.Enabled = enabled;
            chkStartup.Enabled = enabled;
            chkLaunch.Enabled = enabled;
            btnInstall.Enabled = enabled;
            btnCancel.Enabled = enabled;
        }

        static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    class UninstallForm : Form
    {
        readonly Label lblStatus;
        readonly ProgressBar progressBar;
        readonly Button btnUninstall;
        readonly Button btnCancel;
        bool isDone;

        public UninstallForm()
        {
            Text = "Uninstall Dynamic Island";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(420, 185);
            BackColor = Color.FromArgb(16, 18, 24);
            ForeColor = Color.FromArgb(240, 242, 248);
            Font = new Font("Segoe UI", 9.5f);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var lblTitle = new Label
            {
                Text = "Uninstall Dynamic Island?",
                Font = new Font("Segoe UI Semibold", 12.5f),
                ForeColor = Color.White,
                Location = new Point(22, 20),
                AutoSize = true
            };
            Controls.Add(lblTitle);

            lblStatus = new Label
            {
                Text = "This will remove Dynamic Island, its shortcuts, and startup entry.",
                ForeColor = Color.FromArgb(170, 178, 195),
                Location = new Point(22, 54),
                Size = new Size(376, 36)
            };
            Controls.Add(lblStatus);

            progressBar = new ProgressBar
            {
                Location = new Point(22, 102),
                Size = new Size(376, 10),
                Minimum = 0,
                Maximum = 100
            };
            Controls.Add(progressBar);

            btnUninstall = new Button
            {
                Text = "Uninstall",
                Location = new Point(214, 132),
                Size = new Size(92, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(215, 65, 65),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9.5f),
                Cursor = Cursors.Hand
            };
            btnUninstall.FlatAppearance.BorderSize = 0;
            btnUninstall.Click += OnUninstallClick;
            Controls.Add(btnUninstall);

            btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(314, 132),
                Size = new Size(84, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 49),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(58, 64, 80);
            btnCancel.Click += (s, e) => Close();
            Controls.Add(btnCancel);
        }

        async void OnUninstallClick(object sender, EventArgs e)
        {
            if (isDone)
            {
                Close();
                return;
            }

            btnUninstall.Enabled = false;
            btnCancel.Enabled = false;
            string dir = Path.GetDirectoryName(Application.ExecutablePath);

            try
            {
                await Task.Run(() => InstallerEngine.Uninstall(dir, (pct, msg) =>
                {
                    if (!IsDisposed)
                    {
                        BeginInvoke((Action)(() =>
                        {
                            progressBar.Value = Math.Min(100, Math.Max(0, pct));
                            lblStatus.Text = msg;
                        }));
                    }
                }));

                isDone = true;
                lblStatus.ForeColor = Color.FromArgb(90, 215, 140);
                btnUninstall.BackColor = Color.FromArgb(46, 125, 246);
                btnUninstall.Text = "Close";
                btnUninstall.Enabled = true;
            }
            catch (Exception ex)
            {
                btnUninstall.Enabled = true;
                btnCancel.Enabled = true;
                MessageBox.Show(this, "Uninstall failed:\n" + ex.Message, "Uninstall Dynamic Island", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
