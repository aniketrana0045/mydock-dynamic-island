using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DockIsland
{
    static class IslandStartup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "MyDockDynamicIsland";
        const string Arguments = "--follow-dock";
        const int InteractiveToken = 3, CreateOrUpdate = 6, AboveNormalTaskPriority = 2;
        const int TaskNotFound = unchecked((int)0x80070002);
        static string LegacyCommand { get { return "\"" + Forms.Application.ExecutablePath + "\" " + Arguments; } }

        static string UserSid()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return identity.User.Value;
        }

        static string TaskName(string sid) { return "MyDock Dynamic Island Sign-in " + sid; }

        static dynamic Connect()
        {
            var service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            ((dynamic)service).Connect();
            return service;
        }

        static dynamic GetTask(dynamic folder, string name)
        {
            try { return folder.GetTask(name); }
            catch (COMException ex)
            {
                if (ex.ErrorCode == TaskNotFound) return null;
                throw;
            }
        }

        static bool IsIslandTask(dynamic task)
        {
            if (task == null || task.Definition.Actions.Count != 1) return false;
            dynamic action = task.Definition.Actions.Item(1);
            return action.Type == 0 && String.Equals((string)action.Path, Forms.Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)
                && String.Equals((string)action.Arguments, Arguments, StringComparison.Ordinal);
        }

        static bool HasLegacyEntry()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && String.Equals(key.GetValue(RunName) as string, LegacyCommand, StringComparison.OrdinalIgnoreCase);
        }

        static void RemoveLegacyEntry()
        {
            if (!HasLegacyEntry()) return;
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (key != null) key.DeleteValue(RunName, false);
        }

        public static bool StartsWithWindows()
        {
            if (HasLegacyEntry()) return true;
            try
            {
                dynamic task = GetTask(Connect().GetFolder(@"\"), TaskName(UserSid()));
                return IsIslandTask(task) && task.Enabled;
            }
            // A missing Task Scheduler entry, startup folder, or stale legacy
            // path simply means startup is disabled. It should not surface as
            // an error in the Island settings panel.
            catch (Exception) { return false; }
        }

        public static void MigrateLegacy()
        {
            if (HasLegacyEntry()) EnableFastStartup();
        }

        public static void SetStartup(bool enabled)
        {
            if (enabled)
            {
                try { EnableFastStartup(); }
                catch (Exception)
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                        key.SetValue(RunName, LegacyCommand);
                }
                return;
            }
            try
            {
                dynamic folder = Connect().GetFolder(@"\");
                string name = TaskName(UserSid());
                if (IsIslandTask(GetTask(folder, name))) folder.DeleteTask(name, 0);
            }
            catch (Exception)
            {
                if (!HasLegacyEntry()) throw;
            }
            finally { RemoveLegacyEntry(); }
        }

        static void EnableFastStartup()
        {
            dynamic service = Connect();
            string sid = UserSid();
            dynamic definition = service.NewTask(0);
            definition.RegistrationInfo.Description = "Start Dynamic Island at Windows sign-in.";
            definition.Principal.UserId = sid;
            definition.Principal.LogonType = InteractiveToken;
            definition.Principal.RunLevel = 0;
            definition.Settings.Enabled = true;
            definition.Settings.Priority = AboveNormalTaskPriority;
            definition.Settings.ExecutionTimeLimit = "PT0S";
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.MultipleInstances = 2;
            dynamic trigger = definition.Triggers.Create(9);
            trigger.UserId = sid;
            dynamic action = definition.Actions.Create(0);
            action.Path = Forms.Application.ExecutablePath;
            action.Arguments = Arguments;
            action.WorkingDirectory = Path.GetDirectoryName(Forms.Application.ExecutablePath);
            dynamic task = service.GetFolder(@"\").RegisterTaskDefinition(TaskName(sid), definition,
                CreateOrUpdate, sid, null, InteractiveToken, null);
            if (!IsIslandTask(task) || !(bool)task.Enabled || task.Definition.Settings.Priority != AboveNormalTaskPriority)
                throw new InvalidOperationException("Windows did not enable the Island sign-in task.");
            RemoveLegacyEntry();
        }
    }
}
