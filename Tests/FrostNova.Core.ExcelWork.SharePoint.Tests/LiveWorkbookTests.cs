using System.Text.Json;
using System.Text.Json.Nodes;

namespace FrostNova.Core.ExcelWork.SharePoint.Tests
{
    public class LiveWorkbookTests
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private readonly FakeGraph _graph = FakeGraph.WithBook();
        private readonly List<(string Path, string Body)> _sent = [];
        private int _sessions;

        private async Task<LiveWorkbook> OpenAsync(Func<string, string, HttpResponseMessage?>? answer = null)
        {
            _graph.Workbook = (request, path, body) =>
            {
                if (path == "createSession")
                {
                    Assert.True(JsonNode.Parse(body)!["persistChanges"]!.GetValue<bool>());
                    return FakeGraph.Json(201, $$"""{"id":"session-{{++_sessions}}","persistChanges":true}""");
                }
                Assert.Equal($"session-{_sessions}", request.Headers.GetValues("workbook-session-id").Single());
                if (path == "closeSession") return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
                _sent.Add((request.Method + " " + path, body));
                return answer?.Invoke(path, body) ?? FakeGraph.Json(200, "{}");
            };
            return await (await _graph.Client().GetFileAsync(FakeGraph.FileUrl, Cancel)).OpenLiveAsync(Cancel);
        }

        [Fact]
        public async Task Write_SendsValuesAsTheyAre()
        {
            await using (var live = await OpenAsync())
            {
                await live.WriteAsync("売上 1", "B3", new object?[,]
                {
                    { 1.5, "abc", null, true, "" },
                    { "001", "=1+1", "2026/1/2", "true", "'x" },
                    { new DateTime(2026, 1, 2, 12, 0, 0), new DateOnly(1900, 1, 1), new TimeOnly(6, 0), TimeSpan.FromHours(36), 0.1f },
                }, Cancel);
                await live.WriteAsync("Sheet1", "A1", 5, Cancel);
                await live.WriteFormulasAsync("Sheet1", "C1", new[,] { { "=SUM(A1:B1)", null } }, Cancel);
            }
            Assert.Equal("PATCH worksheets/売上 1/range(address='B3:F5')", _sent[0].Path);
            Assert.Equal("""{"values":[[1.5,"abc",null,true,""],["'001","'=1+1","'2026/1/2","'true","''x"],[46024.5,1,0.25,1.5,0.1]]}""", System.Text.RegularExpressions.Regex.Unescape(_sent[0].Body));
            Assert.Equal(("PATCH worksheets/Sheet1/range(address='A1')", """{"values":[[5]]}"""), _sent[1]);
            Assert.Equal(("PATCH worksheets/Sheet1/range(address='C1:D1')", """{"formulas":[["=SUM(A1:B1)",null]]}"""), _sent[2]);
            Assert.EndsWith("closeSession", _graph.Log[^1]);
        }

