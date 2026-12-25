using System.IO;
using System.IO.Compression;
using System.Text.Json;
using GoodbyeDiscord.Models;
using GoodbyeDiscord.Services;

int passed = 0;
int failed = 0;
var originalDataDirectory = Environment.GetEnvironmentVariable("GOODBYEDISCORD_DATA");
var testDataDirectory = Path.Combine(Path.GetTempPath(), "gd-tests-" + Guid.NewGuid().ToString("N"));
Environment.SetEnvironmentVariable("GOODBYEDISCORD_DATA", testDataDirectory);

void Test(string name, Action body)
{
    try
    {
        body();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

void AssertTrue(bool cond, string msg = "Expected true.")
{
    if (!cond) throw new Exception(msg);
}

void AssertFalse(bool cond, string msg = "Expected false.")
{
    if (cond) throw new Exception(msg);
}

void AssertEqual<T>(T expected, T actual, string msg = "")
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{msg} Expected <{expected}>, got <{actual}>.");
}

void AssertThrows<TEx>(Action action, string msg = "") where TEx : Exception
{
    try
    {
        action();
    }
    catch (TEx)
    {
        return;
    }
    throw new Exception($"Expected exception {typeof(TEx).Name}. {msg}");
}

// ── 1. InputValidator: Modeset, TTL, Port, IP, Digits ──────────────
Test("IsModeset accepts -1..-99 and rejects -0/injection", () =>
{
    AssertTrue(InputValidator.IsModeset("-1"));
    AssertTrue(InputValidator.IsModeset("-5"));
    AssertTrue(InputValidator.IsModeset("-99"));
    AssertFalse(InputValidator.IsModeset("-0"));
    AssertFalse(InputValidator.IsModeset("-100"));
    AssertFalse(InputValidator.IsModeset("-5 --blacklist evil.txt"));
    AssertFalse(InputValidator.IsModeset("5"));
    AssertFalse(InputValidator.IsModeset(""));
});

Test("IsTtl accepts 1..255 and rejects 0/256/negative/text", () =>
{
    AssertTrue(InputValidator.IsTtl("1"));
    AssertTrue(InputValidator.IsTtl("5"));
    AssertTrue(InputValidator.IsTtl("255"));
    AssertFalse(InputValidator.IsTtl("0"));
    AssertFalse(InputValidator.IsTtl("256"));
    AssertFalse(InputValidator.IsTtl("-3"));
    AssertFalse(InputValidator.IsTtl("abc"));
});

Test("IsPort accepts 1..65535 and rejects 0/65536", () =>
{
    AssertTrue(InputValidator.IsPort("53"));
    AssertTrue(InputValidator.IsPort("9953"));
    AssertTrue(InputValidator.IsPort("65535"));
    AssertFalse(InputValidator.IsPort("0"));
    AssertFalse(InputValidator.IsPort("65536"));
    AssertFalse(InputValidator.IsPort("-1"));
});

Test("IsIp accepts IPv4/IPv6 and rejects hostnames/injection", () =>
{
    AssertTrue(InputValidator.IsIp("9.9.9.9"));
    AssertTrue(InputValidator.IsIp("2620:fe::fe"));
    AssertFalse(InputValidator.IsIp("discord.com"));
    AssertFalse(InputValidator.IsIp("9.9.9.9 --blacklist c:\\x"));
});

Test("IsDigitsOnly accepts ASCII digits only (rejects Unicode digits)", () =>
{
    AssertTrue(InputValidator.IsDigitsOnly("0123456789"));
    AssertFalse(InputValidator.IsDigitsOnly("١٢٣")); // Arabic-Indic digits
    AssertFalse(InputValidator.IsDigitsOnly("12a"));
    AssertFalse(InputValidator.IsDigitsOnly(""));
});

// ── 2. InputValidator: ExtraArgs Token Allowlist ───────────────────
Test("TryParseExtraArgs allows safe GoodbyeDPI switches", () =>
{
    AssertTrue(InputValidator.TryParseExtraArgs("-f 2 -e 5 --native-frag --max-payload", out var t1));
    AssertEqual(6, t1.Count);
    AssertTrue(InputValidator.TryParseExtraArgs("-f 2 -e 5 --native-frag --frag-by-sni --wrong-chksum --max-payload 1200", out _));
    AssertTrue(InputValidator.TryParseExtraArgs("--auto-ttl 1-4-10 --fake-with-sni cloudflare.com", out _));
    AssertTrue(InputValidator.TryParseExtraArgs("--port 443 --ip-id 1234", out _));
});

Test("TryParseExtraArgs blocks file/injection/unknown switches", () =>
{
    AssertFalse(InputValidator.TryParseExtraArgs("--blacklist C:\\evil.txt", out _));
    AssertFalse(InputValidator.TryParseExtraArgs("--fake-from-hex deadbeef", out _));
    AssertFalse(InputValidator.TryParseExtraArgs("-f 2 && calc.exe", out _));
    AssertFalse(InputValidator.TryParseExtraArgs("--unknown-flag", out _));
    AssertFalse(InputValidator.TryParseExtraArgs("--min-ttl 0", out _));
    AssertFalse(InputValidator.TryParseExtraArgs("--port 99999", out _));
    AssertFalse(InputValidator.TryParseExtraArgs("--ip-id 70000", out _));
    AssertFalse(InputValidator.TryParseExtraArgs(new string('a', 600), out _));
});

// ── 3. InputValidator: Hostname Parsing & Language Code Traversal ──
Test("ParseHosts normalizes URLs, strips www, blocks IPs and invalid entries", () =>
{
    var hosts = InputValidator.ParseHosts("https://www.discord.com/channels\nDISCORD.GG; 1.1.1.1; notahost; ftp://evil.com; cdn.discordapp.com\ndiscord.com");
    AssertEqual(3, hosts.Count);
    AssertEqual("discord.com", hosts[0]);
    AssertEqual("discord.gg", hosts[1]);
    AssertEqual("cdn.discordapp.com", hosts[2]);
});

Test("IsValidLanguageCode blocks path traversal", () =>
{
    AssertTrue(InputValidator.IsValidLanguageCode("tr-TR"));
    AssertTrue(InputValidator.IsValidLanguageCode("en-US"));
    AssertTrue(InputValidator.IsValidLanguageCode("zh-CN"));
    AssertFalse(InputValidator.IsValidLanguageCode("..\\..\\secret"));
    AssertFalse(InputValidator.IsValidLanguageCode("../en-US"));
    AssertFalse(InputValidator.IsValidLanguageCode("en-US.json"));
    AssertFalse(InputValidator.IsValidLanguageCode(""));
});

Test("SanitizeForLog strips CR/LF and control characters", () =>
{
    var sanitized = InputValidator.SanitizeForLog("ok\r\n[ERROR] forged\x00\x07line");
    AssertFalse(sanitized.Contains('\r'));
    AssertFalse(sanitized.Contains('\n'));
    AssertFalse(sanitized.Contains('\0'));
});

// ── 4. GoodbyeDpiService: Structured ArgumentList Building ─────────
Test("BuildArguments returns structured tokens without injection", () =>
{
    var s = new SettingsFile
    {
        Modeset = "-5 --blacklist c:\\evil", // invalid -> dropped
        TTL = "0", // invalid -> dropped
        ExtraArgs = "-f 2 -e 5 --native-frag --blacklist x", // invalid -> dropped
        V4Address = "9.9.9.9",
        V4Port = "9953",
        V6Address = "not-an-ip",
        V6Port = "9953",
        AdBlockEnabled = false,
    };
    var args = GoodbyeDpiService.BuildArguments(s, @"C:\Users\Test User\target_sites.txt");
    AssertEqual("--dns-addr", args[0]);
    AssertEqual("9.9.9.9", args[1]);
    AssertEqual("--dns-port", args[2]);
    AssertEqual("9953", args[3]);
    AssertEqual("--blacklist", args[4]);
    AssertEqual(@"C:\Users\Test User\target_sites.txt", args[5]); // exact path, no manual quoting needed!
    AssertEqual("--allow-no-sni", args[6]);
    AssertEqual(7, args.Count);
});

Test("BuildArguments uses AdGuard DNS when AdBlockEnabled=true", () =>
{
    var s = new SettingsFile
    {
        V4Address = "9.9.9.9",
        V4Port = "9953",
        AdBlockEnabled = true,
    };
    var args = GoodbyeDpiService.BuildArguments(s);
    AssertTrue(args.Contains("94.140.14.14"));
    AssertTrue(args.Contains("5353"));
    AssertFalse(args.Contains("9.9.9.9"));
});

// ── 5. BinaryIntegrityService: Fail-Closed Embedded Hashes ─────────
Test("BinaryIntegrityService verifies real bundled x86 and x86_64 binaries", () =>
{
    var baseDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "essentials", "goodbyedpi"));
    if (!Directory.Exists(baseDir))
        throw new Exception($"Bundled goodbyedpi directory missing at {baseDir}");

    AssertTrue(BinaryIntegrityService.VerifyDirectory(Path.Combine(baseDir, "x86_64"), baseDir));
    AssertTrue(BinaryIntegrityService.VerifyDirectory(Path.Combine(baseDir, "x86"), baseDir));
});

