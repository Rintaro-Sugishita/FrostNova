using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests
{
    /// <summary>
    /// Compares with an installed LibreOffice, and is skipped where there is none. The variable SOFFICE names its
    /// program when it is not in a usual place.
    /// </summary>
    public sealed class LibreOfficeTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("frostnova-lo-").FullName;

        public void Dispose() => Directory.Delete(_folder, true);

        private static readonly string? Program = new[]
        {
            Environment.GetEnvironmentVariable("SOFFICE"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.com"),
            "/usr/bin/soffice", "/usr/local/bin/soffice", "/Applications/LibreOffice.app/Contents/MacOS/soffice",
        }.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));

        /// <summary>Converts with settings of its own, which calculate every formula again, whatever the user's settings are.</summary>
        private void Convert(string file, string format)
        {
            var settings = Directory.CreateDirectory(Path.Combine(_folder, "profile", "user")).FullName;
            File.WriteAllText(Path.Combine(settings, "registrymodifications.xcu"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <oor:items xmlns:oor="http://openoffice.org/2001/registry" xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                <item oor:path="/org.openoffice.Office.Calc/Formula/Load"><prop oor:name="OOXMLRecalcMode" oor:op="fuse"><value>0</value></prop></item>
                </oor:items>
                """);
            var start = new ProcessStartInfo(Program!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-env:UserInstallation=" + new Uri(Path.Combine(_folder, "profile")).AbsoluteUri, "--headless", "--convert-to", format, "--outdir", _folder, file }) start.ArgumentList.Add(a);
            using var process = Process.Start(start)!;
            if (process.WaitForExit(90_000)) return;
            process.Kill(true);
            Assert.Fail("LibreOffice did not finish.");
        }

        [Fact]
        public void SpilledResults_AreThoseOfLibreOffice()
        {
            Assert.SkipWhen(Program == null, "LibreOffice is not installed.");
            // Left out: UNIQUE without a result (#CALC! in Excel) and TEXTBEFORE of several texts, where LibreOffice differs from Excel.
            string[] formulas =
            [
                "FILTER(#A1:C5,#C1:C5>90)", "FILTER(#A1:C5,(#C1:C5>90)*(#B1:B5=\"Fruit\"))", "FILTER(#A1:A5,#C1:C5>999,\"none\")", "SORT(#A1:C5,3,-1)", "SORT(UNIQUE(#B1:B5))",
                "SORTBY(#A1:A5,#B1:B5,1,#C1:C5,-1)", "SEQUENCE(3,4,10,-2)", "VSTACK(#A1:B2,#A4:C5)", "HSTACK(#A1:A5,#C1:C3)", "TOCOL(#A1:C2)", "TOROW(#A1:C2,0,TRUE)",
                "WRAPROWS(#A1:A5,2)", "WRAPCOLS(#A1:A5,2,\"-\")", "CHOOSECOLS(#A1:C5,3,1)", "CHOOSEROWS(#A1:C5,-1,1)", "TAKE(#A1:C5,-2,-1)", "DROP(#A1:C5,1,-1)", "EXPAND(#A1:B2,3,3,\"x\")",
                "TEXTSPLIT(\"a,b;c\",\",\",\";\",FALSE,0,\"?\")", "#C1:C5*{1,10}", "#A1:A3&\"-\"&#B1:B3", "XLOOKUP(\"Pear\",#A1:A5,#B1:C5)", "XLOOKUP(#A1:A3,#A1:A5,#C1:C5)", "VLOOKUP(#A1:A3,#A1:C5,3,FALSE)",
                "INDEX(#A1:C5,2,0)", "TRANSPOSE(#A1:C2)", "FREQUENCY(#C1:C5,{80,100})", "LET(x,#C1:C5,FILTER(x,x>70))", "SUMIF(#B1:B5,UNIQUE(#B1:B5),#C1:C5)", "MMULT({1,2;3,4},{5,6;7,8})", "MUNIT(3)",
                "ROUND(#C1:C5/7,{0,2})", "LARGE(#C1:C5,SEQUENCE(3))", "SUM(FILTER(#C1:C5,#B1:B5=\"Veg\"))", "TREND(#C1:C5)",
            ];
            using var x = new ExcelOperator();
            x.Open();
            var data = x.GetSheet(1);
            data.Name = "Data";
            data.GetRange("A1:C5").Value = new object[,] { { "Apple", "Fruit", 120 }, { "Leek", "Veg", 80 }, { "Pear", "Fruit", 150 }, { "Kale", "Veg", 95 }, { "Plum", "Fruit", 60 } };
            for (int i = 0; i < formulas.Length; i++) x.AddSheet($"T{i}").GetRange("A1").SetDynamicFormula(formulas[i].Replace("#", "Data!"));
            x.Calculate();
            Assert.Empty(x.UncalculatedCells);
            var file = Path.Combine(_folder, "book.xlsx");
            x.SaveAs(file);

            Convert(file, "csv:Text - txt - csv (StarCalc):9,,76,1,,0,false,true,false,false,false,-1");
            for (int i = 0; i < formulas.Length; i++)
            {
                var area = x.GetSheet($"T{i}").GetRange("A1").SpillRange!;
                var ours = string.Join('\n', Enumerable.Range(1, area.RowCount).Select(r => string.Join('\t', Enumerable.Range(1, area.ColumnCount).Select(c => x.GetSheet($"T{i}").GetRange(r, c).Text))));
                var theirs = File.ReadAllText(Path.Combine(_folder, $"book-T{i}.csv"), Encoding.UTF8).TrimStart('\uFEFF').Replace("\r", "").TrimEnd('\n');
                Assert.Equal((formulas[i], theirs), (formulas[i], ours));
            }
        }

        [Fact]
        public void NewWorkbook_HasTheSamePages()
        {
            Assert.SkipWhen(Program == null, "LibreOffice is not installed.");
            using var x = new ExcelOperator();
            x.Open();
            var s = x.GetSheet(1);
            for (int r = 1; r <= 300; r++) s.GetRange(r, 1).Value = r % 3 == 0 ? $"{r}\nb\nc" : $"{r}";
            for (int r = 3; r <= 300; r += 3) s.GetRange(r, 1).SetWrapText(true);
            s.PageSetup.TitleRows = "1:2";
            var file = Path.Combine(_folder, "book.xlsx");
            x.SaveAs(file);
            int ours = x.SavePdf(Path.Combine(_folder, "ours.pdf"), new PrintOptions { Layout = PrintLayout.LibreOffice }).PageCount;

            Convert(file, "pdf");
            var pdf = Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(_folder, "book.pdf")));
            Assert.Equal(Regex.Count(pdf, @"/Type\s*/Page\b"), ours);
            // The font of the workbook, and not one that LibreOffice puts in when the file names none.
            Assert.DoesNotContain("LiberationSans", pdf);
        }
    }
}
