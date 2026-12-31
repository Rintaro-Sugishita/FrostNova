using System.IO.Compression;
using System.Xml.Linq;

namespace FrostNova.Core.ExcelWork.OpenXml.Tests;

/// <summary>Form controls. The states, groups and links asserted here were also read by Excel from files made this way.</summary>
public sealed class FormControlTests : IDisposable
{
    private readonly TemplateFile _file = new();

    public void Dispose() => _file.Dispose();

    private ExcelOperator Reopen() => new(_file.Path);

    private List<XElement> LegacyShapes(string part = "")
    {
        using var zip = ZipFile.OpenRead(_file.Path);
        return zip.Entries.Where(e => e.FullName.EndsWith(".vml", StringComparison.Ordinal) && e.FullName.Contains(part)).SelectMany(e =>
        {
            using var stream = e.Open();
            return XDocument.Load(stream).Root!.Elements().Where(x => x.Name.LocalName == "shape").ToList();
        }).ToList();
    }

    private static string? Legacy(XElement shape, string name) => shape.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

    [Fact]
    public void AllKinds_AreStored()
    {
        _file.EditReport(sheet =>
        {
            for (int i = 1; i <= 5; i++) sheet.SetValue(i, 30, $"Item {i}");
            var button = sheet.AddFormControl(FormControlType.Button, "Run <A&B>\nnow", sheet.GetRange("P2:Q3"));
            Assert.False(button.IsPrinted);
            (button.Macro, button.IsPrinted) = ("DoIt", true);
            button.SetFont("Arial", 12, bold: true);
            var box = sheet.AddFormControl(FormControlType.CheckBox, "Agree", sheet.GetRange("P5:Q5"));
            box.IsChecked = true;
            box.LinkedCell = "Z1";
            sheet.AddFormControl(FormControlType.Label, "A label", sheet.GetRange("P6:Q6")).Name = "My label";
            var drop = sheet.AddFormControl(FormControlType.DropDown, cells: sheet.GetRange("P7:Q7"));
            (drop.ListRange, drop.SelectedIndex, drop.LinkedCell, drop.DropDownLines) = ("=$AD$1:$AD$5", 2, "Z2", 4);
            var list = sheet.AddFormControl(FormControlType.ListBox, cells: sheet.GetRange("P8:Q12"));
            list.SetItems("red", "green", "blue");
            list.Selection = ListSelection.Multiple;
            list.SelectedIndices = [2, 0];
            var bar = sheet.AddFormControl(FormControlType.ScrollBar, cells: sheet.GetRange("P13:Q13"));
            (bar.IsHorizontal, bar.Maximum, bar.Minimum, bar.Value, bar.PageStep, bar.Step) = (true, 500, 10, 60, 50, 5);
            var spinner = sheet.AddFormControl(FormControlType.Spinner, cells: sheet.GetRange("P14:P16"));
            (spinner.Maximum, spinner.LinkedCell, spinner.Value, spinner.IsLocked) = (9, "$Z$3", 4, false);
            spinner.Placement = DrawingPlacement.FreeFloating;
        });
        using var excel = Reopen();
        var sheet = excel.GetSheet("Report");
        var all = sheet.GetFormControls();
        Assert.Equal([FormControlType.Button, FormControlType.CheckBox, FormControlType.Label, FormControlType.DropDown, FormControlType.ListBox, FormControlType.ScrollBar, FormControlType.Spinner], all.Select(c => c.Type));
        Assert.Equal(("Run <A&B>\nnow", "DoIt", true), (all[0].Text, all[0].Macro, all[0].IsPrinted));
        Assert.Equal((true, "Z1"), (all[1].IsChecked, all[1].LinkedCell));
        Assert.Equal(true, sheet.GetValue("Z1"));
        Assert.Equal("A label", sheet.GetFormControl("My label").Text);
        Assert.Equal((2, "Item 3", 4, 5), (all[3].SelectedIndex, all[3].SelectedItem, all[3].DropDownLines, all[3].Items.Count));
        Assert.Equal(3.0, sheet.GetValue("Z2"));
        Assert.Equal(["red", "green", "blue"], all[4].Items);
        Assert.Equal([0, 2], all[4].SelectedIndices);
        Assert.Equal((true, 10, 500, 60, 50, 5), (all[5].IsHorizontal, all[5].Minimum, all[5].Maximum, all[5].Value, all[5].PageStep, all[5].Step));
        Assert.Equal((4, false, DrawingPlacement.FreeFloating), (all[6].Value, all[6].IsLocked, all[6].Placement));
        Assert.Equal((15, 4), (all[1].ColumnIndex, all[1].RowIndex));
        // They are no shapes, although a hidden one stands for each.
        Assert.DoesNotContain(sheet.GetShapes(), s => s.Name == "My label");

        var shapes = LegacyShapes().Where(s => (string?)s.Attribute("type") == "#_x0000_t201").ToList();
        Assert.Equal(["Button", "Checkbox", "Label", "Drop", "List", "Scroll", "Spin"], shapes.Select(s => (string)s.Descendants().First(e => e.Name.LocalName == "ClientData").Attribute("ObjectType")!));
        Assert.Equal(("1", "Z1", "DoIt", "1, 3"), (Legacy(shapes[1], "Checked"), Legacy(shapes[1], "FmlaLink"), Legacy(shapes[0], "FmlaMacro"), Legacy(shapes[4], "MultiSel")));
    }

