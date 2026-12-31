namespace FrostNova.Core.ExcelWork.SharePoint.Tests
{
    public class FileTests
    {
        private static CancellationToken Cancel => TestContext.Current.CancellationToken;

        private static Task<SharePointFile> FileOf(SharePointClient client) => client.GetFileAsync(FakeGraph.FileUrl, Cancel);

        [Fact]
        public async Task Edit_SavesTheWorkbook()
        {
            var graph = FakeGraph.WithBook(e => e.GetSheet("Sheet1").GetRange("A1").Value = "old");
            using var client = graph.Client();
            var file = await FileOf(client);
            Assert.Equal(("book.xlsx", "Hanako"), (file.Name, file.LastModifiedBy));
            var before = file.ContentVersion;
            await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("B1").Value = 5, cancel: Cancel);
            Assert.Equal(("old", 5d), (graph.Read("A1"), Convert.ToDouble(graph.Read("B1"))));
            Assert.NotEqual(before, file.ContentVersion);
            await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("B1").Value = 6, cancel: Cancel);
            Assert.Equal(6d, Convert.ToDouble(graph.Read("B1")));
        }

        [Fact]
        public async Task Edit_RunsAgainOnTheNewVersion_WhenSomebodySavedInBetween()
        {
            var graph = FakeGraph.WithBook(e => e.GetSheet("Sheet1").GetRange("A1").Value = 1);
            using var client = graph.Client();
            int runs = 0;
            await (await FileOf(client)).EditAsync(e =>
            {
                if (++runs <= 2) graph.Change(o => o.GetSheet("Sheet1").GetRange("A1").Value = runs * 10);
                var cell = e.GetSheet("Sheet1").GetRange("A1");
                e.GetSheet("Sheet1").GetRange("B1").Value = Convert.ToDouble(cell.Value) + 1;
            }, cancel: Cancel);
            Assert.Equal((3, 20d, 21d), (runs, Convert.ToDouble(graph.Read("A1")), Convert.ToDouble(graph.Read("B1"))));
        }

        [Fact]
        public async Task Edit_GivesUp_WhenTheFileNeverRests()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client(o => o.ConflictRetries = 2);
            int runs = 0;
            var file = await FileOf(client);
            await Assert.ThrowsAsync<SharePointConflictException>(() => file.EditAsync(_ => graph.Change(o => o.GetSheet("Sheet1").GetRange("A1").Value = ++runs), cancel: Cancel));
            Assert.Equal((3, 3d), (runs, Convert.ToDouble(graph.Read("A1"))));
        }

        [Fact]
        public async Task Save_RefusesToOverwrite_UnlessAsked()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client();
            using var workbook = await (await FileOf(client)).OpenAsync(cancel: Cancel);
            workbook.Excel.GetSheet("Sheet1").GetRange("A1").Value = "mine";
            graph.Change(o => o.GetSheet("Sheet1").GetRange("A1").Value = "theirs");
            for (int i = 0; i < 2; i++) await Assert.ThrowsAsync<SharePointConflictException>(() => workbook.SaveAsync(cancel: Cancel));
            Assert.Equal("theirs", graph.Read("A1"));
            await workbook.SaveAsync(overwrite: true, cancel: Cancel);
            Assert.Equal("mine", graph.Read("A1"));
            await workbook.SaveAsync(cancel: Cancel);
        }

        [Fact]
        public async Task Save_IsNotStopped_WhenOnlyThePropertiesChanged()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client();
            using var workbook = await (await FileOf(client)).OpenAsync(cancel: Cancel);
            workbook.Excel.GetSheet("Sheet1").GetRange("A1").Value = "mine";
            graph.Book.Version++;
            await workbook.SaveAsync(cancel: Cancel);
            Assert.Equal("mine", graph.Read("A1"));
        }

        [Fact]
        public async Task Save_WaitsForALock_AndKeepsWhatTheOtherSaved()
        {
            var graph = FakeGraph.WithBook();
            bool locked = true;
            graph.Before = (_, entry) => locked && entry.EndsWith("createUploadSession") ? FakeGraph.Error(423, "resourceLocked") : null;
            graph.Time.Waiting = () =>
            {
                if (!locked || graph.Time.Waits.Count < 3) return;
                locked = false;
                graph.Change(o => o.GetSheet("Sheet1").GetRange("A1").Value = "theirs");
            };
            using var client = graph.Client();
            await (await FileOf(client)).EditAsync(e => e.GetSheet("Sheet1").GetRange("B1").Value = "mine", cancel: Cancel);
            Assert.Equal(("theirs", "mine"), (graph.Read("A1"), graph.Read("B1")));
        }

        [Fact]
        public async Task Save_ReportsALock_AfterTheTimeout()
        {
            var graph = FakeGraph.WithBook();
            graph.Before = (_, entry) => entry.EndsWith("createUploadSession") ? FakeGraph.Error(423, "resourceLocked") : null;
            using var client = graph.Client(o => o.LockTimeout = TimeSpan.FromSeconds(20));
            var file = await FileOf(client);
            var error = await Assert.ThrowsAsync<SharePointLockedException>(() => file.EditAsync(_ => { }, cancel: Cancel));
            Assert.Equal((423, "resourceLocked"), (error.StatusCode, error.Code));
            Assert.Equal(20, graph.Time.Waits.Sum(w => w.TotalSeconds));
        }

        private static void Fill(ExcelOperator excel)
        {
            // Text that does not compress, so that the file needs three fragments.
            var random = new Random(1);
            var bytes = new byte[15000];
            for (int row = 1; row <= 1400; row++)
            {
                random.NextBytes(bytes);
                excel.GetSheet("Sheet1").GetRange("B" + row).Value = Convert.ToBase64String(bytes);
            }
        }

        [Fact]
        public async Task LargeFile_SurvivesABrokenConnection_AndIsCheckedBeforeTheEnd()
        {
            var graph = FakeGraph.WithBook(Fill);
            using var client = graph.Client();
            using var workbook = await (await FileOf(client)).OpenAsync(cancel: Cancel);
            workbook.Excel.GetSheet("Sheet1").GetRange("A1").Value = 1;
            int puts = 0;
            // The second fragment arrives, its answer does not.
            graph.After = (_, entry) => { if (entry.StartsWith("PUT") && ++puts == 2) throw new HttpRequestException("lost"); };
            await workbook.SaveAsync(cancel: Cancel);
            Assert.Equal(3, puts);
            Assert.Equal(1d, Convert.ToDouble(graph.Read("A1")));

            // Somebody saves while the fragments are on their way.
            puts = 0;
            graph.After = (_, entry) => { if (entry.StartsWith("PUT") && ++puts == 1) graph.Book.ContentVersion = graph.Book.Version = 50; };
            await Assert.ThrowsAsync<SharePointConflictException>(() => workbook.SaveAsync(cancel: Cancel));
            Assert.Equal((2, 50), (puts, graph.Book.Version));
            Assert.StartsWith("DELETE", graph.Log[^2]);
        }

        [Fact]
        public async Task LostAnswerToTheLastFragment_IsNotGuessed()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client();
            var file = await FileOf(client);
            int runs = 0;
            graph.After = (_, entry) => { if (entry.StartsWith("PUT")) throw new HttpRequestException("lost"); };
            var error = await Assert.ThrowsAsync<SharePointException>(() => file.EditAsync(e => { runs++; e.GetSheet("Sheet1").GetRange("A1").Value = "saved"; }, cancel: Cancel));
            Assert.True(error.IsOutcomeUnknown);
            Assert.Equal((1, "saved"), (runs, graph.Read("A1")));

            // The fragment never arrived and the session ended: nothing was saved, so it is sent again.
            graph.After = null;
            int puts = 0;
            graph.Before = (request, entry) =>
            {
                if (!entry.StartsWith("PUT") || puts++ > 0) return entry.StartsWith("GET https://contoso") ? FakeGraph.Error(404, "itemNotFound") : null;
                throw new HttpRequestException("lost");
            };
            await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("A1").Value = "again", cancel: Cancel);
            Assert.Equal((2, "again"), (puts, graph.Read("A1")));
        }

        [Fact]
        public async Task BusyServer_IsAskedAgain_AfterTheTimeItNames()
        {
            var graph = FakeGraph.WithBook();
            int refusals = 2;
            graph.Before = (_, _) => refusals-- > 0 ? FakeGraph.Error(429, "tooManyRequests", 7) : null;
            using var client = graph.Client();
            await FileOf(client);
            Assert.Equal([7, 7], graph.Time.Waits.Select(w => w.TotalSeconds));

            refusals = 100;
            var error = await Assert.ThrowsAsync<SharePointException>(() => FileOf(client));
            Assert.Equal(429, error.StatusCode);
        }

        [Fact]
        public async Task Create_MakesAFile_AndDoesNotReplaceOneByItself()
        {
            var graph = FakeGraph.WithBook(e => e.GetSheet("Sheet1").GetRange("A1").Value = "old");
            using var client = graph.Client();
            using var excel = new ExcelOperator();
            excel.Open();
            excel.GetSheet("Sheet1").GetRange("A1").Value = "new";
            var file = await client.CreateFileAsync(FakeGraph.FolderUrl, "報告 #1.xlsx", excel, cancel: Cancel);
            Assert.Equal("報告 #1.xlsx", file.Name);
            await Assert.ThrowsAsync<SharePointConflictException>(() => client.CreateFileAsync(FakeGraph.FolderUrl, "book.xlsx", excel, cancel: Cancel));
            Assert.Equal("old", graph.Read("A1"));
            await client.CreateFileAsync(FakeGraph.FolderUrl, "book.xlsx", excel, overwrite: true, cancel: Cancel);
            Assert.Equal("new", graph.Read("A1"));
            await client.CreateFileAsync("https://contoso.sharepoint.com/sites/Sales", "2026/plan.xlsx", null, excel, cancel: Cancel);
            Assert.Equal("2026/plan.xlsx", (await client.GetFileAsync("https://contoso.sharepoint.com/sites/Sales", "2026/plan.xlsx", cancel: Cancel)).Name);
        }

        [Fact]
        public async Task Library_IsFoundByNameOrAddress()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client();
            const string site = "https://contoso.sharepoint.com/sites/Sales";
            foreach (var library in new[] { "ドキュメント", "Shared Documents", null })
                Assert.Equal("book.xlsx", (await client.GetFileAsync(site, "book.xlsx", library, Cancel)).Name);
            var error = await Assert.ThrowsAsync<SharePointException>(() => client.GetFileAsync(site, "book.xlsx", "Missing", Cancel));
            Assert.Contains("Other, ドキュメント", error.Message);
        }

        [Fact]
        public async Task PasswordAndCheckOut()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client();
            var file = await FileOf(client);
            using (var workbook = await file.OpenAsync(cancel: Cancel))
            {
                workbook.Excel.GetSheet("Sheet1").GetRange("A1").Value = "secret";
                await workbook.SaveAsync(password: "pass", cancel: Cancel);
            }
            await Assert.ThrowsAsync<ExcelPasswordException>(() => file.OpenAsync(cancel: Cancel));
            await file.EditAsync(e => Assert.Equal("secret", e.GetSheet("Sheet1").GetRange("A1").Value), "pass", Cancel);
            await file.CheckOutAsync(Cancel);
            await file.CheckInAsync("done", Cancel);
            await file.DiscardCheckOutAsync(Cancel);
            Assert.Equal(["checkout", "checkin", "discardCheckout"], graph.Log.TakeLast(3).Select(l => l.Split('/')[^1]));
        }

        [Fact]
        public async Task Errors_NameTheReason()
        {
            var graph = FakeGraph.WithBook();
            using var client = graph.Client();
            Assert.Equal((404, "itemNotFound"), await Failure(() => client.GetFileAsync("https://contoso.sharepoint.com/none.xlsx", Cancel)));
            await Assert.ThrowsAsync<SharePointException>(() => client.GetFileAsync(FakeGraph.FolderUrl, Cancel));
            await Assert.ThrowsAsync<ArgumentException>(() => client.GetFileAsync("http://contoso.sharepoint.com/book.xlsx", Cancel));
            graph.Before = (_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = new StringContent("<html>proxy</html>") };
            Assert.Equal((403, ""), await Failure(() => FileOf(client)));

            static async Task<(int, string)> Failure(Func<Task> action)
            {
                var error = await Assert.ThrowsAsync<SharePointException>(action);
                return (error.StatusCode, error.Code);
            }
        }
    }
}
