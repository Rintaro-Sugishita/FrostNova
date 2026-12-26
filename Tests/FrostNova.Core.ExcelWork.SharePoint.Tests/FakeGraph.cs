using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FrostNova.Core.ExcelWork.SharePoint;

namespace FrostNova.Core.ExcelWork.SharePoint.Tests
{
    /// <summary>Stands in for Microsoft Graph, following its published description. It keeps files in memory.</summary>
    internal sealed class FakeGraph : HttpMessageHandler
    {
        public const string Token = "token-1", FileUrl = "https://contoso.sharepoint.com/sites/Sales/Shared Documents/book.xlsx", FolderUrl = "https://contoso.sharepoint.com/sites/Sales/Shared Documents";
        private const string Root = "https://graph.microsoft.com/v1.0/", Upload = "https://contoso.sharepoint.com/upload/", Files = "https://contoso.sharepoint.com/download/";

        public sealed class Item
        {
            public string Name = "";
            public byte[] Content = [];
            public int Version = 1, ContentVersion = 1;
        }

        private sealed class Session
        {
            public string? Id;
            public string Name = "";
            public byte[]? Content;
            public int Received;
        }

        private readonly Dictionary<string, Session> _uploads = [];
        private int _next = 1;

        public Dictionary<string, Item> Items { get; } = [];
        public List<string> Log { get; } = [];
        public InstantTime Time { get; } = new();

        /// <summary>Called before each request is handled; an answer replaces the usual one.</summary>
        public Func<HttpRequestMessage, string, HttpResponseMessage?>? Before { get; set; }

        /// <summary>Called after a request was handled; throwing loses the answer.</summary>
        public Action<HttpRequestMessage, string>? After { get; set; }

        /// <summary>Answers the requests below "/workbook/".</summary>
        public Func<HttpRequestMessage, string, string, HttpResponseMessage>? Workbook { get; set; }

        public Item Book => Items["F1"];

        public SharePointClient Client(Action<SharePointOptions>? change = null)
        {
            var options = new SharePointOptions { HttpClient = new HttpClient(this), TimeProvider = Time };
            change?.Invoke(options);
            return new SharePointClient(_ => Task.FromResult(Token), options);
        }

        public static FakeGraph WithBook(Action<ExcelOperator>? fill = null)
        {
            var graph = new FakeGraph();
            graph.Items["F1"] = new Item { Name = "book.xlsx", Content = Workbook1(fill) };
            return graph;
        }

        public static byte[] Workbook1(Action<ExcelOperator>? fill = null)
        {
            using var excel = new ExcelOperator();
            excel.Open();
            fill?.Invoke(excel);
            using var stream = new MemoryStream();
            excel.SaveAs(stream);
            return stream.ToArray();
        }

        /// <summary>Somebody else saves.</summary>
        public void Change(Action<ExcelOperator> edit, string id = "F1")
        {
            using var excel = new ExcelOperator();
            excel.Open(new MemoryStream(Items[id].Content));
            edit(excel);
            using var stream = new MemoryStream();
            excel.SaveAs(stream);
            Put(id, stream.ToArray());
        }

        public object? Read(string address, string id = "F1")
        {
            using var excel = new ExcelOperator();
            excel.Open(new MemoryStream(Items[id].Content));
            return excel.GetSheet("Sheet1").GetRange(address).Value;
        }

        private void Put(string id, byte[] content)
        {
            Items[id].Content = content;
            Items[id].Version++;
            Items[id].ContentVersion++;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            var entry = $"{request.Method} {url.Replace(Root, "")}";
            lock (Log) Log.Add(entry);
            bool isGraph = url.StartsWith(Root, StringComparison.Ordinal);
            // The token belongs to Microsoft Graph and to nobody else.
            Assert.Equal(isGraph ? Token : null, request.Headers.Authorization?.Parameter);
            var response = Before?.Invoke(request, entry) ?? await HandleAsync(request, url, isGraph);
            After?.Invoke(request, entry);
            return response;
        }

