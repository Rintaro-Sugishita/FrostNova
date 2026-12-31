# FrostNova.Core.ExcelWork.SharePoint

Edits workbooks on SharePoint and OneDrive for Business through Microsoft Graph. It builds on
[FrostNova.Core.ExcelWork.OpenXml](FrostNova.Core.ExcelWork.OpenXml.md). [日本語](FrostNova.Core.ExcelWork.SharePoint.ja.md)

> **Tried on one real SharePoint** (December 2026): creating, editing, conflicts, files above 20 MB, checking out, and writing
> cells on the server while the workbook was open in desktop Excel. While it was open there, SharePoint refused to replace
> the whole file; once it was closed, saving worked at once. Not tried: Excel in the browser, and signing in as an app.
> `Sample/FrostNova.Core.ExcelWork.SharePoint.Check` tries it on your own site.

```csharp
using FrostNova.Core.ExcelWork;
using FrostNova.Core.ExcelWork.SharePoint;

using var client = new SharePointClient(getToken);
var file = await client.GetFileAsync("https://contoso.sharepoint.com/:x:/s/Sales/…");   // from "Copy link"

await file.EditAsync(excel =>
{
    excel.GetSheet("Report").GetRange("B3").Value = 1200;
});
```

## Two ways

| | `EditAsync`, `OpenAsync` | `OpenLiveAsync` |
| --- | --- | --- |
| How | reads the file, edits it here, saves it as a new version | Excel on the server changes single cells |
| Can do | everything of the OpenXml package: templates, charts, tables, PDF … | read and write cells, add rows to tables |
| Others have the file open | expect a lock: it waits, and fails after `LockTimeout` without saving | made for this |
| Sign-in | a person or an app | a person only |

This is not co-authoring in the sense of Excel, where every key stroke is merged. The first way replaces the file, but never
one that somebody else changed since it was read.

### While somebody has the workbook open in Excel

- **What they type reaches the file late.** On the site we tried, a typed text was in the file about 30 seconds after Excel had shown "Saved". `EditAsync` and `OpenAsync` read the file, so they can miss the latest entries.
- **Saving the whole file is refused in the meantime**, so those entries are not replaced. It worked within a second after the workbook had been closed in desktop Excel.
- **`OpenLiveAsync` on its own did not keep the file locked**: saving the whole file right after it worked.

## Access token

The package contains no sign-in. Pass a function that returns a token for Microsoft Graph; with `Azure.Identity`:

```csharp
var credential = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
{
    TenantId = "…", ClientId = "…", RedirectUri = new Uri("http://localhost"),
});
var context = new TokenRequestContext(["https://graph.microsoft.com/Files.ReadWrite.All"]);
using var client = new SharePointClient(async cancel => (await credential.GetTokenAsync(context, cancel)).Token);
```

The function is called for every request, so it should keep the token, as `Azure.Identity` does. The token is sent to
Microsoft Graph only. An app needs a registration in Microsoft Entra ID with the permission `Files.ReadWrite.All`; finding a
file by site and path also needs `Sites.Read.All`. Without a signed-in person, saving needs `Sites.ReadWrite.All`. In many companies an administrator has to agree.

## SharePointClient

| Member | Description |
| --- | --- |
| `SharePointClient(getToken, options = null)` | Can be used for many files, also at the same time. |
| `GetFileAsync(url)` | The file behind a link from "Copy link". The plain address of a file is expected to work too, but Microsoft does not document it. |
| `GetFileAsync(siteUrl, path, library = null)` | A file by its path in a library, such as `"Reports/2026.xlsx"`. The library is named as shown or as in the address; null is the default one. |
| `CreateFileAsync(folderUrl, name, excel, overwrite = false, password = "")` | Saves a workbook in a folder. An existing file is a conflict unless `overwrite` is true. |
| `CreateFileAsync(siteUrl, path, library, excel, overwrite = false, password = "")` | The same by site and path. |

