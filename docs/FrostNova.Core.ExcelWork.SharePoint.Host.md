# frostnova-sharepoint

A small program that lets other languages, such as Node.js, use
[FrostNova.Core.ExcelWork.SharePoint](FrostNova.Core.ExcelWork.SharePoint.md): it reads requests from its standard input and
writes answers to its standard output. [日本語](FrostNova.Core.ExcelWork.SharePoint.Host.ja.md)

It moves files and cells. It does not edit workbooks itself: templates, calculation and PDF are not included.

## Building

```powershell
.\publish-sharepoint-host.cmd win-x64 linux-x64
```

| Folder below `.artifacts\bin\sharepoint-host` | Needs | Start with |
| --- | --- | --- |
| `portable` | the .NET 10 runtime; the same files for every OS | `dotnet frostnova-sharepoint.dll` |
| `win-x64`, `linux-x64`, `osx-arm64` … | nothing | `frostnova-sharepoint` |

`dotnet pack FrostNova.Core.ExcelWork.SharePoint.Host -c Release` makes a .NET tool instead, for `dotnet tool install`.

| Option | Default | Description |
| --- | --- | --- |
| `--lock-timeout <seconds>` | 60 | How long saving waits for a locked file. |
| `--endpoint <address>` | `https://graph.microsoft.com/v1.0/` | Another one for national clouds. |

## Requests and answers

UTF-8, one JSON object per line. `id` is a number or a text of your choice; the answer repeats it.

```json
{"id":1,"method":"info","params":{"file":"https://contoso.sharepoint.com/:x:/s/Sales/…"}}
{"id":1,"result":{"name":"book.xlsx","webUrl":"https://…","size":12782,"lastModified":"2026-12-31T00:00:00+00:00","lastModifiedBy":"…","version":"…"}}
```

Requests run at the same time, and answers come when they are ready. Where the order matters, wait for the answer before
sending the next request. At the end of the input the program finishes what is running and ends.

### Access token

The program has no sign-in. When it needs a token, it writes a line without an `id`:

```json
{"event":"tokenNeeded"}
```

Answer within two minutes, or send the token beforehand:

```json
{"id":2,"method":"setToken","params":{"token":"…","expiresOn":"2026-12-31T10:00:00Z"}}
```

With `expiresOn` it asks for a new one a minute before the end. Without it, it asks after the server has refused the token;
the request that was refused fails and has to be sent again. The token is kept in memory and sent to Microsoft Graph only.

## Methods

`file` is an address from "Copy link", or `{"site":"https://contoso.sharepoint.com/sites/Sales","path":"Reports/2026.xlsx","library":"Documents"}`;
without `library` it is the default one of the site.

| Method | `params` | `result` |
| --- | --- | --- |
| `info` | `file` | The properties, as above |
| `download` | `file`, `saveTo` | The properties. The file is written to the path `saveTo`, replacing what is there; without `saveTo` it is in `content` as Base64. |
| `upload` | `file`, `readFrom` or `content`, `version` or `overwrite` | The new properties. Saves only if the file still has the `version` that `download` answered with. `"overwrite":true` replaces the changes of others. |
| `create` | `folder` and `name`, or `file` with `site` and `path`; `readFrom` or `content`; `overwrite` | The properties. An existing file is a conflict unless `overwrite` is true. |
| `checkOut`, `checkIn`, `discardCheckOut` | `file`; `comment` for `checkIn` | null |
| `openLive` | `file` | `{"workbook":"1"}`, for the methods below. They work while others have the workbook open in Excel. |
| `sheetNames` | `workbook` | `["Sheet1", …]` |
| `readCells` | `workbook`, `sheet`, `address` | `{"address":"A1:B2","values":[[…]],"text":[[…]],"formulas":[[…]]}`; without `address` all cells with values |
| `writeCells` | `workbook`, `sheet`, `cell`, `values` | null. `values` is a list of rows from `cell` on; null leaves a cell as it is, `""` empties it. |
| `writeFormulas` | `workbook`, `sheet`, `cell`, `formulas` | null |
| `addRows` | `workbook`, `table`, `rows` | null |
| `closeLive` | `workbook` | null |
| `setToken` | `token`, `expiresOn` | null |
| `cancel` | `id` of a running request | Whether it was still running |

- A date is written as `{"date":"2026-12-31"}` or `{"date":"2026-12-31T09:00:00"}`; a plain text stays a text. A time zone is refused, because a cell has none: `JSON.stringify` turns a `Date` into UTC, which would be another time than meant.
- Dates are read as Excel's numbers, and errors as texts such as `"#N/A"`.

## Errors

```json
{"id":3,"error":{"type":"conflict","message":"…","status":412,"code":"resourceModified","isOutcomeUnknown":false}}
```

| `type` | Meaning |
| --- | --- |
| `conflict` | Somebody else changed the file, or the name is taken. Nothing was saved. Download again and repeat the change. |
| `locked` | Open in Excel or checked out. Nothing was saved. |
| `sharePoint` | Every other refusal of the server, with `status` and `code` |
| `token` | No access token was given in time. |
| `canceled` | Stopped by `cancel` |
| `invalidRequest` | The request cannot be understood. |
| `localFile` | A file on this machine cannot be read or written. |
| `internal` | Everything else |

When `isOutcomeUnknown` is true, nobody can tell whether the change was made. Look at the file before repeating it.

## From Node.js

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
    const { accessToken, expiresOn } = await getToken();   // yours, such as from @azure/msal-node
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
// … change book.xlsx …
await call("upload", { file, readFrom: "book.xlsx", version });
host.stdin.end();
```