Test("BinaryIntegrityService fails closed on unknown DLL or tampered file", () =>
{
    var tempRoot = Path.Combine(Path.GetTempPath(), "gd-integrity-test-" + Guid.NewGuid().ToString("N"));
    var archDir = Path.Combine(tempRoot, "x86_64");
    Directory.CreateDirectory(archDir);
    try
    {
        var realArch = Path.Combine(AppContext.BaseDirectory, "essentials", "goodbyedpi", "x86_64");
        foreach (var f in Directory.GetFiles(realArch))
            File.Copy(f, Path.Combine(archDir, Path.GetFileName(f)));

        AssertTrue(BinaryIntegrityService.VerifyDirectory(archDir, tempRoot));

        // 1. Unknown extra DLL (DLL hijacking simulation) MUST fail!
        var evilDll = Path.Combine(archDir, "version.dll");
        File.WriteAllText(evilDll, "evil");
        AssertFalse(BinaryIntegrityService.VerifyDirectory(archDir, tempRoot), "Expected hijacked DLL to fail.");
        File.Delete(evilDll);

        // 2. Tampered existing binary MUST fail!
        var exe = Path.Combine(archDir, "goodbyedpi.exe");
        File.AppendAllText(exe, "tamper");
        AssertFalse(BinaryIntegrityService.VerifyDirectory(archDir, tempRoot), "Expected tampered binary to fail.");
    }
    finally
    {
        if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
    }
});

