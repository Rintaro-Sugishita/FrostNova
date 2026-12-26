using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>
/// Compares with results that Excel itself calculated: the lists in Assets hold formulas and what Excel 2021
/// (Japanese) made of them, over the cells written by <see cref="Fill"/>.
/// </summary>
public class ExcelResultTests
{
    [Theory]
    [InlineData("excel-results.tsv", false)]
    [InlineData("excel-array-results.tsv", true)] // each entered as an array formula in one cell
    public void Results_EqualExcel(string file, bool asArray)
    {
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Assets", file)).Select(l => l.Split('\t')).ToList();
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet(1);
        Fill(sheet);
        for (int i = 0; i < expected.Count; i++) sheet.GetRange(i + 1, 10).SetFormula(expected[i][0]);
        foreach (var cell in sheet.WorksheetPart.Worksheet!.Descendants<Cell>().Where(c => c.CellFormula != null))
        {
            // The results are those of formulas confined to their cells.
            cell.CellMetaIndex = null;
            cell.CellFormula!.FormulaType = asArray ? CellFormulaValues.Array : null;
            cell.CellFormula.Reference = asArray ? cell.CellReference!.Value : null;
        }
        excel.Calculate();

        Assert.Empty(excel.UncalculatedCells);
        var cells = sheet.WorksheetPart.Worksheet!.Descendants<Cell>().ToDictionary(c => c.CellReference!.Value!);
        var wrong = new List<string>();
        for (int i = 0; i < expected.Count; i++)
        {
            var cell = cells["J" + (i + 1)];
            string type = cell.DataType?.InnerText ?? "n", text = Regex.Replace(cell.CellValue?.Text ?? "", "_x([0-9A-F]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            var actual = $"{type} {Regex.Replace(text, @"[\x00-\x1f]", m => $"<{(int)m.Value[0]}>")}";
            if (actual != expected[i][1] && !(type == "n" && expected[i][1].StartsWith("n ") && Near(Parse(text), Parse(expected[i][1][2..])))) wrong.Add($"{expected[i][0]}: {actual} instead of {expected[i][1]}");
        }
        Assert.Empty(wrong);

        static double Parse(string s) => double.Parse(s, CultureInfo.InvariantCulture);
        // The last digits of long calculations differ.
        static bool Near(double a, double b) => a == b || Math.Abs(a - b) <= 1e-11 * Math.Max(Math.Abs(a), Math.Abs(b));
    }

    private static void Fill(Sheet s)
    {
        Block(1, 1,
        [
            [1, 10.5, "apple", "5", new DateTime(2026, 12, 24)], [2, 20.5, "banana", true, new DateTime(2026, 12, 24, 13, 45, 30)],
            [3, 30.5, "cherry"], [4, 40.5, "apple", -3], [6, 60.5, "りんご", "abc"],
        ]);
        string[] texts = ["5.0", " 5", "5%", "1,000", "1E2", "５", "2026/12/24", "¥5", "TRUE", "0", "", "5 ", "+5", "-5", "\u00a0a\u00a0", "\ta\t", "\na\n", "1-2", "1001-1", "(5)", "1.2.3", "24-Dec-2026", "注意1:確認", "03-1234", "10:30", "令和8年12月24日"];
        for (int i = 0; i < texts.Length; i++) s.SetValue(i + 1, 7, texts[i]);
        s.SetValue(27, 7, new TimeOnly(8, 30));
        s.SetValue(28, 7, new TimeOnly(9, 0));
        s.SetValue(29, 7, new TimeSpan(30, 0, 0));
        Block(1, 8, [[0.1], [0.2], [-0.3]]);
        // A database and its criteria.
        Block(1, 12,
        [
            ["品名", "区分", "数量", "単価"], ["りんご", "果物", 10, 120], ["みかん", "果物", 25, 40], ["りんごジュース", "飲料", 5, 200],
            ["お茶", "飲料", null, 150], ["apple", "果物", 3, "n/a"], ["りんご", "果物", 7, 130],
        ]);
        Block(1, 17, [["品名", "数量", "数量"], ["りんご", ">5"], ["みかん", null, "<30"], [], ["区分"], ["=飲料"], [], ["品名"], ["お茶"]]);
        s.GetRange("F1").SetFormula("1/0");
        s.GetRange("F2").SetFormula("NA()");
        s.GetRange("F3").SetFormula("\"\"");

        void Block(int row, int column, object?[][] values)
        {
            for (int r = 0; r < values.Length; r++)
                for (int c = 0; c < values[r].Length; c++)
                    if (values[r][c] is { } value) s.SetValue(row + r, column + c, value);
        }
    }
}
