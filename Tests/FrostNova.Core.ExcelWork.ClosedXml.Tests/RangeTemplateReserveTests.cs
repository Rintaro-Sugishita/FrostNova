using FrostNova.Core.ExcelWork;
using FrostNova.Core.ExcelWork.TemplateFramework;

namespace FrostNova.Core.ExcelWork.ClosedXml.Tests;

/// <summary>
/// Tests for <see cref="RangeTemplate.Reserve(int)"/> — the bulk row reservation that lets a
/// row-wise flush skip its per-row insert. The point of the feature is speed, so these tests
/// pin down that the RESULT is identical to flushing without a reservation.
/// </summary>
public class RangeTemplateReserveTests
{
    private sealed record Row(string Name, int Qty);

    /// <summary>
    /// Sheet shaped like a typical export template: a header block, a column-header row, and a
    /// single template row carrying {{key}} placeholders. Optionally some content below it.
    /// </summary>
    private static ExcelOperator NewBook(bool contentBelowTemplate = false)
    {
        var xls = new ExcelOperator();
        xls.Open();
        var sheet = xls.GetSheet(1);
        sheet.Name = "data";
        sheet.SetValue(1, 1, "title");
        sheet.SetValue(3, 1, "Name");
        sheet.SetValue(3, 2, "Qty");
        sheet.SetValue(4, 1, "{{Name}}");
        sheet.SetValue(4, 2, "{{Qty}}");
        if (contentBelowTemplate)
        {
            sheet.SetValue(6, 1, "footer");
        }
        return xls;
    }

    private static List<(string a, string b)> ReadRows(Sheet sheet, int fromRow, int count)
    {
        var rows = new List<(string, string)>();
        for (int i = 0; i < count; i++)
        {
            rows.Add((sheet.GetValue(fromRow + i, 1)?.ToString() ?? "",
                      sheet.GetValue(fromRow + i, 2)?.ToString() ?? ""));
        }
        return rows;
    }

    private static List<(string a, string b)> Flush(int reserveRows, Row[] data, bool contentBelowTemplate = false)
    {
        using var xls = NewBook(contentBelowTemplate);
        var sheet = xls.GetSheet("data");
        using (var t = sheet.GetTemplate(4, "A", 4, "B", InsertShiftType.EntireRow, reserveRows))
        {
            for (int i = 0; i < data.Length; i++)
            {
                t.Flush(data[i], t.FromRow + i + 1);
            }
        }
        return ReadRows(sheet, 4, data.Length);
    }

    private static readonly Row[] Data =
    [
        new("alpha", 1),
        new("bravo", 2),
        new("charlie", 3),
    ];

    /// <summary>Reserving exactly the number of flushed rows produces the same sheet as not reserving.</summary>
    [Fact]
    public void Reserve_ProducesSameRowsAsNoReserve()
    {
        var withoutReserve = Flush(0, Data);
        var withReserve = Flush(Data.Length, Data);

        Assert.Equal(new[] { ("alpha", "1"), ("bravo", "2"), ("charlie", "3") }, withoutReserve);
        Assert.Equal(withoutReserve, withReserve);
    }

    /// <summary>The same holds when the template is not the last thing on the sheet (rows must shift).</summary>
    [Fact]
    public void Reserve_ProducesSameRowsAsNoReserve_WhenContentIsBelowTheTemplate()
    {
        var withoutReserve = Flush(0, Data, contentBelowTemplate: true);
        var withReserve = Flush(Data.Length, Data, contentBelowTemplate: true);

        Assert.Equal(new[] { ("alpha", "1"), ("bravo", "2"), ("charlie", "3") }, withReserve);
        Assert.Equal(withoutReserve, withReserve);
    }

    /// <summary>Content below the template is pushed down, not overwritten.</summary>
    [Fact]
    public void Reserve_KeepsContentBelowTheTemplate()
    {
        using var xls = NewBook(contentBelowTemplate: true);
        var sheet = xls.GetSheet("data");
        using (var t = sheet.GetTemplate(4, "A", 4, "B", InsertShiftType.EntireRow, Data.Length))
        {
            for (int i = 0; i < Data.Length; i++) t.Flush(Data[i], t.FromRow + i + 1);
        }

        // The footer started at row 6 (one row below the template row); three data rows were added,
        // and the template row itself is removed on Dispose, so it ends up two rows lower.
        var footerRow = -1;
        for (int r = 1; r <= 20; r++)
        {
            if ((sheet.GetValue(r, 1)?.ToString() ?? "") == "footer") { footerRow = r; break; }
        }
        Assert.Equal(8, footerRow);
    }

    /// <summary>
    /// An over-estimated reservation must not leave blank rows behind: the sheet has to end up
    /// exactly as it would without a reservation (same data rows, footer at the same row).
    /// </summary>
    [Fact]
    public void Reserve_MoreThanFlushed_LeavesNoBlankRows()
    {
        static (List<(string, string)> rows, int footerRow) Run(int reserve)
        {
            using var xls = NewBook(contentBelowTemplate: true);
            var sheet = xls.GetSheet("data");
            using (var t = sheet.GetTemplate(4, "A", 4, "B", InsertShiftType.EntireRow, reserve))
            {
                for (int i = 0; i < Data.Length; i++) t.Flush(Data[i], t.FromRow + i + 1);
            }
            int footer = -1;
            for (int r = 1; r <= 30; r++)
            {
                if ((sheet.GetValue(r, 1)?.ToString() ?? "") == "footer") { footer = r; break; }
            }
            return (ReadRows(sheet, 4, Data.Length), footer);
        }

        var baseline = Run(0);
        var over = Run(10);

        Assert.Equal(new[] { ("alpha", "1"), ("bravo", "2"), ("charlie", "3") }, over.rows);
        Assert.Equal(baseline.rows, over.rows);
        Assert.Equal(baseline.footerRow, over.footerRow);   // no blank rows left over
    }

    /// <summary>Reserving nothing (the default) keeps the previous behaviour exactly.</summary>
    [Fact]
    public void Reserve_Zero_IsANoOp()
    {
        Assert.Equal(Flush(0, Data), Flush(-1, Data));
    }
}