// ── 6. UpdateService: URL Allowlist & Zip Slip Protection ──────────
Test("UpdateService allows only HTTPS GitHub hosts", () =>
{
    AssertTrue(UpdateService.IsAllowedHttpsUrl("https://api.github.com/repos/foo/bar/releases"));
    AssertTrue(UpdateService.IsAllowedHttpsUrl("https://github.com/foo/bar/releases/download/v2.0.1/GoodbyeDiscord-v2.0.1-win-x64.zip"));
    AssertTrue(UpdateService.IsAllowedHttpsUrl("https://objects.githubusercontent.com/some/asset"));
    AssertFalse(UpdateService.IsAllowedHttpsUrl("http://github.com/foo/bar")); // HTTP downgrade blocked
    AssertFalse(UpdateService.IsAllowedHttpsUrl("https://evil.com/github.com/a.zip"));
    AssertFalse(UpdateService.IsAllowedHttpsUrl("file:///C:/Windows/System32/cmd.exe"));
    AssertTrue(UpdateService.IsConfigured); // official GoodbyeDiscord release feed
});

Test("UpdateService.SafeExtractZip blocks Zip Slip traversal", () =>
{
    var tempRoot = Path.Combine(Path.GetTempPath(), "gd-zip-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tempRoot);
    try
    {
        var zipPath = Path.Combine(tempRoot, "evil.zip");
        using (var fs = File.Create(zipPath))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../../pwned.txt");
            using var w = new StreamWriter(entry.Open());
            w.Write("evil");
        }
        AssertThrows<InvalidDataException>(() => UpdateService.SafeExtractZip(zipPath, Path.Combine(tempRoot, "out")));
    }
    finally
    {
        if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
    }
});

Test("UpdateService restores the complete previous file set", () =>
{
    var tempRoot = Path.Combine(Path.GetTempPath(), "gd-rollback-test-" + Guid.NewGuid().ToString("N"));
    var staged = Path.Combine(tempRoot, "staged");
    var installed = Path.Combine(tempRoot, "installed");
    Directory.CreateDirectory(staged);
    Directory.CreateDirectory(installed);
    try
    {
        File.WriteAllText(Path.Combine(staged, "GoodbyeDiscord.exe"), "new-exe");
        File.WriteAllText(Path.Combine(staged, "localization.json"), "new-localization");
        File.WriteAllText(Path.Combine(installed, "GoodbyeDiscord.exe"), "old-exe");
        File.WriteAllText(Path.Combine(installed, "localization.json"), "old-localization");

        UpdateService.ReplaceFiles(staged, installed);
        AssertEqual("new-exe", File.ReadAllText(Path.Combine(installed, "GoodbyeDiscord.exe")));
        AssertEqual("new-localization", File.ReadAllText(Path.Combine(installed, "localization.json")));
        AssertTrue(UpdateService.HasPreviousFiles(installed));

        AssertTrue(UpdateService.RestorePreviousFiles(installed));
        AssertEqual("old-exe", File.ReadAllText(Path.Combine(installed, "GoodbyeDiscord.exe")));
        AssertEqual("old-localization", File.ReadAllText(Path.Combine(installed, "localization.json")));
        AssertFalse(UpdateService.HasPreviousFiles(installed));
    }
    finally
    {
        if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
    }
});

