# FrostNova.Core.ExcelWork.SharePoint

SharePoint と OneDrive for Business にあるブックを、Microsoft Graph を通して編集します。
[FrostNova.Core.ExcelWork.OpenXml](FrostNova.Core.ExcelWork.OpenXml.ja.md) を使っています。[English](FrostNova.Core.ExcelWork.SharePoint.md)

> **本物の SharePoint 1 か所で確認しました**（2026 年 12 月）。作成、編集、変更の衝突、20 MB を超えるファイル、チェックアウト、
> デスクトップ版の Excel で開いている間のセルの書き込みは動きました。Excel で開いている間は、ファイルごとの保存を SharePoint が
> 受け付けませんでしたが、閉じるとすぐに保存できました。ブラウザー版の Excel と、アプリとしてのサインインは未確認です。
> 自分のサイトで確認するには `Sample/FrostNova.Core.ExcelWork.SharePoint.Check` を使います。

```csharp
using FrostNova.Core.ExcelWork;
using FrostNova.Core.ExcelWork.SharePoint;

using var client = new SharePointClient(getToken);
var file = await client.GetFileAsync("https://contoso.sharepoint.com/:x:/s/Sales/…");   // 「リンクのコピー」のアドレス

await file.EditAsync(excel =>
{
    excel.GetSheet("Report").GetRange("B3").Value = 1200;
});
```

## 2 つの方法

| | `EditAsync`、`OpenAsync` | `OpenLiveAsync` |
| --- | --- | --- |
| しくみ | ファイルを読み、手元で編集し、新しい版として保存 | サーバー上の Excel がセルだけを変更 |
| できること | OpenXml パッケージのすべて（テンプレート、グラフ、テーブル、PDF など） | セルの読み書き、テーブルへの行の追加 |
| 他の人が開いているとき | ロックされる前提。解除を待ち、`LockTimeout` を過ぎると保存せずに例外 | このための方法 |
| サインイン | 人でもアプリでも可 | 人のみ |

Excel の共同編集のように、1 文字ごとに変更を合わせるものではありません。左の方法はファイルを丸ごと置き換えますが、
読んだ後に他の人が変更したファイルは置き換えません。

### 他の人が Excel でブックを開いているとき

- **入力した内容は、遅れてファイルに入ります。** 確認したサイトでは、Excel に「保存済み」と出てからファイルに入るまで約 30 秒かかりました。`EditAsync` と `OpenAsync` はファイルを読むので、直前の入力が含まれないことがあります。
- **その間、ファイルごとの保存は拒否される**ので、その入力を置き換えることはありません。デスクトップ版の Excel でブックを閉じた後は、1 秒ほどで保存できました。
- **`OpenLiveAsync` だけでは、ファイルはロックされたままになりませんでした。** 直後でもファイルごと保存できました。

## アクセストークン

サインインの機能は含みません。Microsoft Graph のトークンを返す関数を渡します。`Azure.Identity` を使う例です。

```csharp
var credential = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
{
    TenantId = "…", ClientId = "…", RedirectUri = new Uri("http://localhost"),
});
var context = new TokenRequestContext(["https://graph.microsoft.com/Files.ReadWrite.All"]);
using var client = new SharePointClient(async cancel => (await credential.GetTokenAsync(context, cancel)).Token);
```

関数は通信のたびに呼ばれるので、`Azure.Identity` のようにトークンを使い回すものにしてください。トークンの送り先は
Microsoft Graph だけです。Microsoft Entra ID へのアプリの登録と、アクセス許可 `Files.ReadWrite.All` が必要です。サイトとパスで
ファイルを指定するときは `Sites.Read.All` も必要です。人のサインインなしで保存するには `Sites.ReadWrite.All` が要ります。会社によっては管理者の同意が要ります。

## SharePointClient

| メンバー | 説明 |
| --- | --- |
| `SharePointClient(getToken, options = null)` | 1 つを多くのファイルに、同時にも使えます。 |
| `GetFileAsync(url)` | 「リンクのコピー」のアドレスのファイル。ファイルの普通のアドレスでも動く見込みですが、Microsoft の仕様書には書かれていません。 |
| `GetFileAsync(siteUrl, path, library = null)` | ライブラリ内のパス（`"Reports/2026.xlsx"` など）で指定します。ライブラリは表示名かアドレスでの名前。null は既定のライブラリです。 |
| `CreateFileAsync(folderUrl, name, excel, overwrite = false, password = "")` | フォルダーにブックを保存します。同じ名前のファイルがあると、`overwrite` が true でない限り例外になります。 |
| `CreateFileAsync(siteUrl, path, library, excel, overwrite = false, password = "")` | 同じことをサイトとパスで指定します。 |

