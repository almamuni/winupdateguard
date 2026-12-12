using System;
using System.Diagnostics;
using System.ServiceProcess;
using Microsoft.Win32;

namespace WinUpdateGuard
{
    public static class UpdateEngine
    {
        private const string AppRegPath = @"SOFTWARE\WinUpdateGuard";
        private const string WuPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        private const string WuAuPolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU";
        private const string UxSettingsPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";

        // Note: Keep UsoSvc intact so Windows 11 Settings -> Windows Update page renders normally
        // without "Something went wrong". Disabling wuauserv + DoSvc + Policies + Pause-to-2099
        // + Scheduled Tasks + Click-Guard Shield locks updates system-wide from everywhere.
        private static readonly string[] TargetServices = new[] { "wuauserv", "DoSvc" };

        private static readonly string[] TargetTasks = new[]
        {
            @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan",
            @"\Microsoft\Windows\UpdateOrchestrator\Schedule Scan Static Task",
            @"\Microsoft\Windows\UpdateOrchestrator\Schedule Work",
            @"\Microsoft\Windows\UpdateOrchestrator\USO_UxBroker",
            @"\Microsoft\Windows\UpdateOrchestrator\Reboot_AC",
            @"\Microsoft\Windows\UpdateOrchestrator\Reboot_Battery",
            @"\Microsoft\Windows\UpdateOrchestrator\Report policies",
            @"\Microsoft\Windows\UpdateOrchestrator\UpdateModelTask",
            @"\Microsoft\Windows\WindowsUpdate\Scheduled Start",
            @"\Microsoft\Windows\WindowsUpdate\sih",
            @"\Microsoft\Windows\WindowsUpdate\sihboot"
        };

        private static readonly object SyncLock = new object();

