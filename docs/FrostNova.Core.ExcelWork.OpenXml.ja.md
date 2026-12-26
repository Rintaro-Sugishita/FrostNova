# FrostNova.Core.ExcelWork.OpenXml — API 仕様

[English](FrostNova.Core.ExcelWork.OpenXml.md) | 日本語 | [概要](../README.md#frostnovacoreexcelworkopenxml)

- [基本](#基本)
  - [番号の数え方と単位](#番号の数え方と単位)
  - [例外](#例外)
- [ExcelOperator — ブック](#exceloperator--ブック)
- [Sheet — シート](#sheet--シート)
  - [シートのコピー](#シートのコピー)
- [Range — セル範囲](#range--セル範囲)
  - [値](#値)
  - [大量データ](#大量データ)
  - [JSON](#json)
  - [数式](#数式)
  - [部分書式・リンク・メモ](#部分書式リンクメモ)
  - [返信できるコメント](#返信できるコメント)
  - [書式](#書式)
  - [.NET の書式文字列](#net-の書式文字列)
  - [コピー・移動・結合](#コピー移動結合)
  - [入力規則と条件付き書式](#入力規則と条件付き書式)
- [テーブルとフィルター](#テーブルとフィルター)
- [図形・画像・グラフ](#図形画像グラフ)
  - [アンカー](#アンカー)
  - [図形](#図形)
  - [画像](#画像)
  - [グラフ](#グラフ)
  - [フォームコントロール](#フォームコントロール)
- [ピボットテーブル](#ピボットテーブル)
  - [絞り込み・値での並べ替え・集計アイテム](#絞り込み値での並べ替え集計アイテム)
  - [集計フィールド](#集計フィールド)
  - [スライサー](#スライサー)
  - [タイムライン](#タイムライン)
- [ページ設定](#ページ設定)
- [PDF と印刷](#pdf-と印刷)
- [画像への出力](#画像への出力)
- [HTML](#html)
- [デジタル署名](#デジタル署名)
  - [署名欄](#署名欄)
- [計算](#計算)
  - [対応している関数（470）](#対応している関数470)
  - [結果を出さないもの](#結果を出さないもの)
- [帳票への流し込み](#帳票への流し込み)
  - [値](#値)
  - [繰り返し](#繰り返し)
  - [数式とグラフ](#数式とグラフ)
  - [間違いの知らせ方](#間違いの知らせ方)
- [テンプレート機能](#テンプレート機能)
- [補助クラス](#補助クラス)
- [制限事項](#制限事項)

## 基本

```csharp
using FrostNova.Core.ExcelWork;

using var excel = new ExcelOperator("template.xlsx");
var sheet = excel.GetSheet("Report");
sheet.SetValue("B2", DateTime.Today);
sheet.InsertRow(6, 10);                             // formulas, charts and shapes follow
excel.SaveAs("report.xlsx");
```

- 名前空間は `FrostNova.Core.ExcelWork`、テンプレート機能は `FrostNova.Core.ExcelWork.TemplateFramework` です。他の ExcelWork 実装と同じ名前を使うため、1 つのプロジェクトで参照するのはどれか 1 つにしてください。
- .NET 8 / 9 / 10 で、OS を問わず動きます。例外は、表計算ソフトのあるデスクトップが要る `OpenExcel` と、Windows 専用の `PrinterOptions` の `OutputFile` だけです。
- **変更した項目だけが変わります。** ライブラリが知らない内容も、ファイルにそのまま残ります。
- 対応ファイルは `.xlsx`、`.xlsm`、`.xltx`、`.xltm` です。旧形式の `.xls` は開けません。マクロ入りのブックは `.xlsm` か `.xltm` で保存する必要があります。
- 色は `System.Drawing.Color` で指定します。これはどの OS でも使えます。Windows 限定なのは `System.Drawing.Common` で、こちらは使っていません。色の透明度は無視します。
- 暗黙の using が有効だと、型名 `Range` は `System.Range` とあいまいになります。`var` で受けるか、`using Range = FrostNova.Core.ExcelWork.Range;` を加えてください。
- 複数スレッドから同時に同じオブジェクトを使うことはできません。`ExcelOperator` はスレッドごとに用意してください。

### 番号の数え方と単位

| 対象 | 起点・単位 |
| --- | --- |
| 行・列・シート（`Sheet`、`Range`、`PageSetup`） | 1 |
| リスト内の列（`Sort`、`AutoFilter.Filter`） | 1 |
| 図形などの `RowIndex`、`ColumnIndex` | **0** |
| グラフの系列と要素 | **0** |
| `Range.Value` が返す行列 | **0** |
| 列幅 | 文字数（Excel と同じ） |
| 行の高さ、フォントサイズ、線の太さ | ポイント |
| 図形などの位置とサイズ、メモのサイズ | 100 %（96 dpi）でのピクセル |
| ページ余白 | センチメートル |

### 例外

| 例外 | 発生する場合 |
| --- | --- |
| `ExcelPasswordException`（`IOException` の派生） | パスワードがない、または違う |
| `ArgumentException` | シート名や図形名が見つからない（メッセージに候補が出ます）、アドレスが不正、数式が不完全 |
| `ArgumentOutOfRangeException` | 数値が範囲外 |
| `InvalidOperationException` | 使用中のシート名を付けるなど、状態に合わない操作 |
| `NotSupportedException` | ファイルを壊さずには行えない変更。何も変更されていません |

## ExcelOperator — ブック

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

| メンバー | 説明 |
| --- | --- |
| `new ExcelOperator()`、`new ExcelOperator(fileName)` | 後者はファイルを開きます。前者は `Open` の呼び出しが必要です。 |
| `Open(fileName = "", password = "")` | ファイルを開きます。名前を省くと新しいブックになります。ファイルはロックしません。 |
| `Open(stream, password = "")` | ストリームを最後まで読みます。ストリームは閉じません。 |
| `Save(password = "")` | 開いた元のファイルに保存します。 |
| `SaveAs(fileName, password = "")`、`SaveAs(stream, password = "")` | 別の場所に保存します。パスワードを渡すと AES-256 で暗号化します。パスワードは記憶しないので、次に省いて保存すると保護のないファイルになります。 |
| `Dispose()` | 保存せずに閉じます。 |
| `FileName` | ファイルのフルパス。なければ null。 |
| `GetSheet(name)`、`GetSheet(index)` | シートを名前または 1 始まりの位置で取得します。グラフシートは数えません。 |
| `GetSheetNames()` | シート名を並び順で返します。 |
| `AddSheet(name = "")` | 空のシートを末尾に追加します。名前を省くと `sheet1`、`sheet2` … になります。 |
| `AddSheet(sheet)` | シートのコピーを追加します。**別のブック**のシートも渡せます。その場合、このブックにないシートや名前を使う数式は、計算結果の値に置き換わります。 |
| `CopySheet(name)`、`CopySheets(names…)` | [シートのコピー](#シートのコピー)を参照。 |
| `RemoveSheet(name)` | シートを削除します。存在しない名前は無視します。 |
| `Names` | 定義された名前の一覧。`NameDefinition`（`Name`、`RefersTo`、`SheetName`、`IsHidden`、`Comment`）で返します。Excel が内部で使う名前は含みません。 |
| `DefineName(name, range, onlyOnItsSheet = false)` | セルに名前を付けます。同じ名前の定義は置き換えます。 |
| `DefineName(name, refersTo, sheetName = null)` | 定数や数式に名前を付けます。セルはシート名と `$` を付けて書いてください（`Sheet1!$A$1`）。 |
| `RemoveName(name, sheetName = null)` | 名前を削除し、存在したかどうかを返します。 |
| `GetRange(nameOrAddress)` | 名前、またはシート付きアドレス（`Sheet1!A1:B2`）のセル。 |
| `Properties` | `BookProperties`: `Title`、`Subject`、`Author`、`LastModifiedBy`、`Keywords`、`Category`、`Comments`、`Created`、`Modified`、`Company`、`Manager`。null か空文字で削除します。 |
| `ProtectStructure(password = "")`、`UnprotectStructure()`、`IsStructureProtected` | シートの追加・削除・改名・移動・再表示を防ぎます。 |
| `CalculationMode`、`IsAutoCalculate`、`Calculate()`、`UncalculatedCells` | [計算](#計算)を参照。 |
| `SavePdf(…)`、`Print(…)`、`GetPrinters()` | [PDF と印刷](#pdf-と印刷)を参照。 |
| `SavePageImages(…)` | [画像への出力](#画像への出力)を参照。 |
| `Document` | Open XML SDK の `SpreadsheetDocument`。このライブラリにない機能に使います。 |
| `IsExcelInstalled()`、`OpenExcel(fileName)` | 静的メソッド。関連付けられたアプリでファイルを開きます。失敗しても例外は出ません。 |
| `MAX_ROW_COUNT`、`MAX_COLUMN` | 1,048,576 と 16,384。 |

```csharp
excel.DefineName("Total", sheet.GetRange("D20"));
excel.DefineName("TaxRate", "0.1");
var total = excel.GetRange("Total");
```

## Sheet — シート

| メンバー | 説明 |
| --- | --- |
| `Name` | 変更すると、シートを参照する数式・名前・グラフも更新します。 |
| `Index` | 1 始まりの位置。設定するとシートが移動します。 |
| `Visibility` | `SheetVisibility`: `Visible`、`Hidden`、`VeryHidden`（Excel のメニューに出ない）。表示シートは最低 1 枚必要です。 |
| `GetRange(…)` | アドレス（`"A1:C5"`）、セル `(row, column)`、四隅 `(fromRow, fromColumn, toRow, toColumn)` で指定します。 |
| `GetRangeFromCount(fromRow, fromColumn, rowCount, columnCount)` | 左上と行数・列数で指定します。 |
| `GetUsedRange(needA1Cell = true)` | ファイルにあるすべてのセル。書式だけの空のセルも含みます。`true` なら A1 から始まります。 |
| `GetValue(…)`、`GetValue<T>(…)`、`SetValue(…)` | 1 セルの値。`(row, column)`、`(row, "B")`、`"B2"` で指定します。[値](#値)を参照。 |
| `InsertRow(row, count = 1)`、`InsertColumn(column, count = 1)`、`DeleteRow(row, count = 1)`、`DeleteColumn(column, count = 1)` | ブック全体の参照、グラフ、図形、各種ルール、テーブル、改ページが追従します。 |
| `InsertRange(…, InsertShiftType)`、`DeleteRange(…, DeleteShiftType)` | 行や列の一部だけの挿入・削除。`InsertShiftType`: `Right`、`Down`、`EntireRow`、`EntireColumn`。`DeleteShiftType`: `Left`、`Top`、`EntireRow`、`EntireColumn`。 |
| `CopyRow(srcRow, count, destRow)`、`CopyColumn(srcColumn, count, destColumn)` | 既存のセルに上書きコピーします。挿入はしません。 |
| `GetColumnWidth(column)`、`SetColumnWidth(column, width)`、`GetRowHeight(row)`、`SetRowHeight(row, height)` | 列幅は文字数、行の高さはポイント。 |
| `AutoFit()`、`AutoFit(column)`、`AutoFit(fromColumn, toColumn)` | 表示される文字に列幅を合わせます。結合セルは対象外で、折り返す文字では列は広がりません。 |
| `AutoFitRow()`、`AutoFitRow(row)`、`AutoFitRow(fromRow, toRow)` | フォントサイズ、改行、折り返しに行の高さを合わせます。先に列幅を決めてください。Excel ではできない、横に結合したセルの自動調整もします。どちらもフォントなしで動く推定値です。 |
| `HideRow`、`ShowRow`、`HideColumn`、`ShowColumn` `(first, count = 1)`、`IsRowHidden`、`IsColumnHidden` | 行と列の表示・非表示。 |
| `GroupRows`、`GroupColumns` `(first, count, collapsed = false)`、`UngroupRows`、`UngroupColumns` | アウトラインのグループ化（7 段階まで）。畳んだ行は、解除しても非表示のままです。 |
| `FreezePanes(rows, columns)`、`FrozenRows`、`FrozenColumns` | ウィンドウ枠の固定。`(0, 0)` で解除します。 |
| `Zoom`、`ShowsGridLines`、`ShowsHeadings`、`ShowsZeros`、`IsRightToLeft`、`TabColor` | 画面表示の設定。`Zoom` は 10〜400 %。 |
| `Protect(password = "", permissions = SheetPermissions.Default)`、`Unprotect()`、`IsProtected` | Excel での誤操作を防ぎます。内容は読め、このライブラリからは編集できます。`SheetPermissions` は組み合わせて指定します: `SelectLockedCells`、`SelectUnlockedCells`、`FormatCells`、`FormatColumns`、`FormatRows`、`InsertColumns`、`InsertRows`、`InsertHyperlinks`、`DeleteColumns`、`DeleteRows`、`Sort`、`AutoFilter`、`PivotTables`、`EditObjects`、`EditScenarios`。 |
| `Find(text, matchCase = false, wholeCell = false)` | 表示文字に指定の文字を含むセルを返します。 |
| `Replace(oldText, newText, matchCase = true)` | 文字のセルだけを置換し、変えたセル数を返します。数式と数値は変えません。 |
| `Select()`、`Select(…)`、`SetSelect()`、`IsTabSelected` | シートをアクティブにする、またはセルを選択します。 |
| `ReadRows(fromRow = 1)`、`ReadRows<T>(headerRow = 1)` | 行を順に読みます。[大量データ](#大量データ)を参照。 |
| `Tables`、`PivotTables`、`AutoFilter`、`RemoveAutoFilter()` | [テーブルとフィルター](#テーブルとフィルター)、[ピボットテーブル](#ピボットテーブル)を参照。 |
| `GetSlicers()`、`GetSlicer(name)`、`GetTimelines()`、`GetTimeline(name)` | [スライサー](#スライサー)と[タイムライン](#タイムライン)を参照。 |
| `GetCharts()`、`GetShapes()`、`GetImages()`、`GetChart(name)`、`GetShape(name)`、`GetImage(name)`、`AddChart`、`AddShape`、`AddImage` | [図形・画像・グラフ](#図形画像グラフ)を参照。 |
| `GetFormControls()`、`GetFormControl(name)`、`AddFormControl` | [フォームコントロール](#フォームコントロール)を参照。 |
| `GetSignatureLines()` | [署名欄](#署名欄)を参照。 |
| `PageSetup`、`SavePdf`、`Print`、`SaveImage`、`SaveHtml`、`ToHtml` | [ページ設定](#ページ設定)、[PDF と印刷](#pdf-と印刷)、[画像への出力](#画像への出力)、[HTML](#html) を参照。 |
| `WorksheetPart`、`Refresh()` | SDK のパーツ。これを使ってセルを変更したら `Refresh` を呼んでください。 |

### シートのコピー

```csharp
Sheet[] copies = excel.CopySheets("Input", "Summary");   // the new Summary reads from the new Input
```

- グラフ、図形、画像、テーブル、各種ルール、印刷設定もコピーします。コピーしたグラフはコピー先のデータを表示します。
- 数式は元のシートを参照し続けます。ただし、**同じ呼び出しでコピーしたシート同士**は、コピー先を参照し合います。
- コピーしたシートを指すブック全体の名前には、コピー先のシートだけで有効な同名の定義ができます。
- コピーしたテーブルには `Sales_2` のような新しい名前が付き、コピー先の数式はそれを使います。
- シートをまたぐ参照（`Jan:Dec!B2`）の片方の端だけをコピーした場合は、元のシートを指したままです。
- コピーしたピボットテーブルは同じ集計元を使います。集計元のシートも同じ呼び出しでコピーした場合は、コピー側を使います。コピーしたスライサーは、コピー側の表だけを絞り込みます。
- 別のブックからのコピーで集計元がこのブックにないピボットテーブルは、表示内容をそのまま保ちます。更新するには `PivotTable.Source` を設定してください。

## Range — セル範囲

位置は `Row`、`Column`、`ToRow`、`ToColumn`、`RowCount`、`ColumnCount`、`Address`、`IsSingleCell` で取得します。`Width` と `Height` は、読み取りでは先頭の列・行、設定ではすべての列・行が対象です。書式・リンク・メモを読むプロパティは、先頭のセルを見ます。

### 値

| メンバー | 説明 |
| --- | --- |
| `Value` | 1 セルならその値、複数セルなら行列 `object?[,]`。読み書きできます。 |
| `GetValue<T>()` | `T` 型の値。空または変換できないときは `default`。 |
| `Text` | 先頭のセルを Excel の表示どおりの文字で返します（`1,234` など）。`####` にはなりません。 |
| `GetRangeValue()` | メモリ上の写し `RangeValue`。`[row, column]`、`["B2"]`、`[row, "B"]`、`GetValue<T>` で読み、`Apply()` か `Apply(range)` で書き戻します。 |
| `SetTable(dataTable, isCreateColumn = true, maxRow)` | セルを `DataTable` に**読み込みます**。`true` なら列を作り直します。 |
| `SetData(dataTable, withHeader = true, repeatFormat = false)`、`SetData(reader, …)`、`SetData<T>(items, …)` | 先頭のセルから行を書き込み、使ったセルを返します。元データは `DataTable`、`IDataReader`、オブジェクトのどれかです。`repeatFormat` を `true` にすると、データの 1 行目の書式を全行に付けます。オブジェクトは公開プロパティごとに 1 列になります。`[DisplayName]` が見出しになり、`[Browsable(false)]` のプロパティは除きます。 |
| `SetCsv(csv, separator = ',', convertNumbers = true)`、`ToCsv(separator = ',')` | 区切り文字付きテキスト。数字は数値にしますが、`007` のように情報が失われるものは文字のままです。 |
| `SetJson(json, withHeader = true, repeatFormat = false, convertDates = true)`、`ToJson(isIndented = false)` | オブジェクトを並べた JSON。[JSON](#json) を参照。 |
| `Sort(column = 1, isDescending = false, hasHeader = false)`、`Sort(hasHeader, keys…)` | 範囲内の列で行を並べ替えます。キーは `SortKey(Column, IsDescending)`。順序は数値、文字、論理値、エラー、空白。文字はふりがなではなく文字そのもので比べます。 |
| `ClearContents()` | 値と数式を消し、書式は残します。 |

数値は `double`、文字は `string`、論理値は `bool`、日付や時刻の書式のセルは `DateTime` で返ります。`DateTime`、`DateOnly`、`TimeOnly`、`TimeSpan` は、数式で計算できる Excel の日付・時刻として保存します。取り出すときはこれらのどの型でも、`double`（日数）でも受け取れます。セルの表示形式は維持し、ないときだけ既定の形式を付けます（`TimeSpan` は `[h]:mm:ss`）。1900 年と 1904 年の両方の日付方式に対応しています。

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

### 大量データ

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

`SetData`、`Value` への行列の代入、`ReadRows` は行数の多いデータに対応しています。1,000 行以上をまとめて書くと、メモリ上では圧縮して保持します。`ReadRows` は、変更していないシートをファイルから直接読みます。

| 10 列の場合 | 時間 | 最大メモリ |
| --- | --- | --- |
| 10 万行を書いて保存 | 2 秒 | 110 MB |
| 100 万行を書いて保存 | 15 秒 | 200 MB |
| 100 万行を `ReadRows` で読む | 8 秒 | 150 MB |

1 台の PC で測った目安です。

- `SheetRow` には `Index`、`ColumnCount`、`[column]`、`["B"]`、`GetValue<T>(column)`、`ToArray()` があります。セルのない行は返しません。
- `ReadRows<T>` は、見出しと `[DisplayName]` またはプロパティ名を、大文字小文字を区別せずに対応付けます。列のないプロパティは元の値のままです。一致する見出しが 1 つもなければ `InvalidOperationException`、型に合わない値があれば番地付きの `FormatException` になります。
- 計算、データの列全体への書式設定、`AutoFit`、ピボットテーブル、シートのコピーでは、圧縮したまま処理します。データ内の個別のセルの変更、`Sort`、`AutoFitRow`、PDF、印刷もできますが、行を通常のセルに戻すため、メモリを数倍使います。
- 計算するときは、数式のあるシートをすべて読み込みます。読むだけなら、計算せずに `ReadRows` を使ってください。

### JSON

```csharp
sheet.GetRange("A1").SetJson("""[{ "Item": "Apple", "Price": 120, "Date": "2026-12-26" }]""");
var items = sheet.GetRange("A1:C2").CreateTable("Items");
items.AppendJson("""[{ "item": "Pear", "price": 90 }]""");            // by the names of the columns
string json = items.ToJson();                                       // [{"Item":"Apple","Price":120, ...
```

- 1 つのオブジェクトが 1 行、プロパティが列になります。名前は範囲の 1 行目か、テーブルの列名です。一部のオブジェクトにないプロパティは空のセルになります。
- 出力: 数値、文字、`true`/`false`。空のセルとエラーは null。日付は `2026-12-26` か `2026-12-26T09:30:00`、時刻は `09:30:00`、経過時間（`[h]:mm`）は `1.06:15:00`。`System.Text.Json` で `DateTime`、`TimeOnly`、`TimeSpan` として読めます。
- 入力: `convertDates` を `false` にしない限り、日付と時刻の形の文字は日付と時刻にします。`+09:00` のような時差は換算しません。セルに収まらない桁数の整数は文字にします。プロパティの中のリストやオブジェクトは `NotSupportedException` になります。
- `AppendJson` は順序に関係なく列名で対応付けます。テーブルにない名前は例外になります。

### 数式

| メンバー | 説明 |
| --- | --- |
| `SetFormula(formula)`、`Formula` | A1 形式の数式。`=` はあってもなくても構いません。範囲のすべてのセルに**同じ文字列**が入ります。 |
| `SetFormulaR1C1(formula)` | R1C1 形式の数式。相対参照はセルごとに変わります。 |
| `SetArrayFormula(formula)` | 範囲全体で 1 つの配列数式。Ctrl+Shift+Enter と同じです。 |
| `SetDynamicFormula(formula)` | 先頭のセルに数式を置き、結果を必要な数のセルに広げます。 |
| `SpillRange` | 先頭のセルの数式が広がっている範囲。そのような数式でなければ `null`。 |
| `HasFormula` | 先頭のセルが数式かどうか。 |

かっこ・引用符・値の足りない数式は、Excel がファイルを開けなくなるため `ArgumentException` になります。新しい関数も Excel と同じように書けます（ファイル内で必要な接頭辞は自動で付きます）。結果については[計算](#計算)を参照してください。

#### 結果が複数のセルに広がる数式

```csharp
sheet.GetRange("E1").SetFormula("SORT(FILTER(A2:C100,C2:C100>90),3,-1)"); // E1:G… に自動で広がる
sheet.GetRange("I1").SetDynamicFormula("C2:C100*1.1");                    // 普通の数式を広げる
sheet.GetRange("K1").SetFormula("SUM(I1#)");                              // I1 が広がったセルすべて
book.Calculate();
var cells = sheet.GetRange("E1").SpillRange;                              // 今広がっている範囲
```

- 複数の値を返す関数（`FILTER`、`SORT`、`UNIQUE`、`SEQUENCE` など）は、`SetFormula` でも自動で広がります。それ以外の数式は 1 セルのままなので、広げるときは `SetDynamicFormula` を使います。
- `A1#` は `A1` が広がったセルすべて、`@` は自分と同じ行・列の 1 つの値です。
- 結果の大きさが変わると、次の計算で広がる範囲も変わります。セルの書式はそのまま残ります。
- 広がる先に値がある、結合されている、テーブルの中である場合は、何も上書きせず結果は `#SPILL!` になります。`FILTER` に該当がなく第 3 引数もないときは `#CALC!` です。Excel がファイル内でこの 2 つを受け付けないため、ファイルには `#VALUE!` と書き、Excel が開いたときに計算し直します。
- 新しい 2 つの結果が同じセルを必要とするときは、どちらもここでは計算せず、Excel が開いたときに決めます。`UncalculatedCells` で確認できます。

### 部分書式・リンク・メモ

| メンバー | 説明 |
| --- | --- |
| `SetRichText(runs…)`、`GetRichText()` | 部分ごとにフォントの違う文字。`TextRun`: `Text`、`FontFamily`、`FontSize`、`IsBold`、`IsItalic`、`IsStrikethrough`、`Underline`、`Position`、`Foreground`。null はセルの設定に従います。文字列をそのまま渡すこともできます。 |
| `SetHyperlink(target, text = null, tooltip = "", applyFormat = true)`、`RemoveHyperlink(resetFormat = true)`、`Hyperlink` | Web アドレス、ファイル、`mailto:…`、ブック内の `#Sheet2!A1`。`CellHyperlink`: `Target`、`Tooltip`。 |
| `SetComment(text, author = "", width = null, height = null, isVisible = false)`、`RemoveComment()`、`Comment` | 先頭のセルのメモ。`CellComment`: `Text`、`Author`。 |

```csharp
sheet.GetRange("A1").SetRichText("H", new TextRun("2") { Position = FontPosition.Subscript }, "O");
sheet.GetRange("A2").SetHyperlink("#Summary!A1", "To the summary");
sheet.GetRange("A3").SetComment("Please check", author: "Tanaka");
```

### 返信できるコメント

```csharp
var thread = sheet.GetRange("C5").AddCommentThread("@Hanako Is this amount right?", "Taro", mentions: ["Hanako"]);
thread.Reply("Yes, it includes tax.", "Hanako");
thread.IsResolved = true;

foreach (var open in sheet.GetCommentThreads().Where(t => !t.IsResolved))
    Console.WriteLine($"{open.Cell.Address} {open.Comments[0].Author.Name}: {open.Comments[0].Text} ({open.Comments.Count - 1} replies)");
```

Excel でシートの横に表示され、返信でやり取りできる「コメント」です。黄色い枠の「メモ」（上の `SetComment`）とは別のもので、1 つのセルにはどちらか一方しか付けられません。

| メンバー | 説明 |
| --- | --- |
| `Range.AddCommentThread(text, author, time = null, mentions = null)` | 先頭のセルにコメントを付けます。すでにメモかコメントがあれば `InvalidOperationException` になります。 |
| `Range.CommentThread`、`Sheet.GetCommentThreads()` | 先頭のセルのコメント（なければ null）と、シートのすべてのコメント。 |
| `CommentThread`: `Comments`、`Cell`、`IsResolved`、`Reply(text, author, time = null, mentions = null)`、`Remove()` | `Comments` は最初のコメントと返信の一覧、`IsResolved` は「解決済み」です。 |
| `ThreadComment`: `Text`、`Author`、`Time`、`Mentions`、`IsReply`、`Remove()` | 最初のコメントを削除すると返信も消えます。 |
| `CommentPerson(Name, UserId = "", ProviderId = "None")` | 投稿者。文字列を渡すと、アカウントのない人になります。Microsoft Entra ID のアカウントでは `ProviderId` を `AD`、`UserId` を Excel が書く形（`S::name@example.com::` とオブジェクト ID）にします。 |

- `mentions` は、本文に `@名前` と書いた相手です。Excel で強調表示されますが、**メールは送られません**。通知が飛ぶのは Excel で入力したときだけです。
- 行や列の挿入・削除に追従し、シートと一緒にコピーされます。テンプレートの繰り返し範囲の中では、最初の 1 件にだけ残ります。
- コメントに対応しないプログラムのために、Excel と同じ代わりのメモも書きます。そのセルの `Comment` はコメントの本文を返します。`SetComment` と `RemoveComment` はコメントも置き換え・削除します。
- PDF と印刷には出ません。

### 書式

| メンバー | 説明 |
| --- | --- |
| `SetFontFamily`、`SetFontSize`、`SetBold`、`SetItalic`、`SetUnderline`、`SetStrikethrough`、`SetFontPosition`、`SetForeground` | フォント。`UnderlineStyle`: `None`、`Single`、`Double`。`FontPosition`: `Normal`、`Superscript`、`Subscript`。 |
| `SetBackground`、`ClearBackground` | 塗りつぶし。 |
| `DrawBorder(color, position = All, style = Thin)`、`ClearBorder(position = All)` | **各セル**の罫線。`BorderPosition` は組み合わせて指定します: `Left`、`Top`、`Right`、`Bottom`、`All`。`Horizontal`（上と右）と `Vertical`（左と上）は互換性のために残した組み合わせです。`BorderStyle`: `None`、`Hair`、`Dotted`、`DashDot`、`Thin`、`DashDotDot`、`Dashed`、`MediumDashDotDot`、`MediumDashed`、`MediumDashDot`、`Thick`、`Medium`、`Double`。 |
| `DrawOutline(color, style = Thin)` | 範囲全体の外枠。 |
| `DrawDiagonal(color, diagonal = Up, style = Thin)` | 斜線。`DiagonalBorder`: `None`、`Up`、`Down`、`Both`。 |
| `SetFormat(format)` | `#,##0` などの Excel の表示形式。 |
| `SetFormat<T>(format, culture = null)` | [.NET の書式文字列](#net-の書式文字列)で指定する表示形式。 |
| `SetHorizontalContentAlignment`、`SetVerticalContentAlignment` | `HorizontalAlignment`: `General`、`Left`、`Center`、`CenterContinuous`、`Right`、`Fill`、`Distributed`、`Justify`。`VerticalAlignment`: `Top`、`Center`、`Bottom`、`Distributed`、`Justify`。 |
| `SetWrapText`、`SetShrinkToFit`、`SetIndent`、`SetRotation(degrees)`、`SetVerticalText` | 角度は −90（下向き）〜 90（上向き）。折り返しにしても行の高さは変わりません。`AutoFitRow` を使ってください。 |
| `SetLocked`、`SetFormulaHidden` | シートを保護すると効きます。初期状態では全セルがロックされています。 |
| `Style` | 先頭のセルの書式 `CellStyle`（読み取り専用）: `FontFamily`、`FontSize`、`IsBold`、`IsItalic`、`IsStrikethrough`、`Underline`、`FontPosition`、`Foreground`、`Background`、`HorizontalAlignment`、`VerticalAlignment`、`IsWrapped`、`IsShrunkToFit`、`Indent`、`Rotation`、`IsVerticalText`、`Format`、`IsLocked`、`IsFormulaHidden`、`LeftBorder`、`RightBorder`、`TopBorder`、`BottomBorder`、`DiagonalBorder`（それぞれ `Style` と `Color` を持つ `BorderLine`）、`Diagonal`。 |
| `ClearFormats()` | 書式をすべて消し、内容は残します。 |

どのメソッドも指定した項目だけを変え、ほかの書式は残します。列全体（`B:D`）や行全体（`5:6`）では列や行そのものに書式を付けるので、後から入力したセルにも効きます。

### .NET の書式文字列

```csharp
sheet.GetRange("A2").SetFormat<DateTime>("yyyy/MM/dd HH:mm");   // yyyy/mm/dd hh:mm
sheet.GetRange("B:B").SetFormat<decimal>("N2");                 // #,##0.00
sheet.GetRange("C2").SetFormat<TimeSpan>(@"hh\:mm");            // hh:mm

var japanese = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
string code = ExcelFormat.FromDotNet<DateOnly>("M月d日(ddd)", japanese);   // [$-411]m"月"d"日("ddd)
```

`SetFormat<T>` と `ExcelFormat.FromDotNet<T>` には、`ToString` と同じ書式文字列を渡せます。標準書式（`d`、`N2`、`C`）もカスタム書式も使えます。`T` は何の書式かを表し、数値型、`DateTime`、`DateOnly`、`TimeOnly`、`DateTimeOffset`、`TimeSpan` を指定できます。区切り文字・名前・記号はカルチャに従い（既定は現在のカルチャ）、曜日と月の名前もその言語で表示します。

Excel で表示できない書式は理由付きの `NotSupportedException`、.NET として正しくない書式は `FormatException` になります。次のものは変換できません。

- 日付: `tt` のない `h`、`tt` と `HH` の併用、時の隣の月、分だけの書式、タイムゾーン（`K`、`z`）、ミリ秒より細かい桁、末尾の 0 を省く `F`
- `TimeSpan`: 日数と、標準書式の `c`、`g`、`G`。24 時間を超える表示には `SetFormat("[h]:mm:ss")` を使ってください。
- 数値: `X`、`G3`、`‰`、小文字の `e`、3 桁ごと以外の桁区切り

表示するのは Excel なので、値によっては `ToString` と違います。

- 数値の小数点と桁区切りの記号は、カルチャではなく利用者の Excel の設定に従います。
- Excel は四捨五入します（`-1234.5` の `N0` は `-1,235`、.NET では `-1,234`）。丸めて 0 になった数値に符号は付きません。
- セクションのある書式で 0 用のセクションを使うかどうかは、丸める前の値で決まります。
- `#,##0.##` は整数でも小数点が残り、`5.` になります。

### コピー・移動・結合

| メンバー | 説明 |
| --- | --- |
| `CopyToRange(dest)` | 値、数式（相対参照は追従）、書式、結合をコピーします。条件付き書式と入力規則はコピーしません。 |
| `CopyFormatTo(dest)` | 書式だけ。コピー先が大きければ繰り返して埋めます。 |
| `CopyValuesTo(dest)` | 値と、数式の計算結果。 |
| `Insert(InsertShiftType)`、`Delete(DeleteShiftType)` | 隣のセルをずらして挿入・削除します。 |
| `Merge()`、`Unmerge()`、`IsMerged`、`MergedRange` | 結合すると、Excel と同じく先頭の値だけが残ります。 |
| `Select()` | セルを選択し、シートをアクティブにします。 |

### 入力規則と条件付き書式

```csharp
sheet.GetRange("C2:C100").AddWholeNumberValidation(ComparisonOperator.Between, 1, 10,
    new ValidationMessage { Error = "Enter 1 to 10." });
sheet.GetRange("D2:D100").AddCompareRule(ComparisonOperator.LessThan, 0, new RuleStyle { Foreground = Color.Red });
sheet.GetRange("A2:F100").AddFormulaRule("$F2=\"done\"", new RuleStyle { Background = Color.LightGray });
```

| 入力規則 | 許可するもの |
| --- | --- |
| `AddListValidation(items, …)` | 指定した文字のどれか（合計 255 文字まで） |
| `AddListValidation(range)` | 別のセルにある値のどれか |
| `AddWholeNumberValidation`、`AddNumberValidation`、`AddDateValidation`、`AddTimeValidation`、`AddTextLengthValidation` `(comparison, value, value2 = null, message = null)` | 1 つまたは 2 つの値との比較を満たす整数・数値・日付・時刻・文字数 |
| `AddFormulaValidation(formula, message = null)` | 数式が真になる入力。数式は先頭のセル用に書きます |
| `RemoveValidation()` | 規則を外します。隣のセルの規則は残ります |

`ComparisonOperator`: `Between`、`NotBetween`、`Equal`、`NotEqual`、`GreaterThan`、`LessThan`、`GreaterThanOrEqual`、`LessThanOrEqual`。`ValidationMessage`: `Action`（`ValidationAction`: `Stop`、`Warning`、`Information`）、`ErrorTitle`、`Error`、`PromptTitle`、`Prompt`、`AllowsBlank`。

| 条件付き書式 | 対象 |
| --- | --- |
| `AddCompareRule(comparison, value, style, value2 = null)` | 数値・日付・文字・`=` で始まる数式との比較を満たすセル |
| `AddFormulaRule(formula, style)` | 先頭のセル用に書いた数式が真になるセル |
| `AddTextRule(text, style)` | 指定の文字を含むセル |
| `AddDuplicateRule`、`AddUniqueRule`、`AddBlankRule`、`AddErrorRule` `(style)` | 重複、一意、空白、エラーのセル |
| `AddTopRule(rank, style, isPercent = false, isBottom = false)` | 上位または下位の値 |
| `AddAverageRule(style, isBelow = false)` | 平均より上または下のセル |
| `AddColorScale(min, max, middle = null)` | 全セル。値に応じた色 |
| `AddDataBar(color, min = null, max = null, showsValue = true)` | 全セル。データバー |
| `AddIconSet(icons, isReversed = false, showsValue = true)` | 全セル。`IconSet` のアイコン: `ThreeArrows`、`ThreeArrowsGray`、`ThreeFlags`、`ThreeTrafficLights`、`ThreeTrafficLightsWithFrame`、`ThreeSigns`、`ThreeSymbols`、`ThreeSymbolsWithoutCircle`、`FourArrows`、`FourArrowsGray`、`FourRedToBlack`、`FourRatings`、`FourTrafficLights`、`FiveArrows`、`FiveArrowsGray`、`FiveRatings`、`FiveQuarters` |
| `ClearConditionalFormats()` | セルのルールを消します |

`RuleStyle`: `Foreground`、`Background`、`IsBold`、`IsItalic`、`IsStrikethrough`、`Underline`、`BorderColor`、`Format`。null はセルの書式のままです。

`AddSparklines(data, type = Line, color = null, showsMarkers = false)` は、各セルに小さなグラフを表示します。データの 1 行（セルが横 1 行なら 1 列）が 1 セルに対応します。`SparklineType`: `Line`、`Column`、`WinLoss`。

## テーブルとフィルター

```csharp
ExcelTable table = sheet.GetRange("A1:D10").CreateTable("Sales");
table.AppendRows([["A-1", "East", 3, 1200], ["A-2", "West", 1, 800]]);
table.SetTotalLabel(table.ColumnNames[0], "Total");
table.SetTotal(table.ColumnNames[3], TotalFunction.Sum);
table.AutoFilter!.Filter(2, "East");
```

`Range.CreateTable(name = null, styleName = "TableStyleMedium2")` は範囲をテーブルにします。先頭行が見出しになります。

| `ExcelTable` | 説明 |
| --- | --- |
| `Name`、`Range`、`DataRange`、`ColumnNames` | `DataRange` は見出しと集計行を除いた範囲です。 |
| `StyleName`、`HasBandedRows`、`HasBandedColumns`、`HighlightsFirstColumn`、`HighlightsLastColumn` | 見た目。スタイルは `TableStyleLight1`〜`21`、`Medium1`〜`28`、`Dark1`〜`11`、または null。 |
| `AppendRows(rows)` | 行を追加します。必要なら下のセルをずらし、書式と列の数式を引き継ぎます。 |
| `ToJson(isIndented = false)`、`AppendJson(json, convertDates = true)` | [JSON](#json) を参照。 |
| `Resize(lastRow)` | テーブルに含める行を変えます。セルは動きません。 |
| `SetTotal(column, function)`、`SetTotalLabel(column, label)`、`RemoveTotals()` | 集計行。`TotalFunction`: `None`、`Sum`、`Average`、`Count`、`CountNumbers`、`Max`、`Min`、`StdDev`、`Var`。 |
| `AutoFilter` | 見出しのフィルター。なければ null。 |
| `AddSlicer(column, sheet = null)`、`Slicers` | [スライサー](#スライサー)を参照。 |
| `CreatePivotTable(destination, options)` | あとで増えた行も集計元に含まれます。 |
| `Delete()` | 普通のセルに戻します。名前を使う数式がある間はできません。 |
| `Element` | テーブルの XML。 |

`Range.SetAutoFilter()` はテーブル以外の場所にフィルターを付けます。1 シートに 1 つで、`Sheet.AutoFilter` で取得します。

| `AutoFilter` | 説明 |
| --- | --- |
| `Range` | 見出しを含むリスト。 |
| `Filter(column, texts…)` | 表示文字がどれかに一致する行だけを表示します。空文字は空白セルを表します。 |
| `Filter(column, comparison, value, comparison2 = null, value2 = null, matchesEither = false)` | 1 つまたは 2 つの条件。文字には `*` と `?` が使えます。 |
| `Clear(column)`、`Clear()` | 条件を外します。 |
| `Apply()` | 値が変わったあとに条件を適用し直します。 |

## 図形・画像・グラフ

グラフ・図形・画像は、共通の基底クラス `ExcelDrawing` を持ちます。Excel の名前ボックスに出る名前で取得し、グループの中も探します。グループ内のものは、位置とサイズがグループ全体のものになります。

| `ExcelDrawing` | 説明 |
| --- | --- |
| `Name` | 名前ボックスの名前。 |
| `RowIndex`、`ColumnIndex` | 左上のセル（**0 始まり**）。設定するとサイズを変えずに移動します。 |
| `Left`、`Top` | そのセル内での位置（ピクセル）。 |
| `GetSize()`、`SetSize(width, height)` | サイズ（ピクセル）。左上の位置と `Placement` は変わりません。 |
| `Placement` | セルが変わったときの動き。次の節を参照。 |
| `AnchorTo(cells, placement = MoveAndSize, margin = default)` | 同じシートのセル範囲に移動し、サイズもその範囲に合わせます。`margin` の分だけ内側に収めます。 |
| `GetAnchorRange()` | 重なっているセル範囲。 |
| `SaveImage(ファイルまたはストリーム, options = null)` | この図形だけの画像。[画像への出力](#画像への出力)を参照。 |
| `Delete()` | シートから削除します。 |
| `Element` | XML。 |

### アンカー

`Placement` は、Excel の［図形の書式設定］→［サイズとプロパティ］→［プロパティ］と同じ設定です。

| `DrawingPlacement` | Excel での名前 | 上に行を挿入 | 下のセルのサイズ変更・非表示 |
| --- | --- | --- | --- |
| `MoveAndSize` | セルに合わせて移動やサイズ変更をする | 移動する | 伸び縮みする |
| `MoveOnly` | セルに合わせて移動するがサイズ変更はしない | 移動する | サイズを保つ |
| `FreeFloating` | セルに合わせて移動やサイズ変更をしない | 動かない | 動かない |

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

- `margin` はセル範囲の端からの余白（ピクセル）です。数値なら四辺とも同じ、辺ごとに変えるなら `DrawingMargin(horizontal, vertical)` か `DrawingMargin(left, top, right, bottom)` を渡します（`Left`、`Top`、`Right`、`Bottom` で読めます）。負の値は `ArgumentOutOfRangeException`、図形の入る場所がなくなる値は `ArgumentException` になり、図形は変わりません。
- `AnchorTo` は画像の縦横比を保ちません。
- `Placement` を変えても図形は動きません。新しく追加したものは `MoveOnly` で始まり、テンプレートのものは元の設定を保ちます。
- このライブラリで行や列を変えたとき（挿入、削除、サイズ変更、`AutoFit`、非表示、フィルター）も、その後 Excel で変えたときも、この設定に従います。
- 2 つのセルの間に置く図形（`MoveAndSize`、`FreeFloating`）は、両端のセルで保存されます。Excel は画面に合わせて列幅を丸めるため、表示サイズが `GetSize` と数ピクセル違うことがあります。`MoveOnly` では、`SetSize` のサイズが正確に保存されます。

### 図形

`Sheet.AddShape(shapeStyle)` は B2 に図形を追加します。`ShapeStyle`: `Rectangle`、`RoundRectangle`、`Ellipse`、`Triangle`、`RightTriangle`、`Diamond`、`Parallelogram`、`Trapezoid`、`Hexagon`、`Octagon`、`Plus`、`Pentagon`、`Chevron`、`Star5`、`RightArrow`、`LeftArrow`、`UpArrow`、`DownArrow`、`Heart`、`Cloud`、`Can`、`Cube`。

| `ExcelDrawingShape` | 説明 |
| --- | --- |
| `Text` | 設定しても先頭の段落の書式を保ちます。セルへのリンクは外れます。 |
| `VerticalAlignment` | 文字の縦位置: `Top`、`Center`、`Bottom`。 |
| `HorizontalAlignment` | 全行の横位置: `Left`、`Center`、`Right`、`Justify`、`Distributed`。 |
| `Rotation` | 時計回りの角度。 |
| `SetBackground(color)`、`SetBackgroundGradient(colors)` | 塗りつぶし。グラデーションは上（0）から下（100）へ。 |
| `SetBorder(color)`、`SetBorderWidth(points)`、`SetBorderGradient(colors)` | 枠線。 |

### 画像

`Sheet.AddImage(path)` と `AddImage(stream)` は、PNG・JPEG・GIF・BMP を元のサイズで A1 に追加します。`ExcelDrawingImage` には、位置・サイズ・トリミングを保って差し替える `Replace(path)`・`Replace(stream)` と、`ResizeToOriginal()` があります。

### グラフ

Excel で作ったグラフは、見た目を保ったまま変更できます。

```csharp
var chart = sheet.GetChart("SalesChart");           // the name shown in Excel's name box
chart.Title = "Sales 2026";
chart.SetSeriesRange(0, sheet.GetRange("B4:B18"), sheet.GetRange("A4:A18"));
```

最初から作ることもできます。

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

`ChartType`: `Line`、`Bar`、`Column`、`Scatter`、`Pie`、`Doughnut`、`Area`、`Radar`、`StackedColumn`、`StackedColumn100`、`StackedBar`、`StackedBar100`、`StackedArea`、`StackedArea100`、`StackedLine`、`Waterfall`、`Treemap`。バブル、株価、3-D など、ほかの種類はテンプレートにあれば編集できます。Excel 2016 で加わった種類のうち、ウォーターフォール（滝グラフ）とツリーマップは作成も印刷もできます。それ以外（サンバースト、ヒストグラム、じょうごなど）は一覧に出て編集もできますが、PDF・印刷・画像には出ません。

| `ExcelDrawingChart` | 説明 |
| --- | --- |
| `Title` | 設定しても既存のタイトルの書式を保ちます。 |
| `SeriesCount`、`GetSeriesFormula(index)` | 系列の数と、系列の参照元（`Report!$B$2:$B$10`）。 |
| `SetSeriesRange(index, values, categories = null)`、`SetSeriesName(index, nameCell)` | 見た目を保って、系列の参照先を変えます。 |
| `AddSeries(values, categories, nameCell = null)`、`AddSeries(xRange, yRanges)` | グラフと同じ種類の系列を追加します。 |
| `AddSeries(type, values, categories, nameCell = null, onSecondaryAxis = false)` | 別の種類の系列を追加します。縦棒・折れ線・面を組み合わせられます。 |
| `RemoveSeries(index)` | 系列を削除します。 |
| `SetSeriesColor(index, color)`、`SetPointColor(index, point, color)` | 系列の色と、円グラフの 1 切れなど 1 要素の色。 |
| `SetSeriesLine(index, width = null, hasMarkers = null, isSmooth = null)` | 折れ線・散布図・レーダーの線。太さ 0 はマーカーだけになります。 |
| `SetDataLabels(index, labels, format = null)` | `ChartLabels` は組み合わせて指定します: `None`、`Value`、`CategoryName`、`SeriesName`、`Percentage`。 |
| `LegendPosition` | `None`、`Bottom`、`Top`、`Left`、`Right`、`TopRight`。 |
| `CategoryAxis`、`ValueAxis`、`SecondaryValueAxis` | `ChartAxis`。軸がなければ null。 |
| `TotalPoints`、`HasConnectorLines` | ウォーターフォール専用。軸から立てる合計の要素（0 から数えます）と、柱をつなぐ線。 |
| `GroupLabels`、`SetGroupColor(name, color)` | ツリーマップ専用。グループ名の表示方法（`TreemapGroupLabels`: `None`、`Banner`、`Overlapping`）と、グループの色。 |
| `Part`、`ChartPart` | SDK のパーツ。ウォーターフォールとツリーマップは `ExtendedChartPart` で、`Part` だけが返します。 |

`ChartAxis`: `Title`、`Minimum`、`Maximum`、`MajorUnit`、`LogBase`、`IsReversed`、`Format`、`HasGridLines`、`IsVisible`、`Element`。null は自動を表します。

1 要素ごとの色・ラベル・合計の指定は、行や列を挿入・削除しても、テンプレートに流し込んでも、元のセルに付いていきます。

#### ウォーターフォールとツリーマップ

```csharp
var profit = sheet.AddChart(ChartType.Waterfall);
profit.AddSeries(sheet.GetRange("B2:B8"), sheet.GetRange("A2:A8"));
profit.TotalPoints = [0, 6];                        // the first and the last column stand on the axis

var sales = sheet.AddChart(ChartType.Treemap);
sales.AddSeries(sheet.GetRange("F2:F20"), sheet.GetRange("D2:E20")); // D: group, E: item
sales.GroupLabels = TreemapGroupLabels.Banner;
sales.SetGroupColor("Fruit", Color.SeaGreen);
```

- 系列は 1 つだけです。ほかの種類専用のプロパティを使うと `InvalidOperationException` になります。
- ツリーマップの項目は、グループから品目まで 1 階層を 1 列にします。空のセルは上のグループの続きになります。
- 表示できるのは Excel 2016 以降で、それより前の版では代わりに説明文が出ます。LibreOffice 26.8 もこのグラフを描けませんが、このライブラリの PDF には `PrintLayout.LibreOffice` でも出ます。

### フォームコントロール

チェックボックス、オプションボタン、リスト、ボタンなど、Excel の［開発］→［挿入］にあるコントロールです。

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

`AddFormControl(type, text = "", cells = null)` は、指定したセル範囲の上（省略すると B2 に標準サイズ）に追加します。`FormControl` は `ExcelDrawing` の一種なので、位置・名前・削除の扱いは図形と同じです。取得は `GetFormControls()` と `GetFormControl(name)` で、図形の一覧には含まれません。`FormControlType` は `Button`、`CheckBox`、`OptionButton`、`GroupBox`、`DropDown`、`ListBox`、`Label`、`ScrollBar`、`Spinner` です。

| `FormControl` | 対象 | 説明 |
| --- | --- | --- |
| `Type` | すべて | 種類。 |
| `Text` | `Button`、`CheckBox`、`OptionButton`、`GroupBox`、`Label` | 表示文字。 |
| `SetFont(name, size, bold, italic, color)` | `Button` | すべて省略可。省略したものは変えません。 |
| `IsChecked`、`State` | `CheckBox`、`OptionButton` | `CheckState` は `Unchecked`、`Checked`、`Mixed`（チェックボックスのみ）。 |
| `LinkedCell` | 状態を持つもの | 状態を入れるセル。`"C5"` や `"Data!C5"`、なければ null。 |
| `ListRange`、`SetItems(items)`、`Items` | `DropDown`、`ListBox` | 項目をセル範囲から取るか、固定の文字で指定します。 |
| `SelectedIndex`、`SelectedItem` | `DropDown`、`ListBox` | **0 始まり**。未選択は -1 と null。 |
| `Selection`、`SelectedIndices` | `ListBox` | `ListSelection` は `Single`、`Multiple`、`Extended`。 |
| `DropDownLines` | `DropDown` | 開いたときの行数。 |
| `Value`、`Minimum`、`Maximum`、`Step`、`PageStep`、`IsHorizontal` | `ScrollBar`、`Spinner` | 0～30000。`PageStep` と `IsHorizontal` はスクロールバーのみ。 |
| `Macro` | すべて | すでにブック（.xlsm）にあるマクロの名前。マクロ自体は書き込みません。 |
| `IsPrinted`、`IsLocked`、`Is3D` | すべて。`Is3D` はボタン・ラベル・スクロールバー・スピンボタンを除く | 初期状態ではボタン以外が印刷されます。 |

- **状態はリンクするセルが優先です。** 状態の取得はセルを読み、設定はセルに書き込みます（数式やテンプレートのタグも上書きします）。`LinkedCell` を設定したときも、今の状態をセルに書き込みます。セルの値は、チェックボックスが TRUE・FALSE・#N/A、オプションボタンとリストが **1 から数えた**番号（未選択は 0）、ほかは値そのものです。空のセルはオフとみなします。
- オプションボタンは、同じ `GroupBox` に完全に入っているもの同士、またはどの枠にも入っていないもの同士が 1 組になり、1 つのセルを共有します。
- リンクするセルとリストの範囲は、行の挿入に追従します。コピーしたシートでは、コピー先のセルを使います。テンプレートの繰り返し部分では、行ごとにコントロールとリンク先が作られ、表示文字の `{{タグ}}` も埋まります。
- PDF・印刷・画像には、今の状態で描かれます。Excel はスクロールバーを灰色の塗りつぶしで印刷しますが、ここでは画面と同じ見た目にします。また Excel は拡大表示の画面でチェックの印を小さく印刷しますが、ここでは常に同じ大きさです。
- その種類にない項目を設定すると `InvalidOperationException` になります。Excel 2007 で保存したファイルのコントロールと ActiveX コントロールは、ファイルにはそのまま残りますが、一覧には出ません。

## ピボットテーブル

```csharp
var pivot = source.GetRange("A1:F500").CreatePivotTable(excel.AddSheet("Pivot").GetRange("A3"), new PivotOptions
{
    Rows = [new("Date") { GroupBy = PivotGrouping.Years }, new("Date") { GroupBy = PivotGrouping.Months }, "Region"],
    Columns = ["Product"],
    Filters = [new("Channel") { Only = ["Web"] }],
    Values = ["Amount", new("Amount", PivotFunction.Average) { Name = "Average", Format = "#,##0.0" }],
});
```

集計元の先頭行が列名になります。結果はセルにも書き込むので、Excel なしで読み取りや印刷ができます。

| `PivotOptions` | 既定値 | 説明 |
| --- | --- | --- |
| `Name` | `PivotTable1` … | |
| `Rows`、`Values` | — | それぞれ 1 つ以上必要です。 |
| `Columns`、`Filters` | なし | `Filters` は表の上に置かれます。 |
| `CalculatedFields` | なし | `PivotCalculatedField(Name, Formula)`。`Values` で使える列を数式で追加します。 |
| `HasValuesInRows` | false | 複数の値を横ではなく縦に並べます。 |
| `ValuesPosition` | 最後 | 値の前に置く行（または列）フィールドの数。0 なら値が先頭になります。 |
| `Layout` | `Compact` | `PivotLayout`: `Compact`、`Outline`、`Tabular`。 |
| `HasRowTotals`、`HasColumnTotals` | true | 右端と下端の総計。 |
| `StyleName` | `PivotStyleLight16` | |
| `RefreshOnOpen` | true | Excel が開くときに集計元を読み直します。 |
| `Culture` | スレッドの設定 | 見出しの言語。日本語、それ以外は英語です。 |

`PivotField(Column)`（文字列でも指定できます）:

| メンバー | 説明 |
| --- | --- |
| `Sort` | `PivotSort`: `Ascending`、`Descending`、`Source`（出現順）。 |
| `HasSubtotal` | 続くフィールドがあるときの小計。既定は true。 |
| `GroupBy` | `PivotGrouping`: `None`、`Years`、`Quarters`、`Months`、`Days`、`Numbers`。1 つの日付列を複数のフィールドに使えます。 |
| `GroupInterval`、`GroupStart`、`GroupEnd` | 数値の区切りの幅と範囲、または日数。 |
| `Only` | 集計に含める値だけを指定します。null は空白を表します。 |

`PivotValue(Column, Function = Sum)`（文字列なら合計）: `Name`（見出し）、`Format`、`ShowAs`（`PivotShowAs`: `Value`、`PercentOfTotal`、`PercentOfColumn`、`PercentOfRow`）。`PivotFunction`: `Sum`、`Count`、`Average`、`Max`、`Min`、`Product`、`CountNumbers`、`StdDev`、`StdDevP`、`Var`、`VarP`。

| `PivotTable` | 説明 |
| --- | --- |
| `Name`、`Range` | `Range` はフィルター欄を含みません。 |
| `Source` | 集計元のセル。このブックになければ null。設定したら `Refresh` を呼んでください。 |
| `Refresh()` | 集計元を読み直します。テンプレートのピボットにも使えます。集計元を共有する表は、Excel と同じくまとめて更新します。未対応の機能を使う表は、変更せずに例外を出します。 |
| `RefreshOnOpen` | 更新を Excel に任せます。どんな機能を使う表でも使えます。 |
| `AddSlicer(field, sheet = null)`、`Slicers` | [スライサー](#スライサー)を参照。 |
| `AddTimeline(column, sheet = null)`、`Timelines` | [タイムライン](#タイムライン)を参照。 |
| `Delete()` | 表とそのセルの内容を削除します。 |
| `Element` | XML。 |

### 絞り込み・値での並べ替え・集計アイテム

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

`PivotField.Conditions` には、値・ラベル・日付のフィルターを 1 つずつ指定できます。更新するたびに適用し直します。

| `PivotFilter` | 説明 |
| --- | --- |
| `Top(amount, unit = Items, by = null)`、`Bottom(…)` | 上位または下位の項目。`PivotRank`: `Items`（件数）、`Percent`、`Sum`（合計がその値に達するまで）。`by` は基準にする値の名前で、既定は最初の値です。 |
| `ByValue(comparison, value, second = null, by = null)` | 値を `ComparisonOperator` で比べます。 |
| `ByLabel(comparison, text, second = null)`、`LabelContains(text, negate = false)`、`LabelBeginsWith(…)`、`LabelEndsWith(…)` | 表示される文字で比べます。 |
| `ByDate(comparison, date, second = null)` | グループ化していない日付の列に使います。 |

- `PivotField.SortBy` に値の名前を指定すると、その値で `Sort` の向きに並べ替えます。同じ値の並び順も Excel と同じです。
- `PivotCalculatedItem(Column, Name, Formula)` は、`=East+West*2` のように、同じフィールドのほかの項目から計算する項目を加えます。Excel と同じく、グループ化したフィールド、平均・標準偏差・分散とは併用できず、ページのフィルターに使うフィールドには作れません。
- `GETPIVOTDATA` は表に表示されている値を返し、それ以外は `#REF!` になります。指定の仕方は Excel と同じです。ページのフィルターの項目は、その 1 つだけを選んでいるときに使えます。グループは名前のほか、数値の範囲は下限、年・四半期・月・日・時・分・秒は番号（`2026`、`3` など）、日数の範囲は中の日付でも指定できます。外側のフィールドは、該当する行か列が 1 つに決まるなら省けます。

### 集計フィールド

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

- Excel と同じく、数式は列の**合計**に対して計算します。総計でも同じです。`Amount/Quantity` は「金額の合計 ÷ 数量の合計」です。
- 空白や記号を含む列名は `'Unit price' * 2` のように単一引用符で囲みます。ほかの集計フィールドと関数は使えますが、セル参照は使えません。
- 数値の範囲でグループ化した列は数式に使えません。Excel が 0 として扱うためです。

### スライサー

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

`PivotTable.AddSlicer` と `ExcelTable.AddSlicer` は、表の横か、指定したシートに置きます。ピボットテーブルの日付には `new("Date") { GroupBy = PivotGrouping.Months }` のようにフィールドを渡せます。テンプレートのスライサーは `Sheet.GetSlicers()` と `GetSlicer(name)` で取得します。

| `Slicer` | 説明 |
| --- | --- |
| `Select(items)`、`SelectAll()` | ボタンを選択します。値か表示文字列で指定し、null は空白を表します。ピボットテーブルは再集計し、テーブルは行を隠します。 |
| `Items` | `SlicerItem`: `Text`、`Value`、`IsSelected`、`HasData`（ほかの絞り込みで該当データがなければ false）。 |
| `Connect(pivotTable)` | 同じ集計元の別のピボットテーブルも一緒に絞り込みます。 |
| `Name`、`Field`、`PivotTables`、`Table` | 絞り込みの対象。ピボットテーブル用なら `Table` は null。 |
| `Caption`、`HasHeader`、`ColumnCount`、`ButtonHeight` | `ButtonHeight` はポイント単位。 |
| `StyleName` | `SlicerStyleLight1`〜`6`、`Dark1`〜`6`、`Other1`、`Other2`、ブック内のスタイル、または null。 |
| `Delete()` | 絞り込みはそのまま残ります。すべて表示するには、先に `SelectAll()` を呼んでください。 |

大きさ、位置、`SaveImage` はほかの[図形](#図形画像グラフ)と同じです。PDF、印刷、画像にも描画します。LibreOffice のレイアウトでは、スライサーに対応していない LibreOffice と同じ代替テキストになります。

### タイムライン

```csharp
var sales = source.GetRange("A1:F500").CreateTable("Sales");
var months = sales.CreatePivotTable(excel.AddSheet("Months").GetRange("A10"), new PivotOptions { Rows = ["Region"], Values = ["Amount"] });

Timeline timeline = months.AddTimeline("Date");
timeline.Level = TimelineLevel.Months;
timeline.Select(new DateTime(2026, 4, 1), new DateTime(2026, 6, 30));
```

ピボットテーブルを期間で絞り込みます。日付の列が必要ですが、表に表示していない列でも使えます。

| `Timeline` | 説明 |
| --- | --- |
| `Select(from, to)`、`SelectAll()` | 両端の日を含みます。ピボットテーブルは再集計します。 |
| `StartDate`、`EndDate` | 期間。なければ null。 |
| `Level` | `TimelineLevel`: `Years`、`Quarters`、`Months`、`Days`。 |
| `Connect(pivotTable)`、`PivotTables`、`Field`、`Name`、`Caption`、`Delete()` | スライサーと同じです。 |
| `ScrollPosition` | 表示を始める日付。 |
| `HasHeader`、`HasSelectionLabel`、`HasLevelSelector`、`HasScrollBar` | 表示する部分。 |
| `StyleName` | `TimeSlicerStyleLight1`〜`6`、`Dark1`〜`6`、ブック内のスタイル、または null。 |

テンプレートのタイムラインは `Sheet.GetTimelines()` と `GetTimeline(name)` で取得します。

## ページ設定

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

| `PageSetup` | 説明 |
| --- | --- |
| `PrintArea` | 印刷範囲。`"A1:H40"`、カンマ区切りで複数、null でシート全体。 |
| `TitleRows`、`TitleColumns` | 全ページに繰り返す行と列: `"1:3"`、`"A:B"`、または null。 |
| `PaperSize` | `Letter`、`Tabloid`、`Legal`、`A3`、`A4`、`A5`、`A6`、`B4`、`B5`（JIS）、`Postcard`。ほかは Excel の番号を `(PaperSize)番号` で指定します。ファイルに指定がなければ null。 |
| `Orientation` | `PageOrientation`: `Portrait`、`Landscape`。 |
| `Scale` | 10〜400 %。設定すると `FitToPages` は解除されます。 |
| `FitToPages(wide = 1, tall = 1)`、`IsFitToPages` | 指定ページ数に収めます。null は必要なだけ。この間、Excel は手動の改ページを無視します。 |
| `LeftMargin`、`RightMargin`、`TopMargin`、`BottomMargin`、`HeaderMargin`、`FooterMargin`、`SetMargins(top, bottom, left, right)` | 余白（センチメートル）。 |
| `IsCenteredHorizontally`、`IsCenteredVertically` | ページ中央への配置。 |
| `PrintsGridLines`、`PrintsHeadings`、`IsBlackAndWhite` | 枠線、行列番号、白黒印刷。 |
| `FirstPageNumber`、`IsOverThenDown` | 先頭のページ番号と、ページの順序（左から右を先に）。 |
| `AddRowBreak(row)`、`AddColumnBreak(column)` | その行・列から新しいページにします。 |
| `RowBreaks`、`ColumnBreaks`、`RemoveRowBreak(row)`、`RemoveColumnBreak(column)`、`ClearBreaks()` | 手動の改ページ位置。 |
| `Header`、`Footer` | 全ページ用。偶数ページを別にした場合は奇数ページ用。 |
| `FirstPageHeader`、`FirstPageFooter`、`IsFirstPageDifferent` | 先頭ページ用。文字を設定すると自動で有効になります。 |
| `EvenPageHeader`、`EvenPageFooter`、`IsEvenPageDifferent` | 偶数ページ用。同上。 |

`HeaderFooter` には `Left`、`Center`、`Right` と `Set(left, center, right)` があります。定数 `PageNumber`、`PageCount`、`Date`、`Time`、`FileName`、`FilePath`、`SheetName` を文字と組み合わせられ、Excel のほかのコードも使えます。`&` を含む文字は `HeaderFooter.Escape(text)` を通すと、そのまま表示されます。

## PDF と印刷

```csharp
PrintResult result = excel.SavePdf("report.pdf");
foreach (var omission in result.Omissions) Console.WriteLine(omission);

excel.SavePdf("as-on-screen.pdf", new PrintOptions { Layout = PrintLayout.Screen });
sheet.SavePdf("sheet.pdf", new PrintOptions { Layout = PrintLayout.LibreOffice });
excel.Print(new PrinterOptions { PrinterName = "Office printer", Copies = 2 });
```

| メンバー | 説明 |
| --- | --- |
| `ExcelOperator.SavePdf(ファイルまたはストリーム, options = null)` | 表示中のすべてのシート。 |
| `ExcelOperator.SavePdf(ファイルまたはストリーム, sheetNames, options = null)` | 指定したシートを指定した順で。 |
| `Sheet.SavePdf(ファイルまたはストリーム, options = null)` | 1 シート。 |
| `ExcelOperator.Print(printer = null, options = null)`、`Print(sheetNames, …)`、`Sheet.Print(…)` | 同じページをプリンターへ出力します。 |
| `ExcelOperator.GetPrinters()` | プリンター名の一覧。 |

| `PrintOptions` | 既定値 | 説明 |
| --- | --- | --- |
| `Layout` | `Excel` | `PrintLayout`: `Excel` と `LibreOffice` はそれぞれの印刷結果、`Screen` は Excel の画面表示に、文字と線の配置を合わせます。 |
| `FontDirectories` | なし | システムのフォントより先に探すフォルダー。 |
| `DefaultPaperSize` | `A4` | 用紙の指定がないシートに使います。 |
| `FirstPage`、`LastPage` | 全ページ | 1 から数えます。 |
| `Now` | 現在時刻 | ヘッダー・フッターの日付と時刻。 |
| `ScreenDpi` | ブックから判断 | Excel を動かす画面の解像度。100 % なら 96、200 % なら 192。Excel の印刷時の行の高さはこれで変わります。`Screen` では列と文字の幅も変わります。 |

| `PrinterOptions` | 既定値 | 説明 |
| --- | --- | --- |
| `PrinterName` | 通常使うプリンター | |
| `Copies`、`Collate` | 1、true | 部数と、部単位での印刷。 |
| `Duplex` | `PrinterDefault` | `PrinterDuplex`: `PrinterDefault`、`OneSided`、`LongEdge`、`ShortEdge`。 |
| `Color` | プリンターの設定 | true はカラー、false はグレースケール。 |
| `DocumentName` | ファイル名 | 印刷待ちの一覧に出る名前。 |
| `OutputFile` | なし | Windows 専用。「Microsoft Print to PDF」などでファイルに出力します。 |

`PrintResult` の `PageCount` はページ数、`Omissions` は描けなかったものや簡略化したものと、その理由の一覧です。

- Excel は、印刷すると画面と違う位置で折り返すことがあり、画面では収まっている文字が紙では切れることがあります。`PrintLayout.Excel` はこれも再現し、`PrintLayout.Screen` では起きません。折り返しと数値の表示桁は、どの倍率でも画面のままです。改ページの位置は Excel の印刷と同じで、収まらないページがあれば、そのシートの全ページをわずかに縮小します。ヘッダーとフッターはどちらも同じです。
- Excel も LibreOffice も不要です。フォントはシステムのものを使い、PDF に埋め込みます。Linux では `fonts-noto-cjk` などの日本語フォントを入れてください。
- 位置は、ほとんどの場合 1 ポイント以内で本物と一致します。グラフは数ポイント、円グラフのラベルは最大 12 ポイントほど違うことがあります。凡例が複数行になるツリーマップは、区切り方が Excel と違うことがあります。
- Windows では直接印刷します。Linux と macOS では CUPS（`lp`）を使いますが、**まだ動作を確認していません**。

## 画像への出力

```csharp
sheet.SaveImage("sheet.png");                                   // everything on the sheet, or its print area
sheet.GetRange("A1:F20").SaveImage("part.png", new ImageOptions { Scale = 2 });
sheet.GetChart("SalesChart").SaveImage("chart.svg");

excel.SavePageImages("report.png");                             // report-1.png, report-2.png ...

using var preview = new MemoryStream();                         // for a web response, for example
sheet.SaveImage(preview, new ImageOptions { Format = ImageFileFormat.Jpeg, JpegQuality = 80 });
```

| メンバー | 説明 |
| --- | --- |
| `Sheet.SaveImage(ファイルまたはストリーム, options = null)` | 印刷範囲があればその範囲、なければ A1 から最後のセルや図形まで。 |
| `Range.SaveImage(ファイルまたはストリーム, options = null)` | 指定したセルと、その上の図形。 |
| `ExcelDrawing.SaveImage(ファイルまたはストリーム, options = null)` | グラフ・図形・画像を 1 つだけ。グループの中のものも出力できます。 |
| `ExcelOperator.SavePageImages(fileName, options = null, print = null)` | PDF と同じページを 1 ページ 1 ファイルで。ファイル名には `report-1.png` のように番号が付きます。 |
| `ExcelOperator.SavePageImages(open, options = null, print = null)` | 同じ内容を、`open` がページ番号に対して返すストリームへ。書き終えたストリームは閉じます。 |

| `ImageOptions` | 既定値 | 説明 |
| --- | --- | --- |
| `Format` | ファイル名から判断 | `ImageFileFormat`: `Png`、`Jpeg`、`Svg`。拡張子は `.png`、`.jpg`、`.jpeg`、`.svg`。ストリームでは PNG になります。 |
| `Scale` | 1 | 1 は画面の 100 % 表示と同じ大きさ（96 ピクセル/インチ）。2 で縦横とも 2 倍のピクセル数になります。 |
| `Background` | 白 | 塗りつぶしのないセルの色。PNG と SVG では `Color.Transparent` で透明にできます。 |
| `ShowsGridLines` | false | セルの間の薄い枠線。 |
| `ShowsHeadings` | false | 列の文字と行の番号。 |
| `JpegQuality` | 90 | 1～100。 |
| `FontDirectories` | なし | システムのフォントより先に探すフォルダー。 |

`ImageResult` の `Width` と `Height` はピクセル数、`Omissions` は PDF の場合と同じです。`SavePageImages` は `PrintResult` を返します。

- `SaveImage` は Excel の画面と同じ見た目、`SavePageImages` は余白・ヘッダー・改ページを含む印刷と同じ見た目になります。`PrintOptions` はページの画像だけに効きます。
- Excel は不要で、OS も問いません。SVG の文字は図形として描くので、フォントがない環境でも同じ見た目になりますが、文字として選択はできません。
- 画像は最大 2 億 5 千万ピクセル、JPEG は縦横とも最大 65,500 ピクセルです。超えると `ArgumentException` になります。長いシートには `SavePageImages` を使ってください。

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

| メンバー | 説明 |
| --- | --- |
| `ExcelOperator.SaveHtml(ファイルまたはストリーム, options = null)` | 表示中のすべてのシート。各シートへのリンクが付きます。 |
| `Sheet.SaveHtml(…)`、`Range.SaveHtml(…)` | 1 シート（印刷範囲があればその範囲）、または指定したセル。`HtmlResult` を返し、出力できなかったものは `Omissions` に入ります。 |
| `Sheet.ToHtml(options = null)`、`Range.ToHtml(options = null)` | ページやメールに埋め込む HTML の断片。 |

| `HtmlOptions` | 既定 | 説明 |
| --- | --- | --- |
| `Title`、`Language` | ファイル名かシート名、なし | ページの題名と言語。 |
| `ShowsGridLines` | false | セルの間の薄い線。 |
| `IncludesDrawings`、`IncludesComments` | true | メモはセルにマウスを重ねると表示されます。 |
| `DrawingFormat` | `Svg` | `Svg` か `Png`。 |
| `ImageSource` | HTML に埋め込み | 画像ごとに `HtmlImage`（`Name`、`ContentType`、`Content`）を受け取り、使うアドレスを返します。 |
| `UsesInlineStyles` | false。`ToHtml()` を引数なしで呼ぶと true | スタイルシートの代わりに、書式を各セルに書きます。 |
| `FontDirectories` | なし | 文字幅の計測に使うフォントの場所。 |

- セルは検索やコピーのできる本物の表になります。表示形式、フォント、塗りつぶし、罫線、結合、列幅、行の高さ、部分書式、リンク、テーブルのスタイル、条件付き書式を反映します。非表示の行と列は出力しません。
- グラフ、図形、画像、スライサー、タイムライン、回転した文字、アイコンは画像になります。スライサーを押しても絞り込みはできません。
- ページにはブックのフォント名を書きますが、フォント自体は含みません。別のフォントで表示されると、折り返しの位置が変わることがあります。
- 文字は必ずエスケープします。スクリプトを実行できるリンクと、ページにないシートへのリンクは出力せず、`Omissions` で知らせます。
- 多くのメールソフトは、HTML に埋め込んだ画像や自由な位置の画像を表示しません。`ImageSource` で添付ファイルにし、見た目が重要なら範囲を画像にしてください。

## デジタル署名

```csharp
using System.Security.Cryptography.X509Certificates;

var line = sheet.GetRange("B20").AddSignatureLine(new SignatureLineOptions { SignerName = "Taro Yamada", SignerTitle = "Director" });
excel.SaveAs("contract.xlsx");

using var certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.pfx", Environment.GetEnvironmentVariable("PFX_PASSWORD"));   // .NET 9 or later
ExcelSignatures.Sign("contract.xlsx", certificate, new SignatureOptions { Line = line.Id, Purpose = "Approved" });

foreach (var signature in ExcelSignatures.Read("contract.xlsx"))
    Console.WriteLine($"{signature.SignerName}: {(signature.IsValid ? "unchanged" : string.Join(", ", signature.Problems))}, trusted: {signature.IsTrusted()}");
```

署名は、誰が署名したかと、それ以降に変更がないことを示します。完成したファイルに付けるものなので、保存してから最後に署名してください。署名済みのファイルを `ExcelOperator` で保存し直すと、Excel と同じく署名は消えます。

| `ExcelSignatures` | 説明 |
| --- | --- |
| `Sign(file, certificate, options = null, password = "")` | 署名を追加します。前の署名は有効なままなので、複数人が順に署名できます。証明書には秘密鍵（RSA または ECDSA）が必要です。 |
| `Read(file, password = "")` | 署名の一覧。それぞれ内容と照合した結果が付きます。 |
| `Remove(file, password = "")` | すべての署名を外します。内容は変えません。 |

`file` はファイル名、または内容の `byte[]` です。`byte[]` のときは結果を新しい配列で返します。暗号化されたファイルにはパスワードが必要で、署名後も暗号化されたままです。

| `SignatureOptions` | 既定値 | 説明 |
| --- | --- | --- |
| `Purpose`、`Role` | なし | 署名の目的（255 文字まで）と、署名者の役職。 |
| `Time` | 現在 | 署名の日時。 |
| `HashAlgorithm` | SHA256 | ほかに SHA384、SHA512。 |
| `Chain` | なし | 中間証明書など、ファイルに一緒に入れる証明書。 |
| `Line` | なし | 署名する署名欄の `Id`。 |
| `Text`、`Image` | 証明書の名前 | 署名欄に書くもの。100 文字までの文字、または印影などの画像。 |

| `ExcelSignature` | 説明 |
| --- | --- |
| `IsValid`、`Problems` | Excel に表示される内容が署名時のままかどうかと、違う場合の理由。 |
| `IsTrusted(policy = null)` | 証明書がこのコンピューターの信頼するルートにつながり、期限切れでも失効でもないか。認証局にオンラインで問い合わせることがあります。`X509ChainPolicy` で変えられます。 |
| `Certificate`、`Certificates`、`SignerName` | 署名者の証明書、入っているすべての証明書、証明書の名前。 |
| `Time`、`Purpose`、`Role`、`Text`、`Line` | 署名時に記録された内容。日時は署名者のコンピューターのものです。 |
| `Uncovered` | 他のプログラムのデータなど、署名の対象外で Excel も無視するパーツ。 |

- **`IsValid` は、誰が署名したかを保証しません。** どんな名前の証明書でも誰でも作れます。`IsTrusted` を確認するか、知っている証明書と比べてください。Excel が「有効」とするのは両方を満たすときだけで、信頼していない証明書の場合は「修復可能な署名」と表示します。
- ドキュメントのプロパティは、Excel と同じく署名の対象外です。
- 認証局のタイムスタンプは付けられません。VBA プロジェクトの署名は別のもので、ファイルには残りますが、作成はできません。

### 署名欄

| メンバー | 説明 |
| --- | --- |
| `Range.AddSignatureLine(options = null, width = 256, height = 128)` | 先頭のセルの位置に署名欄を追加します。Excel ではダブルクリックで署名できます。 |
| `Sheet.GetSignatureLines()` | シートのすべての署名欄。 |
| `SignatureLine`: `Id`、`Options`、`Cell`、`Remove()` | |
| `SignatureLineOptions`: `SignerName`、`SignerTitle`、`SignerEmail`、`Instructions`、`AllowsComments`、`ShowsDate` | 線の下に出る内容と、Excel が署名者に示す・尋ねる内容。 |

- 署名欄は内容の一部なので、最初の署名より前に追加してください。コピーしたシートの署名欄は別のものになり、個別に署名します。
- PDF・印刷・画像では未署名の状態で描きます。開いたブックは変更されている可能性があり、変更で署名は無効になるためです。`Omissions` にも出ます。
- 署名欄を描くにはフォントが必要です（Linux では `fonts-noto-cjk` など）。

## 計算

| `CalculationMode` | 結果を求める時点 |
| --- | --- |
| `OnSave`（既定） | 保存時、または `Calculate()` を呼んだとき。それまで `GetValue` は前回の結果を返します。 |
| `Always` | `GetValue` が常に最新の結果を返します。変更があったときに、必要なセルだけを計算します。 |
| `OnOpen` | Excel がファイルを開いたとき。保存は最速ですが、それまでほかのプログラムからは結果が見えません。 |
| `Never` | 計算しません。ファイルにある結果がそのまま残ります。 |

モードで変わるのは結果だけです。**行や列の挿入・削除による参照の移動は、どのモードでも必ず行います。** `IsAutoCalculate = false` は `Never` と同じです。

```csharp
excel.CalculationMode = CalculationMode.Always;
sheet.SetValue("B2", 100);
var tax = sheet.GetValue<double>("B3");             // current, without a call to Calculate

foreach (var cell in excel.UncalculatedCells) Console.WriteLine($"{cell.SheetName}!{cell.Address}: {cell.Reason}");
```

- セル同士の依存関係の順に、シートをまたいで計算します。Excel と同じく `double` で計算します。
- **推測はしません。** 確実に計算できない数式には結果を入れず、それに依存するセルとともに `UncalculatedCells` に載せます。内容は `UncalculatedCell`（`SheetName`、`Address`、`Formula`、`Reason`）です。これらは Excel がファイルを開いたときに計算します。
- テーブルは列名で参照でき、シートをまたぐ範囲（`SUM(Jan:Dec!B2)`）も使えます。

```csharp
sheet.GetRange("D3").SetFormula("[@Price]*[@Quantity]");          // inside the table
sheet.GetRange("G2").SetFormula("SUM(Sales[Amount])");
sheet.GetRange("G4").SetFormula("XLOOKUP(\"A-1\",Sales[Code],Sales[Price])");
```

### 対応している関数（470）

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

結果は Excel 2021（日本語版）と比較しました。Excel 2021 にない Microsoft 365 の配列関数（`VSTACK`、`TAKE`、`TEXTSPLIT` など）は、LibreOffice とだけ比較しています。複数のセルに広がる結果は、両方と比較しました。

### 結果を出さないもの

- `LAMBDA` とそれを使う関数、`CUBE*`、`FORECAST.ETS`、`BESSEL*`、`ODD*PRICE`、`ODD*YIELD`、`ACCRINT`、`AMOR*`、`INFO`、`FORMULATEXT`、`DOLLAR`、`YEN`、`BAHTTEXT`
- 手動で非表示にした行を含む `SUBTOTAL`
- `"24-Dec-2026"` を日付として読むなど、Excel の言語によって変わるもの
- 英字の前に円記号（バックスラッシュ）がある形式の `TEXT`。`TEXT` は日本語版 Excel に合わせています

## 帳票への流し込み

`Fill` は、Excel でデザインしたブックに、1 回の呼び出しでデータを流し込みます。セルに書いた目印に従って、行・列・シートを繰り返し、グループ分けや集計をします。コードから 1 ブロックずつ埋める場合は[テンプレート機能](#テンプレート機能)を使ってください。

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

繰り返したセルに付いているものは、すべて一緒に広がります。書式、行の高さ、セル結合、数式、条件付き書式、入力規則、スパークライン、リンク、改ページ、テーブル、印刷範囲、名前、画像、図形、グラフが対象です。

| メソッド | 説明 |
| --- | --- |
| `excel.Fill(data, culture = null)` | 全シート。シート名に目印があれば、シートも繰り返します。 |
| `sheet.Fill(data, culture = null)` | 1 シートだけ。シート名は変わりません。 |

データには、オブジェクト、`Dictionary`、`DataRow`、`DataSet`、JSON(`JsonDocument`、`JsonNode`)を渡せます。リストは列挙できるものと `DataTable` です。大文字と小文字は区別しません。`culture` は、文中の数値・日付と .NET の書式に使います。

### 値

| セルの中身 | 結果 |
| --- | --- |
| `{{Name}}`、`{{Customer.Name}}` | 値。セルに単独で書くと型を保ち、文中に書くと文字列になります。 |
| `{{Sales[Month]}}`、`{{Sales['Apr']}}`、`{{Lines[0]}}` | 別の項目の値、文字列、または 0 から数えた位置で要素を取り出します。要素がなければ空です。 |
| `{{.}}` | 要素そのもの。単純な値のリストに使います。 |
| `{{Date:yyyy/MM/dd}}`、`{{Price:N0}}` | [.NET の書式](#net-の書式文字列)を付けます。セルには値が入り、表示形式が設定されます。 |
| `{{Price;format=#,##0}}` | Excel の表示形式を付けます。 |
| `{{sum(Items.Price)}}` | データに対する `sum`、`count`、`average`、`min`、`max`。`sum(Orders.Lines.Price)` のように、リストの中のリストも対象になります。 |
| `{{$no}}`、`{{$index}}`、`{{$count}}` | 1 から、または 0 からの番号と、件数。`{{no}}` は、データに同じ名前がなければ `{{$no}}` と同じです。 |
| `{{Photo}}` | 画像の `byte[]` か `Stream` を、縦横比を保ってセル(結合セルならその範囲)に収めます。 |
| `{{Name;link=Url}}` | `Url` の値へのハイパーリンクを付けます。 |
| `{{Group;merge}}`、`{{Group;once}}` | 上下に並ぶ同じ値を、結合して 1 つのセルにするか、最初の 1 回だけ表示します。 |

名前は、いちばん内側の要素から外側へ順に探し、最後にデータ全体を探します。目印は図形、グラフのタイトル、ヘッダーとフッターでも使え、書いた文字の書式を保ちます。

### 繰り返し

最初のセルに `{{#Items}}`、最後のセルに `{{/Items}}` を書くと、**その間の行を行全体で**繰り返します。入れ子にもできます。両方を同じセルに書くと、セル内の文字だけを繰り返します。その場合に行や列を繰り返すには、`;down` か `;right` を付けます。

| 目印 | 働き |
| --- | --- |
| `{{#Items}}` … `{{/Items}}` | 要素ごとに 1 回。0 件なら行ごと消えます。単独のオブジェクトは 1 件として扱い、`true` / `false` なら行を残すか消すかになります。 |
| `{{^Items}}` … `{{/Items}}` | 0 件のとき、または値が空か `false` のときだけ残します。 |
| `{{#Items;right}}` | 列全体を繰り返します。行と列の繰り返しが交わるセルでは、`{{Sales[Month]}}` のように両方の要素を使えます。 |
| `;sort=Name`、`;sort=Date desc, Name` | 並べ替えます。 |
| `;group=Group`、`;group=Year, Month` | グループごとに 1 回。その中の `Items` はグループ内の要素を指し、ほかの名前は、グループの全要素に共通する値を指します。 |
| `;chunk=20` | 20 件ごとに 1 回。その中の `Items` は、その 20 件を指します。`{{$no}}` と `{{$count}}` はページ番号とページ数になります。 |
| `;min=20` | 20 行になるまで空行を足します。行数が決まった帳票向けです。 |
| `;page` | 繰り返しごとに改ページします。 |

1 ページ 20 行の帳票は、`{{#Items;chunk=20;page}}` の中に `{{#Items;min=20}}` を書けば作れます。同じ行に横並びにした 2 つのリストは別々に繰り返せないため、エラーになります。上下に並べるか、シートを分けてください。

**シート**: `{{#Customers}}{{Name}}` という名前のシートは、顧客ごとに複製されます。隣り合う、同じリストのシートはまとめて複製され、数式も複製どうしで参照し合います。シート名に使えない文字は `_` になり、同じ名前には番号が付きます。

### 数式とグラフ

数式は、テンプレートの 1 行分だけを書きます。複製に合わせて参照が変わります。

| 数式 | 結果 |
| --- | --- |
| 繰り返す行の `=C4*D4` | それぞれの複製の、同じ行。 |
| 繰り返しの下の `=SUM(E4)` | すべての複製。グループの中なら、そのグループの分だけ。 |
| `=E4/E$4`、`=E4/$E$6` | 繰り返す行に `$` を付けると、すべての複製を指します。それ以外のセルはそのままです。 |
| `=SUM(E$4:E4)` | 累計。最初の複製から自分までです。 |
| 繰り返しのすぐ上の行を使う `=F3+E4` | 1 つ前の複製。残高の計算に使います。 |

- 離れた複製は `SUM(E4:E6,E9:E12)` のように並べるので、間の小計を二重に数えません。`SUMIF` のように範囲を 1 つしか取れない関数では、すべての複製を囲む範囲になります。
- 離れた範囲が 250 を超える場合と、累計の間にほかの数値が挟まる場合はエラーになります。合計と小計の両方に `SUBTOTAL(9,…)` を使うか(ほかの小計を数えません)、`{{sum(…)}}` を使ってください。
- 0 件のとき、`SUM`、`COUNT`、`MAX`、`MIN`、`SUBTOTAL` は 0、`AVERAGE` は 0 除算になります。
- グラフはテンプレートのセルを参照させておけば、系列が複製に合わせて伸びます。繰り返す行の上に置いたグラフは一緒に複製され、それぞれ自分の分を表示します。系列名が繰り返す行や列にあれば、複製ごとに 1 系列になります。

### 間違いの知らせ方

`TemplateException` の `Errors` に、そのシートの間違いがセル番地付きでまとめて入ります。存在しない名前・オプション・書式や、閉じていない繰り返しなどです。そのシートはまだ何も変わっていませんが、それより前のシートは流し込み済みのことがあります。

- テーブルには 1 行以上必要なので、0 件のときは空行が 1 行残ります。テーブルの列と、テーブル全体は繰り返せません。
- セルのコメントは、最初の複製にだけ残ります。
- 数式は、保存時か `Calculate()` で計算されます。
- 4 項目の値を 20 万行流し込むのに 1.4 秒、数式付きの 3 万行に 1.5 秒かかりました。

## テンプレート機能

デザイン済みのセルのまとまりに、1 回、またはデータ 1 行ごとに値を流し込みます。

```csharp
using FrostNova.Core.ExcelWork.TemplateFramework;

// Cells A5:C5 hold {{Name}}, {{Price;format=#,##0}} and {{Quantity}}
using (var template = sheet.GetTemplate("A5", "C5", InsertShiftType.EntireRow, reserveRows: items.Count))
{
    for (int i = 0; i < items.Count; i++) template.Flush(items[i], template.FromRow + i + 1);
}                                                   // the template row is removed here
```

| メンバー | 説明 |
| --- | --- |
| `sheet.GetTemplate(…, shiftType = null, reserveRows = 0)` | 四隅または 2 つのアドレスで範囲を指定します。省くと使用中の範囲になります。戻り値は `RangeTemplate`。 |
| セルの `{{key}}` | キーの値に置き換わります。`{{key;format=#,##0}}` なら表示形式も設定します。 |
| セルの `{{key;formula=…}}` | 値が `TemplateFormulaValue.Value` のときに数式を使います。数式の中の `{other}` は、別のキーのセルを表します。 |
| `{{no}}` | 連番。値を渡した場合はその値になります。 |
| `SetValue(key, value, …)`、`SetValue(relativeRow, relativeColumn, value, …)`、`SetA1Formula(key, formula, …)` | 次の `Flush` で使う値と数式。 |
| `Flush(values, pasteRow = -1, pasteColumn = -1)` | オブジェクトのプロパティ、`Dictionary`、`DataRow` の値を書き込みます。位置を省くと元の範囲に、指定するとそこに挿入したコピーに書き込みます。 |
| `Reserve(rowCount)` | 多数のコピー用の行をまとめて挿入します。`Flush` ごとの挿入よりずっと速くなります。 |
| `Dispose()` | コピー元としてだけ使った範囲と、余った予約行を削除します。 |
| `FromRow`、`ToRow`、`FromColumn`、`ToColumn`、`SheetName`、`TemplateName`、`GetTemplateRange()` | 対象の範囲。 |
| `Analyze()`、`ResolveFormula(…)` | 内部用。ほかの実装との互換性のために公開しています。 |

## 補助クラス

- `ExcelFormat`: `FromDotNet<T>` は [.NET の書式文字列](#net-の書式文字列)を変換します。
- `ExcelFunctions`: `GetColumnIndex("AB")` → 28、`GetColumnName(28)` → `AB`、`IsValidSingleAddress("B3")` → true。
- `SheetExtensions`: 拡張メソッド `GetTemplate` のクラスです。
- `EnumExtensions`: `ToDeleteShiftType()`、`ToInsertShiftType()` は挿入と削除の方向を変換します。

## 制限事項

- `.xls` と `LAMBDA` には対応していません。
- 同じセルに広がる新しい 2 つの数式と、大きさがいつまでも定まらない数式は、Excel に計算を任せます。
- ほかの実装にある `SetFont(Font)` と `AddImage(Bitmap)` は、Windows が必要なためありません。`SetFontFamily`、`SetFontSize`、`SetBold`、`AddImage(stream)` を使ってください。
- 結合セル、テーブル、ピボットテーブル、配列数式を分断する挿入・削除は `NotSupportedException` になり、何も変更しません。
