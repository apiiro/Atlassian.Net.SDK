using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Atlassian.Jira.Remote;
using RestSharp;
using Xunit;

namespace Atlassian.Jira.Test
{
    public class JiraRestClientTest
    {
        private static IRestResponse OkResponse(string content)
            => new RestResponse { StatusCode = HttpStatusCode.OK, ResponseStatus = ResponseStatus.Completed, Content = content };

        [Fact]
        public void GetValidJsonFromResponse_NestedDeeperThan64_ParsesResponse()
        {
            var client = new JiraRestClient("http://localhost");

            var result = client.GetValidJsonFromResponse(new RestRequest(), OkResponse(DeeplyNestedJson.SearchResponse(100)));

            Assert.Equal("TST-1", (string)result["issues"][0]["key"]);
        }

        [Fact]
        public void GetValidJsonFromResponse_NestedDeeperThanConfiguredMaxDepth_ThrowsWithTruncatedContent()
        {
            var settings = new JiraRestClientSettings();
            settings.JsonSerializerSettings.MaxDepth = 64;
            var client = new JiraRestClient("http://localhost", settings: settings);
            var content = DeeplyNestedJson.SearchResponse(100);

            var exception = Assert.Throws<InvalidOperationException>(
                () => client.GetValidJsonFromResponse(new RestRequest(), OkResponse(content)));

            Assert.Contains("MaxDepth of 64", exception.InnerException.Message);
            Assert.Equal(
                $"Failed to parse response as JSON. Content: {content.Substring(0, 1000)}... ({content.Length} characters in total)",
                exception.Message);
        }

        [Fact]
        public void GetValidJsonFromResponse_QuoteLimitInsideSurrogatePair_KeepsPairWhole()
        {
            var client = new JiraRestClient("http://localhost");
            var content = "[\"" + new string('x', 997) + "\U0001F600\"";

            var exception = Assert.Throws<InvalidOperationException>(
                () => client.GetValidJsonFromResponse(new RestRequest(), OkResponse(content)));

            Assert.Equal(
                $"Failed to parse response as JSON. Content: {content.Substring(0, 999)}... ({content.Length} characters in total)",
                exception.Message);
        }

        [Fact]
        public async Task GetValidJsonFromResponse_FallbackWithProxy_UsesProxyWithoutChangingDefaultProxy()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var settings = new JiraRestClientSettings { Proxy = new WebProxy($"http://127.0.0.1:{port}") };
                var client = new JiraRestClient("http://jira.example.invalid", settings: settings);
                var request = new RestRequest("rest/api/2/serverInfo");
                request.AddHeader("Authorization", "Basic dXNlcjpwYXNz");
                var defaultProxy = HttpClient.DefaultProxy;

                var proxied = ServeOneProxyRequestAsync(listener, "{\"version\":\"9.0\"}");
                var result = await Task.Run(() => client.GetValidJsonFromResponse(request, new RestResponse { ErrorMessage = "connection reset" }));

                Assert.Equal("GET http://jira.example.invalid/rest/api/2/serverInfo HTTP/1.1", await proxied.WaitAsync(TimeSpan.FromSeconds(10)));
                Assert.Equal("9.0", (string)result["version"]);
                Assert.Same(defaultProxy, HttpClient.DefaultProxy);
            }
            finally
            {
                listener.Stop();
            }
        }

        private static async Task<string> ServeOneProxyRequestAsync(TcpListener listener, string json)
        {
            using var connection = await listener.AcceptTcpClientAsync();
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync();
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync()))
            {
            }

            var body = Encoding.UTF8.GetBytes(json);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head, 0, head.Length);
            await stream.WriteAsync(body, 0, body.Length);
            return requestLine;
        }
    }
}
