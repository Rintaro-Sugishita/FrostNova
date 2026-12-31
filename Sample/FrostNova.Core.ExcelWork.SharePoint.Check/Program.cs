using System.Diagnostics;
using System.Text;
using Azure.Core;
using Azure.Identity;
using FrostNova.Core.ExcelWork;
using FrostNova.Core.ExcelWork.SharePoint;

// Tries FrostNova.Core.ExcelWork.SharePoint against a real SharePoint. It only touches files it created itself.
// The result it writes contains no address, name or token, so it can be passed on.

Console.OutputEncoding = Encoding.UTF8;
var report = new StringBuilder();
int failures = 0;

Say("SharePoint 対応の動作確認");
Console.WriteLine("指定したフォルダーに新しいファイルを 2 つ作って試します。既存のファイルには触りません。");
Console.WriteLine();
var folder = Ask("テスト用フォルダーのアドレス（「リンクのコピー」またはブラウザーのアドレス）");
var clientId = Ask("アプリ（クライアント）ID。アクセストークンを貼り付ける場合は空のまま Enter");
Func<CancellationToken, Task<string>> getToken;
if (clientId == "")
{
    Console.Write("アクセストークン（表示されません）: ");
    var token = ReadHidden();
    getToken = _ => Task.FromResult(token);
}
else
{
    var tenant = Ask("ディレクトリ（テナント）ID");
    var credential = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions { ClientId = clientId, TenantId = tenant, RedirectUri = new Uri("http://localhost") });
    var context = new TokenRequestContext(["https://graph.microsoft.com/Files.ReadWrite.All"]);
    getToken = async cancel => (await credential.GetTokenAsync(context, cancel)).Token;
}

using var client = new SharePointClient(getToken, new SharePointOptions { LockTimeout = TimeSpan.FromSeconds(20) });
var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
SharePointFile? file = null;

await Step("1 新しいファイルを作る", async () =>
{
    using var excel = new ExcelOperator();
    excel.Open();
    var sheet = excel.GetSheet("Sheet1");
    sheet.GetRange("A1").Value = "品名";
    sheet.GetRange("B1").Value = "数量";
    sheet.GetRange("A2").Value = "りんご";
    sheet.GetRange("B2").Value = 3;
    sheet.GetRange("D1").Formula = "SUM(B:B)";
    sheet.GetRange("A1:B2").CreateTable("Orders");
    file = await client.CreateFileAsync(folder, $"FrostNova確認-{stamp}.xlsx", excel);
    return $"{file.Size:N0} bytes";
});
if (file == null)
{
    Finish();
    return;
}
Console.WriteLine($"  作ったファイル: {file.WebUrl}");

