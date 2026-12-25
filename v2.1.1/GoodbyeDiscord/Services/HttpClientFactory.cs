using System;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;

namespace GoodbyeDiscord.Services
{
    /// <summary>
    /// Centralized factory for HttpClient instances configured to honor the
    /// system proxy, enforce TLS 1.2/1.3, and disable blind auto-redirects so
    /// callers can validate every redirect target.
    /// </summary>
    public static class HttpClientFactory
    {
        public static HttpClient Create(TimeSpan? timeout = null, bool allowAutoRedirect = false)
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = true,
                Proxy = WebRequest.GetSystemWebProxy(),
                AllowAutoRedirect = allowAutoRedirect,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                SslOptions =
                {
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                },
            };

            if (handler.Proxy != null)
            {
                handler.DefaultProxyCredentials = CredentialCache.DefaultCredentials;
            }

            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = timeout ?? TimeSpan.FromSeconds(30),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"GoodbyeDiscord/{UpdateService.CurrentVersion}");
            return client;
        }
    }
}
