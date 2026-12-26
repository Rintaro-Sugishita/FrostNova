# FrostNova.Core.ExcelWork.OpenXml — API specification

English | [日本語](FrostNova.Core.ExcelWork.OpenXml.ja.md) | [Overview](../README.md#frostnovacoreexcelworkopenxml)

- [Basics](#basics)
  - [Numbering and units](#numbering-and-units)
  - [Exceptions](#exceptions)
- [ExcelOperator — the workbook](#exceloperator--the-workbook)
- [Sheet](#sheet)
  - [Copying sheets](#copying-sheets)
- [Range — cells](#range--cells)
  - [Values](#values)
  - [Large data](#large-data)
  - [JSON](#json)
  - [Formulas](#formulas)
  - [Rich text, links and notes](#rich-text-links-and-notes)
  - [Comments with replies](#comments-with-replies)
  - [Format](#format)
  - [Format strings of .NET](#format-strings-of-net)
  - [Copying, moving, merging](#copying-moving-merging)
  - [Validation and conditional formats](#validation-and-conditional-formats)
- [Tables and filters](#tables-and-filters)
- [Drawings](#drawings)
  - [Anchors](#anchors)
  - [Shapes](#shapes)
  - [Pictures](#pictures)
  - [Charts](#charts)
  - [Form controls](#form-controls)
- [Pivot tables](#pivot-tables)
  - [Filters, sorting by values and calculated items](#filters-sorting-by-values-and-calculated-items)
  - [Calculated fields](#calculated-fields)
  - [Slicers](#slicers)
  - [Timelines](#timelines)
- [Page setup](#page-setup)
- [PDF and printing](#pdf-and-printing)
- [Images](#images)
- [HTML](#html)
- [Digital signatures](#digital-signatures)
  - [Signature lines](#signature-lines)
- [Calculation](#calculation)
  - [Supported functions (470)](#supported-functions-470)
  - [Without a result](#without-a-result)
- [Filling a report](#filling-a-report)
  - [Values](#values)
  - [Repeating](#repeating)
  - [Formulas and charts](#formulas-and-charts)
  - [Mistakes](#mistakes)
- [Template framework](#template-framework)
- [Helpers](#helpers)
- [Limitations](#limitations)

## Basics

```csharp
using FrostNova.Core.ExcelWork;

using var excel = new ExcelOperator("template.xlsx");
var sheet = excel.GetSheet("Report");
sheet.SetValue("B2", DateTime.Today);
sheet.InsertRow(6, 10);                             // formulas, charts and shapes follow
excel.SaveAs("report.xlsx");
```

- Namespace `FrostNova.Core.ExcelWork`; the template framework is in `FrostNova.Core.ExcelWork.TemplateFramework`. The other ExcelWork backends use the same names, so reference only one of them per project.
- .NET 8, 9 and 10 on every system. Only `OpenExcel` needs a desktop with a spreadsheet application, and `OutputFile` of `PrinterOptions` needs Windows.
- **Only what you change is changed.** Everything the library does not know stays in the file.
- Files: `.xlsx`, `.xlsm`, `.xltx`, `.xltm`. The old binary `.xls` cannot be opened. A workbook with macros has to be saved as `.xlsm` or `.xltm`.
- Colors are `System.Drawing.Color` values. They work on every system; only `System.Drawing.Common`, which is not used, is limited to Windows. The transparency of a color is ignored.
- With implicit usings, the name `Range` alone is ambiguous with `System.Range`. Write `var`, or add `using Range = FrostNova.Core.ExcelWork.Range;`.
- Objects are not safe for use by several threads at once. Use one `ExcelOperator` per thread.

### Numbering and units

| What | Counted from / unit |
| --- | --- |
| Rows, columns and sheets (`Sheet`, `Range`, `PageSetup`) | 1 |
| Columns within a list (`Sort`, `AutoFilter.Filter`) | 1 |
| `RowIndex` and `ColumnIndex` of drawings | **0** |
| Series and points of charts | **0** |
| Matrix returned by `Range.Value` | **0** |
| Column width | characters, as in Excel |
| Row height, font size, line width | points |
| Position and size of drawings, size of notes | pixels at 100 % (96 dpi) |
| Page margins | centimeters |

### Exceptions

| Exception | When |
| --- | --- |
| `ExcelPasswordException` (an `IOException`) | the password is missing or wrong |
| `ArgumentException` | unknown sheet or drawing name (the message lists those available), invalid address, incomplete formula |
| `ArgumentOutOfRangeException` | a number outside the allowed range |
| `InvalidOperationException` | the operation does not fit the state, such as a sheet name that is taken |
| `NotSupportedException` | the change cannot be made without damaging the file; nothing has been changed |

## ExcelOperator — the workbook

```csharp
using var book = new ExcelOperator();
book.Open();                                        // a new workbook with one sheet, "Sheet1"
book.Open("template.xlsx", "password");             // an encrypted file

using var stream = File.OpenRead("template.xlsx");
book.Open(stream);

using var output = new MemoryStream();
book.SaveAs(output);
book.SaveAs("secret.xlsx", "password");             // AES-256
```

| Member | Description |
| --- | --- |
| `new ExcelOperator()`, `new ExcelOperator(fileName)` | The second form opens the file; the first needs a call to `Open`. |
| `Open(fileName = "", password = "")` | Opens a file, or starts a new workbook without a name. The file is not kept locked. |
| `Open(stream, password = "")` | Reads a stream to its end and leaves it open. |
| `Save(password = "")` | Saves to the file it was opened from. |
| `SaveAs(fileName, password = "")`, `SaveAs(stream, password = "")` | Saves elsewhere. With a password the file is encrypted with AES-256. The password is not remembered: saving again without one writes an unprotected file. |
| `Dispose()` | Closes the workbook without saving. |
| `FileName` | The full path of the file, or null. |
| `GetSheet(name)`, `GetSheet(index)` | A sheet by name or 1-based position. Chart sheets are not counted. |
| `GetSheetNames()` | The names in order. |
| `AddSheet(name = "")` | Adds an empty sheet at the end; without a name it becomes `sheet1`, `sheet2` … |
| `AddSheet(sheet)` | Adds a copy of a sheet, which may belong to **another workbook**. Formulas that use sheets or names this workbook lacks are then replaced by their results. |
| `CopySheet(name)`, `CopySheets(names…)` | See [Copying sheets](#copying-sheets). |
| `RemoveSheet(name)` | Removes a sheet; an unknown name is ignored. |
| `Names` | All defined names as `NameDefinition` (`Name`, `RefersTo`, `SheetName`, `IsHidden`, `Comment`), without those Excel uses itself. |
| `DefineName(name, range, onlyOnItsSheet = false)` | Names cells, replacing an earlier definition. |
| `DefineName(name, refersTo, sheetName = null)` | Names a constant or a formula. Write cells with sheet and `$` (`Sheet1!$A$1`). |
| `RemoveName(name, sheetName = null)` | Removes a name and returns whether it existed. |
| `GetRange(nameOrAddress)` | The cells of a name, or of an address with its sheet (`Sheet1!A1:B2`). |
| `Properties` | `BookProperties`: `Title`, `Subject`, `Author`, `LastModifiedBy`, `Keywords`, `Category`, `Comments`, `Created`, `Modified`, `Company`, `Manager`. Null or an empty text removes one. |
| `ProtectStructure(password = "")`, `UnprotectStructure()`, `IsStructureProtected` | Keeps users from adding, removing, renaming, moving or showing sheets. |
| `CalculationMode`, `IsAutoCalculate`, `Calculate()`, `UncalculatedCells` | See [Calculation](#calculation). |
| `SavePdf(…)`, `Print(…)`, `GetPrinters()` | See [PDF and printing](#pdf-and-printing). |
| `SavePageImages(…)` | See [Images](#images). |
| `Document` | The `SpreadsheetDocument` of the Open XML SDK, for anything not wrapped. |
| `IsExcelInstalled()`, `OpenExcel(fileName)` | Static. Opens a file in the application registered for it; failures are ignored. |
| `MAX_ROW_COUNT`, `MAX_COLUMN` | 1,048,576 and 16,384. |

```csharp
excel.DefineName("Total", sheet.GetRange("D20"));
excel.DefineName("TaxRate", "0.1");
var total = excel.GetRange("Total");
```

## Sheet

| Member | Description |
| --- | --- |
| `Name` | Renaming updates formulas, names and charts that refer to the sheet. |
| `Index` | The 1-based position. Setting it moves the sheet. |
| `Visibility` | `SheetVisibility`: `Visible`, `Hidden`, or `VeryHidden` (Excel's menu does not show it). At least one sheet has to stay visible. |
| `GetRange(…)` | By address (`"A1:C5"`), by cell `(row, column)` or by corners `(fromRow, fromColumn, toRow, toColumn)`. |
| `GetRangeFromCount(fromRow, fromColumn, rowCount, columnCount)` | By corner and size. |
| `GetUsedRange(needA1Cell = true)` | All cells in the file, including empty ones with a format. With `true` it starts at A1. |
| `GetValue(…)`, `GetValue<T>(…)`, `SetValue(…)` | One cell, by `(row, column)`, `(row, "B")` or `"B2"`. See [Values](#values). |
| `InsertRow(row, count = 1)`, `InsertColumn(column, count = 1)`, `DeleteRow(row, count = 1)`, `DeleteColumn(column, count = 1)` | References in the whole workbook, charts, drawings, rules, tables and page breaks follow. |
| `InsertRange(…, InsertShiftType)`, `DeleteRange(…, DeleteShiftType)` | The same for part of a row or column. `InsertShiftType`: `Right`, `Down`, `EntireRow`, `EntireColumn`; `DeleteShiftType`: `Left`, `Top`, `EntireRow`, `EntireColumn`. |
| `CopyRow(srcRow, count, destRow)`, `CopyColumn(srcColumn, count, destColumn)` | Copies cells over existing ones; nothing is inserted. |
| `GetColumnWidth(column)`, `SetColumnWidth(column, width)`, `GetRowHeight(row)`, `SetRowHeight(row, height)` | Characters and points. |
| `AutoFit()`, `AutoFit(column)`, `AutoFit(fromColumn, toColumn)` | Fits columns to the text as displayed. Merged cells do not count, and wrapped text never widens a column. |
| `AutoFitRow()`, `AutoFitRow(row)`, `AutoFitRow(fromRow, toRow)` | Fits row heights to font size, line breaks and wrapping, so set the column widths first. Cells merged across columns count, which Excel itself does not do. Both are estimates that need no fonts. |
| `HideRow`, `ShowRow`, `HideColumn`, `ShowColumn` `(first, count = 1)`; `IsRowHidden`, `IsColumnHidden` | Hides and shows rows and columns. |
| `GroupRows`, `GroupColumns` `(first, count, collapsed = false)`; `UngroupRows`, `UngroupColumns` | Outline groups, up to seven levels. Folded rows stay hidden after ungrouping. |
| `FreezePanes(rows, columns)`, `FrozenRows`, `FrozenColumns` | Keeps the first rows and columns in place. `(0, 0)` releases them. |
| `Zoom`, `ShowsGridLines`, `ShowsHeadings`, `ShowsZeros`, `IsRightToLeft`, `TabColor` | The view on screen. `Zoom` is 10 to 400 percent. |
| `Protect(password = "", permissions = SheetPermissions.Default)`, `Unprotect()`, `IsProtected` | Prevents mistakes in Excel; the content stays readable, and this library can still edit it. `SheetPermissions` are flags: `SelectLockedCells`, `SelectUnlockedCells`, `FormatCells`, `FormatColumns`, `FormatRows`, `InsertColumns`, `InsertRows`, `InsertHyperlinks`, `DeleteColumns`, `DeleteRows`, `Sort`, `AutoFilter`, `PivotTables`, `EditObjects`, `EditScenarios`. |
| `Find(text, matchCase = false, wholeCell = false)` | The cells whose displayed text contains a text. |
| `Replace(oldText, newText, matchCase = true)` | Replaces in cells that hold text and returns their number. Formulas and numbers are left alone. |
| `Select()`, `Select(…)`, `SetSelect()`, `IsTabSelected` | Makes the sheet active, or selects cells on it. |
| `ReadRows(fromRow = 1)`, `ReadRows<T>(headerRow = 1)` | Reads the rows one after another; see [Large data](#large-data). |
| `Tables`, `PivotTables`, `AutoFilter`, `RemoveAutoFilter()` | See [Tables and filters](#tables-and-filters) and [Pivot tables](#pivot-tables). |
| `GetSlicers()`, `GetSlicer(name)`, `GetTimelines()`, `GetTimeline(name)` | See [Slicers](#slicers) and [Timelines](#timelines). |
| `GetCharts()`, `GetShapes()`, `GetImages()`, `GetChart(name)`, `GetShape(name)`, `GetImage(name)`, `AddChart`, `AddShape`, `AddImage` | See [Drawings](#drawings). |
| `GetFormControls()`, `GetFormControl(name)`, `AddFormControl` | See [Form controls](#form-controls). |
| `GetSignatureLines()` | See [Signature lines](#signature-lines). |
| `PageSetup`, `SavePdf`, `Print`, `SaveImage`, `SaveHtml`, `ToHtml` | See [Page setup](#page-setup), [PDF and printing](#pdf-and-printing), [Images](#images) and [HTML](#html). |
| `WorksheetPart`, `Refresh()` | The part of the SDK. Call `Refresh` after changing cells through it. |

### Copying sheets

```csharp
Sheet[] copies = excel.CopySheets("Input", "Summary");   // the new Summary reads from the new Input
```

- Charts, shapes, pictures, tables, rules and print settings are copied. Copied charts show the data of the copy.
- Formulas keep referring to the original sheets, except between sheets **copied in the same call**: there the copies refer to each other.
- A name for the whole workbook that refers to a copied sheet gets a twin that is valid on the copy only.
- Copied tables get new names, such as `Sales_2`, and the formulas of the copies use them.
- A reference across sheets (`Jan:Dec!B2`) of which only one end is copied keeps the original sheets.
- Copied pivot tables read the same source, or its copy if that sheet is copied in the same call. Copied slicers work on the copied tables only.
- In a copy from another workbook, pivot tables whose source did not come along keep what they show. Set `PivotTable.Source` to refresh them.

## Range — cells

`Row`, `Column`, `ToRow`, `ToColumn`, `RowCount`, `ColumnCount`, `Address` and `IsSingleCell` describe the position. `Width` and `Height` read the first column or row and set all of them. Properties that read a format, link or note look at the first cell.

### Values

| Member | Description |
| --- | --- |
| `Value` | One cell: its value. Several cells: a matrix `object?[,]`, for reading and writing. |
| `GetValue<T>()` | The value as `T`, or `default` when the cell is blank or cannot be converted. |
| `Text` | The first cell as Excel displays it, such as `1,234`. It does not turn to `####`. |
| `GetRangeValue()` | A `RangeValue`: a copy in memory, read by `[row, column]`, `["B2"]`, `[row, "B"]` or `GetValue<T>`, and written back with `Apply()` or `Apply(range)`. |
| `SetTable(dataTable, isCreateColumn = true, maxRow)` | Reads the cells **into** a `DataTable`. With `true` its columns are made anew. |
| `SetData(dataTable, withHeader = true, repeatFormat = false)`, `SetData(reader, …)`, `SetData<T>(items, …)` | Writes rows from the first cell on and returns the cells used. The source is a `DataTable`, an `IDataReader` or objects. With `repeatFormat` every row gets the format of the first one with data. Objects get a column per public property; `[DisplayName]` sets the header and `[Browsable(false)]` leaves a property out. |
| `SetCsv(csv, separator = ',', convertNumbers = true)`, `ToCsv(separator = ',')` | Text with separators. Numbers become numbers unless something would be lost (`007`). |
| `SetJson(json, withHeader = true, repeatFormat = false, convertDates = true)`, `ToJson(isIndented = false)` | A JSON list of objects; see [JSON](#json). |
| `Sort(column = 1, isDescending = false, hasHeader = false)`, `Sort(hasHeader, keys…)` | Sorts rows by columns of the range; `SortKey(Column, IsDescending)`. Numbers, texts, logical values, errors, blanks. Texts are compared by characters, not by Japanese readings. |
| `ClearContents()` | Removes values and formulas and keeps the format. |

Numbers are returned as `double`, texts as `string`, logical values as `bool`, and cells with a date or time format as `DateTime`. `DateTime`, `DateOnly`, `TimeOnly` and `TimeSpan` are stored as real Excel values that formulas can calculate with, and can be read back as any of these types or as `double` (days). The number format of the cell is kept; only a cell without one gets a default (`[h]:mm:ss` for a `TimeSpan`). Both date systems, 1900 and 1904, are supported.

```csharp
sheet.SetValue("A4", new DateOnly(2026, 12, 24));
sheet.SetValue("B4", new TimeOnly(22, 0));          // start
sheet.SetValue("C4", new TimeOnly(6, 30));          // end, on the next day
sheet.SetValue("D4", TimeSpan.FromHours(1));        // break
sheet.GetRange("E4").SetFormula("FLOOR(MOD(C4-B4,1)-D4,\"0:15\")");

excel.Calculate();
var worked = sheet.GetValue<TimeSpan>("E4");        // 07:30:00
var end = sheet.GetValue<TimeOnly?>("C5");          // null when the cell is blank
```

### Large data

```csharp
// Write: objects, a DataTable or an IDataReader. Rows are taken one at a time.
sheet.GetRange("A4").SetData(Enumerable.Range(1, 1_000_000).Select(i => new { No = i, Date = new DateOnly(2026, 1, 1).AddDays(i % 365), Amount = i * 1.5 }),
    repeatFormat: true);                            // every row looks like row 5, the first one with data

// Read: rows with cells ...
foreach (var row in sheet.ReadRows(fromRow: 5))
{
    var date = row.GetValue<DateOnly>("B");
    var amount = row.GetValue<decimal>(3);
}

// ... or objects, matched by the texts in the header row.
foreach (var item in sheet.ReadRows<Item>(headerRow: 4)) Console.WriteLine($"{item.Name} {item.Price}");
```

`SetData`, `Value` with a matrix and `ReadRows` are made for many rows. From 1,000 rows on, data written at once is kept compressed in memory, and `ReadRows` reads a sheet that has not been changed straight from the file.

| 10 columns | Time | Memory at most |
| --- | --- | --- |
| Write 100,000 rows and save | 2 s | 110 MB |
| Write 1,000,000 rows and save | 15 s | 200 MB |
| Read 1,000,000 rows with `ReadRows` | 8 s | 150 MB |

Measured on one PC; take them as a guide.

- A `SheetRow` has `Index`, `ColumnCount`, `[column]`, `["B"]`, `GetValue<T>(column)` and `ToArray()`. Rows without cells are left out.
- `ReadRows<T>` finds a property by its `[DisplayName]` or its name, ignoring case. Properties without a column keep their value. If no header matches, it throws `InvalidOperationException`; a value that does not fit its property throws `FormatException` with the address.
- Calculating, formatting whole columns of the data, `AutoFit`, pivot tables and copying the sheet keep the data compressed. Changing single cells in it, `Sort`, `AutoFitRow`, PDF and printing work too, but turn the rows into ordinary cells, which takes several times the memory.
- Calculating a workbook reads all sheets with formulas. For reading only, use `ReadRows` without calculating.

### JSON

```csharp
sheet.GetRange("A1").SetJson("""[{ "Item": "Apple", "Price": 120, "Date": "2026-12-26" }]""");
var items = sheet.GetRange("A1:C2").CreateTable("Items");
items.AppendJson("""[{ "item": "Pear", "price": 90 }]""");            // by the names of the columns
string json = items.ToJson();                                       // [{"Item":"Apple","Price":120, ...
```

- One object is one row, and its properties are the columns; the names come from the first row or the columns of the table. A name that is missing in some objects leaves their cells empty.
- Written: numbers, texts, `true`/`false`, null for empty cells and errors, dates as `2026-12-26` or `2026-12-26T09:30:00`, times as `09:30:00`, durations (`[h]:mm`) as `1.06:15:00`. `System.Text.Json` reads these as `DateTime`, `TimeOnly` and `TimeSpan`.
- Read: texts in these forms for dates and times become dates and times unless `convertDates` is false; an offset such as `+09:00` is not converted. Whole numbers with more digits than a cell keeps become texts. Lists and objects inside a property are refused with `NotSupportedException`.
- `AppendJson` finds the columns by name, whatever the order, and refuses names the table does not have.

### Formulas

| Member | Description |
| --- | --- |
| `SetFormula(formula)`, `Formula` | An A1 formula, with or without `=`. Every cell of the range gets the **same text**. |
| `SetFormulaR1C1(formula)` | An R1C1 formula; relative references differ from cell to cell. |
| `SetArrayFormula(formula)` | One array formula for the whole range, as with Ctrl+Shift+Enter. |
| `SetDynamicFormula(formula)` | A formula in the first cell whose result fills as many cells as it needs. |
| `SpillRange` | The cells filled by the formula in the first cell, or `null` when it is not such a formula. |
| `HasFormula` | Whether the first cell holds a formula. |

A formula with a missing parenthesis, quotation mark or operand throws `ArgumentException`, because Excel would refuse the file. Newer functions are written as in Excel; the prefixes in the file are added. See [Calculation](#calculation) for results.

#### Formulas that fill several cells

```csharp
sheet.GetRange("E1").SetFormula("SORT(FILTER(A2:C100,C2:C100>90),3,-1)"); // fills E1:G… by itself
sheet.GetRange("I1").SetDynamicFormula("C2:C100*1.1");                    // an ordinary formula that is to fill cells
sheet.GetRange("K1").SetFormula("SUM(I1#)");                              // all cells filled by I1
book.Calculate();
var cells = sheet.GetRange("E1").SpillRange;                              // the cells filled now
```

- `SetFormula` fills cells by itself for functions that return several values (`FILTER`, `SORT`, `UNIQUE`, `SEQUENCE` …). Other formulas stay in one cell; use `SetDynamicFormula` for them.
- `A1#` is everything `A1` fills. `@` takes the one value of the own row or column.
- When the result grows or shrinks, the filled cells follow at the next calculation. They keep their own formatting.
- When a cell in the way has content, is merged or belongs to a table, nothing is overwritten and the result is `#SPILL!`. `FILTER` without a match and without a third argument gives `#CALC!`. In the file both are `#VALUE!`, because Excel refuses them there, and Excel calculates them again when it opens the file.
- When two new results need the same cell, neither is calculated here; Excel decides when it opens the file. `UncalculatedCells` lists them.

### Rich text, links and notes

| Member | Description |
| --- | --- |
| `SetRichText(runs…)`, `GetRichText()` | Parts with fonts of their own. `TextRun`: `Text`, `FontFamily`, `FontSize`, `IsBold`, `IsItalic`, `IsStrikethrough`, `Underline`, `Position`, `Foreground`; null takes the setting of the cell. A string can stand for a run. |
| `SetHyperlink(target, text = null, tooltip = "", applyFormat = true)`, `RemoveHyperlink(resetFormat = true)`, `Hyperlink` | A web address, a file, `mailto:…`, or `#Sheet2!A1` in this workbook. `CellHyperlink`: `Target`, `Tooltip`. |
| `SetComment(text, author = "", width = null, height = null, isVisible = false)`, `RemoveComment()`, `Comment` | A note on the first cell. `CellComment`: `Text`, `Author`. |

```csharp
sheet.GetRange("A1").SetRichText("H", new TextRun("2") { Position = FontPosition.Subscript }, "O");
sheet.GetRange("A2").SetHyperlink("#Summary!A1", "To the summary");
sheet.GetRange("A3").SetComment("Please check", author: "Tanaka");
```

### Comments with replies

```csharp
var thread = sheet.GetRange("C5").AddCommentThread("@Hanako Is this amount right?", "Taro", mentions: ["Hanako"]);
thread.Reply("Yes, it includes tax.", "Hanako");
thread.IsResolved = true;

foreach (var open in sheet.GetCommentThreads().Where(t => !t.IsResolved))
    Console.WriteLine($"{open.Cell.Address} {open.Comments[0].Author.Name}: {open.Comments[0].Text} ({open.Comments.Count - 1} replies)");
```

These are the comments Excel shows beside the sheet and people discuss in; notes are the yellow boxes above. A cell has either a note or a thread.

| Member | Description |
| --- | --- |
| `Range.AddCommentThread(text, author, time = null, mentions = null)` | Starts a thread on the first cell. Throws `InvalidOperationException` if the cell has a note or thread already. |
| `Range.CommentThread`, `Sheet.GetCommentThreads()` | The thread of the first cell or null, and all of the sheet. |
| `CommentThread`: `Comments`, `Cell`, `IsResolved`, `Reply(text, author, time = null, mentions = null)`, `Remove()` | `Comments` holds the first comment and its replies. |
| `ThreadComment`: `Text`, `Author`, `Time`, `Mentions`, `IsReply`, `Remove()` | Removing the first comment removes the thread. |
| `CommentPerson(Name, UserId = "", ProviderId = "None")` | A string stands for a person without an account. For an account of Microsoft Entra ID, `ProviderId` is `AD` and `UserId` is what Excel writes, `S::name@example.com::` with the object id. |

- `mentions` are people whose names stand in the text after an `@`. Excel marks them, but **no mail is sent**: that happens only when someone types the comment in Excel.
- Threads follow inserted and deleted rows and columns and are copied with their sheet. Within a repeated section of a template they stay on the first copy.
- Every thread also gets the note that Excel writes for programs without threads; `Comment` returns the texts of the thread there. `SetComment` and `RemoveComment` replace and remove a thread too.
- PDF and print do not contain comments.

### Format

| Member | Description |
| --- | --- |
| `SetFontFamily`, `SetFontSize`, `SetBold`, `SetItalic`, `SetUnderline`, `SetStrikethrough`, `SetFontPosition`, `SetForeground` | The font. `UnderlineStyle`: `None`, `Single`, `Double`; `FontPosition`: `Normal`, `Superscript`, `Subscript`. |
| `SetBackground`, `ClearBackground` | The fill. |
| `DrawBorder(color, position = All, style = Thin)`, `ClearBorder(position = All)` | Lines around **each** cell. `BorderPosition` are flags: `Left`, `Top`, `Right`, `Bottom`, `All`. `Horizontal` (top and right) and `Vertical` (left and top) are combinations kept for compatibility. `BorderStyle`: `None`, `Hair`, `Dotted`, `DashDot`, `Thin`, `DashDotDot`, `Dashed`, `MediumDashDotDot`, `MediumDashed`, `MediumDashDot`, `Thick`, `Medium`, `Double`. |
| `DrawOutline(color, style = Thin)` | A frame around the range as a whole. |
| `DrawDiagonal(color, diagonal = Up, style = Thin)` | `DiagonalBorder`: `None`, `Up`, `Down`, `Both`. |
| `SetFormat(format)` | The number format of Excel, such as `#,##0`. |
| `SetFormat<T>(format, culture = null)` | The number format, given as a [format string of .NET](#format-strings-of-net). |
| `SetHorizontalContentAlignment`, `SetVerticalContentAlignment` | `HorizontalAlignment`: `General`, `Left`, `Center`, `CenterContinuous`, `Right`, `Fill`, `Distributed`, `Justify`; `VerticalAlignment`: `Top`, `Center`, `Bottom`, `Distributed`, `Justify`. |
| `SetWrapText`, `SetShrinkToFit`, `SetIndent`, `SetRotation(degrees)`, `SetVerticalText` | Rotation runs from −90 (downwards) to 90 (upwards). Wrapping does not change the row height; see `AutoFitRow`. |
| `SetLocked`, `SetFormulaHidden` | Take effect once the sheet is protected. All cells are locked by default. |
| `Style` | The format of the first cell as `CellStyle`, read only: `FontFamily`, `FontSize`, `IsBold`, `IsItalic`, `IsStrikethrough`, `Underline`, `FontPosition`, `Foreground`, `Background`, `HorizontalAlignment`, `VerticalAlignment`, `IsWrapped`, `IsShrunkToFit`, `Indent`, `Rotation`, `IsVerticalText`, `Format`, `IsLocked`, `IsFormulaHidden`, `LeftBorder`, `RightBorder`, `TopBorder`, `BottomBorder`, `DiagonalBorder` (each a `BorderLine` with `Style` and `Color`) and `Diagonal`. |
| `ClearFormats()` | Removes all formatting and keeps the contents. |

Each method changes only the named setting and keeps the rest of the format. For whole columns (`B:D`) and rows (`5:6`) the format is set on the column or row itself, so cells filled in later have it too.

### Format strings of .NET

```csharp
sheet.GetRange("A2").SetFormat<DateTime>("yyyy/MM/dd HH:mm");   // yyyy/mm/dd hh:mm
sheet.GetRange("B:B").SetFormat<decimal>("N2");                 // #,##0.00
sheet.GetRange("C2").SetFormat<TimeSpan>(@"hh\:mm");            // hh:mm

var japanese = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
string code = ExcelFormat.FromDotNet<DateOnly>("M月d日(ddd)", japanese);   // [$-411]m"月"d"日("ddd)
```

`SetFormat<T>` and `ExcelFormat.FromDotNet<T>` take the strings known from `ToString`, standard (`d`, `N2`, `C`) and custom ones. `T` says what they are meant for: a number type, `DateTime`, `DateOnly`, `TimeOnly`, `DateTimeOffset` or `TimeSpan`. Separators, names and symbols come from the culture, by default the current one, and names of days and months appear in its language.

What Excel cannot show throws `NotSupportedException` with the reason, and what .NET does not accept throws `FormatException`. Not possible are:

- dates: `h` without `tt`, `HH` with `tt`, a month next to hours, minutes alone, time zones (`K`, `z`), more than milliseconds, `F` for optional decimals
- `TimeSpan`: days and the standard formats `c`, `g`, `G`. For more than 24 hours use `SetFormat("[h]:mm:ss")`.
- numbers: `X`, `G3`, `‰`, a lowercase `e`, and grouping other than by thousands

Some values look different from `ToString`, because Excel displays them:

- The decimal point and the thousands separator of numbers are those of the user's Excel, not of the culture.
- Excel rounds halves away from zero (`-1234.5` as `N0` is `-1,235`, in .NET `-1,234`), and shows no sign for a number rounded to zero.
- Whether a format with sections uses the one for zero is decided before rounding.
- `#,##0.##` leaves the point after a whole number: `5.`.

### Copying, moving, merging

| Member | Description |
| --- | --- |
| `CopyToRange(dest)` | Values, formulas (relative references follow), formats and merged cells. Conditional formats and validations are not copied. |
| `CopyFormatTo(dest)` | Only the format. A larger destination is filled by repeating the pattern. |
| `CopyValuesTo(dest)` | Values and results of formulas. |
| `Insert(InsertShiftType)`, `Delete(DeleteShiftType)` | Moves the neighboring cells. |
| `Merge()`, `Unmerge()`, `IsMerged`, `MergedRange` | Merging keeps the first value only, as in Excel. |
| `Select()` | Selects the cells and activates the sheet. |

### Validation and conditional formats

```csharp
sheet.GetRange("C2:C100").AddWholeNumberValidation(ComparisonOperator.Between, 1, 10,
    new ValidationMessage { Error = "Enter 1 to 10." });
sheet.GetRange("D2:D100").AddCompareRule(ComparisonOperator.LessThan, 0, new RuleStyle { Foreground = Color.Red });
sheet.GetRange("A2:F100").AddFormulaRule("$F2=\"done\"", new RuleStyle { Background = Color.LightGray });
```

| Validation | Allows |
| --- | --- |
| `AddListValidation(items, …)` | one of the texts, at most 255 characters together |
| `AddListValidation(range)` | one of the values in other cells |
| `AddWholeNumberValidation`, `AddNumberValidation`, `AddDateValidation`, `AddTimeValidation`, `AddTextLengthValidation` `(comparison, value, value2 = null, message = null)` | values that compare to one or two limits |
| `AddFormulaValidation(formula, message = null)` | what makes a formula true; it is written for the first cell |
| `RemoveValidation()` | everything again; rules of neighboring cells stay |

`ComparisonOperator`: `Between`, `NotBetween`, `Equal`, `NotEqual`, `GreaterThan`, `LessThan`, `GreaterThanOrEqual`, `LessThanOrEqual`. `ValidationMessage`: `Action` (`ValidationAction`: `Stop`, `Warning`, `Information`), `ErrorTitle`, `Error`, `PromptTitle`, `Prompt`, `AllowsBlank`.

| Conditional format | Applies to |
| --- | --- |
| `AddCompareRule(comparison, value, style, value2 = null)` | cells that compare to numbers, dates, texts or formulas starting with `=` |
| `AddFormulaRule(formula, style)` | cells for which a formula, written for the first cell, is true |
| `AddTextRule(text, style)` | cells whose text contains another one |
| `AddDuplicateRule`, `AddUniqueRule`, `AddBlankRule`, `AddErrorRule` `(style)` | as the names say |
| `AddTopRule(rank, style, isPercent = false, isBottom = false)` | the largest or smallest values |
| `AddAverageRule(style, isBelow = false)` | cells above or below the average |
| `AddColorScale(min, max, middle = null)` | all, with a color by value |
| `AddDataBar(color, min = null, max = null, showsValue = true)` | all, with a bar |
| `AddIconSet(icons, isReversed = false, showsValue = true)` | all, with an icon of `IconSet`: `ThreeArrows`, `ThreeArrowsGray`, `ThreeFlags`, `ThreeTrafficLights`, `ThreeTrafficLightsWithFrame`, `ThreeSigns`, `ThreeSymbols`, `ThreeSymbolsWithoutCircle`, `FourArrows`, `FourArrowsGray`, `FourRedToBlack`, `FourRatings`, `FourTrafficLights`, `FiveArrows`, `FiveArrowsGray`, `FiveRatings`, `FiveQuarters` |
| `ClearConditionalFormats()` | removes the rules of the cells |

`RuleStyle`: `Foreground`, `Background`, `IsBold`, `IsItalic`, `IsStrikethrough`, `Underline`, `BorderColor`, `Format`; null keeps the format of the cell.

`AddSparklines(data, type = Line, color = null, showsMarkers = false)` shows a small chart in each cell, one per row (or, for a single row of cells, per column) of the data. `SparklineType`: `Line`, `Column`, `WinLoss`.

## Tables and filters

```csharp
ExcelTable table = sheet.GetRange("A1:D10").CreateTable("Sales");
table.AppendRows([["A-1", "East", 3, 1200], ["A-2", "West", 1, 800]]);
table.SetTotalLabel(table.ColumnNames[0], "Total");
table.SetTotal(table.ColumnNames[3], TotalFunction.Sum);
table.AutoFilter!.Filter(2, "East");
```

`Range.CreateTable(name = null, styleName = "TableStyleMedium2")` makes a range a table; its first row becomes the header.

| `ExcelTable` | Description |
| --- | --- |
| `Name`, `Range`, `DataRange`, `ColumnNames` | `DataRange` leaves out header and totals. |
| `StyleName`, `HasBandedRows`, `HasBandedColumns`, `HighlightsFirstColumn`, `HighlightsLastColumn` | The look: `TableStyleLight1`–`21`, `Medium1`–`28`, `Dark1`–`11`, or null. |
| `AppendRows(rows)` | Adds rows of values. Cells below move down when needed; format and column formulas continue. |
| `ToJson(isIndented = false)`, `AppendJson(json, convertDates = true)` | See [JSON](#json). |
| `Resize(lastRow)` | Changes which rows belong to the table. No cells move. |
| `SetTotal(column, function)`, `SetTotalLabel(column, label)`, `RemoveTotals()` | The totals row. `TotalFunction`: `None`, `Sum`, `Average`, `Count`, `CountNumbers`, `Max`, `Min`, `StdDev`, `Var`. |
| `AutoFilter` | The filter of the header, or null. |
| `AddSlicer(column, sheet = null)`, `Slicers` | See [Slicers](#slicers). |
| `CreatePivotTable(destination, options)` | Later rows of the table belong to the source, too. |
| `Delete()` | Turns the table into ordinary cells. Refused while formulas use its name. |
| `Element` | The XML of the table. |

`Range.SetAutoFilter()` adds a filter outside of tables; a sheet can have one, in `Sheet.AutoFilter`.

| `AutoFilter` | Description |
| --- | --- |
| `Range` | The list with its header. |
| `Filter(column, texts…)` | Shows rows whose cell displays one of the texts; an empty text stands for blanks. |
| `Filter(column, comparison, value, comparison2 = null, value2 = null, matchesEither = false)` | One or two conditions. Texts may contain `*` and `?`. |
| `Clear(column)`, `Clear()` | Removes conditions. |
| `Apply()` | Applies them again after values have changed. |

## Drawings

Charts, shapes and pictures share the base class `ExcelDrawing`. They are found by the name shown in Excel's name box, also inside groups. For an object in a group, position and size are those of the group.

| `ExcelDrawing` | Description |
| --- | --- |
| `Name` | The name in the name box. |
| `RowIndex`, `ColumnIndex` | The cell of the top-left corner, **0-based**. Setting moves the drawing without resizing it. |
| `Left`, `Top` | The offset within that cell, in pixels. |
| `GetSize()`, `SetSize(width, height)` | Pixels. The top-left corner and the placement stay. |
| `Placement` | What happens when cells change; see below. |
| `AnchorTo(cells, placement = MoveAndSize, margin = default)` | Moves the drawing to cells of its sheet and gives it their size, less the `margin`. |
| `GetAnchorRange()` | The cells the drawing touches. |
| `SaveImage(file or stream, options = null)` | An image of the drawing alone; see [Images](#images). |
| `Delete()` | Removes it from the sheet. |
| `Element` | The XML of the drawing. |

### Anchors

`Placement` is the setting under *Format Shape → Size & Properties → Properties* in Excel:

| `DrawingPlacement` | In Excel | Rows inserted above | Cells under it resized or hidden |
| --- | --- | --- | --- |
| `MoveAndSize` | Move and size with cells | moves | is stretched |
| `MoveOnly` | Move but don't size with cells | moves | keeps its size |
| `FreeFloating` | Don't move or size with cells | stays | stays |

```csharp
var shape = sheet.AddShape(ShapeStyle.RoundRectangle);
shape.Name = "Note";
shape.Text = "Checked";
shape.VerticalAlignment = VerticalAlignment.Center;
shape.HorizontalAlignment = HorizontalAlignment.Center;

shape.AnchorTo(sheet.GetRange("B3:D6"));                              // exactly over the cells, stretched with them
shape.AnchorTo(sheet.GetRange("B3:D6"), DrawingPlacement.MoveOnly);   // same place, but the size is fixed
shape.AnchorTo(sheet.GetRange("B3:D6"), margin: 4);                   // 4 pixels inside the edges of the cells
shape.AnchorTo(sheet.GetRange("B3:D6"), margin: new DrawingMargin(left: 8, top: 4, right: 8, bottom: 4));

(shape.RowIndex, shape.ColumnIndex) = (2, 1);                         // 0-based: cell B3
(shape.Left, shape.Top) = (5, 5);                                     // pixels within that cell
shape.SetSize(200, 80);
shape.Placement = DrawingPlacement.FreeFloating;                      // stays when rows or columns change

sheet.GetImage("Logo").Placement = DrawingPlacement.MoveOnly;         // drawings of a template, too
```

- `margin` is the space to the edges of the cells in pixels: a number for all sides, or a `DrawingMargin(horizontal, vertical)` or `DrawingMargin(left, top, right, bottom)` with `Left`, `Top`, `Right` and `Bottom`. A negative margin throws `ArgumentOutOfRangeException`, and one that leaves no room for the drawing `ArgumentException`; the drawing is then unchanged.
- `AnchorTo` does not keep the proportions of a picture.
- Changing `Placement` does not move the drawing. New drawings start as `MoveOnly`; those of a template keep their setting.
- The setting is followed when this library changes rows and columns (inserting, deleting, sizes, `AutoFit`, hiding, filters), and by Excel afterwards.
- A drawing between two cells (`MoveAndSize`, `FreeFloating`) is stored by its corner cells. Excel rounds column widths for the screen, so its size there can differ from `GetSize` by some pixels. With `MoveOnly`, `SetSize` stores an exact size.

### Shapes

`Sheet.AddShape(shapeStyle)` adds a shape at B2. `ShapeStyle`: `Rectangle`, `RoundRectangle`, `Ellipse`, `Triangle`, `RightTriangle`, `Diamond`, `Parallelogram`, `Trapezoid`, `Hexagon`, `Octagon`, `Plus`, `Pentagon`, `Chevron`, `Star5`, `RightArrow`, `LeftArrow`, `UpArrow`, `DownArrow`, `Heart`, `Cloud`, `Can`, `Cube`.

| `ExcelDrawingShape` | Description |
| --- | --- |
| `Text` | Setting keeps the format of the first paragraph; a link to a cell is removed. |
| `VerticalAlignment` | Where the text stands: `Top`, `Center` or `Bottom`. |
| `HorizontalAlignment` | `Left`, `Center`, `Right`, `Justify` or `Distributed`, for all lines. |
| `Rotation` | Degrees, clockwise. |
| `SetBackground(color)`, `SetBackgroundGradient(colors)` | Fill; gradients run from the top (0) to the bottom (100). |
| `SetBorder(color)`, `SetBorderWidth(points)`, `SetBorderGradient(colors)` | Outline. |

### Pictures

`Sheet.AddImage(path)` and `AddImage(stream)` add a PNG, JPEG, GIF or BMP at A1 in its own size. `ExcelDrawingImage` has `Replace(path)` and `Replace(stream)`, which keep place, size and cropping, and `ResizeToOriginal()`.

### Charts

Changing a chart designed in Excel leaves its look alone:

```csharp
var chart = sheet.GetChart("SalesChart");           // the name shown in Excel's name box
chart.Title = "Sales 2026";
chart.SetSeriesRange(0, sheet.GetRange("B4:B18"), sheet.GetRange("A4:A18"));
```

Charts can also be made from scratch:

```csharp
var combined = sheet.AddChart(ChartType.Column);
combined.AddSeries(sheet.GetRange("B2:B13"), sheet.GetRange("A2:A13"), sheet.GetRange("B1"));
combined.AddSeries(ChartType.Line, sheet.GetRange("C2:C13"), sheet.GetRange("A2:A13"), sheet.GetRange("C1"), onSecondaryAxis: true);
combined.ValueAxis!.Format = "#,##0";
combined.SecondaryValueAxis!.Format = "0%";
combined.LegendPosition = LegendPosition.Right;
combined.SetSeriesColor(1, Color.Firebrick);
combined.SetDataLabels(1, ChartLabels.Value, "0%");
```

`ChartType`: `Line`, `Bar`, `Column`, `Scatter`, `Pie`, `Doughnut`, `Area`, `Radar`, `StackedColumn`, `StackedColumn100`, `StackedBar`, `StackedBar100`, `StackedArea`, `StackedArea100`, `StackedLine`, `Waterfall`, `Treemap`. Other kinds, such as bubble, stock and 3-D charts, can be edited when a template contains them. Of the kinds introduced with Excel 2016, waterfalls and treemaps can be made and printed; the others (sunburst, histogram, funnel …) are listed and can be edited, but are left out of PDF, print and images.

| `ExcelDrawingChart` | Description |
| --- | --- |
| `Title` | Setting keeps the format of an existing title. |
| `SeriesCount`, `GetSeriesFormula(index)` | The number of series, and the source of one (`Report!$B$2:$B$10`). |
| `SetSeriesRange(index, values, categories = null)`, `SetSeriesName(index, nameCell)` | Points a series at other cells, keeping its look. |
| `AddSeries(values, categories, nameCell = null)`, `AddSeries(xRange, yRanges)` | Adds series of the chart's own type. |
| `AddSeries(type, values, categories, nameCell = null, onSecondaryAxis = false)` | Adds a series of another type. Columns, lines and areas can be combined. |
| `RemoveSeries(index)` | Removes a series. |
| `SetSeriesColor(index, color)`, `SetPointColor(index, point, color)` | The color of a series or of one point, such as a slice of a pie. |
| `SetSeriesLine(index, width = null, hasMarkers = null, isSmooth = null)` | Lines, scatter and radar charts. A width of 0 leaves only the markers. |
| `SetDataLabels(index, labels, format = null)` | `ChartLabels` are flags: `None`, `Value`, `CategoryName`, `SeriesName`, `Percentage`. |
| `LegendPosition` | `None`, `Bottom`, `Top`, `Left`, `Right`, `TopRight`. |
| `CategoryAxis`, `ValueAxis`, `SecondaryValueAxis` | A `ChartAxis`, or null when the chart has none. |
| `TotalPoints`, `HasConnectorLines` | Waterfalls only: the points, counted from 0, that stand on the axis as totals, and the lines between the columns. |
| `GroupLabels`, `SetGroupColor(name, color)` | Treemaps only: how the names of the groups are shown (`TreemapGroupLabels`: `None`, `Banner`, `Overlapping`), and the color of a group. |
| `Part`, `ChartPart` | The part of the SDK. Waterfalls and treemaps have an `ExtendedChartPart`, which only `Part` returns. |

`ChartAxis`: `Title`, `Minimum`, `Maximum`, `MajorUnit`, `LogBase`, `IsReversed`, `Format`, `HasGridLines`, `IsVisible`, `Element`. Null stands for automatic.

Colors, labels and totals of single points stay with their cells when rows or columns are inserted or deleted, or a template is filled in.

#### Waterfall and treemap

```csharp
var profit = sheet.AddChart(ChartType.Waterfall);
profit.AddSeries(sheet.GetRange("B2:B8"), sheet.GetRange("A2:A8"));
profit.TotalPoints = [0, 6];                        // the first and the last column stand on the axis

var sales = sheet.AddChart(ChartType.Treemap);
sales.AddSeries(sheet.GetRange("F2:F20"), sheet.GetRange("D2:E20")); // D: group, E: item
sales.GroupLabels = TreemapGroupLabels.Banner;
sales.SetGroupColor("Fruit", Color.SeaGreen);
```

- Such a chart has one series. Properties of the other kinds throw an `InvalidOperationException`.
- The categories of a treemap have a column for each level, from the group to the item. An empty cell continues the group above it.
- Excel 2016 or later shows these charts; earlier versions show a note in their place. LibreOffice 26.8 cannot draw them either, but the PDF of this library contains them with `PrintLayout.LibreOffice` too.

### Form controls

Check boxes, option buttons, lists and buttons, as in Excel under Developer, Insert.

```csharp
var agree = sheet.AddFormControl(FormControlType.CheckBox, "I agree", sheet.GetRange("B3:C3"));
agree.LinkedCell = "H3";                                        // TRUE or FALSE, for use in formulas
agree.IsChecked = true;

sheet.AddFormControl(FormControlType.GroupBox, "Delivery", sheet.GetRange("B5:D8"));
var normal = sheet.AddFormControl(FormControlType.OptionButton, "Normal", sheet.GetRange("B6:C6"));
sheet.AddFormControl(FormControlType.OptionButton, "Express", sheet.GetRange("B7:C7"));
normal.LinkedCell = "H5";                                       // 1 or 2, for both buttons
normal.IsChecked = true;

var city = sheet.AddFormControl(FormControlType.DropDown, cells: sheet.GetRange("B10:C10"));
city.SetItems("Tokyo", "Osaka", "Fukuoka");                     // or city.ListRange = "Data!$A$2:$A$20"
city.SelectedIndex = 1;

foreach (var control in sheet.GetFormControls().Where(c => c.Type == FormControlType.CheckBox))
    Console.WriteLine($"{control.Text}: {control.IsChecked}");
```

`AddFormControl(type, text = "", cells = null)` puts a control over the given cells, or at B2 in a usual size. A `FormControl` is an `ExcelDrawing`, so it is placed, named and deleted like one. Controls are found with `GetFormControls()` and `GetFormControl(name)`, and are not among the shapes. `FormControlType` is `Button`, `CheckBox`, `OptionButton`, `GroupBox`, `DropDown`, `ListBox`, `Label`, `ScrollBar` or `Spinner`.

| `FormControl` | For | Description |
| --- | --- | --- |
| `Type` | all | The kind of control. |
| `Text` | `Button`, `CheckBox`, `OptionButton`, `GroupBox`, `Label` | The caption. |
| `SetFont(name, size, bold, italic, color)` | `Button` | All optional; what is left out stays. |
| `IsChecked`, `State` | `CheckBox`, `OptionButton` | `CheckState` is `Unchecked`, `Checked` or, for check boxes, `Mixed`. |
| `LinkedCell` | all with a state | The cell that holds the state, such as `"C5"` or `"Data!C5"`, or null. |
| `ListRange`, `SetItems(items)`, `Items` | `DropDown`, `ListBox` | The items come from cells or are fixed texts. |
| `SelectedIndex`, `SelectedItem` | `DropDown`, `ListBox` | **0-based**; -1 and null for none. |
| `Selection`, `SelectedIndices` | `ListBox` | `ListSelection` is `Single`, `Multiple` or `Extended`. |
| `DropDownLines` | `DropDown` | The lines shown when open. |
| `Value`, `Minimum`, `Maximum`, `Step`, `PageStep`, `IsHorizontal` | `ScrollBar`, `Spinner` | 0 to 30000. `PageStep` and `IsHorizontal` are for scroll bars only. |
| `Macro` | all | The name of a macro that is in the workbook (.xlsm) already. This library does not write macros. |
| `IsPrinted`, `IsLocked`, `Is3D` | all; `Is3D` not for buttons, labels, scroll bars and spinners | At first everything but buttons is printed. |

- **The linked cell is in charge.** Reading the state reads the cell, setting it writes there, over a formula or a template tag too, and so does setting `LinkedCell`. The cell holds TRUE, FALSE or #N/A for a check box, the number of the choice **counted from 1** for option buttons and lists (0 for none), or the value. An empty cell means off.
- Option buttons belong together when they lie entirely inside the same `GroupBox`, or outside all of them. They share one linked cell.
- Linked cells and list ranges follow inserted rows. On a copied sheet the controls use the cells of the copy. In a repeated section of a template each copy gets its own control with its own linked cell, and `{{tags}}` in captions are filled in.
- PDF, printing and images show controls in their present state. Unlike Excel, which prints scroll bars as plain gray areas, they look as on the screen. Excel prints check marks smaller on a magnified display; here their size is always the same.
- A member that a control does not have throws `InvalidOperationException` when set. Controls of files saved by Excel 2007 are kept but not listed, and neither are ActiveX controls.

## Pivot tables

```csharp
var pivot = source.GetRange("A1:F500").CreatePivotTable(excel.AddSheet("Pivot").GetRange("A3"), new PivotOptions
{
    Rows = [new("Date") { GroupBy = PivotGrouping.Years }, new("Date") { GroupBy = PivotGrouping.Months }, "Region"],
    Columns = ["Product"],
    Filters = [new("Channel") { Only = ["Web"] }],
    Values = ["Amount", new("Amount", PivotFunction.Average) { Name = "Average", Format = "#,##0.0" }],
});
```

The first row of the source holds the column names. The result is written into the cells as well, so it can be read and printed without Excel.

| `PivotOptions` | Default | Description |
| --- | --- | --- |
| `Name` | `PivotTable1` … | |
| `Rows`, `Values` | — | At least one of each. |
| `Columns`, `Filters` | none | `Filters` stand above the table. |
| `CalculatedFields` | none | `PivotCalculatedField(Name, Formula)`: more columns to use in `Values`. |
| `HasValuesInRows` | false | Several values stand below each other instead of side by side. |
| `ValuesPosition` | last | How many row fields (or column fields) come before the values; 0 puts the values first. |
| `Layout` | `Compact` | `PivotLayout`: `Compact`, `Outline`, `Tabular`. |
| `HasRowTotals`, `HasColumnTotals` | true | Grand totals at the right and at the bottom. |
| `StyleName` | `PivotStyleLight16` | |
| `RefreshOnOpen` | true | Excel reads the source again when it opens the file. |
| `Culture` | that of the thread | Captions in Japanese, or in English for all others. |

`PivotField(Column)`; a string can stand for it:

| Member | Description |
| --- | --- |
| `Sort` | `PivotSort`: `Ascending`, `Descending`, `Source` (order of appearance). |
| `HasSubtotal` | Subtotals when further fields follow. Default true. |
| `GroupBy` | `PivotGrouping`: `None`, `Years`, `Quarters`, `Months`, `Days`, `Numbers`. One date column can be used for several fields. |
| `GroupInterval`, `GroupStart`, `GroupEnd` | The width and limits of ranges of numbers, or the number of days. |
| `Only` | The only values to include; null stands for blanks. |

`PivotValue(Column, Function = Sum)`; a string stands for a sum: `Name` (caption), `Format`, `ShowAs` (`PivotShowAs`: `Value`, `PercentOfTotal`, `PercentOfColumn`, `PercentOfRow`). `PivotFunction`: `Sum`, `Count`, `Average`, `Max`, `Min`, `Product`, `CountNumbers`, `StdDev`, `StdDevP`, `Var`, `VarP`.

| `PivotTable` | Description |
| --- | --- |
| `Name`, `Range` | Without the filters. |
| `Source` | The source cells, or null when they are not in this workbook. After setting them call `Refresh`. |
| `Refresh()` | Reads the source again, also for tables of a template. Tables that share one source are refreshed together, as in Excel. Tables with features the library does not know are refused and left as they are. |
| `RefreshOnOpen` | Leaves that to Excel, whatever features the table uses. |
| `AddSlicer(field, sheet = null)`, `Slicers` | See [Slicers](#slicers). |
| `AddTimeline(column, sheet = null)`, `Timelines` | See [Timelines](#timelines). |
| `Delete()` | Removes the table and its cells. |
| `Element` | The XML of the table. |

### Filters, sorting by values and calculated items

```csharp
var ranking = source.GetRange("A1:F500").CreatePivotTable(excel.AddSheet("Ranking").GetRange("A3"), new PivotOptions
{
    Rows = [new("Product") { Conditions = [PivotFilter.Top(10)], Sort = PivotSort.Descending, SortBy = "Amount" }],
    Columns = ["Region"],
    Values = ["Amount"],
    CalculatedItems = [new("Region", "East + West", "=East+West")],
});
// The ten best products, the best one first. In a formula:
sheet.GetRange("H1").SetFormula("=GETPIVOTDATA(\"Amount\",Ranking!A3,\"Region\",\"East\")");
```

`PivotField.Conditions` takes one filter of each kind: by values, by labels and by dates. They are applied again with every refresh.

| `PivotFilter` | Description |
| --- | --- |
| `Top(amount, unit = Items, by = null)`, `Bottom(…)` | The largest or smallest items. `PivotRank`: `Items` (their number), `Percent`, `Sum` (as many as are needed for that sum). `by` names a value; default the first one. |
| `ByValue(comparison, value, second = null, by = null)` | Items whose value compares with `ComparisonOperator`. |
| `ByLabel(comparison, text, second = null)`, `LabelContains(text, negate = false)`, `LabelBeginsWith(…)`, `LabelEndsWith(…)` | By the texts shown. |
| `ByDate(comparison, date, second = null)` | For a column of dates that is not grouped. |

- `PivotField.SortBy` names the value to sort by, in the direction of `Sort`. Equal values come in the same order as in Excel.
- `PivotCalculatedItem(Column, Name, Formula)` adds an item to a field, made of its other items: `=East+West*2`. As in Excel, this is not possible together with grouped fields, with averages, standard deviations or variances, and for fields used as filters of the page.
- `GETPIVOTDATA` reads what the table shows and is `#REF!` for anything else. Items are given as in Excel. An item of a page filter works when it is the only one selected. Groups go by their caption, or by a number: the lower bound of a range of numbers, the number of a year, quarter, month, day, hour, minute or second (such as `2026` or `3`), or a date within a range of days. Outer fields may be left out as long as only one row or column fits.

### Calculated fields

```csharp
var margins = source.GetRange("A1:F500").CreatePivotTable(excel.AddSheet("Margins").GetRange("A3"), new PivotOptions
{
    Rows = ["Region"],
    Columns = [new("Date") { GroupBy = PivotGrouping.Years }],
    CalculatedFields = [new("Margin", "=(Amount-Cost)/Amount")],
    Values = ["Amount", new("Margin") { Format = "0.0%" }],
    HasValuesInRows = true,                         // Amount and Margin below each other
});
```

- As in Excel, the formula works on the **sums** of the columns, in the totals too: `Amount/Quantity` divides the sum of the amounts by the sum of the quantities.
- Column names with spaces or signs go in single quotes: `'Unit price' * 2`. Other calculated fields and functions can be used, cell references cannot.
- A column grouped into ranges of numbers cannot be used in a formula; Excel would take it for zero.

### Slicers

```csharp
var orders = source.GetRange("A1:F500").CreateTable("Orders");
var report = excel.AddSheet("Report");
var byRegion = orders.CreatePivotTable(report.GetRange("A3"), new PivotOptions { Rows = ["Region"], Values = ["Amount"] });
var byProduct = orders.CreatePivotTable(report.GetRange("A20"), new PivotOptions { Rows = ["Product"], Values = ["Amount"] });

Slicer slicer = byRegion.AddSlicer("Channel");      // any column of the source
slicer.Connect(byProduct);                          // filters both tables
slicer.Select("Web", "Shop");                       // the tables are calculated again
slicer.AnchorTo(report.GetRange("E3:F12"));
slicer.StyleName = "SlicerStyleDark2";

orders.AddSlicer("Region").Select("East");          // hides rows of the table
```

`PivotTable.AddSlicer` and `ExcelTable.AddSlicer` put it beside the table, or on the sheet given. For dates of a pivot table pass a field: `new("Date") { GroupBy = PivotGrouping.Months }`. `Sheet.GetSlicers()` and `GetSlicer(name)` find those of a template.

| `Slicer` | Description |
| --- | --- |
| `Select(items)`, `SelectAll()` | Presses buttons: values or the texts shown, null for blanks. Pivot tables are refreshed, rows of a table are hidden. |
| `Items` | `SlicerItem`: `Text`, `Value`, `IsSelected`, and `HasData`, which is false when other filters leave nothing of it. |
| `Connect(pivotTable)` | Filters another pivot table with the same source as well. |
| `Name`, `Field`, `PivotTables`, `Table` | What it filters. `Table` is null for pivot tables. |
| `Caption`, `HasHeader`, `ColumnCount`, `ButtonHeight` | `ButtonHeight` in points. |
| `StyleName` | `SlicerStyleLight1`–`6`, `Dark1`–`6`, `Other1`, `Other2`, a style of the workbook, or null. |
| `Delete()` | What it has filtered stays filtered; call `SelectAll()` first to show everything again. |

Size, place and `SaveImage` work as for other [drawings](#drawings). Slicers appear in PDF files, prints and images; with the layout of LibreOffice, which has no slicers, the text it shows instead.

### Timelines

```csharp
var sales = source.GetRange("A1:F500").CreateTable("Sales");
var months = sales.CreatePivotTable(excel.AddSheet("Months").GetRange("A10"), new PivotOptions { Rows = ["Region"], Values = ["Amount"] });

Timeline timeline = months.AddTimeline("Date");
timeline.Level = TimelineLevel.Months;
timeline.Select(new DateTime(2026, 4, 1), new DateTime(2026, 6, 30));
```

A timeline filters pivot tables by a period. Its field needs dates, and need not be shown in the table.

| `Timeline` | Description |
| --- | --- |
| `Select(from, to)`, `SelectAll()` | Both days belong to the period. The pivot tables are refreshed. |
| `StartDate`, `EndDate` | The period, or null. |
| `Level` | `TimelineLevel`: `Years`, `Quarters`, `Months`, `Days`. |
| `Connect(pivotTable)`, `PivotTables`, `Field`, `Name`, `Caption`, `Delete()` | As for slicers. |
| `ScrollPosition` | The date from which it shows. |
| `HasHeader`, `HasSelectionLabel`, `HasLevelSelector`, `HasScrollBar` | The parts to show. |
| `StyleName` | `TimeSlicerStyleLight1`–`6`, `Dark1`–`6`, a style of the workbook, or null. |

`Sheet.GetTimelines()` and `GetTimeline(name)` find those of a template.

## Page setup

```csharp
var page = sheet.PageSetup;
page.PaperSize = PaperSize.A4;
page.Orientation = PageOrientation.Landscape;
page.PrintArea = "A1:H120";
page.TitleRows = "1:3";                             // repeated on every page
page.FitToPages(wide: 1, tall: null);
page.SetMargins(top: 1.5, bottom: 1.5, left: 1, right: 1);
page.Header.Center = HeaderFooter.SheetName;
page.Footer.Right = $"{HeaderFooter.PageNumber} / {HeaderFooter.PageCount}";
page.AddRowBreak(40);                               // row 40 starts a new page
```

| `PageSetup` | Description |
| --- | --- |
| `PrintArea` | `"A1:H40"`, several areas with commas, or null for the whole sheet. |
| `TitleRows`, `TitleColumns` | Repeated on every page: `"1:3"`, `"A:B"`, or null. |
| `PaperSize` | `Letter`, `Tabloid`, `Legal`, `A3`, `A4`, `A5`, `A6`, `B4`, `B5` (JIS), `Postcard`, or another number of Excel as `(PaperSize)number`. Null when the file does not say. |
| `Orientation` | `PageOrientation`: `Portrait`, `Landscape`. |
| `Scale` | 10 to 400 percent. Setting it ends `FitToPages`. |
| `FitToPages(wide = 1, tall = 1)`, `IsFitToPages` | At most this many pages; null means as many as needed. Excel ignores manual page breaks while this is on. |
| `LeftMargin`, `RightMargin`, `TopMargin`, `BottomMargin`, `HeaderMargin`, `FooterMargin`, `SetMargins(top, bottom, left, right)` | Centimeters. |
| `IsCenteredHorizontally`, `IsCenteredVertically` | Centers the content on the page. |
| `PrintsGridLines`, `PrintsHeadings`, `IsBlackAndWhite` | What is printed. |
| `FirstPageNumber`, `IsOverThenDown` | Page numbers and order. |
| `AddRowBreak(row)`, `AddColumnBreak(column)` | The row or column starts a new page. |
| `RowBreaks`, `ColumnBreaks`, `RemoveRowBreak(row)`, `RemoveColumnBreak(column)`, `ClearBreaks()` | Page breaks set by hand. |
| `Header`, `Footer` | All pages, or the odd ones when even pages differ. |
| `FirstPageHeader`, `FirstPageFooter`, `IsFirstPageDifferent` | Setting a text turns the switch on. |
| `EvenPageHeader`, `EvenPageFooter`, `IsEvenPageDifferent` | The same for even pages. |

`HeaderFooter` has `Left`, `Center`, `Right` and `Set(left, center, right)`. The constants `PageNumber`, `PageCount`, `Date`, `Time`, `FileName`, `FilePath` and `SheetName` can be mixed with text; Excel's other codes work, too. `HeaderFooter.Escape(text)` makes a text with `&` appear as it is.

## PDF and printing

```csharp
PrintResult result = excel.SavePdf("report.pdf");
foreach (var omission in result.Omissions) Console.WriteLine(omission);

excel.SavePdf("as-on-screen.pdf", new PrintOptions { Layout = PrintLayout.Screen });
sheet.SavePdf("sheet.pdf", new PrintOptions { Layout = PrintLayout.LibreOffice });
excel.Print(new PrinterOptions { PrinterName = "Office printer", Copies = 2 });
```

| Member | Description |
| --- | --- |
| `ExcelOperator.SavePdf(file or stream, options = null)` | All visible sheets. |
| `ExcelOperator.SavePdf(file or stream, sheetNames, options = null)` | Some sheets in the given order. |
| `Sheet.SavePdf(file or stream, options = null)` | One sheet. |
| `ExcelOperator.Print(printer = null, options = null)`, `Print(sheetNames, …)`, `Sheet.Print(…)` | The same pages on a printer. |
| `ExcelOperator.GetPrinters()` | The names of the printers. |

| `PrintOptions` | Default | Description |
| --- | --- | --- |
| `Layout` | `Excel` | `PrintLayout`: `Excel` and `LibreOffice` place text and lines as these programs print them, `Screen` as Excel shows them in its window. |
| `FontDirectories` | none | Folders searched before the fonts of the system. |
| `DefaultPaperSize` | `A4` | For sheets that do not say. |
| `FirstPage`, `LastPage` | all | Counted from 1. |
| `Now` | now | The time in headers and footers. |
| `ScreenDpi` | from the workbook | The screen Excel would run on: 96 at 100 %, 192 at 200 %. Excel's row heights in print depend on it, and with `Screen` the widths of columns and text, too. |

| `PrinterOptions` | Default | Description |
| --- | --- | --- |
| `PrinterName` | the default printer | |
| `Copies`, `Collate` | 1, true | |
| `Duplex` | `PrinterDefault` | `PrinterDuplex`: `PrinterDefault`, `OneSided`, `LongEdge`, `ShortEdge`. |
| `Color` | the printer's setting | true for color, false for gray. |
| `DocumentName` | the file name | The name in the queue. |
| `OutputFile` | none | Windows only, for printers such as "Microsoft Print to PDF". |

`PrintResult` has `PageCount` and `Omissions`, which lists what could not be drawn or only in a simpler way, with the reason.

- On paper, Excel breaks some lines elsewhere than in its window, so text that fits on the screen can be cut off in print. `PrintLayout.Excel` repeats this, `PrintLayout.Screen` avoids it: line breaks and shown digits stay as in the window at every scale. Pages break where Excel's print breaks them; if one would not fit, all pages of the sheet get slightly smaller. Headers and footers are the same in both.
- Neither Excel nor LibreOffice is needed. Fonts come from the system and are embedded; on Linux install Japanese fonts, for example `fonts-noto-cjk`.
- Positions are usually within a point of the original. Charts can differ by a few points, and labels of pies by up to 12. A treemap whose legend takes several rows can be divided differently than in Excel.
- Windows prints directly. Linux and macOS print through CUPS (`lp`), which has **not been tried yet**.

## Images

```csharp
sheet.SaveImage("sheet.png");                                   // everything on the sheet, or its print area
sheet.GetRange("A1:F20").SaveImage("part.png", new ImageOptions { Scale = 2 });
sheet.GetChart("SalesChart").SaveImage("chart.svg");

excel.SavePageImages("report.png");                             // report-1.png, report-2.png ...

using var preview = new MemoryStream();                         // for a web response, for example
sheet.SaveImage(preview, new ImageOptions { Format = ImageFileFormat.Jpeg, JpegQuality = 80 });
```

| Member | Description |
| --- | --- |
| `Sheet.SaveImage(file or stream, options = null)` | The print area if there is one, otherwise A1 to the last cell or drawing. |
| `Range.SaveImage(file or stream, options = null)` | These cells and the drawings on them. |
| `ExcelDrawing.SaveImage(file or stream, options = null)` | One chart, shape or picture alone, also one inside a group. |
| `ExcelOperator.SavePageImages(fileName, options = null, print = null)` | The pages of the PDF, one file each. A number is added to the name: `report-1.png`. |
| `ExcelOperator.SavePageImages(open, options = null, print = null)` | The same, to the stream that `open` returns for the number of a page. The stream is closed afterwards. |

| `ImageOptions` | Default | Description |
| --- | --- | --- |
| `Format` | by the file name | `ImageFileFormat`: `Png`, `Jpeg`, `Svg`. Files end in `.png`, `.jpg`, `.jpeg` or `.svg`; streams get PNG. |
| `Scale` | 1 | 1 is the size on a screen at 100 % (96 pixels per inch), 2 twice as many pixels each way. |
| `Background` | white | What shows where a cell has no fill. `Color.Transparent` works for PNG and SVG. |
| `ShowsGridLines` | false | The pale lines between cells. |
| `ShowsHeadings` | false | The letters of the columns and the numbers of the rows. |
| `JpegQuality` | 90 | 1 to 100. |
| `FontDirectories` | none | Folders searched before the fonts of the system. |

`ImageResult` has `Width` and `Height` in pixels and `Omissions`, as for a PDF. `SavePageImages` returns a `PrintResult`.

- `SaveImage` shows cells as Excel's window does; `SavePageImages` shows pages as they are printed, with margins, headers and page breaks. `PrintOptions` applies to pages only.
- Works without Excel and on every system. Text in SVG files is drawn as shapes, so that it looks the same without the fonts; it cannot be selected.
- An image has at most 250 million pixels, a JPEG at most 65,500 each way; more throws `ArgumentException`. Use `SavePageImages` for long sheets.

## HTML

```csharp
excel.SaveHtml("report.html", new HtmlOptions { Language = "ja" });   // all visible sheets, in one file

// For a mail: the look is in each cell, the images are attachments.
var images = new List<HtmlImage>();
string body = sheet.GetRange("A1:H30").ToHtml(new HtmlOptions
{
    UsesInlineStyles = true,
    DrawingFormat = ImageFileFormat.Png,
    ImageSource = image => { images.Add(image); return $"cid:image{images.Count}"; },
});
```

| Member | Description |
| --- | --- |
| `ExcelOperator.SaveHtml(file or stream, options = null)` | All visible sheets, with links to each. |
| `Sheet.SaveHtml(…)`, `Range.SaveHtml(…)` | One sheet (its print area if there is one) or some cells. Returns `HtmlResult` with its `Omissions`. |
| `Sheet.ToHtml(options = null)`, `Range.ToHtml(options = null)` | A piece of HTML for a page or a mail. |

| `HtmlOptions` | Default | Description |
| --- | --- | --- |
| `Title`, `Language` | name of the file or sheet, none | Of the page. |
| `ShowsGridLines` | false | The pale lines between cells. |
| `IncludesDrawings`, `IncludesComments` | true | Notes appear when the mouse is over the cell. |
| `DrawingFormat` | `Svg` | `Svg` or `Png`. |
| `ImageSource` | inside the HTML | Gets each `HtmlImage` (`Name`, `ContentType`, `Content`) and returns the address to use. |
| `UsesInlineStyles` | false; true for `ToHtml()` without options | The look in each cell instead of a style sheet. |
| `FontDirectories` | none | Fonts to measure with. |

- Cells are a real table with text that can be searched and copied: number formats, fonts, fills, lines, merged cells, column widths, row heights, rich text, links, table styles and conditional formats. Hidden rows and columns are left out.
- Charts, shapes, pictures, slicers, timelines, turned text and icons are images; slicers do not react to clicks.
- The page names the fonts of the workbook but does not contain them. With other fonts lines may break elsewhere.
- Text is always escaped. Links that could run a script or lead to a sheet that is not in the page are left out and reported in `Omissions`.
- Many mail programs do not show images inside the HTML or place them freely: attach them with `ImageSource`, and use an image of the range where the look matters.

## Digital signatures

```csharp
using System.Security.Cryptography.X509Certificates;

var line = sheet.GetRange("B20").AddSignatureLine(new SignatureLineOptions { SignerName = "Taro Yamada", SignerTitle = "Director" });
excel.SaveAs("contract.xlsx");

using var certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.pfx", Environment.GetEnvironmentVariable("PFX_PASSWORD"));   // .NET 9 or later
ExcelSignatures.Sign("contract.xlsx", certificate, new SignatureOptions { Line = line.Id, Purpose = "Approved" });

foreach (var signature in ExcelSignatures.Read("contract.xlsx"))
    Console.WriteLine($"{signature.SignerName}: {(signature.IsValid ? "unchanged" : string.Join(", ", signature.Problems))}, trusted: {signature.IsTrusted()}");
```

A signature shows who signed a file, and that nothing has changed since. It belongs to the finished file, so save first and sign last: saving a signed file with `ExcelOperator` again removes its signatures, as in Excel.

| `ExcelSignatures` | Description |
| --- | --- |
| `Sign(file, certificate, options = null, password = "")` | Adds a signature. Earlier ones stay valid, so several people can sign one after the other. The certificate needs its private key, RSA or ECDSA. |
| `Read(file, password = "")` | The signatures, each checked against the content. |
| `Remove(file, password = "")` | Removes all signatures and leaves the content alone. |

`file` is a file name, or the content as `byte[]`; then the result is returned as a new array. An encrypted file needs its password and stays encrypted.

| `SignatureOptions` | Default | Description |
| --- | --- | --- |
| `Purpose`, `Role` | none | Why the file is signed, up to 255 characters, and the role of the signer. |
| `Time` | now | The time of signing. |
| `HashAlgorithm` | SHA256 | Or SHA384, SHA512. |
| `Chain` | none | Further certificates to store in the file, such as intermediate ones. |
| `Line` | none | The `Id` of a signature line to sign on. |
| `Text`, `Image` | the name in the certificate | What stands on the line: a text of up to 100 characters or a picture, such as a seal. |

| `ExcelSignature` | Description |
| --- | --- |
| `IsValid`, `Problems` | Whether everything Excel shows is as it was signed, and if not, why. |
| `IsTrusted(policy = null)` | Whether the certificate leads to a root this computer trusts, is not expired and not revoked. This may ask the certificate authority online; an `X509ChainPolicy` decides otherwise. |
| `Certificate`, `Certificates`, `SignerName` | The certificate of the signer, all that are stored, and the name in it. |
| `Time`, `Purpose`, `Role`, `Text`, `Line` | What was stated on signing. The time is that of the signer's computer. |
| `Uncovered` | Parts that the signature does not speak of and Excel ignores, such as data of other programs. |

- **`IsValid` does not say who signed.** Anyone can make a certificate with any name. Check `IsTrusted`, or compare the certificate with one you know. Excel shows a signature as valid only if both hold; with a certificate it does not trust, it reports a "recoverable" signature.
- The document properties are not signed, as in Excel.
- Time stamps of an authority are not added. Signatures of VBA projects are something else: they stay in the file, but cannot be made here.

### Signature lines

| Member | Description |
| --- | --- |
| `Range.AddSignatureLine(options = null, width = 256, height = 128)` | Adds a line at the first cell. In Excel, a double click signs on it. |
| `Sheet.GetSignatureLines()` | All lines of the sheet. |
| `SignatureLine`: `Id`, `Options`, `Cell`, `Remove()` | |
| `SignatureLineOptions`: `SignerName`, `SignerTitle`, `SignerEmail`, `Instructions`, `AllowsComments`, `ShowsDate` | What stands below the line, and what Excel tells and asks the signer. |

- Lines are part of the content: add them before anyone signs. Lines on a copied sheet are new ones and are signed separately.
- PDF, print and images show lines unsigned, because the signature ends with the change an open workbook may contain. `Omissions` says so.
- Drawing a line needs a font, on Linux for example `fonts-noto-cjk`.

## Calculation

| `CalculationMode` | When results are determined |
| --- | --- |
| `OnSave` (default) | On saving, or by `Calculate()`. Until then `GetValue` returns the last result. |
| `Always` | `GetValue` always returns the current result. Only what it depends on is calculated, and only after a change. |
| `OnOpen` | By Excel, when it opens the file. Saves fastest, but other programs see no results until then. |
| `Never` | Not at all; the results in the file stay. |

The mode is only about results: **references always follow inserted and deleted rows and columns.** `IsAutoCalculate = false` stands for `Never`.

```csharp
excel.CalculationMode = CalculationMode.Always;
sheet.SetValue("B2", 100);
var tax = sheet.GetValue<double>("B3");             // current, without a call to Calculate

foreach (var cell in excel.UncalculatedCells) Console.WriteLine($"{cell.SheetName}!{cell.Address}: {cell.Reason}");
```

- Results follow the order in which cells depend on each other, also across sheets, and use `double` like Excel.
- **No guessing.** A formula the calculator is not sure about gets no result. It is listed in `UncalculatedCells` as an `UncalculatedCell` (`SheetName`, `Address`, `Formula`, `Reason`), as are the cells that depend on it. Excel calculates them when it opens the file.
- Tables can be used by column name, and ranges can reach across sheets (`SUM(Jan:Dec!B2)`):

```csharp
sheet.GetRange("D3").SetFormula("[@Price]*[@Quantity]");          // inside the table
sheet.GetRange("G2").SetFormula("SUM(Sales[Amount])");
sheet.GetRange("G4").SetFormula("XLOOKUP(\"A-1\",Sales[Code],Sales[Price])");
```

### Supported functions (470)

- `ABS` `ACCRINTM` `ACOS` `ACOSH` `ACOT` `ACOTH` `ADDRESS` `AGGREGATE` `AND` `ARABIC` `ARRAYTOTEXT` `ASC` `ASIN` `ASINH` `ATAN` `ATAN2` `ATANH` `AVEDEV` `AVERAGE` `AVERAGEA` `AVERAGEIF` `AVERAGEIFS`
- `BASE` `BETA.DIST` `BETA.INV` `BETADIST` `BETAINV` `BIN2DEC` `BIN2HEX` `BIN2OCT` `BINOM.DIST` `BINOM.DIST.RANGE` `BINOM.INV` `BINOMDIST` `BITAND` `BITLSHIFT` `BITOR` `BITRSHIFT` `BITXOR`
- `CEILING` `CEILING.MATH` `CEILING.PRECISE` `CELL` `CHAR` `CHIDIST` `CHIINV` `CHISQ.DIST` `CHISQ.DIST.RT` `CHISQ.INV` `CHISQ.INV.RT` `CHISQ.TEST` `CHITEST` `CHOOSE` `CHOOSECOLS` `CHOOSEROWS` `CLEAN` `CODE` `COLUMN` `COLUMNS` `COMBIN` `COMBINA` `COMPLEX` `CONCAT` `CONCATENATE` `CONFIDENCE` `CONFIDENCE.NORM` `CONFIDENCE.T` `CONVERT` `CORREL` `COS` `COSH` `COT` `COTH` `COUNT` `COUNTA` `COUNTBLANK` `COUNTIF` `COUNTIFS` `COUPDAYBS` `COUPDAYS` `COUPDAYSNC` `COUPNCD` `COUPNUM` `COUPPCD` `COVAR` `COVARIANCE.P` `COVARIANCE.S` `CRITBINOM` `CSC` `CSCH` `CUMIPMT` `CUMPRINC`
- `DATE` `DATEDIF` `DATESTRING` `DATEVALUE` `DAVERAGE` `DAY` `DAYS` `DAYS360` `DB` `DBCS` `DCOUNT` `DCOUNTA` `DDB` `DEC2BIN` `DEC2HEX` `DEC2OCT` `DECIMAL` `DEGREES` `DELTA` `DEVSQ` `DGET` `DISC` `DMAX` `DMIN` `DOLLARDE` `DOLLARFR` `DPRODUCT` `DROP` `DSTDEV` `DSTDEVP` `DSUM` `DURATION` `DVAR` `DVARP`
- `EDATE` `EFFECT` `ENCODEURL` `EOMONTH` `ERF` `ERF.PRECISE` `ERFC` `ERFC.PRECISE` `ERROR.TYPE` `EVEN` `EXACT` `EXP` `EXPAND` `EXPON.DIST` `EXPONDIST`
- `F.DIST` `F.DIST.RT` `F.INV` `F.INV.RT` `F.TEST` `FACT` `FACTDOUBLE` `FALSE` `FDIST` `FILTER` `FIND` `FINDB` `FINV` `FISHER` `FISHERINV` `FIXED` `FLOOR` `FLOOR.MATH` `FLOOR.PRECISE` `FORECAST` `FORECAST.LINEAR` `FREQUENCY` `FTEST` `FV` `FVSCHEDULE`
- `GAMMA` `GAMMA.DIST` `GAMMA.INV` `GAMMADIST` `GAMMAINV` `GAMMALN` `GAMMALN.PRECISE` `GAUSS` `GCD` `GEOMEAN` `GESTEP` `GETPIVOTDATA` `GROWTH`
- `HARMEAN` `HEX2BIN` `HEX2DEC` `HEX2OCT` `HLOOKUP` `HOUR` `HSTACK` `HYPERLINK` `HYPGEOM.DIST` `HYPGEOMDIST`
- `IF` `IFERROR` `IFNA` `IFS` `IMABS` `IMAGINARY` `IMARGUMENT` `IMCONJUGATE` `IMCOS` `IMCOSH` `IMCOT` `IMCSC` `IMCSCH` `IMDIV` `IMEXP` `IMLN` `IMLOG10` `IMLOG2` `IMPOWER` `IMPRODUCT` `IMREAL` `IMSEC` `IMSECH` `IMSIN` `IMSINH` `IMSQRT` `IMSUB` `IMSUM` `IMTAN` `INDEX` `INDIRECT` `INT` `INTERCEPT` `INTRATE` `IPMT` `IRR` `ISBLANK` `ISERR` `ISERROR` `ISEVEN` `ISFORMULA` `ISLOGICAL` `ISNA` `ISNONTEXT` `ISNUMBER` `ISO.CEILING` `ISODD` `ISOWEEKNUM` `ISPMT` `ISREF` `ISTEXT`
- `KURT`
- `LARGE` `LCM` `LEFT` `LEFTB` `LEN` `LENB` `LET` `LINEST` `LN` `LOG` `LOG10` `LOGEST` `LOGINV` `LOGNORM.DIST` `LOGNORM.INV` `LOGNORMDIST` `LOOKUP` `LOWER`
- `MATCH` `MAX` `MAXA` `MAXIFS` `MDETERM` `MDURATION` `MEDIAN` `MID` `MIDB` `MIN` `MINA` `MINIFS` `MINUTE` `MINVERSE` `MIRR` `MMULT` `MOD` `MODE` `MODE.MULT` `MODE.SNGL` `MONTH` `MROUND` `MULTINOMIAL` `MUNIT`
- `N` `NA` `NEGBINOM.DIST` `NEGBINOMDIST` `NETWORKDAYS` `NETWORKDAYS.INTL` `NOMINAL` `NORM.DIST` `NORM.INV` `NORM.S.DIST` `NORM.S.INV` `NORMDIST` `NORMINV` `NORMSDIST` `NORMSINV` `NOT` `NOW` `NPER` `NPV` `NUMBERSTRING` `NUMBERVALUE`
- `OCT2BIN` `OCT2DEC` `OCT2HEX` `ODD` `OFFSET` `OR`
- `PDURATION` `PEARSON` `PERCENTILE` `PERCENTILE.EXC` `PERCENTILE.INC` `PERCENTRANK` `PERCENTRANK.EXC` `PERCENTRANK.INC` `PERMUT` `PERMUTATIONA` `PHI` `PHONETIC` `PI` `PMT` `POISSON` `POISSON.DIST` `POWER` `PPMT` `PRICE` `PRICEDISC` `PRICEMAT` `PROB` `PRODUCT` `PROPER` `PV`
- `QUARTILE` `QUARTILE.EXC` `QUARTILE.INC` `QUOTIENT`
- `RADIANS` `RAND` `RANDARRAY` `RANDBETWEEN` `RANK` `RANK.AVG` `RANK.EQ` `RATE` `RECEIVED` `REPLACE` `REPLACEB` `REPT` `RIGHT` `RIGHTB` `ROMAN` `ROUND` `ROUNDDOWN` `ROUNDUP` `ROW` `ROWS` `RRI` `RSQ`
- `SEARCH` `SEARCHB` `SEC` `SECH` `SECOND` `SEQUENCE` `SERIESSUM` `SHEET` `SHEETS` `SIGN` `SIN` `SINH` `SKEW` `SKEW.P` `SLN` `SLOPE` `SMALL` `SORT` `SORTBY` `SQRT` `SQRTPI` `STANDARDIZE` `STDEV` `STDEV.P` `STDEV.S` `STDEVA` `STDEVP` `STDEVPA` `STEYX` `SUBSTITUTE` `SUBTOTAL` `SUM` `SUMIF` `SUMIFS` `SUMPRODUCT` `SUMSQ` `SUMX2MY2` `SUMX2PY2` `SUMXMY2` `SWITCH` `SYD`
- `T` `T.DIST` `T.DIST.2T` `T.DIST.RT` `T.INV` `T.INV.2T` `T.TEST` `TAKE` `TAN` `TANH` `TBILLEQ` `TBILLPRICE` `TBILLYIELD` `TDIST` `TEXT` `TEXTAFTER` `TEXTBEFORE` `TEXTJOIN` `TEXTSPLIT` `TIME` `TIMEVALUE` `TINV` `TOCOL` `TODAY` `TOROW` `TRANSPOSE` `TREND` `TRIM` `TRIMMEAN` `TRUE` `TRUNC` `TTEST` `TYPE`
- `UNICHAR` `UNICODE` `UNIQUE` `UPPER`
- `VALUE` `VALUETOTEXT` `VAR` `VAR.P` `VAR.S` `VARA` `VARP` `VARPA` `VDB` `VLOOKUP` `VSTACK`
- `WEEKDAY` `WEEKNUM` `WEIBULL` `WEIBULL.DIST` `WORKDAY` `WORKDAY.INTL` `WRAPCOLS` `WRAPROWS`
- `XIRR` `XLOOKUP` `XMATCH` `XNPV` `XOR`
- `YEAR` `YEARFRAC` `YIELD` `YIELDDISC` `YIELDMAT`
- `Z.TEST` `ZTEST`

The results were compared with Excel 2021 (Japanese). The array functions of Microsoft 365 that Excel 2021 lacks (`VSTACK`, `TAKE`, `TEXTSPLIT` …) were compared with LibreOffice only. Results that fill several cells were compared with both.

### Without a result

- `LAMBDA` and the functions that need it, `CUBE*`, `FORECAST.ETS`, `BESSEL*`, `ODD*PRICE`, `ODD*YIELD`, `ACCRINT`, `AMOR*`, `INFO`, `FORMULATEXT`, `DOLLAR`, `YEN`, `BAHTTEXT`
- `SUBTOTAL` over rows hidden by hand
- Results that depend on Excel's language, such as reading `"24-Dec-2026"` as a date
- `TEXT` with a backslash before a letter. `TEXT` follows Japanese Excel.

## Filling a report

`Fill` fills a workbook designed in Excel with data in one call: rows, columns and whole sheets are repeated, grouped and totaled as the marks in the cells say. For filling block by block from code, see [Template framework](#template-framework).

```text
   A                                B            C              D            E          F
1  {{Customer.Name}}                                                         {{Date:yyyy/MM/dd}}
2  No                               Item         Quantity       Price        Amount
3  {{#Items;group=Group}}{{Group}}
4  {{#Items}}{{$no}}                {{Name}}     {{Quantity}}   {{Price}}    =C4*D4     {{/Items}}
5                                   Subtotal                                 =SUM(E4)   {{/Items}}
6                                   Total                                    =SUM(E5)
```

```csharp
excel.Fill(new
{
    Date = DateTime.Today,
    Customer = new { Name = "Example Ltd." },
    Items = new[] { new { Name = "Apple", Group = "Fruit", Quantity = 3, Price = 120m }, new { Name = "Leek", Group = "Vegetable", Quantity = 2, Price = 95m } },
});
excel.SaveAs("invoice.xlsx");
```

Everything that belongs to the repeated cells follows: formats, row heights, merged cells, formulas, conditional formats, validation, sparklines, links, page breaks, tables, print areas, names, pictures, shapes and charts.

| Method | Description |
| --- | --- |
| `excel.Fill(data, culture = null)` | All sheets, and repeats sheets whose names say so. |
| `sheet.Fill(data, culture = null)` | One sheet; its name stays. |

The data can be an object, a `Dictionary`, a `DataRow`, a `DataSet` or a JSON document (`JsonDocument`, `JsonNode`); lists are anything that can be enumerated, and `DataTable`. Upper and lower case do not matter. The culture is used for numbers and dates within texts and for .NET formats.

### Values

| In a cell | Result |
| --- | --- |
| `{{Name}}`, `{{Customer.Name}}` | The value. Alone in a cell it keeps its type; between other text it becomes text. |
| `{{Sales[Month]}}`, `{{Sales['Apr']}}`, `{{Lines[0]}}` | An entry by the value of another name, by a text, or by position from 0. Nothing when there is no such entry. |
| `{{.}}` | The item itself, for lists of plain values. |
| `{{Date:yyyy/MM/dd}}`, `{{Price:N0}}` | With a [format string of .NET](#format-strings-of-net). The cell keeps the value and gets the number format. |
| `{{Price;format=#,##0}}` | With a number format of Excel. |
| `{{sum(Items.Price)}}` | `sum`, `count`, `average`, `min` and `max` over the data. Lists within lists are included: `sum(Orders.Lines.Price)`. |
| `{{$no}}`, `{{$index}}`, `{{$count}}` | The number of the item from 1 or from 0, and how many there are. `{{no}}` works like `{{$no}}` if the data has no such name. |
| `{{Photo}}` | A `byte[]` or `Stream` with a picture is fitted into the cell, or its merged area, keeping its proportions. |
| `{{Name;link=Url}}` | With a hyperlink to the value of `Url`. |
| `{{Group;merge}}`, `{{Group;once}}` | Equal values below each other become one merged cell, or show only once. |

Names are looked up in the innermost item first, then in those around it, and last in the data itself. Tags also work in shapes, chart titles, headers and footers, and keep the format of the text they are written in.

### Repeating

`{{#Items}}` in the first cell and `{{/Items}}` in the last repeat **all rows in between, over their whole width**. Sections can contain others. If both are in the same cell, only the text in it is repeated; `;down` or `;right` repeats its row or column instead.

| Mark | Effect |
| --- | --- |
| `{{#Items}}` … `{{/Items}}` | Once for each item. With no items the rows disappear. A single object counts as one item, and `true`/`false` keeps or drops the rows. |
| `{{^Items}}` … `{{/Items}}` | Only when there are no items, or the value is empty or `false`. |
| `{{#Items;right}}` | Repeats whole columns. Where repeated rows and columns cross, a cell sees both items, as in `{{Sales[Month]}}`. |
| `;sort=Name`, `;sort=Date desc, Name` | Sorts the items. |
| `;group=Group`, `;group=Year, Month` | Once for each group. Within it, `Items` means the items of the group, and other names those that all of its items share. |
| `;chunk=20` | Once for every 20 items, within which `Items` means those. `{{$no}}` and `{{$count}}` are the page and the number of pages. |
| `;min=20` | Adds blank rows up to 20, for forms of fixed length. |
| `;page` | Each repetition starts a new page. |

A form with 20 lines per page is therefore `{{#Items;chunk=20;page}}` around `{{#Items;min=20}}`. Two lists side by side in the same rows cannot be repeated independently and are refused; put them below each other or on separate sheets.

**Sheets**: a sheet named `{{#Customers}}{{Name}}` is repeated for each customer. Neighboring sheets for the same list are copied together, and their formulas refer to each other. Characters that sheet names cannot have become `_`, and equal names get a number.

### Formulas and charts

Write formulas for the one row of the template; they follow the copies.

| Formula | Result |
| --- | --- |
| `=C4*D4` in the repeated row | The same row of each copy. |
| `=SUM(E4)` below the section | All copies. In a group, those of the group. |
| `=E4/E$4`, `=E4/$E$6` | A `$` on a repeated row means all copies; other cells stay the same. |
| `=SUM(E$4:E4)` | The running total: from the first copy to this one. |
| `=F3+E4` with the row directly above the section | The previous copy, for balances. |

- Copies that are not next to each other are listed, as in `SUM(E4:E6,E9:E12)`, so that subtotals between them are not counted twice. Functions that take only one range, such as `SUMIF`, get the range around all copies.
- More than 250 separate ranges, and running totals with other numbers in between, are refused. Use `SUBTOTAL(9,…)` for the total as well as the subtotals, which passes over other subtotals, or `{{sum(…)}}`.
- Without any items `SUM`, `COUNT`, `MAX`, `MIN` and `SUBTOTAL` give 0, and `AVERAGE` a division by zero.
- Point a chart at the cells of the template; its series grow with the copies. A chart on repeated rows is repeated and shows its own copy. If the name of a series is on the repeated row or column, there is one series for each copy.

### Mistakes

`TemplateException` reports all mistakes of a sheet together in `Errors`, with the cell: unknown names, options and formats, sections that are not closed. Nothing on that sheet has changed then; sheets before it may be filled already.

- A table needs at least one row, so a blank one stays when there are no items. Its columns, and the table as a whole, cannot be repeated.
- A cell comment stays with the first copy.
- The formulas are calculated on saving, or by `Calculate()`.
- 200,000 rows of 4 plain values took 1.4 seconds to fill, and 30,000 rows with a formula 1.5 seconds.

## Template framework

Fills a designed block of cells, once or once per row of data.

```csharp
using FrostNova.Core.ExcelWork.TemplateFramework;

// Cells A5:C5 hold {{Name}}, {{Price;format=#,##0}} and {{Quantity}}
using (var template = sheet.GetTemplate("A5", "C5", InsertShiftType.EntireRow, reserveRows: items.Count))
{
    for (int i = 0; i < items.Count; i++) template.Flush(items[i], template.FromRow + i + 1);
}                                                   // the template row is removed here
```

| Member | Description |
| --- | --- |
| `sheet.GetTemplate(…, shiftType = null, reserveRows = 0)` | The block, given by corners or two addresses; without them the used range. Returns a `RangeTemplate`. |
| `{{key}}` in a cell | Replaced by the value for the key. `{{key;format=#,##0}}` also sets the number format. |
| `{{key;formula=…}}` in a cell | The formula is used when the value is `TemplateFormulaValue.Value`. `{other}` in it stands for the cell of another key. |
| `{{no}}` | The running number, unless a value is given. |
| `SetValue(key, value, …)`, `SetValue(relativeRow, relativeColumn, value, …)`, `SetA1Formula(key, formula, …)` | Values and formulas for the next `Flush`. |
| `Flush(values, pasteRow = -1, pasteColumn = -1)` | Values from an object's properties, a `Dictionary` or a `DataRow`. Without a position the block itself is filled; with one a copy is inserted there. |
| `Reserve(rowCount)` | Makes room for many copies in one step, which is much faster than one insertion per `Flush`. |
| `Dispose()` | Removes the block when it was only used for copies, and reserved rows that were not needed. |
| `FromRow`, `ToRow`, `FromColumn`, `ToColumn`, `SheetName`, `TemplateName`, `GetTemplateRange()` | The block. |
| `Analyze()`, `ResolveFormula(…)` | Used internally; public for compatibility with the other backends. |

## Helpers

- `ExcelFormat`: `FromDotNet<T>` translates a [format string of .NET](#format-strings-of-net).
- `ExcelFunctions`: `GetColumnIndex("AB")` → 28, `GetColumnName(28)` → `AB`, `IsValidSingleAddress("B3")` → true.
- `SheetExtensions`: holds the extension method `GetTemplate`.
- `EnumExtensions`: `ToDeleteShiftType()`, `ToInsertShiftType()` convert between the two directions.

## Limitations

- `.xls` and `LAMBDA` are not supported.
- Two new formulas that fill the same cell are left to Excel, and so are formulas that never settle on a size.
- `SetFont(Font)` and `AddImage(Bitmap)` of the other backends do not exist, because they need Windows. Use `SetFontFamily`, `SetFontSize`, `SetBold` and `AddImage(stream)`.
- Inserting or deleting cells that would tear a merged cell, table, pivot table or array formula apart throws `NotSupportedException` and changes nothing.