await Step("2 同じ名前では作らせない", async () =>
{
    using var excel = new ExcelOperator();
    excel.Open();
    await Expect<SharePointConflictException>(() => client.CreateFileAsync(folder, $"FrostNova確認-{stamp}.xlsx", excel));
    return "";
});
await Step("3 ブラウザーのアドレスから開く", async () => (await client.GetFileAsync(file.WebUrl)).ContentVersion == file.ContentVersion ? "同じ版" : "版の番号が違う");
await Step("4 編集して保存（続けて 3 回）", async () =>
{
    for (int i = 1; i <= 3; i++) await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("F" + i).Value = i);
    return await Cells(file, "F1", "F2", "F3");
});
await Step("5 1 度開いて 2 回保存（10 秒あける）", async () =>
{
    using var workbook = await file.OpenAsync();
    workbook.Excel.GetSheet("Sheet1").GetRange("G1").Value = 1;
    await workbook.SaveAsync();
    var version = file.ContentVersion;
    await Task.Delay(TimeSpan.FromSeconds(10));
    await file.RefreshAsync();
    // SharePoint may work on a file after it was saved; that must not look like somebody else's change.
    var note = file.ContentVersion == version ? "版はそのまま" : "保存後に版が変わった";
    workbook.Excel.GetSheet("Sheet1").GetRange("G2").Value = 2;
    await workbook.SaveAsync();
    return note;
});
await Step("6 他の変更を上書きしない", async () =>
{
    using var workbook = await file.OpenAsync();
    await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("H1").Value = "他の人");
    workbook.Excel.GetSheet("Sheet1").GetRange("H1").Value = "自分";
    await Expect<SharePointConflictException>(() => workbook.SaveAsync());
    return await Cells(file, "H1");
});
await Step("7 20 MB を超えるファイル（分割送信）", async () =>
{
    using var excel = new ExcelOperator();
    excel.Open();
    var random = new Random(1);
    var bytes = new byte[15000];
    for (int row = 1; row <= 1400; row++)
    {
        random.NextBytes(bytes);
        excel.GetSheet("Sheet1").GetRange("B" + row).Value = Convert.ToBase64String(bytes);
    }
    var large = await client.CreateFileAsync(folder, $"FrostNova確認-{stamp}-大.xlsx", excel);
    await large.EditAsync(e => e.GetSheet("Sheet1").GetRange("A1").Value = "済");
    return $"{large.Size / 1048576.0:N1} MB, {await Cells(large, "A1")}";
});
await Step("8 チェックアウトとチェックイン", async () =>
{
    await file.CheckOutAsync();
    await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("I1").Value = "チェックアウト中");
    await file.CheckInAsync("確認");
    return await Cells(file, "I1");
});
await Step("9 サーバー上のブックに書き込む", LiveAsync);
// Shows whether the session on the server itself keeps the file locked for a while.
await Step("9-2 その直後にファイルごと編集して保存", async () =>
{
    var time = Stopwatch.StartNew();
    await RetryAsync(() => file.EditAsync(e => e.GetSheet("Sheet1").GetRange("L1").Value = "直後"), TimeSpan.FromMinutes(3));
    return $"{await Cells(file, "L1")}、保存まで {time.Elapsed.TotalSeconds:N0} 秒";
});

Console.WriteLine();
Console.WriteLine("ここからは Excel で開いた状態で試します。");
Console.WriteLine($"  {file.WebUrl}");
Ask("上のファイルをデスクトップ版の Excel で開き（自動保存はオン）、開いたら Enter");
await Step("10 Excel で開いているとき: サーバー上のブックに書き込む", LiveAsync);
Ask("Excel の画面に J 列の新しい値と表の行が出ましたか（はい／いいえ／分からない）", "10 の画面への反映");
await Step("11 Excel で開いているとき: ファイルごと編集して保存", async () =>
{
    try
    {
        await file.EditAsync(e => e.GetSheet("Sheet1").GetRange("K1").Value = "ファイルごと");
    }
    catch (SharePointLockedException)
    {
        return await Cells(file, "K1") == "" ? "ロックされていて、何も保存しない" : throw new InvalidOperationException("ロックの例外なのに保存された");
    }
    return await Cells(file, "K1");
});
Ask("Excel の画面はどうなりましたか（K1 が出た／再読み込みを求められた／変わらない など）", "11 の画面");
Ask("Excel で A10 に「手入力」と入れて確定し、画面上部のファイル名の横が「保存済み」になってから Enter");
await Step("12 手入力がファイルに出るか", async () =>
{
    for (var time = Stopwatch.StartNew(); time.Elapsed < TimeSpan.FromSeconds(90); await Task.Delay(3000))
    {
        if (await Cells(file, "A10") != "") return $"{time.Elapsed.TotalSeconds:N0} 秒";
    }
    throw new InvalidOperationException("90 秒たっても A10 が空のまま");
});
Ask("Excel を閉じて Enter");
await Step("13 Excel を閉じた後にファイルごと編集して保存", async () =>
{
    var time = Stopwatch.StartNew();
    await RetryAsync(() => file.EditAsync(e => e.GetSheet("Sheet1").GetRange("M1").Value = "閉じた後"), TimeSpan.FromMinutes(5));
    var waited = time.Elapsed.TotalSeconds;
    var cells = await Cells(file, "A10", "M1");
    if (cells.StartsWith(',')) throw new InvalidOperationException("手入力が消えた、または保存されていない");
    return $"{cells}、保存まで {waited:N0} 秒";
});
Finish();

static async Task RetryAsync(Func<Task> action, TimeSpan limit)
{
    for (var time = Stopwatch.StartNew(); ;)
    {
        try
        {
            await action();
            return;
        }
        catch (SharePointLockedException) when (time.Elapsed < limit)
        {
        }
    }
}

