using GoodbyeDiscord.Models;

namespace GoodbyeDiscord.Services
{
    public static class PresetService
    {
        // Yandex DNS on a non-standard port, as shipped in GoodbyeDPI's own scripts.
        private static Preset Yandex(string name, string modeset, string ttl = "") => new()
        {
            Name = name,
            Modeset = modeset,
            TTL = ttl,
            DNSV4Address = "77.88.8.8",
            DNSV4Port = "1253",
            DNSV6Address = "2a02:6b8::feed:0ff",
            DNSV6Port = "1253",
        };

        // Quad9 on its alternate port.
        private static Preset Quad9(string name, string extraArgs, string ttl = "") => new()
        {
            Name = name,
            TTL = ttl,
            ExtraArgs = extraArgs,
            DNSV4Address = "9.9.9.9",
            DNSV4Port = "9953",
            DNSV6Address = "2620:fe::fe",
            DNSV6Port = "9953",
        };

        // Cloudflare DNS (alternative fast resolver on port 53 fallback via alt port where supported;
        // paired here with Quad9 alt port or direct DPI bypass).
        private static Preset DpiOnly(string name, string modeset = "", string ttl = "", string extraArgs = "") => new()
        {
            Name = name,
            Modeset = modeset,
            TTL = ttl,
            ExtraArgs = extraArgs,
        };

        /// <summary>
        /// The default for new installs. "Compatible (Recommended)" avoids breaking
        /// Turkish bank/government firewalls while unblocking Discord and other sites.
        /// </summary>
        public static Preset Recommended => Quad9("Compatible (Recommended)", "-f 2 -e 5 --native-frag --max-payload");

        /// <summary>
        /// Built-in profiles, gentlest first.
        /// </summary>
        public static List<Preset> GetPresets() =>
        [
            Quad9("DNS only", ""),
            Recommended,
            Quad9("Discord Turbo (SNI split)", "-f 2 -e 5 --native-frag --frag-by-sni --max-payload"),
            Quad9("Discord + Decoy packets", "-f 2 -e 5 --native-frag --wrong-chksum --max-payload"),
            DpiOnly("Turkey Superonline", ttl: "3"),
            Quad9("Turkey Superonline (Quad9 DNS)", "", ttl: "3"),
            DpiOnly("Turkey Superonline (Alt)", extraArgs: "-f 2 -e 5 --native-frag --wrong-chksum --max-payload"),
            DpiOnly("Any Country", modeset: "-5"),
            Yandex("Any Country (DNS Redir)", "-5"),
            Yandex("Turkey (DNS Redir)", "-5", "5"),
        ];
    }
}