Test("UpdateService.SelectNewest validates digest, asset name, and HTTPS host", () =>
{
    var validHash = new string('a', 64);
    var json = JsonSerializer.Serialize(new[]
    {
        new
        {
            draft = false,
            prerelease = false,
            assets = new object[]
            {
                new { name = "GoodbyeAhmet-WPF-v9.9.9-win-x64.zip", browser_download_url = "https://github.com/a/b/releases/1", digest = "sha256:" + validHash },
                new { name = "GoodbyeDiscord-v2.5.0-Portable-win-x64.zip", browser_download_url = "https://evil.com/a.zip", digest = "sha256:" + validHash },
                new { name = "GoodbyeDiscord-v2.4.0-Setup-win-x64.exe", browser_download_url = "https://github.com/a/b/releases/2", digest = "sha256:short" },
                new { name = "GoodbyeDiscord-v2.3.0-Portable-win-x64.zip", browser_download_url = "https://github.com/a/b/releases/3", digest = "sha256:" + validHash },
            }
        }
    });

    var picked = UpdateService.SelectNewest(json, new Version(2, 0, 0));
    AssertTrue(picked != null);
    AssertEqual(new Version(2, 3, 0), picked!.Version);
});

Test("UpdateService.SelectNewest accepts portable and setup package names", () =>
{
    var validHash = new string('b', 64);
    var json = JsonSerializer.Serialize(new[]
    {
        new
        {
            draft = false,
            prerelease = false,
            assets = new object[]
            {
                new { name = "GoodbyeDiscord-v2.3.1-Setup-win-x64.exe", browser_download_url = "https://github.com/a/b/releases/setup", digest = "sha256:" + validHash },
                new { name = "GoodbyeDiscord-v2.3.1-Portable-win-x64.zip", browser_download_url = "https://github.com/a/b/releases/portable", digest = "sha256:" + validHash },
            }
        }
    });

    var picked = UpdateService.SelectNewest(json, new Version(2, 3, 0));
    AssertTrue(picked != null);
    AssertEqual(new Version(2, 3, 1), picked!.Version);
});

// ── 7. AutostartService XML Escaping ───────────────────────────────
Test("AutostartService.BuildXml escapes special XML characters in path and SID", () =>
{
    var xml = AutostartService.BuildXml(@"C:\Apps\A&B<test>\GoodbyeDiscord.exe", "S-1-5-21-123<evil>");
    AssertTrue(xml.Contains("A&amp;B&lt;test&gt;"));
    AssertTrue(xml.Contains("S-1-5-21-123&lt;evil&gt;"));
    AssertFalse(xml.Contains("<evil>"));
    AssertTrue(xml.Contains("<RunLevel>HighestAvailable</RunLevel>"));
});

// ── 8. PresetImportExportService Sanitization ──────────────────────
Test("PresetImportExportService sanitizes malicious presets and caps count", () =>
{
    var input = new List<Preset>
    {
        new() { Name = "Bad\r\nPreset", Modeset = "-5 --blacklist x", TTL = "999", DNSV4Address = "not-ip", DNSV4Port = "70000", ExtraArgs = "--blacklist c:\\a" },
        new() { Name = "   ", Modeset = "-5" }, // dropped
    };
    for (int i = 0; i < 250; i++)
        input.Add(new Preset { Name = $"P{i}", ExtraArgs = "-f 2 -e 5 --native-frag" });

    var clean = PresetImportExportService.Sanitize(input);
    AssertEqual(PresetImportExportService.MaxPresetCount, clean.Count);
    AssertEqual("", clean[0].Modeset);
    AssertEqual("", clean[0].TTL);
    AssertEqual("", clean[0].DNSV4Address);
    AssertEqual("", clean[0].DNSV4Port);
    AssertEqual("", clean[0].ExtraArgs);
    AssertFalse(clean[0].Name.Contains('\n'));
});