async Task<string> LiveAsync()
{
    var time = Stopwatch.StartNew();
    var mark = DateTime.Now.ToString("HH:mm:ss");
    LiveRange cells;
    await using (var live = await file!.OpenLiveAsync())
    {
        await live.WriteAsync("Sheet1", "J1", new object?[,] { { "001" }, { "=1+1" }, { 2.5 }, { mark }, { "2026/1/2" } });
        await live.WriteFormulasAsync("Sheet1", "J6", new[,] { { "=J3*2" } });
        await live.AddRowsAsync("Orders", [["みかん", 5]]);
        cells = await live.ReadAsync("Sheet1", "J1:J6");
        if (cells.Values[0, 0] is not "001" || cells.Values[1, 0] is not "=1+1" || cells.Values[4, 0] is not "2026/1/2") throw new InvalidOperationException($"文字が変わった: {cells.Values[0, 0]} / {cells.Values[1, 0]} / {cells.Values[4, 0]}");
        if (cells.Values[5, 0] is not 5d) throw new InvalidOperationException($"数式の結果: {cells.Values[5, 0]}");
        _ = await live.ReadAsync("Sheet1");
    }
    var opened = time.Elapsed.TotalSeconds;
    // How long until the file itself has it.
    for (time.Restart(); time.Elapsed < TimeSpan.FromSeconds(60); await Task.Delay(2000))
    {
        if (await Cells(file, "J4") == mark) return $"{opened:N1} 秒、ファイルに出るまで {time.Elapsed.TotalSeconds:N0} 秒";
    }
    return $"{opened:N1} 秒、60 秒たってもファイルには出ない";
}

static async Task<string> Cells(SharePointFile file, params string[] addresses)
{
    using var workbook = await file.OpenAsync();
    var sheet = workbook.Excel.GetSheet("Sheet1");
    return string.Join(", ", addresses.Select(a => sheet.GetRange(a).Text));
}

static async Task Expect<T>(Func<Task> action) where T : Exception
{
    try
    {
        await action();
    }
    catch (T)
    {
        return;
    }
    throw new InvalidOperationException("止まらずに保存された");
}

async Task Step(string name, Func<Task<string>> action)
{
    var time = Stopwatch.StartNew();
    string result;
    try
    {
        result = "OK " + await action();
    }
    catch (Exception e)
    {
        failures++;
        // Messages of the server can contain names and addresses; they are shown here but not put into the report.
        Console.WriteLine("  " + e.Message);
        result = e is SharePointException s ? $"NG {s.GetType().Name} {s.StatusCode} {s.Code}{(s.IsOutcomeUnknown ? " 結果不明" : "")}"
            : e is InvalidOperationException && e.GetType().Assembly == typeof(object).Assembly ? "NG " + e.Message : "NG " + e.GetType().Name;
    }
    Say($"{name}: {result} [{time.Elapsed.TotalSeconds:N1} 秒]");
}

string Ask(string question, string? label = null)
{
    Console.Write(question + ": ");
    var answer = Console.ReadLine()?.Trim().Trim('"') ?? "";
    if (label != null) report.AppendLine($"{label}: {answer}");
    return answer;
}

static string ReadHidden()
{
    if (Console.IsInputRedirected) return Console.ReadLine()?.Trim() ?? "";
    var text = new StringBuilder();
    for (var key = Console.ReadKey(true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(true))
    {
        if (key.Key == ConsoleKey.Backspace && text.Length > 0) text.Length--;
        else if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
    }
    Console.WriteLine();
    return text.ToString().Trim();
}

void Say(string line)
{
    Console.WriteLine(line);
    report.AppendLine(line);
}

void Finish()
{
    Say(failures == 0 ? "すべて OK" : $"NG {failures} 件");
    var path = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "result.txt");
    File.WriteAllText(path, report.ToString(), new UTF8Encoding(true));
    Console.WriteLine();
    Console.WriteLine($"結果: {path}（アドレス・氏名・トークンは入っていません）");
    Console.WriteLine("作ったファイル（名前が「FrostNova確認-」で始まる 2 つ）は、不要なら SharePoint で削除してください。");
}
