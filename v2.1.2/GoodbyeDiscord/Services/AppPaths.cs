using System;
using System.IO;
using System.Security.Principal;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Central provider for per-user data paths.
    /// Storing settings/cache under %LOCALAPPDATA% prevents one user from
    /// reading or sabotaging another user's configuration on shared installs,
    /// and avoids permission issues writing under Program Files.
    /// </summary>
    public static class AppPaths
    {
        public const string AppFolderName = "GoodbyeDiscord";

        private static readonly Lazy<string> _userDataDir = new(InitializeUserDataDir);

        /// <summary>Per-user data directory (created on first access).</summary>
        public static string UserDataDirectory => _userDataDir.Value;

        public static string SettingsFilePath => Path.Combine(UserDataDirectory, "settings.json");
        public static string TargetListPath => Path.Combine(UserDataDirectory, "target_sites.txt");

        /// <summary>Read-only directory shipped with the app (essentials/goodbyedpi/etc.).</summary>
        public static string AppBaseDirectory => AppDomain.CurrentDomain.BaseDirectory;

        internal static bool AllowDataDirOverride()
        {
#if DEBUG
            return true;
#else
            // Never allow an unprivileged environment variable to redirect data/logs
            // when running with elevated Administrator privileges.
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return !new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
#endif
        }

        private static string InitializeUserDataDir()
        {
            if (AllowDataDirOverride())
            {
                var overrideDir = Environment.GetEnvironmentVariable("GOODBYEDISCORD_DATA");
                if (!string.IsNullOrWhiteSpace(overrideDir) && Path.IsPathFullyQualified(overrideDir))
                {
                    Directory.CreateDirectory(overrideDir);
                    return overrideDir;
                }
            }

            string baseDir;
            try
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(baseDir))
                    baseDir = AppContext.BaseDirectory;
            }
            catch
            {
                baseDir = AppContext.BaseDirectory;
            }

            var dir = Path.Combine(baseDir, AppFolderName);
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not create user data directory '{dir}'.", ex);
            }
            return dir;
        }
    }
}