    [Fact]
    public void State_IsThatOfTheLinkedCell()
    {
        _file.EditReport(sheet =>
        {
            var box = sheet.AddFormControl(FormControlType.CheckBox);
            box.IsChecked = true;
            // Linking writes the state to the cell, which is in charge from then on.
            box.LinkedCell = "Z1";
            Assert.Equal(true, sheet.GetValue("Z1"));
            sheet.SetValue("Z1", false);
            Assert.False(box.IsChecked);
            box.State = CheckState.Mixed;
            Assert.Equal("#N/A", sheet.GetRange("Z1").Text);
            Assert.Equal(CheckState.Mixed, box.State);
            sheet.SetValue("Z1", null);
            Assert.Equal(CheckState.Unchecked, box.State);
            sheet.GetRange("Z1").Formula = "1+1=2";

            var bar = sheet.AddFormControl(FormControlType.ScrollBar);
            bar.LinkedCell = "Z2";
            sheet.SetValue("Z2", 1000);
            Assert.Equal(100, bar.Value);
            var drop = sheet.AddFormControl(FormControlType.DropDown);
            drop.SetItems("a", "b");
            drop.LinkedCell = "Z3";
            sheet.SetValue("Z3", 9);
            Assert.Equal("b", drop.SelectedItem);
            sheet.SetValue("Z3", -1);
            Assert.Null(drop.SelectedItem);
        });
        using var excel = Reopen();
        Assert.True(excel.GetSheet("Report").GetFormControls()[0].IsChecked);
        // The result of the formula is also in the older description.
        Assert.Contains(LegacyShapes(), s => Legacy(s, "FmlaLink") == "Z1" && Legacy(s, "Checked") == "1");
    }

