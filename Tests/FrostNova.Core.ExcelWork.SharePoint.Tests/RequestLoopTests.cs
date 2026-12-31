using System.Text.Json.Nodes;
using System.Threading.Channels;
using FrostNova.Core.ExcelWork.SharePoint.Host;

namespace FrostNova.Core.ExcelWork.SharePoint.Tests
{
    public class RequestLoopTests
    {
        /// <summary>The other side of the standard input and output.</summary>
        private sealed class Peer : TextReader
        {
            private readonly Channel<string> _requests = Channel.CreateUnbounded<string>(), _answers = Channel.CreateUnbounded<string>();
            private readonly Task _loop;

            public Peer(FakeGraph graph, Action<SharePointOptions>? change = null, bool withToken = true)
            {
                var options = new SharePointOptions { HttpClient = new HttpClient(graph), TimeProvider = graph.Time };
                change?.Invoke(options);
                _loop = new RequestLoop(this, new Lines(_answers.Writer), options).RunAsync();
                if (withToken) Send("""{"id":"t","method":"setToken","params":{"token":"token-1"}}""");
                if (withToken) Assert.Equal("""{"id":"t","result":null}""", ReadAsync().Result.ToJsonString());
            }

            private sealed class Lines(ChannelWriter<string> lines) : StringWriter
            {
                public override void Write(char value)
                {
                    Assert.Equal('\n', value);
                    lines.TryWrite(ToString());
                    GetStringBuilder().Clear();
                }
            }

            public override async Task<string?> ReadLineAsync() => await _requests.Reader.WaitToReadAsync() && _requests.Reader.TryRead(out var line) ? line : null;

            public void Send(string line) => _requests.Writer.TryWrite(line);

            public async Task<JsonNode> ReadAsync() => JsonNode.Parse(await _answers.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(20)))!;

            public async Task<JsonNode> CallAsync(string method, JsonObject parameters)
            {
                Send(new JsonObject { ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString());
                return await ReadAsync();
            }

            public async Task<JsonNode> ResultAsync(string method, JsonObject parameters)
            {
                var answer = await CallAsync(method, parameters);
                Assert.Null(answer["error"]?.ToJsonString());
                return answer["result"]!;
            }

            public async Task<string> ErrorAsync(string method, JsonObject parameters) => (await CallAsync(method, parameters))["error"]!["type"]!.GetValue<string>();

            public async Task EndAsync()
            {
                _requests.Writer.TryComplete();
                await _loop.WaitAsync(TimeSpan.FromSeconds(20));
            }
        }

        private static JsonObject File(params (string Name, JsonNode? Value)[] more)
        {
            var result = new JsonObject { ["file"] = FakeGraph.FileUrl };
            foreach (var (name, value) in more) result[name] = value;
            return result;
        }

        [Fact]
        public async Task Upload_ReplacesOnlyTheVersionItIsBasedOn()
        {
            var graph = FakeGraph.WithBook();
            var peer = new Peer(graph);
            var read = await peer.ResultAsync("download", File());
            Assert.Equal(("book.xlsx", "Hanako"), (read["name"]!.GetValue<string>(), read["lastModifiedBy"]!.GetValue<string>()));
            Assert.Equal(graph.Book.Content, Convert.FromBase64String(read["content"]!.GetValue<string>()));

            var mine = Convert.ToBase64String(FakeGraph.Workbook1(e => e.GetSheet("Sheet1").GetRange("A1").Value = "mine"));
            var saved = await peer.ResultAsync("upload", File(("content", mine), ("version", read["version"]!.DeepClone())));
            Assert.Equal("mine", graph.Read("A1"));
            Assert.NotEqual(read["version"]!.GetValue<string>(), saved["version"]!.GetValue<string>());
            // The version that is answered is the one to go on with.
            await peer.ResultAsync("upload", File(("content", mine), ("version", saved["version"]!.DeepClone())));

            graph.Change(e => e.GetSheet("Sheet1").GetRange("A1").Value = "theirs");
            Assert.Equal("conflict", await peer.ErrorAsync("upload", File(("content", mine), ("version", saved["version"]!.DeepClone()))));
            Assert.Equal("invalidRequest", await peer.ErrorAsync("upload", File(("content", mine))));
            Assert.Equal("invalidRequest", await peer.ErrorAsync("upload", File(("content", ""), ("overwrite", true))));
            Assert.Equal("theirs", graph.Read("A1"));
            await peer.ResultAsync("upload", File(("content", mine), ("overwrite", true)));
            Assert.Equal("mine", graph.Read("A1"));
            await peer.EndAsync();
        }

