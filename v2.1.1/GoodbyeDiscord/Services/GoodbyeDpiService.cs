using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    /// <summary>Owns the goodbyedpi.exe child process inside a Windows Job Object.</summary>
    public sealed class GoodbyeDpiService : IDisposable
    {
        // AdGuard's public ad-blocking resolver on its alternate port, which
        // providers that hijack port 53 do not intercept.
        private const string AdBlockV4 = "94.140.14.14";
        private const string AdBlockV6 = "2a10:50c0::ad1:ff";
        private const string AdBlockPort = "5353";

        // GoodbyeDPI exits within a few milliseconds when the driver or an
        // argument is bad; polling quickly catches fast failures without
        // adding unnecessary startup latency.
        private const int StartupProbeMs = 750;
        private const int StartupPollSliceMs = 50;

        private readonly object _lock = new();
        private Process? _process;
        private JobObject? _job;

        private static string ExePath => Path.Combine(
            AppPaths.AppBaseDirectory, "essentials", "goodbyedpi",
            Environment.Is64BitOperatingSystem ? "x86_64" : "x86", "goodbyedpi.exe");

        /// <summary>
        /// Raised on a pool thread when the process dies without Stop() being called.
        /// </summary>
        public event EventHandler<GoodbyeDpiExitedEventArgs>? UnexpectedExit;

        /// <summary>
        /// Starts GoodbyeDPI with structured ArgumentList and blocks briefly until it
        /// proves to stay alive. Call from a background thread.
        /// </summary>
        public void Start(IReadOnlyList<string> arguments)
        {
            lock (_lock)
            {
                StopLocked();
                KillOrphans();

                var exe = ExePath;
                var archDir = Path.GetDirectoryName(exe)!;
                if (!File.Exists(exe))
                    throw new FileNotFoundException($"GoodbyeDPI not found: {exe}", exe);

                // Strict fail-closed verification of every file in the arch directory
                // (prevents tampered binaries, deleted hashes.txt, symlinks, and DLL hijacking).
                if (!BinaryIntegrityService.VerifyDirectory(archDir))
                    throw new InvalidOperationException("GoodbyeDPI binary integrity check failed.");

                Logger.Info($"Starting GoodbyeDPI: {InputValidator.SanitizeForLog(string.Join(' ', arguments))}");

                var output = new StringBuilder();
                var startInfo = new ProcessStartInfo(exe)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WorkingDirectory = archDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var arg in arguments)
                    startInfo.ArgumentList.Add(arg);

                var proc = new Process { StartInfo = startInfo };

                void OnLine(object _, DataReceivedEventArgs e)
                {
                    if (string.IsNullOrWhiteSpace(e.Data)) return;
                    Logger.Debug("[gdpi] " + e.Data);
                    lock (output)
                    {
                        if (output.Length < 4000) output.AppendLine(e.Data);
                    }
                }
                proc.OutputDataReceived += OnLine;
                proc.ErrorDataReceived += OnLine;

                var job = new JobObject();
                try
                {
                    proc.Start();
                    // Immediately bind to Job Object so child dies if parent crashes.
                    job.AssignProcess(proc);
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    var waited = 0;
                    var exitedEarly = false;
                    while (waited < StartupProbeMs)
                    {
                        if (proc.WaitForExit(StartupPollSliceMs))
                        {
                            exitedEarly = true;
                            break;
                        }
                        waited += StartupPollSliceMs;
                    }

                    if (exitedEarly)
                    {
                        proc.WaitForExit(); // drain redirected output
                        var code = proc.ExitCode;
                        proc.Dispose();
                        job.Dispose();
                        string reason;
                        lock (output)
                        {
                            var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            reason = lines.FirstOrDefault(l =>
                                l.Contains("error", StringComparison.OrdinalIgnoreCase)
                                || l.Contains("fail", StringComparison.OrdinalIgnoreCase)
                                || l.Contains("denied", StringComparison.OrdinalIgnoreCase)
                                || l.Contains("unable", StringComparison.OrdinalIgnoreCase))
                                ?? (lines.Length > 0 ? lines[^1] : "");
                        }
                        throw new InvalidOperationException($"GoodbyeDPI exited immediately (code {code}). {reason}".Trim());
                    }

                    _job = job;
                    _process = proc;
                    proc.Exited += OnProcessExited;
                    proc.EnableRaisingEvents = true;
                }
                catch
                {
                    if (!ReferenceEquals(_process, proc))
                    {
                        proc.Dispose();
                        job.Dispose();
                    }
                    throw;
                }
            }
            FlushDns();
        }

        public void Stop()
        {
            lock (_lock) StopLocked();
            FlushDns();
        }

        private void StopLocked()
        {
            var proc = _process;
            var job = _job;
            _process = null;
            _job = null;

            if (proc != null)
            {
                // Detach first: an intentional stop must never look like a crash.
                proc.Exited -= OnProcessExited;
                Kill(proc);
                Logger.Info("GoodbyeDPI stopped.");
            }
            job?.Dispose();
        }

        /// <summary>
        /// Removes copies of our own goodbyedpi.exe left over from a crash. Two
        /// instances would each rewrite the other's packets.
        /// </summary>
        private static void KillOrphans()
        {
            var expectedPath = Path.GetFullPath(ExePath);
            foreach (var p in Process.GetProcessesByName("goodbyedpi"))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* not ours to inspect */ }

                if (path != null && string.Equals(Path.GetFullPath(path), expectedPath, StringComparison.OrdinalIgnoreCase))
                {
                    Kill(p);
                }
                else
                {
                    Logger.Warn($"Another GoodbyeDPI is running (pid {p.Id}, {path ?? "unknown path"}).");
                    p.Dispose();
                }
            }
        }

        private static void Kill(Process p)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(1500);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Logger.Debug($"Kill skipped: {ex.Message}");
            }
            finally
            {
                p.Dispose();
            }
        }

        private void OnProcessExited(object? sender, EventArgs e)
        {
            var proc = (Process)sender!;
            int code;
            lock (_lock)
            {
                if (!ReferenceEquals(_process, proc)) return;
                _process = null;
                _job?.Dispose();
                _job = null;
                try { code = proc.ExitCode; } catch { code = -1; }
                proc.Dispose();
            }
            Logger.Warn($"GoodbyeDPI exited unexpectedly. Code={code}");
            UnexpectedExit?.Invoke(this, new GoodbyeDpiExitedEventArgs(code));
        }

        /// <summary>
        /// Builds a structured argument list for ProcessStartInfo.ArgumentList.
        /// Every value is strictly re-validated here because settings.json can be
        /// edited outside the app.
        /// </summary>
        public static List<string> BuildArguments(SettingsFile s, string? targetListPath = null)
        {
            var args = new List<string>();

            if (InputValidator.IsModeset(s.Modeset))
                args.Add(s.Modeset.Trim());

            if (InputValidator.TryParseExtraArgs(s.ExtraArgs, out var extraTokens))
                args.AddRange(extraTokens);

            if (InputValidator.IsTtl(s.TTL))
            {
                args.Add("--set-ttl");
                args.Add(s.TTL.Trim());
            }

            if (s.AdBlockEnabled)
            {
                AddDns(args, "--dns", AdBlockV4, AdBlockPort);
                AddDns(args, "--dnsv6", AdBlockV6, AdBlockPort);
            }
            else
            {
                AddDns(args, "--dns", s.V4Address, s.V4Port);
                AddDns(args, "--dnsv6", s.V6Address, s.V6Port);
            }

            if (!string.IsNullOrWhiteSpace(targetListPath))
            {
                // --allow-no-sni: browsers send ClientHellos larger than one packet,
                // so the host name is sometimes not in the part GoodbyeDPI can see.
                args.Add("--blacklist");
                args.Add(targetListPath);
                args.Add("--allow-no-sni");
            }

            return args;
        }

        // GoodbyeDPI refuses to start when a port is given without its address.
        private static void AddDns(List<string> args, string prefix, string address, string port)
        {
            if (!InputValidator.IsIp(address)) return;
            args.Add(prefix + "-addr");
            args.Add(address.Trim());
            if (InputValidator.IsPort(port))
            {
                args.Add(prefix + "-port");
                args.Add(port.Trim());
            }
        }

        /// <summary>
        /// Writes the site list for targeted mode. Returns null when targeted mode
        /// is off or the list has no usable entry.
        /// </summary>
        public static string? WriteTargetList(SettingsFile s)
        {
            if (!s.TargetedMode) return null;
            var hosts = InputValidator.ParseHosts(s.TargetSites);
            if (hosts.Count == 0) return null;

            Directory.CreateDirectory(AppPaths.UserDataDirectory);
            var tmp = AppPaths.TargetListPath + ".tmp";
            File.WriteAllText(tmp, string.Join('\n', hosts) + "\n", new UTF8Encoding(false));
            if (File.Exists(AppPaths.TargetListPath)) File.Replace(tmp, AppPaths.TargetListPath, null);
            else File.Move(tmp, AppPaths.TargetListPath);
            return AppPaths.TargetListPath;
        }

        [DllImport("dnsapi.dll")]
        private static extern bool DnsFlushResolverCache();

        /// <summary>Drops answers cached from the previous resolver.</summary>
        public static void FlushDns()
        {
            try { DnsFlushResolverCache(); }
            catch (Exception ex) { Logger.Debug("DNS flush failed: " + ex.Message); }
        }

        public void Dispose() => Stop();
    }

    public sealed class GoodbyeDpiExitedEventArgs(int exitCode) : EventArgs
    {
        public int ExitCode { get; } = exitCode;
    }
}