        public static bool IsLocked
        {
            get
            {
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(AppRegPath))
                    {
                        if (key != null)
                        {
                            object val = key.GetValue("Locked");
                            if (val != null)
                                return Convert.ToInt32(val) == 1;
                        }
                    }
                }
                catch { }
                return true; // Default to LOCKED on first run
            }
            private set
            {
                try
                {
                    using (var key = Registry.LocalMachine.CreateSubKey(AppRegPath))
                    {
                        if (key != null)
                            key.SetValue("Locked", value ? 1 : 0, RegistryValueKind.DWord);
                    }
                }
                catch { }
            }
        }

        public static bool AutoRelockOnBoot
        {
            get
            {
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(AppRegPath))
                    {
                        if (key != null)
                        {
                            object val = key.GetValue("AutoRelockOnBoot");
                            if (val != null)
                                return Convert.ToInt32(val) == 1;
                        }
                    }
                }
                catch { }
                return true; // Default: re-lock after reboot
            }
            set
            {
                try
                {
                    using (var key = Registry.LocalMachine.CreateSubKey(AppRegPath))
                    {
                        if (key != null)
                            key.SetValue("AutoRelockOnBoot", value ? 1 : 0, RegistryValueKind.DWord);
                    }
                }
                catch { }
            }
        }

        public static void LockUpdates()
        {
            lock (SyncLock)
            {
                IsLocked = true;

                // 1. Apply strict Windows Update Group Policies (blocks updates & notifications)
                try
                {
                    using (var key = Registry.LocalMachine.CreateSubKey(WuPolicyPath))
                    {
                        if (key != null)
                        {
                            key.SetValue("DoNotConnectToWindowsUpdateInternetLocations", 1, RegistryValueKind.DWord);
                            // Ensure DisableWindowsUpdateAccess and bogus WUServer are NOT set so Settings doesn't show "Error encountered / Retry"
                            DeleteValueSafe(key, "DisableWindowsUpdateAccess");
                            DeleteValueSafe(key, "WUServer");
                            DeleteValueSafe(key, "WUStatusServer");
                            key.SetValue("UpdateNotificationLevel", 2, RegistryValueKind.DWord);
                            key.SetValue("ExcludeWUDriversInQualityUpdate", 1, RegistryValueKind.DWord);
                        }
                    }

                    using (var key = Registry.LocalMachine.CreateSubKey(WuAuPolicyPath))
                    {
                        if (key != null)
                        {
                            key.SetValue("NoAutoUpdate", 1, RegistryValueKind.DWord);
                            key.SetValue("AUOptions", 2, RegistryValueKind.DWord);
                            DeleteValueSafe(key, "UseWUServer");
                            key.SetValue("NoAutoRebootWithLoggedOnUsers", 1, RegistryValueKind.DWord);
                        }
                    }

                    using (var key = Registry.LocalMachine.CreateSubKey(UxSettingsPath))
                    {
                        if (key != null)
                        {
                            string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                            string farFuture = "2099-12-31T23:59:59Z";
                            key.SetValue("RestartNotificationsAllowed2", 0, RegistryValueKind.DWord);
                            key.SetValue("FlightSettingsMaxPauseDays", 30000, RegistryValueKind.DWord);
                            key.SetValue("PauseUpdatesStartTime", nowIso, RegistryValueKind.String);
                            key.SetValue("PauseUpdatesExpiryTime", farFuture, RegistryValueKind.String);
                            key.SetValue("PauseFeatureUpdatesStartTime", nowIso, RegistryValueKind.String);
                            key.SetValue("PauseFeatureUpdatesEndTime", farFuture, RegistryValueKind.String);
                            key.SetValue("PauseQualityUpdatesStartTime", nowIso, RegistryValueKind.String);
                            key.SetValue("PauseQualityUpdatesEndTime", farFuture, RegistryValueKind.String);
                        }
                    }
                }
                catch { }

                // 2. Ensure UsoSvc is not disabled (required by Windows 11 Settings UI to render the page)
                EnsureUsoSvcAvailable();

                // 3. Stop & Disable Windows Update service (wuauserv)
                foreach (string svcName in TargetServices)
                {
                    DisableAndStopService(svcName);
                }

                // 3. Disable Windows Update Scheduled Tasks
                foreach (string taskPath in TargetTasks)
                {
                    RunHidden("schtasks.exe", string.Format("/Change /TN \"{0}\" /Disable", taskPath));
                }
            }
        }

        public static void UnlockUpdates()
        {
            lock (SyncLock)
            {
                IsLocked = false;

                // 1. Remove blocking Windows Update Group Policies
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(WuPolicyPath, true))
                    {
                        if (key != null)
                        {
                            DeleteValueSafe(key, "DoNotConnectToWindowsUpdateInternetLocations");
                            DeleteValueSafe(key, "DisableWindowsUpdateAccess");
                            DeleteValueSafe(key, "UpdateNotificationLevel");
                            DeleteValueSafe(key, "ExcludeWUDriversInQualityUpdate");
                            DeleteValueSafe(key, "WUServer");
                            DeleteValueSafe(key, "WUStatusServer");
                        }
                    }

                    using (var key = Registry.LocalMachine.OpenSubKey(WuAuPolicyPath, true))
                    {
                        if (key != null)
                        {
                            DeleteValueSafe(key, "NoAutoUpdate");
                            DeleteValueSafe(key, "AUOptions");
                            DeleteValueSafe(key, "UseWUServer");
                            DeleteValueSafe(key, "NoAutoRebootWithLoggedOnUsers");
                        }
                    }

                    using (var key = Registry.LocalMachine.OpenSubKey(UxSettingsPath, true))
                    {
                        if (key != null)
                        {
                            key.SetValue("RestartNotificationsAllowed2", 1, RegistryValueKind.DWord);
                            DeleteValueSafe(key, "FlightSettingsMaxPauseDays");
                            DeleteValueSafe(key, "PauseUpdatesStartTime");
                            DeleteValueSafe(key, "PauseUpdatesExpiryTime");
                            DeleteValueSafe(key, "PauseFeatureUpdatesStartTime");
                            DeleteValueSafe(key, "PauseFeatureUpdatesEndTime");
                            DeleteValueSafe(key, "PauseQualityUpdatesStartTime");
                            DeleteValueSafe(key, "PauseQualityUpdatesEndTime");
                        }
                    }
                }
                catch { }

                // 2. Re-enable & start services so "Check for updates" works right away
                foreach (string svcName in TargetServices)
                {
                    EnableAndStartService(svcName);
                }

                // 3. Re-enable Windows Update Scheduled Tasks
                foreach (string taskPath in TargetTasks)
                {
                    RunHidden("schtasks.exe", string.Format("/Change /TN \"{0}\" /Enable", taskPath));
                }
            }
        }

        public static void EnforceWatchdog()
        {
            if (!IsLocked) return;

            lock (SyncLock)
            {
                if (!IsLocked) return;

                foreach (string svcName in TargetServices)
                {
                    bool needsFix = false;
                    try
                    {
                        using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + svcName))
                        {
                            if (key != null)
                            {
                                object startVal = key.GetValue("Start");
                                if (startVal != null && Convert.ToInt32(startVal) != 4)
                                    needsFix = true;
                            }
                        }

                        using (var sc = new ServiceController(svcName))
                        {
                            if (sc.Status != ServiceControllerStatus.Stopped &&
                                sc.Status != ServiceControllerStatus.StopPending)
                            {
                                needsFix = true;
                            }
                        }
                    }
                    catch { }

                    if (needsFix)
                    {
                        DisableAndStopService(svcName);
                    }
                }

                // Ensure critical policy values stay intact
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(WuPolicyPath))
                    {
                        if (key == null || Convert.ToInt32(key.GetValue("DoNotConnectToWindowsUpdateInternetLocations", 0)) != 1)
                        {
                            LockUpdates();
                        }
                    }
                }
                catch { }
            }
        }

        private static void EnsureUsoSvcAvailable()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\UsoSvc"))
                {
                    if (key != null && Convert.ToInt32(key.GetValue("Start", 3)) == 4)
                    {
                        EnableAndStartService("UsoSvc");
                    }
                }
            }
            catch { }
        }

        private static void DisableAndStopService(string serviceName)
        {
            try
            {
                RunHidden("sc.exe", string.Format("config \"{0}\" start= disabled", serviceName));
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName, true))
                {
                    if (key != null)
                        key.SetValue("Start", 4, RegistryValueKind.DWord);
                }
                using (var sc = new ServiceController(serviceName))
                {
                    if (sc.Status != ServiceControllerStatus.Stopped &&
                        sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(5));
                    }
                }
            }
            catch
            {
                RunHidden("net.exe", string.Format("stop \"{0}\" /y", serviceName));
            }
        }

        private static void EnableAndStartService(string serviceName)
        {
            try
            {
                RunHidden("sc.exe", string.Format("config \"{0}\" start= demand", serviceName));
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName, true))
                {
                    if (key != null)
                        key.SetValue("Start", 3, RegistryValueKind.DWord);
                }
                using (var sc = new ServiceController(serviceName))
                {
                    if (sc.Status == ServiceControllerStatus.Stopped)
                    {
                        sc.Start();
                        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(5));
                    }
                }
            }
            catch { }
        }

        private static void DeleteValueSafe(RegistryKey key, string valueName)
        {
            try
            {
                if (key.GetValue(valueName) != null)
                    key.DeleteValue(valueName, false);
            }
            catch { }
        }

        private static void RunHidden(string fileName, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null)
                        p.WaitForExit(4000);
                }
            }
            catch { }
        }
    }
}
