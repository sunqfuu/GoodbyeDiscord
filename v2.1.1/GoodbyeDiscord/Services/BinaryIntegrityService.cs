using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Fail-closed integrity verifier for bundled GoodbyeDPI v0.2.3rc3 binaries.
    ///
    /// Expected SHA-256 hashes are embedded directly into this assembly so that
    /// deleting or editing hashes.txt on disk cannot bypass verification.
    /// Any unexpected file inside the architecture directory (e.g. a hijacked DLL)
    /// or any symlink/reparse point is rejected before goodbyedpi.exe is launched.
    /// </summary>
    public static class BinaryIntegrityService
    {
        private static readonly IReadOnlyDictionary<string, string> EmbeddedHashes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["x86/windivert.dll"] = "625ffdd95bfabff32d0e8a95beabcd303c01c8bba73b90402d4e84d6e15dd8e5",
                ["x86/windivert32.sys"] = "29ca5ceb59c9c6993a349e82b1fd46078e6f8a302764153ab84fa22e382fcdca",
                ["x86/windivert64.sys"] = "e69b5ba3f0cd6cfb2983e442636e7f0b342b61b15264b0328317d4559c82cf50",
                ["x86/goodbyedpi.exe"] = "66e202c9fce9e769e2bc791b7fd6f56f21eab59f607f4ed0724e0c68c430dd1f",
                ["x86_64/windivert.dll"] = "6110bfa44667405179c3e15e12af1b62037e447ed59b054b19042032995e6c7e",
                ["x86_64/windivert64.sys"] = "e69b5ba3f0cd6cfb2983e442636e7f0b342b61b15264b0328317d4559c82cf50",
                ["x86_64/goodbyedpi.exe"] = "8d412b094bb9c137ff25ba9a794d1122ecc84bb776debff6c249723a13cc31cd",
            };

        private static string BaseDirectory =>
            Path.GetFullPath(Path.Combine(AppPaths.AppBaseDirectory, "essentials", "goodbyedpi"));

        public static bool IsKnown(string filePath, string? baseDirOverride = null)
        {
            var rel = MakeRelative(filePath, baseDirOverride ?? BaseDirectory);
            return rel != null && EmbeddedHashes.ContainsKey(rel);
        }

        /// <summary>
        /// Strictly verifies a single file against the embedded SHA-256 allowlist.
        /// Fails closed if the file is unknown, a reparse point, unreadable, or modified.
        /// </summary>
        public static bool Verify(string filePath, string? baseDirOverride = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;

            var baseDir = Path.GetFullPath(baseDirOverride ?? BaseDirectory);
            var rel = MakeRelative(filePath, baseDir);
            if (rel == null || !EmbeddedHashes.TryGetValue(rel, out var expected))
            {
                Logger.Error($"INTEGRITY FAILURE: Unexpected or unverified file '{filePath}'.");
                return false;
            }

            try
            {
                var attrs = File.GetAttributes(filePath);
                if (attrs.HasFlag(FileAttributes.ReparsePoint) || attrs.HasFlag(FileAttributes.Directory))
                {
                    Logger.Error($"INTEGRITY FAILURE: '{rel}' is a reparse point or directory.");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"INTEGRITY FAILURE: Could not inspect attributes of '{filePath}'.", ex);
                return false;
            }

            string actual;
            try
            {
                actual = ComputeSha256(filePath);
            }
            catch (Exception ex)
            {
                Logger.Error($"INTEGRITY FAILURE: Failed to hash '{filePath}'.", ex);
                return false;
            }

            if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(actual),
                Convert.FromHexString(expected)))
            {
                Logger.Error($"INTEGRITY FAILURE: '{rel}' hash mismatch. Expected={expected}, Actual={actual}");
                return false;
            }

            Logger.Debug($"Integrity OK: {rel} ({actual[..12]}...)");
            return true;
        }

        /// <summary>
        /// Verifies that the architecture folder contains no subdirectories, no symlinks,
        /// no unknown/injected DLLs, and that every required binary matches its embedded hash.
        /// </summary>
        public static bool VerifyDirectory(string archDirectory, string? baseDirOverride = null)
        {
            if (!Directory.Exists(archDirectory))
            {
                Logger.Error($"INTEGRITY FAILURE: Directory does not exist: '{archDirectory}'.");
                return false;
            }

            try
            {
                var dirAttrs = File.GetAttributes(archDirectory);
                if (dirAttrs.HasFlag(FileAttributes.ReparsePoint))
                {
                    Logger.Error($"INTEGRITY FAILURE: Directory is a reparse point: '{archDirectory}'.");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"INTEGRITY FAILURE: Could not inspect attributes of directory '{archDirectory}'.", ex);
                return false;
            }

            if (Directory.GetDirectories(archDirectory).Length > 0)
            {
                Logger.Error($"INTEGRITY FAILURE: Unexpected subdirectory inside '{archDirectory}'.");
                return false;
            }

            var files = Directory.GetFiles(archDirectory);
            if (files.Length == 0)
            {
                Logger.Error($"INTEGRITY FAILURE: Directory is empty: '{archDirectory}'.");
                return false;
            }

            foreach (var file in files)
            {
                if (!Verify(file, baseDirOverride))
                    return false;
            }

            // Ensure all expected files for this architecture are present.
            var archName = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(archDirectory)));
            var prefix = archName.ToLowerInvariant() + "/";
            var baseDir = Path.GetFullPath(baseDirOverride ?? BaseDirectory);
            foreach (var key in EmbeddedHashes.Keys)
            {
                if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var expectedPath = Path.Combine(baseDir, key.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(expectedPath))
                {
                    Logger.Error($"INTEGRITY FAILURE: Required file missing: '{key}'.");
                    return false;
                }
            }

            return true;
        }

        private static string? MakeRelative(string fullPath, string baseDir)
        {
            try
            {
                var full = Path.GetFullPath(fullPath);
                var normalizedBase = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir))
                    + Path.DirectorySeparatorChar;
                if (!full.StartsWith(normalizedBase, StringComparison.OrdinalIgnoreCase))
                    return null;
                return full[normalizedBase.Length..].Replace('\\', '/').ToLowerInvariant();
            }
            catch
            {
                return null;
            }
        }

        public static string ComputeSha256(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
