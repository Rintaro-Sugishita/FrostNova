namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

public class RunningTotalTests
{
    /// <summary>Ranges that share their first row are read once, whatever the order they are asked for.</summary>
    [Fact]
    public void GrowingRanges_AreSummedCorrectly()
    {
        using var x = new ExcelOperator();
        x.Open();
        var s = x.GetSheet(1);
        for (int row = 1; row <= 100; row++)
        {
            // Column A depends on the totals above it, so that lists grow while others are being read.
            if (row <= 20) s.SetValue(row, 1, row); else s.GetRange(row, 1).SetFormula($"SUM(A$1:A{row - 20})/SUM(A$1:A{row - 20})");
            s.GetRange(row, 2).SetFormula($"SUM(A$1:A{row})");
            s.GetRange(101 - row, 3).SetFormula($"SUM(A$1:A{101 - row})+COUNT(A$1:B{101 - row})");
        }
        x.Calculate();
        Assert.Empty(x.UncalculatedCells);
        for (int row = 1; row <= 100; row++)
        {
            double total = row <= 20 ? row * (row + 1) / 2.0 : 210 + row - 20;
            Assert.Equal(total, s.GetValue(row, 2));
            Assert.Equal(total + row * 2, s.GetValue(row, 3));
        }
    }
}