        [Fact]
        public async Task Write_SendsNothing_WhenAValueCannotBeWritten()
        {
            await using var live = await OpenAsync();
            var values = new object?[30000, 1];
            values[29999, 0] = double.NaN;
            await Assert.ThrowsAsync<ArgumentException>(() => live.WriteAsync("Sheet1", "A1", values, Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => live.WriteAsync("Sheet1", "A1048576", new object?[2, 1], Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => live.WriteAsync("Sheet1", "A:A", 1, Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => live.WriteFormulasAsync("Sheet1", "A1", new[,] { { "1+1" } }, Cancel));
            Assert.Empty(_sent);
        }

        [Fact]
        public async Task LargeRanges_AreDivided()
        {
            await using var live = await OpenAsync((path, _) =>
            {
                if (path.StartsWith("worksheets/Sheet1/usedRange")) return FakeGraph.Json(200, """{"address":"'It''s'!A1:B25000"}""");
                if (!path.Contains("?$select=values")) return null;
                var rows = path.Split('\'')[1].Split(':').Select(a => int.Parse(a[1..])).ToArray();
                JsonArray Grid(Func<int, JsonNode?[]> row) => new([.. Enumerable.Range(rows[0], rows[1] - rows[0] + 1).Select(r => new JsonArray(row(r)))]);
                return FakeGraph.Json(200, new JsonObject
                {
                    ["values"] = Grid(r => [r, ""]), ["text"] = Grid(r => [r + "円", ""]), ["formulas"] = Grid(r => ["=ROW()", ""]), ["valueTypes"] = Grid(_ => ["Double", "Empty"]),
                }.ToJsonString());
            });
            var cells = await live.ReadAsync("Sheet1", cancel: Cancel);
            Assert.Equal(("A1:B25000", 25000d, null, "25000円", "=ROW()"), (cells.Address, cells.Values[24999, 0], cells.Values[24999, 1], cells.Text[24999, 0], cells.Formulas[0, 0]));
            Assert.Equal(["A1:B10000", "A10001:B20000", "A20001:B25000"], _sent.Skip(1).Select(s => s.Path.Split('\'')[1]));
            _sent.Clear();
            await live.WriteAsync("Sheet1", "Z2", new object?[25000, 2], Cancel);
            Assert.Equal(["Z2:AA10001", "Z10002:AA20001", "Z20002:AA25001"], _sent.Select(s => s.Path.Split('\'')[1]));
        }

        [Fact]
        public async Task AddRows_AreNeverSentTwice()
        {
            int status = 201;
            await using var live = await OpenAsync((_, _) => status == 201 ? FakeGraph.Json(201, "{}") : FakeGraph.Error(status, "gatewayTimeoutUncategorized"));
            await live.AddRowsAsync("Orders", [["A", 1], ["B", 2]], Cancel);
            Assert.Equal(("POST tables/Orders/rows", """{"values":[["A",1],["B",2]]}"""), _sent.Single());
            status = 504;
            var error = await Assert.ThrowsAsync<SharePointException>(() => live.AddRowsAsync("Orders", [["C", 3]], Cancel));
            Assert.True(error.IsOutcomeUnknown);
            Assert.Equal(2, _sent.Count);
            await Assert.ThrowsAsync<ArgumentException>(() => live.AddRowsAsync("Orders", [["C", 3], ["D"]], Cancel));
        }

        [Fact]
        public async Task LostSession_IsReplaced_ButAMissingSheetIsReported()
        {
            var code = "invalidSessionReCreatable";
            await using var live = await OpenAsync((_, _) => code == "" ? null : FakeGraph.Error(code == "accessConflict" ? 409 : 404, Interlocked.Exchange(ref code, "")));
            await live.AddRowsAsync("Orders", [["A"]], Cancel);
            Assert.Equal((2, 2), (_sessions, _sent.Count));
            code = "itemNotFound";
            await Assert.ThrowsAsync<SharePointException>(() => live.WriteAsync("None", "A1", 1, Cancel));
            Assert.Equal(2, _sessions);
            code = "accessConflict";
            await Assert.ThrowsAsync<SharePointLockedException>(() => live.WriteAsync("Sheet1", "A1", 1, Cancel));
        }

        [Fact]
        public async Task SlowOpening_IsWaitedFor()
        {
            int asked = 0;
            _graph.Workbook = (_, path, _) =>
            {
                var item = "https://graph.microsoft.com/v1.0/drives/D1/items/F1/workbook/";
                if (path == "createSession")
                {
                    var response = FakeGraph.Json(202, "");
                    response.Headers.Location = new Uri(item + "operations/1");
                    return response;
                }
                if (path == "operations/1") return FakeGraph.Json(200, ++asked < 3 ? """{"status":"running"}""" : $$"""{"status":"succeeded","resourceLocation":"{{item}}sessionInfoResource(key='k')"}""");
                if (path.StartsWith("sessionInfo")) return FakeGraph.Json(200, """{"id":"s"}""");
                return FakeGraph.Json(200, """{"value":[{"name":"Sheet1"},{"name":"集計"}]}""");
            };
            var file = await _graph.Client().GetFileAsync(FakeGraph.FileUrl, Cancel);
            await using (var live = await file.OpenLiveAsync(Cancel)) Assert.Equal(["Sheet1", "集計"], await live.GetSheetNamesAsync(Cancel));
            Assert.Equal(3, asked);

            // An address on another server never gets the token.
            _graph.Workbook = (_, _, _) =>
            {
                var response = FakeGraph.Json(202, "");
                response.Headers.Location = new Uri("https://example.com/operations/1");
                return response;
            };
            await Assert.ThrowsAsync<SharePointException>(() => file.OpenLiveAsync(Cancel));
            Assert.DoesNotContain(_graph.Log, l => l.Contains("example.com"));
        }
    }
}