    [Fact]
    public void OptionButtons_BelongTogetherInTheirBox()
    {
        _file.EditReport(sheet =>
        {
            FormControl Option(string cells) => sheet.AddFormControl(FormControlType.OptionButton, cells, sheet.GetRange(cells));
            sheet.AddFormControl(FormControlType.GroupBox, "Outer", sheet.GetRange("P2:S12"));
            sheet.AddFormControl(FormControlType.GroupBox, "Inner", sheet.GetRange("P7:R9"));
            FormControl free = Option("U2"), first = Option("P3"), beyond = Option("S5:T5"), inner = Option("Q8"), second = Option("P4");
            second.LinkedCell = "Z1";
            Assert.Equal("Z1", first.LinkedCell);
            Assert.Null(inner.LinkedCell);
            Assert.Null(free.LinkedCell);
            first.IsChecked = true;
            free.IsChecked = true;
            inner.IsChecked = true;
            Assert.Equal(1.0, sheet.GetValue("Z1"));
            second.IsChecked = true;
            Assert.Equal(2.0, sheet.GetValue("Z1"));
            Assert.Equal((false, true, true, true, false), (first.IsChecked, second.IsChecked, free.IsChecked, inner.IsChecked, beyond.IsChecked));
            // One that reaches out of the box belongs to those outside.
            beyond.IsChecked = true;
            Assert.False(free.IsChecked);
            first.IsChecked = false;
            Assert.True(second.IsChecked);
            Assert.Throws<ArgumentOutOfRangeException>(() => first.State = CheckState.Mixed);
        });
        using var excel = Reopen();
        var checks = excel.GetSheet("Report").GetFormControls().Where(c => c.IsChecked).Select(c => c.Text);
        Assert.Equal(["S5:T5", "Q8", "P4"], checks);
        Assert.Equal(3, LegacyShapes().Count(s => Legacy(s, "FirstButton") != null));
    }

    [Fact]
    public void Controls_FollowTheirCells()
    {
        _file.EditReport(sheet =>
        {
            var box = sheet.AddFormControl(FormControlType.CheckBox, "x", sheet.GetRange("P20:Q20"));
            box.LinkedCell = "$Z$20";
            var drop = sheet.AddFormControl(FormControlType.DropDown, cells: sheet.GetRange("P21:Q21"));
            drop.ListRange = "$Y$20:$Y$25";
            var size = box.GetSize();
            sheet.InsertRow(18, 3);
            sheet.InsertRow(25);
            sheet.SetColumnWidth(16, 30);
            Assert.Equal((22, "$Z$23", "$Y$23:$Y$29", size), (box.RowIndex, box.LinkedCell, drop.ListRange, box.GetSize()));
            box.IsChecked = true;
            Assert.Equal(true, sheet.GetValue("Z23"));
        });
        using var excel = Reopen();
        var saved = excel.GetSheet("Report").GetFormControls()[0];
        Assert.Equal((22, true), (saved.RowIndex, saved.IsChecked));
        // The entry in the sheet and the older description say the same.
        var xml = excel.GetSheet("Report").WorksheetPart.Worksheet!.OuterXml;
        Assert.Matches("<x?:?from><xdr:col>15</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>22</xdr:row>", xml);
        Assert.StartsWith("15, 0, 22, 0, ", Legacy(LegacyShapes().First(s => Legacy(s, "FmlaLink") == "$Z$23"), "Anchor"));
    }

    [Fact]
    public void CopiedSheets_HaveControlsOfTheirOwn()
    {
        _file.Edit(excel =>
        {
            var sheet = excel.GetSheet("Report");
            var box = sheet.AddFormControl(FormControlType.CheckBox, "x", sheet.GetRange("P20:Q20"));
            box.LinkedCell = "Z20";
            var copy = excel.CopySheet("Report");
            copy.GetFormControls()[0].IsChecked = true;
            Assert.False(box.IsChecked);
            using var other = new ExcelOperator();
            other.Open();
            other.GetSheet("Sheet1").AddFormControl(FormControlType.CheckBox, "foreign");
            excel.AddSheet(other.GetSheet("Sheet1"));
        });
        // Excel mixes up controls with the same number, even on different sheets.
        var numbers = LegacyShapes().Where(s => (string?)s.Attribute("type") == "#_x0000_t201").Select(s => (string)s.Attribute("id")!).ToList();
        Assert.Equal(3, numbers.Distinct().Count());
        Assert.Equal(3, numbers.Count);
        using var excel = Reopen();
        var all = excel.Document.WorkbookPart!.Workbook!.Sheets!.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>().SelectMany(s => excel.GetSheet(s.Name!.Value!).GetFormControls()).ToList();
        Assert.Equal([("x", false), ("x", true), ("foreign", false)], all.Select(c => (c.Text, c.IsChecked)).OrderBy(c => c.Text == "foreign").ThenBy(c => c.IsChecked));
    }

