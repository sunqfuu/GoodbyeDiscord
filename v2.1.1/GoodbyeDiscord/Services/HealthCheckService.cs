using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;

namespace GoodbyeDiscord.Services
{
    public enum ConnectionHealth
    {
        Unknown,
        Healthy,
        Degraded,
    }

    public sealed record HealthCheckResult(ConnectionHealth Health, int Successful, int Total);

    public static class HealthCheckService
    {
        private static readonly string[] Hosts =
        [
            "discord.com",
            "gateway.discord.gg",
            "cdn.discordapp.com",
        ];

        public static async Task<HealthCheckResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            var tasks = Hosts.Select(host => ProbeAsync(host, cts.Token));
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            var successful = results.Count(ok => ok);
            var health = successful == Hosts.Length
                ? ConnectionHealth.Healthy
                : successful == 0
                    ? ConnectionHealth.Degraded
                    : ConnectionHealth.Degraded;
            return new HealthCheckResult(health, successful, Hosts.Length);
        }

        private static async Task<bool> ProbeAsync(string host, CancellationToken cancellationToken)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellationToken);
                if (addresses.Length == 0) return false;

                using var tcp = new TcpClient(AddressFamily.InterNetwork);
                await tcp.ConnectAsync(addresses[0], 443, cancellationToken);
                await using var tls = new SslStream(tcp.GetStream());
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                }, cancellationToken);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Health] {host}: {ex.GetType().Name}");
                return false;
            }
        }
    }
}