        [Fact]
        public async Task Upload_NoticesAChangeWhileTheFileIsLocked()
        {
            var graph = FakeGraph.WithBook();
            var peer = new Peer(graph);
            var version = (await peer.ResultAsync("info", File()))["version"]!.DeepClone();
            bool locked = true;
            graph.Before = (_, entry) => locked && entry.EndsWith("createUploadSession") ? FakeGraph.Error(423, "resourceLocked") : null;
            graph.Time.Waiting = () =>
            {
                if (!locked) return;
                locked = false;
                graph.Change(e => e.GetSheet("Sheet1").GetRange("A1").Value = "theirs");
            };
            Assert.Equal("conflict", await peer.ErrorAsync("upload", File(("content", "AAAA"), ("version", version))));
            Assert.Equal("theirs", graph.Read("A1"));
            await peer.EndAsync();
        }

        [Fact]
        public async Task Files_OnTheDisk()
        {
            var graph = FakeGraph.WithBook(e => e.GetSheet("Sheet1").GetRange("A1").Value = "売上");
            var peer = new Peer(graph);
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".xlsx");
            try
            {
                var place = new JsonObject { ["site"] = "https://contoso.sharepoint.com/sites/Sales", ["path"] = "book.xlsx", ["library"] = "ドキュメント" };
                var read = await peer.ResultAsync("download", new JsonObject { ["file"] = place.DeepClone(), ["saveTo"] = path });
                Assert.Null(read["content"]);
                Assert.Equal(graph.Book.Content, System.IO.File.ReadAllBytes(path));

                var created = await peer.ResultAsync("create", new JsonObject { ["folder"] = FakeGraph.FolderUrl, ["name"] = "新規.xlsx", ["readFrom"] = path });
                Assert.Equal("新規.xlsx", created["name"]!.GetValue<string>());
                Assert.Equal("売上", graph.Read("A1", graph.Items.Single(i => i.Value.Name == "新規.xlsx").Key));
                Assert.Equal("conflict", await peer.ErrorAsync("create", new JsonObject { ["file"] = place.DeepClone(), ["readFrom"] = path }));
                await peer.ResultAsync("create", new JsonObject { ["file"] = place.DeepClone(), ["readFrom"] = path, ["overwrite"] = true });
            }
            finally
            {
                System.IO.File.Delete(path);
            }
            Assert.Equal("localFile", await peer.ErrorAsync("upload", File(("readFrom", path), ("overwrite", true))));
            await peer.EndAsync();
        }