// ── 9. Presets include Discord defaults ────────────────────────────
Test("Default TargetSites include core Discord domains and TargetedMode defaults to false (all sites)", () =>
{
    var settings = new SettingsFile();
    AssertFalse(settings.TargetedMode, "TargetedMode must default to false so all DPI-blocked sites work.");
    AssertEqual("Custom", settings.TargetProfile);
    var hosts = InputValidator.ParseHosts(settings.TargetSites);
    AssertTrue(hosts.Contains("discord.com"));
    AssertTrue(hosts.Contains("discord.gg"));
    AssertTrue(hosts.Contains("discordapp.com"));
    AssertTrue(hosts.Contains("discordapp.net"));
    AssertTrue(hosts.Contains("discord.media"));
    AssertTrue(PresetService.GetPresets().Count >= 8);
    AssertEqual("GoodbyeDiscord", Path.GetFileNameWithoutExtension(typeof(Preset).Assembly.GetName().Name));
});

Test("DiagnosticsService exports a ZIP containing sanitized diagnostics", () =>
{
    var temp = Path.Combine(Path.GetTempPath(), "gd-diagnostics-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temp);
    try
    {
        var logPath = Path.Combine(Logger.LogDirectory, "app-20991231.log");
        var profilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var privatePath = Path.Combine(string.IsNullOrWhiteSpace(profilePath) ? @"C:\Users\PrivateUser" : profilePath, "private.txt");
        File.WriteAllText(logPath, $"machine={Environment.MachineName}; path={privatePath}; sid=S-1-5-21-101-202-303-404");

        var zip = Path.Combine(temp, "diagnostics.zip");
        DiagnosticsService.Export(zip, new SettingsFile());
        AssertTrue(File.Exists(zip));
        using var archive = new ZipArchive(File.OpenRead(zip), ZipArchiveMode.Read);
        AssertTrue(archive.GetEntry("diagnostics.json") != null);
        using var reader = new StreamReader(archive.GetEntry("diagnostics.json")!.Open());
        var json = reader.ReadToEnd();
        AssertTrue(json.Contains("\"App\""));
        AssertTrue(json.Contains("\"Goodbye Discord\""));
        AssertFalse(json.Contains(AppPaths.AppBaseDirectory));

        var logEntry = archive.GetEntry("logs/" + Path.GetFileName(logPath));
        AssertTrue(logEntry != null, "Expected the recent log to be included.");
        using var logReader = new StreamReader(logEntry!.Open());
        var sanitizedLog = logReader.ReadToEnd();
        AssertFalse(sanitizedLog.Contains(Environment.MachineName));
        AssertFalse(sanitizedLog.Contains(privatePath));
        AssertFalse(sanitizedLog.Contains("S-1-5-21-101-202-303-404"));
        AssertTrue(sanitizedLog.Contains("[REDACTED-SID]"));
    }
    finally
    {
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
    }
});

// ── 10. LocalizationService sanity ─────────────────────────────────
Test("LocalizationService loads tr-TR and en-US with all required keys", () =>
{
    var loc = LocalizationService.Instance;
    loc.CurrentLanguage = "tr-TR";
    AssertTrue(loc["UpdateNeedsExe"].Contains("GoodbyeDiscord.exe"));
    AssertFalse(loc["UpdateNeedsExe"].Contains("GoodbyeAhmet"));
    AssertTrue(loc["Cancel"] != "Cancel"); // Turkish translation present
    AssertTrue(loc["UnexpectedError"].Length > 5);
    AssertTrue(loc["FinderCancelled"].Length > 5);
    AssertEqual("Tüm Siteler", loc["ModeAllSitesBadge"]);
    AssertEqual("Seçili Siteler", loc["ModeTargetedBadge"]);
    AssertEqual("DPI Bypass", loc["AppSubtitle"]);
    AssertTrue(loc["Credits"].Contains("sunqfu"));

    // Path traversal attempt falls back safely
    loc.CurrentLanguage = "..\\..\\evil";
    AssertEqual("en-US", loc.CurrentLanguage);
});

Environment.SetEnvironmentVariable("GOODBYEDISCORD_DATA", originalDataDirectory);
if (Directory.Exists(testDataDirectory)) Directory.Delete(testDataDirectory, true);

Console.WriteLine();
Console.WriteLine($"Results: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
