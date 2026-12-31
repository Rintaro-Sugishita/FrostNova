using System.ComponentModel;
using System.Data;
using System.Drawing;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public sealed class LargeDataTests : IDisposable
{
    private const int Count = 3000; // more than the number from which rows are kept in a compact form

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");

    public void Dispose() => File.Delete(_path);

    public enum Rank { Low, High }

    public sealed class Item
    {
        [DisplayName("番号")] public int No { get; set; }
        public string? Name { get; set; }
        public decimal? Price { get; set; }
        public DateOnly Day { get; set; }
        public DateTime Stamp { get; set; }
        public TimeOnly Start { get; set; }
        public TimeSpan Length { get; set; }
        public bool Done { get; set; }
        public Rank Rank { get; set; }
        public double Ratio { get; set; }
        [Browsable(false)] public string Hidden { get; set; } = "x";
    }

    private static Item Make(int i) => new()
    {
        No = i,
        Name = i % 7 == 0 ? null : i % 5 == 0 ? $" <a & b>\n_x000D_ \u0001 😀 {i} " : $"名前 {i}",
        Price = i % 3 == 0 ? null : i * 1.1m,
        Day = new DateOnly(2026, 1, 1).AddDays(i % 365),
        Stamp = new DateTime(2026, 1, 1, 8, 30, 0).AddMinutes(i),
        Start = new TimeOnly(i % 24, i % 60),
        Length = TimeSpan.FromMinutes(i),
        Done = i % 2 == 0,
        Rank = (Rank)(i % 2),
        Ratio = i / 3.0,
    };

    private static List<Item> Items(int count = Count) => Enumerable.Range(1, count).Select(Make).ToList();

    private void Create(Action<ExcelOperator, Sheet> edit)
    {
        using (var excel = new ExcelOperator())
        {
            excel.Open();
            edit(excel, excel.GetSheet(1));
            excel.SaveAs(_path);
        }
        TemplateFile.AssertValid(_path);
    }

    private static void AssertSame(IEnumerable<Item> expected, IEnumerable<Item> actual)
        => Assert.Equal(expected.Select(Text), actual.Select(Text));

    private static string Text(Item i) => string.Join("|", i.No, i.Name, i.Price?.ToString("0.##"), i.Day, i.Stamp, i.Start, i.Length, i.Done, i.Rank, i.Ratio);

    [Fact]
    public void ObjectsComeBack_FromFile_AndFromSheet()
    {
        Create((x, s) =>
        {
            Assert.Equal($"B3:K{Count + 3}", s.GetRange("B3").SetData(Items()).Address);
            Assert.Single(s.Context.Blocks);
            AssertSame(Items(), s.ReadRows<Item>(3));
            Assert.Single(s.Context.Blocks);
        });
        using var excel = new ExcelOperator(_path);
        var sheet = excel.GetSheet(1);
        AssertSame(Items(), sheet.ReadRows<Item>(3));
        Assert.False(sheet.Context.Part.IsRootElementLoaded);
        // The same again through the elements
        Assert.Equal($"B3:K{Count + 3}", sheet.GetUsedRange(false).Address);
        AssertSame(Items(), sheet.ReadRows<Item>(3));
    }

    [Fact]
    public void LargeData_EqualsOrdinaryCells()
    {
        // Filled bottom up, every row already exists for the next one, so nothing is kept apart.
        static void Fill(Sheet s, bool isLarge)
        {
            s.GetRange("C:C").SetFormat("0.00");
            var rows = Items().Select(i => new object?[] { i.No, i.Name, i.Price, i.Day, i.Stamp, i.Start, i.Length, i.Done, i.Ratio, double.NaN, 1.5f }).ToList();
            if (isLarge)
            {
                var all = new object?[rows.Count, 11];
                for (int r = 0; r < rows.Count; r++) for (int c = 0; c < 11; c++) all[r, c] = rows[r][c];
                s.GetRange(1, 1, rows.Count, 11).Value = all;
            }
            else for (int r = 0; r < rows.Count; r++) for (int c = 0; c < 11; c++) s.SetValue(r + 1, c + 1, rows[r][c]);
        }
        using var excel = new ExcelOperator();
        excel.Open();
        var (large, plain) = (excel.GetSheet(1), excel.AddSheet("plain"));
        large.SetColumnWidth(3, 20);
        plain.SetColumnWidth(3, 20);
        Fill(large, true);
        Fill(plain, false);
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (int r in new[] { 1, 2, 35, 2047, 2048, 2049, Count })
            {
                for (int c = 1; c <= 12; c++)
                {
                    Assert.Equal(plain.GetValue(r, c), large.GetValue(r, c));
                    Assert.Equal(plain.GetRange(r, c).Text, large.GetRange(r, c).Text);
                }
            }
            Assert.Equal(plain.GetUsedRange().Address, large.GetUsedRange().Address);
            // A change turns the rows into ordinary cells.
            large.SetValue(3, 1, 3);
            Assert.Empty(large.Context.Blocks);
        }
        for (int r = 1; r <= Count; r += 97)
            for (int c = 1; c <= 11; c++) Assert.Equal(plain.GetRange(r, c).Style.Format, large.GetRange(r, c).Style.Format);
    }

    [Fact]
    public void Formulas_TablesOfTotals_AndEdits_FollowLargeData()
    {
        Create((x, s) =>
        {
            s.SetValue("A1", "Total");
            s.GetRange("A3").SetData(Enumerable.Range(1, Count).Select(i => new { No = i, Even = i % 2 == 0 ? "yes" : "no", Amount = i * 2 }));
            s.GetRange("B1").SetFormula($"SUM(C4:C{Count + 3})");
            s.GetRange("C1").SetFormula("SUMIFS(C:C,B:B,\"yes\")");
            s.GetRange("D1").SetFormula($"XLOOKUP(2321,A4:A{Count + 3},C4:C{Count + 3})");
            s.GetRange("E1").SetFormula("SUBTOTAL(103,A:A)");
            s.InsertRow(2, 2);
            s.InsertColumn(1);
            x.Calculate();
            Assert.Empty(x.UncalculatedCells);
            Assert.Single(s.Context.Blocks);
            Assert.Equal((double)Count * (Count + 1), s.GetValue("C1"));
            Assert.Equal(Count / 2 * (Count / 2 + 1) * 2d, s.GetValue("D1"));
            Assert.Equal(4642d, s.GetValue("E1"));
            Assert.Equal($"SUM(D6:D{Count + 5})", s.GetRange("C1").Formula);
            Assert.Equal(1d, s.GetValue("B6"));

            var copy = x.CopySheet(s.Name);
            Assert.Single(copy.Context.Blocks);
            copy.SetValue("B6", 100);
            Assert.Equal(1d, s.GetValue("B6"));

            s.DeleteRow(10, 5); // cuts into the rows
            Assert.Empty(s.Context.Blocks);
            Assert.Equal(10d, s.GetValue("B10"));
            copy.SetValue(Count + 10, 2, "end");
        });
        using var excel = new ExcelOperator(_path);
        Assert.Equal((double)Count * (Count + 1) - 2 * (5 + 6 + 7 + 8 + 9), excel.GetSheet(1).GetValue("C1"));
        Assert.Equal(Count + 3, excel.GetSheet(2).ReadRows().Count());
        Assert.Equal("end", excel.GetSheet(2).ReadRows().Last()["B"]);
    }

    [Fact]
    public void SeveralBlocks_AndRowsBetween()
    {
        Create((x, s) =>
        {
            var rows = new object?[Count, 2];
            for (int i = 0; i < Count; i++) (rows[i, 0], rows[i, 1]) = (i, "t" + i);
            s.SetValue(Count + 5, 1, "between");
            s.SetValue(3 * Count, 1, "far");
            s.GetRange(1, 1, Count, 2).Value = rows;
            s.GetRange(Count + 10, 1, 2 * Count + 9, 2).Value = rows;
            Assert.Equal(2, s.Context.Blocks.Count);
            s.SetValue(Count + 6, 3, "x");
            // Into the row that exists, the free ones after it, and past the end of what is there
            s.GetRange(2 * Count + 10, 1, 3 * Count + 9, 2).Value = rows;
        });
        using var excel = new ExcelOperator(_path);
        var all = excel.GetSheet(1).ReadRows().ToList();
        Assert.Equal(all.Select(r => r.Index).Order().Distinct(), all.Select(r => r.Index));
        Assert.Equal(3 * Count + 2, all.Count);
        Assert.Equal("t0", all.Single(r => r.Index == Count + 10)[2]);
        Assert.Equal((double)(Count - 10), all.Single(r => r.Index == 3 * Count)[1]);
        Assert.Equal(new object?[] { null, null, "x" }, all.Single(r => r.Index == Count + 6).ToArray());
    }

    [Fact]
    public void Template_FormatOfFirstRow_IsRepeated()
    {
        using var file = new TemplateFile();
        file.Edit(x =>
        {
            var s = x.AddSheet("Large");
            s.GetRange("A2:C2").DrawBorder(Color.Red);
            s.GetRange("B2").SetFormat("#,##0.0");
            var range = s.GetRange("A1").SetData(Enumerable.Range(1, Count).Select(i => new { A = i, B = i % 2 == 0 ? i : (int?)null, C = new DateOnly(2026, 1, 1) }), repeatFormat: true);
            Assert.Equal($"A1:C{Count + 1}", range.Address);
            Assert.Single(s.Context.Blocks);
        });
        using var excel = new ExcelOperator(file.Path);
        var last = excel.GetSheet("Large").GetRange(Count, 1, Count, 3); // the value in B is blank here
        Assert.Null(last.GetRangeValue()[Count, 2]);
        Assert.Equal((BorderStyle.Thin, "#,##0.0"), (excel.GetSheet("Large").GetRange(Count, 2).Style.TopBorder.Style, excel.GetSheet("Large").GetRange(Count, 2).Style.Format));
        Assert.Equal(new DateTime(2026, 1, 1), excel.GetSheet("Large").GetValue(Count, 3));
    }

    [Fact]
    public void DataReader_AndPivotTable_AndPassword()
    {
        var table = new DataTable();
        table.Columns.Add("Region", typeof(string));
        table.Columns.Add("Amount", typeof(int));
        for (int i = 0; i < Count; i++) table.Rows.Add(i % 2 == 0 ? "East" : "West", i % 10 == 0 ? DBNull.Value : 1);
        using (var excel = new ExcelOperator())
        {
            excel.Open();
            var s = excel.GetSheet(1);
            using var reader = table.CreateDataReader();
            var range = s.GetRange("A1").SetData(reader);
            var pivot = range.CreatePivotTable(excel.AddSheet("P").GetRange("A3"), new PivotOptions { Rows = ["Region"], Values = ["Amount"] });
            s.AutoFit();
            Assert.Single(s.Context.Blocks);
            Assert.Equal(Count * 0.9, excel.GetSheet("P").GetRange(pivot.Range.ToRow, pivot.Range.ToColumn).GetValue<double>());
            excel.SaveAs(_path, "pw");
            excel.SaveAs(_path, "pw"); // saving leaves everything as it was
        }
        using var again = new ExcelOperator();
        again.Open(_path, "pw");
        Assert.Equal(Count * 0.9, again.GetSheet(1).ReadRows(2).Sum(r => r.GetValue<int>("B")));
    }

    [Fact]
    public void ReadRows_OfTemplate_IsTheSameWithAndWithoutElements()
    {
        using var file = new TemplateFile();
        using var direct = new ExcelOperator(file.Path);
        using var loaded = new ExcelOperator(file.Path);
        foreach (var name in direct.GetSheetNames())
        {
            loaded.GetSheet(name).GetUsedRange();
            static IEnumerable<string> Rows(Sheet s) => s.ReadRows().Select(r => r.Index + ":" + string.Join("|", r.ToArray()));
            Assert.Equal(Rows(loaded.GetSheet(name)), Rows(direct.GetSheet(name)));
            foreach (var row in direct.GetSheet(name).ReadRows())
                for (int c = 1; c <= row.ColumnCount + 1; c++) Assert.Equal(loaded.GetSheet(name).GetValue(row.Index, c), row[c]);
        }
    }

    [Fact]
    public void ReadRows_ReportsWhatDoesNotFit()
    {
        Create((x, s) => s.GetRange("A1:B3").Value = new object?[,] { { " name ", "PRICE" }, { "a", 1 }, { "b", "abc" } });
        using var excel = new ExcelOperator(_path);
        var sheet = excel.GetSheet(1);
        Assert.Equal(1m, sheet.ReadRows<Item>().First().Price);
        Assert.Contains("Sheet1!B3", Assert.Throws<FormatException>(() => sheet.ReadRows<Item>().ToList()).Message);
        Assert.Throws<InvalidOperationException>(() => sheet.ReadRows<Item>(2).ToList());
        Assert.Throws<ArgumentOutOfRangeException>(() => sheet.ReadRows(0));
    }

    [Fact]
    public void TooManyRows_AndTooLongText_AreRefused()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        Assert.Throws<InvalidOperationException>(() => sheet.GetRange("A1048570").SetData(Items(10)));
        Assert.Throws<ArgumentException>(() => sheet.GetRange("A1").SetData([new { A = new string('x', 32768) }]));
        sheet.GetRange("A1").SetData(Items(Count));
        Assert.Throws<InvalidOperationException>(() => sheet.InsertRow(1, ExcelOperator.MAX_ROW_COUNT - Count));
    }
}
