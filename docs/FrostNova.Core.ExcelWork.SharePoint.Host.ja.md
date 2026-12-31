# frostnova-sharepoint

Node.js など、.NET 以外の言語から [FrostNova.Core.ExcelWork.SharePoint](FrostNova.Core.ExcelWork.SharePoint.ja.md) を使うための
小さなプログラムです。標準入力で指示を受け取り、標準出力に結果を返します。[English](FrostNova.Core.ExcelWork.SharePoint.Host.md)

扱うのはファイルとセルの読み書きです。ブックの編集はしません。テンプレート、計算、PDF は含みません。

## 作り方

```powershell
.\publish-sharepoint-host.cmd win-x64 linux-x64
```

| `.artifacts\bin\sharepoint-host` の下のフォルダー | 必要なもの | 起動 |
| --- | --- | --- |
| `portable` | .NET 10 ランタイム。ファイルは全 OS 共通 | `dotnet frostnova-sharepoint.dll` |
| `win-x64`、`linux-x64`、`osx-arm64` など | なし | `frostnova-sharepoint` |

`dotnet pack FrostNova.Core.ExcelWork.SharePoint.Host -c Release` を使うと、`dotnet tool install` で入れる .NET ツールになります。

| オプション | 既定値 | 説明 |
| --- | --- | --- |
| `--lock-timeout <秒>` | 60 | ロックされたファイルへの保存を待つ時間。 |
| `--endpoint <アドレス>` | `https://graph.microsoft.com/v1.0/` | 各国専用のクラウドで変更します。 |

## 指示と結果

UTF-8 で、1 行に JSON を 1 つ書きます。`id` は好きな数値か文字で、結果に同じものが付きます。

```json
{"id":1,"method":"info","params":{"file":"https://contoso.sharepoint.com/:x:/s/Sales/…"}}
{"id":1,"result":{"name":"book.xlsx","webUrl":"https://…","size":12782,"lastModified":"2026-12-31T00:00:00+00:00","lastModifiedBy":"…","version":"…"}}
```

指示は並行して実行し、終わったものから結果を返します。順番が大事なときは、結果を待ってから次を送ってください。
入力が終わると、実行中のものを済ませてから終了します。

### アクセストークン

サインインの機能は含みません。トークンが必要になると、`id` のない行を出します。

```json
{"event":"tokenNeeded"}
```

2 分以内に次のように答えます。先に送っておくこともできます。

```json
{"id":2,"method":"setToken","params":{"token":"…","expiresOn":"2026-12-31T10:00:00Z"}}
```

`expiresOn` があれば、期限の 1 分前から新しいトークンを求めます。なければ、サーバーに拒否された後で求めます。拒否された指示は
エラーになるので、送り直してください。トークンはメモリーにだけ置き、Microsoft Graph にだけ送ります。

## メソッド

`file` は「リンクのコピー」のアドレスか、`{"site":"https://contoso.sharepoint.com/sites/Sales","path":"Reports/2026.xlsx","library":"ドキュメント"}` です。
`library` を省くと、サイトの既定のライブラリになります。

| メソッド | `params` | `result` |
| --- | --- | --- |
| `info` | `file` | 上の例のプロパティ |
| `download` | `file`、`saveTo` | プロパティ。`saveTo` のパスに保存し、同じ名前のファイルは置き換えます。省くと、`content` に Base64 で入ります。 |
| `upload` | `file`、`readFrom` か `content`、`version` か `overwrite` | 新しいプロパティ。ファイルが `download` の返した `version` のままのときだけ保存します。`"overwrite":true` は他の人の変更を置き換えます。 |
| `create` | `folder` と `name`、または `site` と `path` を持つ `file`。`readFrom` か `content`、`overwrite` | プロパティ。同じ名前があると、`overwrite` が true でない限り衝突になります。 |
| `checkOut`、`checkIn`、`discardCheckOut` | `file`。`checkIn` は `comment` も | null |
| `openLive` | `file` | `{"workbook":"1"}`。以下のメソッドで使います。他の人が Excel で開いている間も使えます。 |
| `sheetNames` | `workbook` | `["Sheet1", …]` |
| `readCells` | `workbook`、`sheet`、`address` | `{"address":"A1:B2","values":[[…]],"text":[[…]],"formulas":[[…]]}`。`address` を省くと値のあるセル全体 |
| `writeCells` | `workbook`、`sheet`、`cell`、`values` | null。`values` は `cell` から始まる行のリスト。null は元のまま、`""` は空にします。 |
| `writeFormulas` | `workbook`、`sheet`、`cell`、`formulas` | null |
| `addRows` | `workbook`、`table`、`rows` | null |
| `closeLive` | `workbook` | null |
| `setToken` | `token`、`expiresOn` | null |
| `cancel` | 実行中の指示の `id` | まだ実行中だったかどうか |

- 日付は `{"date":"2026-12-31"}` か `{"date":"2026-12-31T09:00:00"}` と書きます。ただの文字は文字のままです。セルにはタイムゾーンがないので、付いているとエラーにします。`JSON.stringify` は `Date` を UTC にするため、そのまま受け取ると意図と違う時刻になるからです。
- 読むときの日付は Excel の数値、エラーは `"#N/A"` などの文字になります。

## エラー

```json
{"id":3,"error":{"type":"conflict","message":"…","status":412,"code":"resourceModified","isOutcomeUnknown":false}}
```

| `type` | 意味 |
| --- | --- |
| `conflict` | 他の人が変更した、または同じ名前がある。何も保存していません。もう一度ダウンロードして変更し直します。 |
| `locked` | Excel で開かれているか、チェックアウトされている。何も保存していません。 |
| `sharePoint` | そのほかのサーバーの拒否。`status` と `code` を持ちます。 |
| `token` | アクセストークンが時間内に渡されなかった。 |
| `canceled` | `cancel` で止めた。 |
| `invalidRequest` | 指示が正しくない。 |
| `localFile` | この PC のファイルを読み書きできない。 |
| `internal` | そのほか |

`isOutcomeUnknown` が true のときは、変更できたかどうか分かりません。やり直す前にファイルを確認してください。

## Node.js から使う例

```js
import { spawn } from "node:child_process";
import { createInterface } from "node:readline";

const host = spawn("./frostnova-sharepoint", { stdio: ["pipe", "pipe", "inherit"] });
const waiting = new Map();
let last = 0;

function call(method, params) {
  const id = ++last;
  host.stdin.write(JSON.stringify({ id, method, params }) + "\n");
  return new Promise((resolve, reject) => waiting.set(id, { resolve, reject }));
}

createInterface({ input: host.stdout }).on("line", async line => {
  const { id, event, result, error } = JSON.parse(line);
  if (event === "tokenNeeded") {
    const { accessToken, expiresOn } = await getToken();   // 自分で用意する。@azure/msal-node など
    await call("setToken", { token: accessToken, expiresOn });
    return;
  }
  const request = waiting.get(id);
  waiting.delete(id);
  if (error) request.reject(Object.assign(new Error(error.message), error));
  else request.resolve(result);
});

const file = "https://contoso.sharepoint.com/:x:/s/Sales/…";
const { version } = await call("download", { file, saveTo: "book.xlsx" });
// … book.xlsx を変更 …
await call("upload", { file, readFrom: "book.xlsx", version });
host.stdin.end();
```
