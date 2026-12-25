using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Starts the app at sign-in through Task Scheduler. The Run registry key and
    /// the Startup folder silently skip programs that require elevation, which
    /// this app does; a task with the highest run level starts it without a prompt.
    /// </summary>
    public static class AutostartService
    {
        public const string Argument = "--autostart";
        private const int TimeoutMs = 15_000;

        private static string Sid
        {
            get
            {
                using var identity = WindowsIdentity.GetCurrent();
                return identity.User?.Value ?? throw new InvalidOperationException("Could not determine current user SID.");
            }
        }

        private static string TaskName => $"GoodbyeDiscord_{Sid}";

        /// <summary>
        /// Makes the scheduled task match the setting. Re-registering on every
        /// launch keeps the path right after the app folder is moved.
        /// </summary>
        public static void Apply(bool enabled)
        {
            if (!enabled)
            {
                if (Run("/query", "/tn", TaskName).Code == 0)
                    RunOrThrow("/delete", "/tn", TaskName, "/f");
                return;
            }

            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown program path.");
            Directory.CreateDirectory(AppPaths.UserDataDirectory);
            var xmlPath = Path.Combine(AppPaths.UserDataDirectory, $"autostart-{Guid.NewGuid():N}.xml");
            File.WriteAllText(xmlPath, BuildXml(exe, Sid), Encoding.Unicode);
            try { RunOrThrow("/create", "/tn", TaskName, "/xml", xmlPath, "/f"); }
            finally
            {
                try { File.Delete(xmlPath); } catch { /* ignore */ }
            }
            Logger.Info($"[Autostart] Registered for {exe}");
        }

        public static string BuildXml(string exe, string sid)
        {
            var path = SecurityElement.Escape(exe) ?? throw new ArgumentException("Invalid executable path.", nameof(exe));
            var rawDir = Path.GetDirectoryName(exe) ?? AppPaths.AppBaseDirectory;
            var dir = SecurityElement.Escape(rawDir) ?? "";
            var escapedSid = SecurityElement.Escape(sid) ?? throw new ArgumentException("Invalid SID.", nameof(sid));
            return $"""
                <?xml version="1.0" encoding="UTF-16"?>
                <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                  <Triggers>
                    <LogonTrigger><Enabled>true</Enabled><UserId>{escapedSid}</UserId></LogonTrigger>
                  </Triggers>
                  <Principals>
                    <Principal id="Author">
                      <UserId>{escapedSid}</UserId>
                      <LogonType>InteractiveToken</LogonType>
                      <RunLevel>HighestAvailable</RunLevel>
                    </Principal>
                  </Principals>
                  <Settings>
                    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                    <Priority>5</Priority>
                  </Settings>
                  <Actions Context="Author">
                    <Exec><Command>"{path}"</Command><Arguments>{Argument}</Arguments><WorkingDirectory>{dir}</WorkingDirectory></Exec>
                  </Actions>
                </Task>
                """;
        }

        private static void RunOrThrow(params string[] args)
        {
            var (code, error) = Run(args);
            if (code != 0) throw new InvalidOperationException($"schtasks failed ({code}): {error}");
        }

        private static (int Code, string Error) Run(params string[] args)
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start schtasks.exe.");
            var errorTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(TimeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw new TimeoutException("schtasks.exe timed out.");
            }
            var error = errorTask.GetAwaiter().GetResult().Trim();
            return (p.ExitCode, error);
        }
    }
}