        [Fact]
        public async Task Cells_OfAnOpenWorkbook()
        {
            var graph = FakeGraph.WithBook();
            var sent = new List<string>();
            graph.Workbook = (request, path, body) =>
            {
                if (path == "createSession") return FakeGraph.Json(201, """{"id":"s"}""");
                sent.Add($"{request.Method} {path} {body}");
                return path.Contains("$select=values") ? FakeGraph.Json(200, """{"values":[[1.5,"",true]],"text":[["¥2","","TRUE"]],"formulas":[["=A2","",true]],"valueTypes":[["Double","Empty","Boolean"]]}""") : FakeGraph.Json(200, "{}");
            };
            var peer = new Peer(graph);
            var workbook = (await peer.ResultAsync("openLive", File()))["workbook"]!.GetValue<string>();
            JsonObject On(string json)
            {
                var parameters = JsonNode.Parse(json)!.AsObject();
                parameters["workbook"] = workbook;
                return parameters;
            }
            var cells = await peer.ResultAsync("readCells", On("""{"sheet":"Sheet1","address":"A1:C1"}"""));
            Assert.Equal("""{"address":"A1:C1","values":[[1.5,null,true]],"text":[["¥2","","TRUE"]],"formulas":[["=A2","","TRUE"]]}""", cells.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            sent.Clear();
            Assert.Null((await peer.CallAsync("writeCells", On("""{"sheet":"Sheet1","cell":"B3","values":[[1.5,null,"abc"],[{"date":"2026-01-02T12:00"},true,0.1]]}""")))["error"]);
            Assert.Null((await peer.CallAsync("writeFormulas", On("""{"sheet":"Sheet1","cell":"A1","formulas":[["=SUM(B1:B3)",null]]}""")))["error"]);
            Assert.Null((await peer.CallAsync("addRows", On("""{"table":"Orders","rows":[["abc",3]]}""")))["error"]);
            Assert.Equal(
            [
                """PATCH worksheets/Sheet1/range(address='B3:D4') {"values":[[1.5,null,"abc"],[46024.5,true,0.1]]}""",
                """PATCH worksheets/Sheet1/range(address='A1:B1') {"formulas":[["=SUM(B1:B3)",null]]}""",
                """POST tables/Orders/rows {"values":[["abc",3]]}""",
            ], sent);
            sent.Clear();
            // JSON.stringify writes a Date in UTC, which is not what the cell should show.
            Assert.Equal("invalidRequest", await peer.ErrorAsync("writeCells", On("""{"sheet":"Sheet1","cell":"B3","values":[[{"date":"2026-01-01T15:00:00.000Z"}]]}""")));
            Assert.Equal("invalidRequest", await peer.ErrorAsync("writeCells", On("""{"sheet":"Sheet1","cell":"B3","values":[[1,2],[3]]}""")));
            Assert.Equal("invalidRequest", await peer.ErrorAsync("writeCells", On("""{"sheet":"Sheet1","cell":"B3","values":[1]}""")));
            Assert.Empty(sent);
            await peer.CallAsync("closeLive", On("{}"));
            Assert.Equal("invalidRequest", await peer.ErrorAsync("sheetNames", On("{}")));
            // One that is left open is closed at the end.
            await peer.ResultAsync("openLive", File());
            sent.Clear();
            await peer.EndAsync();
            Assert.StartsWith("POST closeSession", sent.Single());
        }

        [Fact]
        public async Task Token_IsAskedForOnce_AndAgainWhenItIsRefusedOrOld()
        {
            var graph = FakeGraph.WithBook();
            var peer = new Peer(graph, withToken: false);
            peer.Send(new JsonObject { ["id"] = 1, ["method"] = "info", ["params"] = File() }.ToJsonString());
            Assert.Equal("""{"event":"tokenNeeded"}""", (await peer.ReadAsync()).ToJsonString());
            // A second request waits for the same token.
            peer.Send(new JsonObject { ["id"] = 2, ["method"] = "info", ["params"] = File() }.ToJsonString());
            peer.Send(new JsonObject { ["id"] = 3, ["method"] = "setToken", ["params"] = new JsonObject { ["token"] = FakeGraph.Token, ["expiresOn"] = graph.Time.GetUtcNow().AddMinutes(10).ToString("O") } }.ToJsonString());
            var answers = new[] { await peer.ReadAsync(), await peer.ReadAsync(), await peer.ReadAsync() };
            Assert.All(answers, a => Assert.True(a["error"] == null && a["event"] == null));
            Assert.Equal([1, 2, 3], answers.Select(a => a["id"]!.GetValue<int>()).Order());

            graph.Before = (_, _) => FakeGraph.Error(401, "InvalidAuthenticationToken");
            Assert.Equal("sharePoint", await peer.ErrorAsync("info", File()));
            graph.Before = null;
            Assert.Equal("tokenNeeded", (await peer.CallAsync("info", File()))["event"]!.GetValue<string>());
            peer.Send(new JsonObject { ["id"] = 4, ["method"] = "setToken", ["params"] = new JsonObject { ["token"] = FakeGraph.Token, ["expiresOn"] = graph.Time.GetUtcNow().AddSeconds(30).ToString("O") } }.ToJsonString());
            Assert.All(new[] { await peer.ReadAsync(), await peer.ReadAsync() }, a => Assert.Null(a["error"]));
            Assert.Equal("tokenNeeded", (await peer.CallAsync("info", File()))["event"]!.GetValue<string>());
            // Nobody can answer any more.
            var end = peer.EndAsync();
            Assert.Equal("token", (await peer.ReadAsync())["error"]!["type"]!.GetValue<string>());
            await end;
        }

        [Fact]
        public async Task Cancel_StopsARequest_WhileOthersGoOn()
        {
            var graph = FakeGraph.WithBook();
            var peer = new Peer(graph);
            // Waits for a token, which is a place where it can stay as long as it likes.
            graph.Before = (_, _) => FakeGraph.Error(401, "InvalidAuthenticationToken");
            await peer.ErrorAsync("info", File());
            graph.Time.Waiting = null;
            peer.Send(new JsonObject { ["id"] = "slow", ["method"] = "checkOut", ["params"] = File() }.ToJsonString());
            Assert.Equal("tokenNeeded", (await peer.ReadAsync())["event"]!.GetValue<string>());
            peer.Send("""{"id":2,"method":"cancel","params":{"id":"slow"}}""");
            var answers = new[] { await peer.ReadAsync(), await peer.ReadAsync() };
            Assert.True(answers.Single(a => a["id"]!.ToString() == "2")["result"]!.GetValue<bool>());
            var error = answers.Single(a => a["id"]!.ToString() == "slow")["error"]!;
            Assert.Equal(("canceled", true), (error["type"]!.GetValue<string>(), error["isOutcomeUnknown"]!.GetValue<bool>()));
            await peer.EndAsync();
        }

        [Theory]
        [InlineData("nonsense")]
        [InlineData("[]")]
        [InlineData("""{"method":"info"}""")]
        [InlineData("""{"id":{},"method":"info"}""")]
        [InlineData("""{"id":1}""")]
        [InlineData("""{"id":1,"method":"delete"}""")]
        [InlineData("""{"id":1,"method":"info"}""")]
        [InlineData("""{"id":1,"method":"info","params":{"file":5}}""")]
        [InlineData("""{"id":1,"method":"info","params":{"file":"C:\\book.xlsx"}}""")]
        public async Task WrongRequests_AreAnswered_AndDoNotEndTheProgram(string line)
        {
            var peer = new Peer(FakeGraph.WithBook());
            peer.Send(line);
            Assert.Equal("invalidRequest", (await peer.ReadAsync())["error"]!["type"]!.GetValue<string>());
            await peer.ResultAsync("info", File());
            await peer.EndAsync();
        }
    }
}
