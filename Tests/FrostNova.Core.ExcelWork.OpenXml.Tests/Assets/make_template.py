"""Regenerates template.xlsx, the fixture of the tests (requires: pip install xlsxwriter)."""
import io, os, re, struct, zipfile, zlib
import xlsxwriter

here = os.path.dirname(os.path.abspath(__file__))
buffer = io.BytesIO()
book = xlsxwriter.Workbook(buffer, {"in_memory": True})
report, other = book.add_worksheet("Report"), book.add_worksheet("Other Sheet")

# Data in A4:C8 below a header; D holds formulas; row 9 holds totals.
rich = book.add_format({"bold": True, "font_color": "#FF0000", "bg_color": "#FFFF00", "left": 1, "left_color": "#0000FF",
                        "text_wrap": True, "rotation": 45, "locked": False, "align": "left", "valign": "top"})
report.merge_range("A1:D1", "Title", rich)
report.write_row("A3", ["Item", "Qty", "Price", "Amount"])
for i in range(5):
    r = 4 + i
    report.write_row(r - 1, 0, [f"item{i + 1}", i + 1, (i + 1) * 10])
    report.write_formula(f"D{r}", f"=B{r}*C{r}", None, (i + 1) * (i + 1) * 10)
report.write_formula("D9", "=SUM(D4:D8)", None, 550)
report.write_comment("B9", "note")
report.write_string("A9", "FURIGANA")
report.merge_range("A11:B12", "merged", rich)
report.set_row(8, 30)
report.set_column("B:C", 12)
report.freeze_panes(3, 0)
report.print_area("A1:H40")
report.set_h_pagebreaks([10])
report.write_url("A14", "https://example.com/")
report.conditional_format("B4:B8", {"type": "data_bar", "data_bar_2010": True, "bar_solid": True})
report.conditional_format("C4:C8", {"type": "formula", "criteria": "=$C4>$D$9", "format": rich})
report.data_validation("A4:A8", {"validate": "list", "source": "='Other Sheet'!$A$1:$A$3"})
report.add_sparkline("F4", {"range": "Report!B4:B8"})

column = book.add_chart({"type": "column", "name": None})
column.add_series({"name": "=Report!$B$3", "categories": "=Report!$A$4:$A$8", "values": "=Report!$B$4:$B$8",
                   "gradient": {"colors": ["#FF0000", "#0000FF"]}, "trendline": {"type": "linear"}, "data_labels": {"value": True}})
line = book.add_chart({"type": "line"})
line.add_series({"name": "=Report!$C$3", "categories": "=Report!$A$4:$A$8", "values": "=Report!$C$4:$C$8", "y2_axis": True})
column.combine(line)
column.set_title({"name": "Sales", "name_font": {"size": 20, "color": "#00AA00"}})
report.insert_chart("F12", column, {"object_position": 1, "description": "chart"})
report.insert_textbox("F30", "hello", {"object_position": 2, "font": {"bold": True, "size": 18, "color": "#112233"},
                                       "gradient": {"colors": ["#FF0000", "#00FF00"]}})

def png(color):
    raw = b"".join(b"\0" + bytes(color) * 4 for _ in range(3))
    chunk = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d))
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 4, 3, 8, 2, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")

report.insert_image("A20", "red.png", {"image_data": io.BytesIO(png((255, 0, 0)))})

other.write_column("A1", ["x", "y", "z"])
other.write_formula("B1", "=SUM(Report!B4:B8)", None, 15)
other.write_formula("B2", '=Report!D9&"Report!D9"', None, "550Report!D9")
other.add_table("D1:E4", {"name": "Items", "data": [["a", 1], ["b", 2], ["c", 3]], "columns": [{"header": "Name"}, {"header": "Value"}]})
other.write_formula("G1", "=SUM(Items[Value])", None, 6)
book.define_name("Quantities", "=Report!$B$4:$B$8")
book.close()

# Features the generator cannot write: named objects, shared formulas, and a phonetic reading.
with zipfile.ZipFile(buffer) as source, zipfile.ZipFile(os.path.join(here, "template.xlsx"), "w", zipfile.ZIP_DEFLATED) as target:
    for name in source.namelist():
        data = source.read(name)
        def swap(old, new):
            global data
            assert data.count(old.encode()) == 1, (name, old)
            data = data.replace(old.encode(), new.encode())
        if name == "xl/worksheets/sheet1.xml":
            swap("<f>B4*C4</f>", '<f t="shared" ref="D4:D8" si="0">B4*C4</f>')
            for r in range(5, 9):
                swap(f"<f>B{r}*C{r}</f>", '<f t="shared" si="0"/>')
        elif name == "xl/sharedStrings.xml":
            swap("<t>FURIGANA</t>", '<t>合計</t><rPh sb="0" eb="2"><t>ゴウケイ</t></rPh><phoneticPr fontId="1"/>')
        elif name == "xl/drawings/drawing1.xml":
            for kind, new in (("Chart", "SalesChart"), ("TextBox", "Message"), ("Picture", "Logo")):
                data, count = re.subn(rb'name="%s \d+"' % kind.encode(), b'name="%s"' % new.encode(), data)
                assert count == 1, (kind, count)
        target.writestr(name, data)