        private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, string url, bool isGraph)
        {
            var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync();
            if (!isGraph) return Transfer(request, url, body);
            var path = Uri.UnescapeDataString(url[Root.Length..]);
            if (path.StartsWith("shares/", StringComparison.Ordinal))
            {
                var token = path.Split('/')[1][2..].Replace('-', '+').Replace('_', '/');
                var shared = Encoding.UTF8.GetString(Convert.FromBase64String(token.PadRight((token.Length + 3) / 4 * 4, '=')));
                return shared == FileUrl ? Json(200, Describe("F1")) : shared == FolderUrl ? Json(200, """{"id":"ROOT","folder":{},"parentReference":{"driveId":"D1"}}""") : Error(404, "itemNotFound");
            }
            if (path == "sites/contoso.sharepoint.com:/sites/Sales") return Json(200, """{"id":"S1"}""");
            if (path == "sites/S1/drive") return Json(200, """{"id":"D1"}""");
            if (path == "sites/S1/drives") return Json(200, $$"""{"value":[{"id":"D0","name":"Other","webUrl":"https://contoso.sharepoint.com/sites/Sales/Other"}],"@odata.nextLink":"{{Root}}sites/S1/drives?page=2"}""");
            if (path == "sites/S1/drives?page=2") return Json(200, """{"value":[{"id":"D1","name":"ドキュメント","webUrl":"https://contoso.sharepoint.com/sites/Sales/Shared%20Documents"}]}""");
            if (path.EndsWith("/createUploadSession", StringComparison.Ordinal)) return CreateSession(request, path[..^20], body);
            if (path.StartsWith("drives/D1/root:/", StringComparison.Ordinal)) return Find(path[16..]) is { } found ? Json(200, Describe(found)) : Error(404, "itemNotFound");
            var parts = path.Split('/', 5);
            if (parts is not ["drives", "D1", "items", _, ..] || !Items.ContainsKey(parts[3])) return Error(404, "itemNotFound");
            var rest = parts.Length > 4 ? parts[4] : "";
            if (rest == "") return Json(200, Describe(parts[3]));
            if (rest == "content") return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Items[parts[3]].Content) };
            if (rest is "checkout" or "checkin" or "discardCheckout") return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (rest.StartsWith("workbook/", StringComparison.Ordinal)) return Workbook!(request, rest[9..], Encoding.UTF8.GetString(body));
            return Error(400, "invalidRequest");
        }

        private HttpResponseMessage CreateSession(HttpRequestMessage request, string target, byte[] body)
        {
            var behavior = JsonNode.Parse(body)!["item"]!["@microsoft.graph.conflictBehavior"]!.GetValue<string>();
            var (id, name) = Resolve(target);
            if (request.Headers.TryGetValues("If-Match", out var tags) && tags.Single() != ETag(id!)) return Error(412, "resourceModified");
            if (id != null && behavior == "fail") return Error(409, "nameAlreadyExists");
            var key = (_next++).ToString();
            _uploads[key] = new Session { Id = id, Name = name };
            return Json(200, $$"""{"uploadUrl":"{{Upload}}{{key}}","expirationDateTime":"2030-01-01T00:00:00Z"}""");
        }

        private (string? Id, string Name) Resolve(string target)
        {
            var parts = target.Split(':');
            if (parts.Length == 1) return (target.Split('/')[^1], "");
            var name = parts[1].TrimStart('/');
            return (Find(name), name);
        }

        private string? Find(string name) => Items.FirstOrDefault(i => i.Value.Name == name).Key;

        private HttpResponseMessage Transfer(HttpRequestMessage request, string url, byte[] body)
        {
            var key = url[Upload.Length..];
            if (!_uploads.TryGetValue(key, out var session)) return Error(404, "itemNotFound");
            if (request.Method == HttpMethod.Delete)
            {
                _uploads.Remove(key);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Put)
            {
                var range = request.Content!.Headers.ContentRange!;
                Assert.Equal(body.Length, range.To - range.From + 1);
                if (range.From != session.Received) return Error(416, "invalidRange");
                Assert.True(body.Length < 60 * 1024 * 1024 && (range.To + 1 == range.Length || body.Length % (320 * 1024) == 0));
                session.Content ??= new byte[range.Length!.Value];
                body.CopyTo(session.Content, session.Received);
                session.Received += body.Length;
                if (session.Received == session.Content.Length)
                {
                    _uploads.Remove(key);
                    if (session.Id != null) Put(session.Id, session.Content);
                    else Items[session.Id = "N" + _next++] = new Item { Name = session.Name, Content = session.Content };
                    return Json(200, Describe(session.Id));
                }
            }
            return Json(request.Method == HttpMethod.Get ? 200 : 202, $$"""{"nextExpectedRanges":["{{session.Received}}-"]}""");
        }

        private string ETag(string id) => $"\"{{{id}}},{Items[id].Version}\"";

        private string Describe(string id) => new JsonObject
        {
            ["id"] = id, ["name"] = Items[id].Name, ["webUrl"] = FileUrl, ["size"] = Items[id].Content.Length, ["eTag"] = ETag(id), ["cTag"] = $"\"c:{{{id}}},{Items[id].ContentVersion}\"",
            ["lastModifiedDateTime"] = "2026-01-02T03:04:05Z", ["lastModifiedBy"] = new JsonObject { ["user"] = new JsonObject { ["displayName"] = "Hanako" } },
            ["parentReference"] = new JsonObject { ["driveId"] = "D1" }, ["file"] = new JsonObject(),
        }.ToJsonString();

        public static HttpResponseMessage Json(int status, string json) => new((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        public static HttpResponseMessage Error(int status, string code, int? retryAfter = null)
        {
            var error = new JsonObject { ["code"] = "general", ["message"] = "Something.", ["innerError"] = new JsonObject { ["code"] = code } };
            var response = Json(status, new JsonObject { ["error"] = error }.ToJsonString());
            if (retryAfter is { } seconds) response.Headers.Add("Retry-After", seconds.ToString());
            return response;
        }
    }

    /// <summary>A clock on which waiting takes no time; it remembers how long the waits were.</summary>
    internal sealed class InstantTime : TimeProvider
    {
        private long _now = DateTimeOffset.UnixEpoch.AddYears(60).Ticks;

        public List<TimeSpan> Waits { get; } = [];

        /// <summary>Called when somebody waits.</summary>
        public Action? Waiting { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _now;
        public override DateTimeOffset GetUtcNow() => new(_now, TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add(dueTime);
            _now += dueTime.Ticks;
            Waiting?.Invoke();
            return System.CreateTimer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }
}
