using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace helvety.screentools.Services
{
    internal static class StartupLaunchService
    {
        internal const string StartupTaskId = "HelvetyScreenToolsStartup";
        internal const string StartupArgument = "--startup";
        internal const string RunValueName = "Helvety Screen Tools";

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupApprovedRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        /// <summary>Enabled blob for Explorer's StartupApproved value (status 0x02 + FILETIME zeros).</summary>
        private static readonly byte[] StartupApprovedEnabledBlob =
        [
            0x02, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
        ];

        /// <summary>Sign-in autostart is supported for packaged (StartupTask) and unpackaged (HKCU Run) builds.</summary>
        internal static bool IsSupported => true;

        internal static bool IsEffectivelyEnabled(StartupTaskState? state) =>
            state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

        internal static bool IsSilentStartupLaunch()
        {
            if (HasStartupCommandLineArgument())
            {
                return true;
            }

            try
            {
                var activatedArgs = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                return activatedArgs.Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.StartupTask;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Startup activation kind could not be read.", ex);
                return false;
            }
        }

        internal static bool HasStartupCommandLineArgument()
        {
            foreach (var argument in Environment.GetCommandLineArgs())
            {
                if (string.Equals(argument, StartupArgument, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Packaged startup must not stay armed when an enabled Run key already launches a different exe.
        /// Those two processes do not share package identity, so both would install a keyboard hook.
        /// </summary>
        internal static bool ShouldYieldStartupToForeignRunKey()
        {
            if (!AppIdentity.IsPackaged)
            {
                return false;
            }

            if (GetUnpackagedState() != StartupTaskState.Enabled)
            {
                return false;
            }

            var runExePath = TryParseRunCommandExePath(ReadRunCommand());
            var currentExePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(runExePath) || string.IsNullOrWhiteSpace(currentExePath))
            {
                return false;
            }

            try
            {
                var runFullPath = Path.GetFullPath(runExePath);
                var currentFullPath = Path.GetFullPath(currentExePath);
                return !string.Equals(runFullPath, currentFullPath, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                AppLog.Warn("Startup Run key path could not be compared.", ex);
                return false;
            }
        }

        internal static async Task<StartupTaskState?> GetStateAsync()
        {
            try
            {
                if (AppIdentity.IsPackaged)
                {
                    var task = await StartupTask.GetAsync(StartupTaskId);
                    return task.State;
                }

                return GetUnpackagedState();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Startup state read failed.", ex);
                return null;
            }
        }

        /// <summary>
        /// Asks Windows to enable startup. Returns the resulting <see cref="StartupTaskState"/> or null on failure.
        /// </summary>
        internal static async Task<StartupTaskState?> RequestEnableAsync()
        {
            try
            {
                if (AppIdentity.IsPackaged)
                {
                    var task = await StartupTask.GetAsync(StartupTaskId);
                    return await task.RequestEnableAsync();
                }

                return EnableUnpackaged() ? StartupTaskState.Enabled : null;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Startup enable failed.", ex);
                return null;
            }
        }

        internal static async Task DisableAsync()
        {
            try
            {
                if (AppIdentity.IsPackaged)
                {
                    var task = await StartupTask.GetAsync(StartupTaskId);
                    task.Disable();
                    return;
                }

                DisableUnpackaged();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Startup disable failed.", ex);
            }
        }

        private static StartupTaskState GetUnpackagedState()
        {
            var runCommand = ReadRunCommand();
            if (string.IsNullOrWhiteSpace(runCommand))
            {
                return StartupTaskState.Disabled;
            }

            return IsUnpackagedStartupApprovedByUser()
                ? StartupTaskState.Enabled
                : StartupTaskState.DisabledByUser;
        }

        private static bool IsUnpackagedStartupApprovedByUser()
        {
            using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: false);
            if (approvedKey?.GetValue(RunValueName) is not byte[] blob || blob.Length < 1)
            {
                return true;
            }

            return blob[0] switch
            {
                0x02 => true,
                0x06 => true,
                0x03 => false,
                0x04 => false,
                _ => true
            };
        }

        private static bool EnableUnpackaged()
        {
            var runCommand = BuildUnpackagedRunCommand();
            if (runCommand is null)
            {
                AppLog.Warn("Startup enable skipped: process path is missing.");
                return false;
            }

            using (var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true))
            {
                if (runKey is null)
                {
                    AppLog.Warn("Startup enable failed: Run key could not be opened.");
                    return false;
                }

                runKey.SetValue(RunValueName, runCommand, RegistryValueKind.String);
            }

            using (var approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedRunKeyPath, writable: true))
            {
                approvedKey?.SetValue(RunValueName, StartupApprovedEnabledBlob, RegistryValueKind.Binary);
            }

            AppLog.Info($"Unpackaged startup registered: {runCommand}");
            return true;
        }

        private static void DisableUnpackaged()
        {
            using (var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true))
            {
                runKey?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            using (var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunKeyPath, writable: true))
            {
                approvedKey?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }
        }

        private static string? ReadRunCommand()
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return runKey?.GetValue(RunValueName) as string;
        }

        private static string? TryParseRunCommandExePath(string? runCommand)
        {
            if (string.IsNullOrWhiteSpace(runCommand))
            {
                return null;
            }

            var trimmed = runCommand.Trim();
            if (trimmed[0] == '"')
            {
                var endQuote = trimmed.IndexOf('"', 1);
                return endQuote > 1 ? trimmed[1..endQuote] : null;
            }

            var separator = trimmed.IndexOf(' ');
            return separator < 0 ? trimmed : trimmed[..separator];
        }

        private static string? BuildUnpackagedRunCommand()
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return null;
            }

            return $"\"{exePath}\" {StartupArgument}";
        }
    }
}