| `SharePointOptions` | Default | Description |
| --- | --- | --- |
| `LockTimeout` | 1 minute | How long saving waits for a locked file. |
| `ConflictRetries` | 5 | How often `EditAsync` starts again. |
| `RequestRetries` | 5 | How often a request is repeated when the server is busy or the connection fails. |
| `HttpClient` | own | For a proxy, for example. It is not disposed. |
| `Endpoint` | `https://graph.microsoft.com/v1.0/` | Another one for national clouds. |
| `TimeProvider` | system | The clock, for tests. |

## SharePointFile

| Member | Description |
| --- | --- |
| `Name`, `WebUrl`, `Size`, `LastModified`, `LastModifiedBy`, `ContentVersion` | As of the last request. `RefreshAsync()` reads them again. |
| `EditAsync(edit, password = "")` | Reads, edits and saves. When somebody else saved in between, it reads the new version and **runs `edit` again**, so take what you need from the workbook you are given and do nothing in there that must happen only once. `edit` may be asynchronous, and does not run on the UI thread. |
| `OpenAsync(password = "")` | Returns a `SharePointWorkbook`. |
| `OpenLiveAsync()` | Returns a `LiveWorkbook`. |
| `CheckOutAsync()`, `CheckInAsync(comment = "")`, `DiscardCheckOutAsync()` | Keeps others from editing for a while. |

```csharp
using var workbook = await file.OpenAsync();
workbook.Excel.SavePdf("report.pdf");
workbook.Excel.GetSheet("Report").GetRange("B4").Value = "sent";
await workbook.SaveAsync();
```

`SaveAsync(overwrite = false, password = "")` throws `SharePointConflictException` when the file was changed since it was read.
With `overwrite` it replaces those changes; they remain in the version history if the library keeps one. The password is not
remembered: without one the file is saved unprotected.

## LiveWorkbook

```csharp
await using var live = await file.OpenLiveAsync();
await live.WriteAsync("Report", "B3", new object?[,] { { 1200, "paid" }, { 800, null } });
await live.AddRowsAsync("Orders", [["Apple", 3], ["Orange", 5]]);
var cells = await live.ReadAsync("Report", "A1:C10");
```

| Member | Description |
| --- | --- |
| `GetSheetNamesAsync()` | The sheets in their order. |
| `ReadAsync(sheet, address = null)` | A `LiveRange` with `Address`, `Values`, `Text` and `Formulas`; null reads all cells with values. Dates are numbers and errors texts such as `"#N/A"`. |
| `WriteAsync(sheet, cell, values)` | Values from a cell on. Null leaves a cell as it is, an empty text empties it. |
| `WriteFormulasAsync(sheet, cell, formulas)` | Formulas in English with commas, such as `"=SUM(A1:A3)"`. |
| `AddRowsAsync(table, rows)` | Adds rows to the end of a table. |

- Every call takes effect at once and cannot be undone. More than 20,000 cells are sent in several steps, so others can see a part of them.
- Texts stay texts, also `"001"` or `"=1+1"`; such a text gets an apostrophe in front, as if it were typed in Excel.
- Dates and times are written as Excel's numbers, so the cells need a date format. Workbooks with the 1904 date system would show other dates.
- The file itself may show the changes a little later than Excel does.

## Errors

| Exception | Meaning |
| --- | --- |
| `SharePointConflictException` | Somebody else changed the file, or the name is taken. Nothing was saved. |
| `SharePointLockedException` | The file is locked, such as by an open Excel, or checked out. Nothing was saved. Try later, or write cells with `OpenLiveAsync`. |
| `SharePointException` | Everything else, with `StatusCode` and `Code`. |

`IsOutcomeUnknown` is true when the connection failed at a point where nobody can tell whether the change was made. It is not
repeated by itself then, because that could make it twice. Look at the file first.

## Limitations

- `.xls` files and files encrypted by a sensitivity label cannot be opened.
- Between the last check of the version and the end of an upload there is a short moment in which a change of somebody else would be replaced. It then remains in the version history.
- Microsoft offers `OpenLiveAsync` for SharePoint and OneDrive for Business only, and only for signed-in people, not for apps.