| `SharePointOptions` | 既定値 | 説明 |
| --- | --- | --- |
| `LockTimeout` | 1 分 | ロックされたファイルへの保存を待つ時間。 |
| `ConflictRetries` | 5 | `EditAsync` がやり直す回数。 |
| `RequestRetries` | 5 | サーバーの混雑や通信の失敗のとき、送り直す回数。 |
| `HttpClient` | 内部で作成 | プロキシを使うときなど。破棄はしません。 |
| `Endpoint` | `https://graph.microsoft.com/v1.0/` | 各国専用のクラウドで変更します。 |
| `TimeProvider` | システム | 時計。テスト用。 |

## SharePointFile

| メンバー | 説明 |
| --- | --- |
| `Name`、`WebUrl`、`Size`、`LastModified`、`LastModifiedBy`、`ContentVersion` | 最後の通信時点の値。`RefreshAsync()` で読み直します。 |
| `EditAsync(edit, password = "")` | 読み込み、編集、保存を行います。その間に他の人が保存していたら、新しい版を読んで **`edit` をもう一度実行します**。必要な値は渡されたブックから取り、1 回だけ行うべき処理は中に書かないでください。`edit` は非同期でもよく、UI スレッドでは動きません。 |
| `OpenAsync(password = "")` | `SharePointWorkbook` を返します。 |
| `OpenLiveAsync()` | `LiveWorkbook` を返します。 |
| `CheckOutAsync()`、`CheckInAsync(comment = "")`、`DiscardCheckOutAsync()` | しばらくの間、他の人の編集を止めます。 |

```csharp
using var workbook = await file.OpenAsync();
workbook.Excel.SavePdf("report.pdf");
workbook.Excel.GetSheet("Report").GetRange("B4").Value = "送付済み";
await workbook.SaveAsync();
```

`SaveAsync(overwrite = false, password = "")` は、読んだ後にファイルが変更されていたら `SharePointConflictException` を投げます。
`overwrite` を付けるとその変更を置き換えます。ライブラリがバージョン履歴を残す設定なら、履歴には残ります。パスワードは
引き継がれません。省略すると保護なしで保存します。

## LiveWorkbook

```csharp
await using var live = await file.OpenLiveAsync();
await live.WriteAsync("Report", "B3", new object?[,] { { 1200, "入金済み" }, { 800, null } });
await live.AddRowsAsync("Orders", [["りんご", 3], ["みかん", 5]]);
var cells = await live.ReadAsync("Report", "A1:C10");
```

| メンバー | 説明 |
| --- | --- |
| `GetSheetNamesAsync()` | シート名を並び順に返します。 |
| `ReadAsync(sheet, address = null)` | `Address`、`Values`、`Text`、`Formulas` を持つ `LiveRange` を返します。null は値のあるセル全体です。日付は数値、エラーは `"#N/A"` などの文字になります。 |
| `WriteAsync(sheet, cell, values)` | 指定のセルから値を書きます。null は元のまま、空文字は空にします。 |
| `WriteFormulasAsync(sheet, cell, formulas)` | 英語表記・カンマ区切りの数式（`"=SUM(A1:A3)"` など）を書きます。 |
| `AddRowsAsync(table, rows)` | テーブルの末尾に行を追加します。 |

- 呼び出すとすぐに反映され、元に戻せません。2 万セルを超える書き込みは何回かに分けて送るので、途中の状態が他の人に見えることがあります。
- 文字は `"001"` や `"=1+1"` でも文字のままです。そのような文字には、Excel で入力するときと同じように先頭に ' を付けます。
- 日付と時刻は Excel の数値で書くので、セルに日付の書式が必要です。1904 年基準のブックでは日付がずれます。
- ファイル自体に変更が現れるのは、Excel の画面より少し遅れることがあります。

## エラー

| 例外 | 意味 |
| --- | --- |
| `SharePointConflictException` | 他の人が変更した、または同じ名前のファイルがある。何も保存していません。 |
| `SharePointLockedException` | Excel で開かれているなどでロックされているか、チェックアウトされている。何も保存していません。後でやり直すか、`OpenLiveAsync` でセルに書き込みます。 |
| `SharePointException` | そのほか。`StatusCode` と `Code` を持ちます。 |

`IsOutcomeUnknown` が true のときは、変更できたかどうか分からない時点で通信が切れています。二重に変更するおそれがあるので、
自動では送り直しません。先にファイルを確認してください。

## 制限

- `.xls` と、秘密度ラベルで暗号化されたファイルは開けません。
- 最後に版を確かめてから送り終えるまでの短い間に他の人が保存すると、その変更を置き換えてしまいます。その場合もバージョン履歴には残ります。
- `OpenLiveAsync` は、Microsoft 側の制限で SharePoint と OneDrive for Business だけ、サインインした人だけが使えます。アプリとしては使えません。
