using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Centralized strict validators for user-supplied network parameters,
    /// presets, hostnames, localization codes, and log output.
    /// </summary>
    public static partial class InputValidator
    {
        public const int MaxHostCount = 5000;

        // Modeset is a GoodbyeDPI switch token from "-1" to "-99" (rejects "-0").
        [GeneratedRegex(@"^-[1-9][0-9]?$", RegexOptions.CultureInvariant)]
        private static partial Regex ModesetRegex();

        // RFC 1123 hostname (at least one dot, lowercase ASCII, IDN/punycode allowed).
        [GeneratedRegex(@"^(?=.{1,253}$)(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant)]
        private static partial Regex HostnameRegex();

        [GeneratedRegex(@"^[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
        private static partial Regex LanguageCodeRegex();

        [GeneratedRegex(@"^[0-9]{1,4}$", RegexOptions.CultureInvariant)]
        private static partial Regex Digits1To4();

        [GeneratedRegex(@"^[0-9]{1,3}$", RegexOptions.CultureInvariant)]
        private static partial Regex Digits1To3();

        [GeneratedRegex(@"^[0-9]{1,2}$", RegexOptions.CultureInvariant)]
        private static partial Regex Digits1To2();

        [GeneratedRegex(@"^[0-9]{1,5}$", RegexOptions.CultureInvariant)]
        private static partial Regex Digits1To5();

        [GeneratedRegex(@"^[0-9]{1,3}-[0-9]{1,3}-[0-9]{1,3}$", RegexOptions.CultureInvariant)]
        private static partial Regex AutoTtlTriple();

        [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$", RegexOptions.CultureInvariant)]
        private static partial Regex SniHostRegex();

        private static readonly HashSet<string> StandaloneFlags = new(StringComparer.Ordinal)
        {
            "-p", "-q", "-r", "-s", "-m", "-n", "-w", "-a",
            "--native-frag", "--reverse-frag", "--frag-by-sni",
            "--wrong-chksum", "--wrong-seq",
        };

        public static bool IsModeset(string? v) =>
            !string.IsNullOrWhiteSpace(v) && ModesetRegex().IsMatch(v.Trim());

        public static bool IsTtl(string? v) =>
            !string.IsNullOrWhiteSpace(v) && byte.TryParse(v.Trim(), out var b) && b > 0;

        public static bool IsPort(string? v) =>
            !string.IsNullOrWhiteSpace(v) && int.TryParse(v.Trim(), out var p) && p > 0 && p <= 65535;

        public static bool IsIp(string? v) =>
            !string.IsNullOrWhiteSpace(v) && IPAddress.TryParse(v.Trim(), out _);

        public static bool IsValidLanguageCode(string? v) =>
            !string.IsNullOrWhiteSpace(v) && v.Length <= 24 && LanguageCodeRegex().IsMatch(v);

        /// <summary>ASCII digits only ('0'..'9'). Used by UI PreviewTextInput on TTL/Port fields.</summary>
        public static bool IsDigitsOnly(string? s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        /// <summary>
        /// Token-by-token allowlist parser for extra GoodbyeDPI switches.
        /// Eliminates regex backtracking risk and prevents smuggling file or
        /// unknown switches into the elevated goodbyedpi.exe process.
        /// </summary>
        public static bool TryParseExtraArgs(string? input, out List<string> tokens)
        {
            tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(input)) return true;
            if (input.Length > 512) return false;

            var parts = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                var tok = parts[i];
                if (StandaloneFlags.Contains(tok))
                {
                    tokens.Add(tok);
                    continue;
                }

                switch (tok)
                {
                    case "-f":
                    case "-k":
                    case "-e":
                        if (i + 1 >= parts.Length || !Digits1To4().IsMatch(parts[i + 1])) return false;
                        tokens.Add(tok);
                        tokens.Add(parts[++i]);
                        break;

                    case "--auto-ttl":
                        tokens.Add(tok);
                        if (i + 1 < parts.Length && AutoTtlTriple().IsMatch(parts[i + 1]))
                            tokens.Add(parts[++i]);
                        break;

                    case "--min-ttl":
                        if (i + 1 >= parts.Length || !IsTtl(parts[i + 1]) || !Digits1To3().IsMatch(parts[i + 1])) return false;
                        tokens.Add(tok);
                        tokens.Add(parts[++i]);
                        break;

                    case "--max-payload":
                        tokens.Add(tok);
                        if (i + 1 < parts.Length && Digits1To5().IsMatch(parts[i + 1]))
                            tokens.Add(parts[++i]);
                        break;

                    case "--fake-gen":
                    case "--fake-resend":
                        if (i + 1 >= parts.Length || !Digits1To2().IsMatch(parts[i + 1])) return false;
                        tokens.Add(tok);
                        tokens.Add(parts[++i]);
                        break;

                    case "--fake-with-sni":
                        if (i + 1 >= parts.Length || !SniHostRegex().IsMatch(parts[i + 1])) return false;
                        tokens.Add(tok);
                        tokens.Add(parts[++i]);
                        break;

                    case "--port":
                        if (i + 1 >= parts.Length || !IsPort(parts[i + 1]) || !Digits1To5().IsMatch(parts[i + 1])) return false;
                        tokens.Add(tok);
                        tokens.Add(parts[++i]);
                        break;

                    case "--ip-id":
                        if (i + 1 >= parts.Length || !Digits1To5().IsMatch(parts[i + 1]) || !ushort.TryParse(parts[i + 1], out _)) return false;
                        tokens.Add(tok);
                        tokens.Add(parts[++i]);
                        break;

                    default:
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Accepts only known GoodbyeDPI switches, returning normalized space-joined text.
        /// </summary>
        public static bool TryNormalizeExtraArgs(string? v, out string normalized)
        {
            if (TryParseExtraArgs(v, out var tokens))
            {
                normalized = string.Join(' ', tokens);
                return true;
            }
            normalized = "";
            return false;
        }

        /// <summary>
        /// Reads RFC-valid host names from free text, one per line or separated by commas/spaces.
        /// Pasted URLs are reduced to their host, and "www." is dropped because GoodbyeDPI
        /// matches subdomains automatically.
        /// </summary>
        public static List<string> ParseHosts(string? text)
        {
            var hosts = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in (text ?? "").Split(['\n', '\r', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (hosts.Count >= MaxHostCount) break;
                var candidate = raw.Trim();
                if (candidate.Length == 0 || candidate.Length > 2048) continue;

                var value = candidate.Contains("://", StringComparison.Ordinal) ? candidate : "http://" + candidate;
                if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) continue;
                if (uri.Scheme != "http" && uri.Scheme != "https") continue;

                var host = uri.IdnHost.ToLowerInvariant().Trim('.');
                if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];

                if (HostnameRegex().IsMatch(host) && !IPAddress.TryParse(host, out _) && seen.Add(host))
                    hosts.Add(host);
            }
            return hosts;
        }

        /// <summary>Strips CR/LF and other ASCII control characters to prevent log injection.</summary>
        public static string SanitizeForLog(string? value, int maxLength = 512)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var limit = Math.Min(value.Length, maxLength);
            var sb = new StringBuilder(limit);
            for (int i = 0; i < limit; i++)
            {
                var c = value[i];
                if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                else if (c < 0x20 || c == 0x7F) sb.Append('?');
                else sb.Append(c);
            }
            if (value.Length > maxLength) sb.Append("...");
            return sb.ToString();
        }
    }
}