    [Fact]
    public void Template_RepeatsControls()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet("Sheet1");
        var box = sheet.AddFormControl(FormControlType.CheckBox, "{{Name}} done", sheet.GetRange("C1:D1"));
        box.LinkedCell = "$B$1";
        var below = sheet.AddFormControl(FormControlType.Spinner, cells: sheet.GetRange("C2:C4"));
        below.LinkedCell = "B2";
        sheet.SetValue("A1", "{{#Items}}{{Name}}");
        sheet.SetValue("B1", "{{Done}}{{/Items}}");
        sheet.SetValue("B2", 7);
        sheet.Fill(new { Items = new[] { new { Name = "a", Done = true }, new { Name = "b", Done = false }, new { Name = "c", Done = true } } });
        excel.SaveAs(_file.Path);

        using var again = Reopen();
        var controls = again.GetSheet("Sheet1").GetFormControls().OrderBy(c => c.RowIndex).ToList();
        Assert.Equal([("a done", true, "$B$1", 0), ("b done", false, "$B$2", 1), ("c done", true, "$B$3", 2), ("", false, "B4", 3)], controls.Select(c => (c.Text, c.IsChecked, c.LinkedCell!, c.RowIndex)));
        Assert.Equal(7, controls[3].Value);
        Assert.Equal(4, LegacyShapes().Select(s => (string)s.Attribute("id")!).Distinct().Count());
    }

    [Fact]
    public void Template_WithoutItems_DropsTheControl()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet("Sheet1");
        sheet.AddFormControl(FormControlType.CheckBox, "x", sheet.GetRange("C1:D1"));
        sheet.SetValue("A1", "{{#Items}}{{Name}}");
        sheet.SetValue("B1", "{{/Items}}");
        sheet.Fill(new { Items = Array.Empty<object>() });
        Assert.Empty(sheet.GetFormControls());
        excel.SaveAs(_file.Path);
        Assert.Empty(LegacyShapes());
    }

    [Fact]
    public void Delete_LeavesNothingBehind()
    {
        _file.EditReport(sheet =>
        {
            var keep = sheet.AddFormControl(FormControlType.CheckBox, "keep");
            var gone = sheet.AddFormControl(FormControlType.CheckBox, "gone");
            gone.LinkedCell = "Z1";
            sheet.GetRange("P3").SetComment("a note", "me");
            gone.Delete();
            Assert.Equal(["keep"], sheet.GetFormControls().Select(c => c.Text));
        });
        _file.EditReport(sheet =>
        {
            Assert.Equal(false, sheet.GetValue("Z1"));
            sheet.GetFormControls().Single().Delete();
        });
        using var excel = Reopen();
        var sheet = excel.GetSheet("Report");
        Assert.Empty(sheet.WorksheetPart.ControlPropertiesParts);
        Assert.DoesNotContain("<controls", sheet.WorksheetPart.Worksheet!.OuterXml.Replace("x:", ""));
        Assert.Equal("a note", sheet.GetRange("P3").Comment!.Text);
    }

    [Fact]
    public void ElementsAddedLater_KeepTheOrderOfTheFormat()
    {
        _file.Edit(excel =>
        {
            var sheet = excel.AddSheet("Later");
            var box = sheet.AddFormControl(FormControlType.CheckBox, "x", sheet.GetRange("E5:F5"));
            sheet.SetValue("A1", "Head");
            sheet.SetValue("A2", 1);
            sheet.GetRange("A1:A2").CreateTable("Later1");
            sheet.GetRange("A2").AddSignatureLine();
            sheet.PageSetup.Header.Left = "x";
            sheet.GetRange("A2").SetHyperlink("https://example.com/");
            sheet.AddShape(ShapeStyle.Ellipse);
            sheet.AddFormControl(FormControlType.CheckBox, "y", sheet.GetRange("E6:F6")).LinkedCell = "C1";
        });
        using var excel = Reopen();
        var names = excel.GetSheet("Later").WorksheetPart.Worksheet!.ChildElements.Select(e => e.LocalName).ToList();
        Assert.Equal(["drawing", "legacyDrawing", "AlternateContent", "tableParts"], names.SkipWhile(n => n != "drawing"));
        Assert.Single(excel.GetSheet("Later").GetShapes());
    }

    [Fact]
    public void NotesAddedLater_DoNotTakeTheNumberOfAControl()
    {
        _file.EditReport(sheet =>
        {
            sheet.AddFormControl(FormControlType.CheckBox, "x");
            sheet.GetRange("P3").SetComment("a note", "me");
            sheet.AddFormControl(FormControlType.CheckBox, "y");
        });
        var ids = LegacyShapes().Select(s => (string)s.Attribute("id")!).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        using var excel = Reopen();
        Assert.Equal(["x", "y"], excel.GetSheet("Report").GetFormControls().Select(c => c.Text));
    }

    [Fact]
    public void ManyControls_GetAnotherBlockOfNumbers()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var second = excel.AddSheet("Second");
        second.AddFormControl(FormControlType.CheckBox, "other");
        var sheet = excel.GetSheet("Sheet1");
        for (int i = 1; i <= 1030; i++) sheet.AddFormControl(FormControlType.CheckBox, $"n{i}").RowIndex = i;
        excel.SaveAs(_file.Path);
        var ids = LegacyShapes().Select(s => (string)s.Attribute("id")!).ToList();
        Assert.Equal((1031, 1031), (ids.Count, ids.Distinct().Count()));
        using var again = Reopen();
        Assert.Equal(1030, again.GetSheet("Sheet1").GetFormControls().Select(c => c.Text).Distinct().Count());
    }

    [Fact]
    public void Print_ShowsControls()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet("Sheet1");
        var button = sheet.AddFormControl(FormControlType.Button, "Run");
        Assert.Throws<InvalidOperationException>(() => sheet.AddFormControl(FormControlType.Spinner).Text = "x");
        sheet.GetFormControls()[1].Delete();
        string Svg()
        {
            using var stream = new MemoryStream();
            button.SaveImage(stream, new ImageOptions { Format = ImageFileFormat.Svg });
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
        Assert.Contains("<path", Svg());
        using var empty = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => excel.SavePdf(empty));
        button.IsPrinted = true;
        using var pdf = new MemoryStream();
        Assert.Equal(1, excel.SavePdf(pdf).PageCount);
    }

    [Fact]
    public void WrongUse_IsRefused()
    {
        using var excel = new ExcelOperator();
        excel.Open();
        var sheet = excel.GetSheet("Sheet1");
        Assert.Throws<ArgumentException>(() => sheet.AddFormControl(FormControlType.DropDown, "text"));
        Assert.Empty(sheet.GetFormControls());
        var drop = sheet.AddFormControl(FormControlType.DropDown);
        Assert.Throws<InvalidOperationException>(() => drop.IsChecked = true);
        Assert.Throws<InvalidOperationException>(() => drop.Value = 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => drop.SelectedIndex = 0);
        Assert.Throws<ArgumentException>(() => drop.LinkedCell = "A1:B2");
        Assert.Throws<ArgumentException>(() => drop.ListRange = "Nowhere!A1");
        var bar = sheet.AddFormControl(FormControlType.ScrollBar);
        Assert.Throws<ArgumentOutOfRangeException>(() => bar.Value = 101);
        Assert.Throws<ArgumentOutOfRangeException>(() => bar.Maximum = 30001);
        Assert.Throws<ArgumentException>(() => sheet.GetFormControl("none"));
    }
}
