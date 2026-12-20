using System;
using System.Net.Http;

namespace SCTool_Redesigned.Utils
{
    public static class HttpNetClient
    {
        private static HttpClient? _client;

        public static HttpClient Client => _client ??= CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            HttpClientHandler handler = new HttpClientHandler();
            HttpClient client = new HttpClient(handler);

            client.DefaultRequestHeaders.UserAgent.ParseAdd($"{App.Name}/{App.Version?.ToString(3)}");
            client.Timeout = TimeSpan.FromMinutes(1);

            return client;
        }
    }
}
