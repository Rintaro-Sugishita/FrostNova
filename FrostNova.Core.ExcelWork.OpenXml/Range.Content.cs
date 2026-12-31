using System.Drawing;
using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>A part of a cell's text with its own font. What is not set is taken from the cell.</summary>
    public sealed record TextRun(string Text)
    {
        public string? FontFamily { get; init; }
        public double? FontSize { get; init; }
        public bool? IsBold { get; init; }
        public bool? IsItalic { get; init; }
        public bool? IsStrikethrough { get; init; }
        public UnderlineStyle? Underline { get; init; }
        public FontPosition? Position { get; init; }
        public Color? Foreground { get; init; }

        public static implicit operator TextRun(string text) => new(text);
    }

    /// <summary>A link of a cell.</summary>
    /// <param name="Target">An address such as "https://…" or "mailto:…", a file, or "#Sheet2!A1" for a place in this workbook.</param>
    public sealed record CellHyperlink(string Target, string Tooltip);

    /// <summary>A note of a cell.</summary>
    public sealed record CellComment(string Text, string Author);

    public partial class Range
    {
        #region rich text

        /// <summary>Set a text whose parts look different: <c>SetRichText("H", new TextRun("2") { Position = FontPosition.Subscript }, "O")</c>.</summary>
        public void SetRichText(params TextRun[] runs)
        {
            if (runs.Sum(r => r.Text.Length) > 32767) throw new ArgumentException("A cell holds at most 32,767 characters.", nameof(runs));
            _sheet.Book.Touch();
            foreach (var (row, column) in Positions())
            {
                var cell = _sheet.GetOrCreateCell(row, column);
                _sheet.Clear(cell);
                var item = new S.SharedStringItem();
                foreach (var run in runs.Where(r => r.Text.Length > 0))
                {
                    var element = new S.Run(new S.Text(SharedStringStore.Encode(run.Text)) { Space = SpaceProcessingModeValues.Preserve });
                    element.RunProperties = PropertiesOf(run, _sheet.Book.Styles.FontOf(_sheet.StyleOf(cell)));
                    item.AppendChild(element);
                }
                if (!item.HasChildren) item.AppendChild(new S.Text(""));
                cell.DataType = S.CellValues.SharedString;
                cell.CellValue = new S.CellValue(_sheet.Book.Strings.Add(item).ToString(CultureInfo.InvariantCulture));
            }
        }

        /// <summary>A run states its font in full: Excel does not fall back to the cell for what is missing.</summary>
        private static S.RunProperties PropertiesOf(TextRun run, S.Font? font)
        {
            var result = new S.RunProperties();
            bool On(bool? wanted, S.BooleanPropertyType? own) => wanted ?? StyleStore.IsOn(own);
            if (On(run.IsBold, font?.Bold)) result.AppendChild(new S.Bold());
            if (On(run.IsItalic, font?.Italic)) result.AppendChild(new S.Italic());
            if (On(run.IsStrikethrough, font?.Strike)) result.AppendChild(new S.Strike());
            var underline = run.Underline ?? StyleStore.UnderlineOf(font?.Underline);
            if (underline != UnderlineStyle.None) result.AppendChild(underline == UnderlineStyle.Double ? new S.Underline { Val = S.UnderlineValues.Double } : new S.Underline());
            var position = run.Position ?? FontPosition.Normal;
            if (position != FontPosition.Normal) result.AppendChild(new S.VerticalTextAlignment { Val = position == FontPosition.Superscript ? S.VerticalAlignmentRunValues.Superscript : S.VerticalAlignmentRunValues.Subscript });
            result.AppendChild(new S.FontSize { Val = run.FontSize ?? font?.FontSize?.Val?.Value ?? 11 });
            if (run.Foreground is { } color) result.AppendChild(new S.Color { Rgb = StyleStore.Argb(color) });
            else if (font?.Color is { } own) result.AppendChild(own.CloneNode(true));
            result.AppendChild(new S.RunFont { Val = run.FontFamily ?? font?.FontName?.Val?.Value ?? "Calibri" });
            if (run.FontFamily == null)
            {
                if (font?.FontFamilyNumbering?.Val?.Value is { } family) result.AppendChild(new S.FontFamily { Val = family });
                if (font?.GetFirstChild<S.FontCharSet>() is { } charset) result.AppendChild(new S.RunPropertyCharSet { Val = charset.Val?.Value });
                if (font?.FontScheme is { } scheme) result.AppendChild(scheme.CloneNode(true));
            }
            return result;
        }

        /// <summary>The parts of the first cell's text; a single one when its text has the same font throughout.</summary>
        public IReadOnlyList<TextRun> GetRichText()
        {
            if (_sheet.FindCell(Row, Column) is not { } cell || _sheet.RunsOf(cell) is not { } runs)
            {
                return GetValue<string>() is { Length: > 0 } text ? [new TextRun(text)] : [];
            }
            var styles = _sheet.Book.Styles;
            return runs.Select(run =>
            {
                var text = SharedStringStore.Decode(run.Text?.Text ?? "");
                if (run.RunProperties is not { } p) return new TextRun(text);
                return new TextRun(text)
                {
                    FontFamily = p.GetFirstChild<S.RunFont>()?.Val?.Value,
                    FontSize = p.GetFirstChild<S.FontSize>()?.Val?.Value,
                    IsBold = StyleStore.IsOn(p.GetFirstChild<S.Bold>()),
                    IsItalic = StyleStore.IsOn(p.GetFirstChild<S.Italic>()),
                    IsStrikethrough = StyleStore.IsOn(p.GetFirstChild<S.Strike>()),
                    Underline = StyleStore.UnderlineOf(p.GetFirstChild<S.Underline>()),
                    Position = p.GetFirstChild<S.VerticalTextAlignment>()?.Val?.InnerText switch { "superscript" => FontPosition.Superscript, "subscript" => FontPosition.Subscript, _ => FontPosition.Normal },
                    Foreground = styles.Resolve(p.GetFirstChild<S.Color>()),
                };
            }).ToList();
        }

        #endregion

        #region hyperlinks

        /// <summary>The link of the first cell, or null. Links made by the HYPERLINK function are not included.</summary>
        public CellHyperlink? Hyperlink
        {
            get
            {
                if (LinksIn(new CellArea(Row, Column, Row, Column)).FirstOrDefault() is not { } link) return null;
                var target = link.Id?.Value is { } id ? _sheet.Part.HyperlinkRelationships.FirstOrDefault(r => r.Id == id)?.Uri.OriginalString ?? "" : "";
                return new CellHyperlink(link.Location?.Value is { Length: > 0 } location ? target + "#" + location : target, link.Tooltip?.Value ?? "");
            }
        }

        /// <summary>
        /// Link the cells to a web address, a file or, with "#Sheet2!A1", a place in this workbook. The value of the cell
        /// stays unless a text is given.
        /// </summary>
        /// <param name="applyFormat">Give the cells the usual look of a link: underlined, in the theme's color.</param>
        public void SetHyperlink(string target, string? text = null, string tooltip = "", bool applyFormat = true)
        {
            if (string.IsNullOrEmpty(target)) throw new ArgumentException("The target is empty.", nameof(target));
            if (tooltip.Length > 255) throw new ArgumentException("A tooltip holds at most 255 characters.", nameof(tooltip));
            var link = new S.Hyperlink { Reference = Address, Tooltip = tooltip.Length > 0 ? tooltip : null };
            int mark = target.IndexOf('#');
            string address = mark < 0 ? target : target[..mark], place = mark < 0 ? "" : target[(mark + 1)..];
            Uri? uri = null;
            if (address.Length > 0 && !Uri.TryCreate(address, UriKind.RelativeOrAbsolute, out uri)) throw new ArgumentException($"'{target}' is not a valid address.", nameof(target));
            RemoveHyperlink(resetFormat: false);
            if (uri != null) link.Id = _sheet.Part.AddHyperlinkRelationship(uri, true).Id;
            if (place.Length > 0) link.Location = place;
            (_sheet.Xml.GetFirstChild<S.Hyperlinks>() ?? _sheet.AddElement(new S.Hyperlinks())).AppendChild(link);
            if (text != null) Value = text;
            else if (IsSingleCell && _sheet.GetValue(Row, Column) == null && !HasFormula) Value = target.TrimStart('#');
            if (applyFormat) ApplyStyle(new StyleChange { Underline = true, FontColor = _sheet.Book.Styles.Theme[10] });
        }

        /// <summary>Remove links from the cells, keeping their text.</summary>
        /// <param name="resetFormat">Also remove the underline and the color.</param>
        public void RemoveHyperlink(bool resetFormat = true)
        {
            foreach (var link in LinksIn(Area).ToList())
            {
                var rest = CellArea.Parse(link.Reference!.Value!).Subtract(Area).ToList();
                foreach (var area in rest)
                {
                    var part = (S.Hyperlink)link.CloneNode(true);
                    part.Reference = area.ToString();
                    link.InsertBeforeSelf(part);
                }
                link.Remove();
                if (resetFormat) ApplyStyle(new StyleChange { Underline = false, FontColor = Color.Black });
                if (rest.Count == 0 && link.Id?.Value is { } id && !_sheet.Xml.Descendants<S.Hyperlink>().Any(l => l.Id?.Value == id)) _sheet.Part.DeleteReferenceRelationship(id);
            }
            if (_sheet.Xml.GetFirstChild<S.Hyperlinks>() is { HasChildren: false } empty) empty.Remove();
        }

        private IEnumerable<S.Hyperlink> LinksIn(CellArea area)
            => (_sheet.Xml.GetFirstChild<S.Hyperlinks>()?.Elements<S.Hyperlink>() ?? []).Where(l => CellArea.TryParse(l.Reference?.Value, out var a) && a.Intersects(area));

        #endregion

        #region comments

        /// <summary>The note of the first cell, or null.</summary>
        public CellComment? Comment => CommentStore.Get(_sheet, Row, Column);

        /// <summary>Attach a note to the first cell, replacing an earlier one. It shows when the pointer is on the cell.</summary>
        /// <param name="width">The width of the box in pixels; by default it fits the text.</param>
        public void SetComment(string text, string author = "", int? width = null, int? height = null, bool isVisible = false)
            => CommentStore.Set(_sheet, Row, Column, text, author, width, height, isVisible);

        public void RemoveComment()
        {
            foreach (var (row, column) in CommentStore.Positions(_sheet).Where(c => Area.Contains(new CellArea(c.row, c.column, c.row, c.column))).ToList()) CommentStore.Remove(_sheet, row, column);
        }

        #endregion

        /// <summary>
        /// Set one array formula for the whole range, as entered with Ctrl+Shift+Enter. Its cells can only be changed
        /// together afterwards.
        /// </summary>
        public void SetArrayFormula(string formula)
        {
            foreach (var table in _sheet.Part.TableDefinitionParts.Select(p => CellArea.Parse(p.Table!.Reference!.Value!)))
            {
                if (!IsSingleCell && table.Intersects(Area)) throw new InvalidOperationException($"Array formulas of several cells are not allowed in the table at {table}.");
            }
            foreach (var merge in Merges(_sheet).Select(m => CellArea.Parse(m.Reference!.Value!)))
            {
                if (merge.Intersects(Area)) throw new InvalidOperationException($"Array formulas are not allowed in the merged cell at {merge}.");
            }
            _sheet.SetFormula(Row, Column, formula, spills: false);
            foreach (var (row, column) in Positions()) if ((row, column) != (Row, Column)) _sheet.SetValue(row, column, null);
            foreach (var (row, column) in Positions()) _sheet.GetOrCreateCell(row, column);
            var element = _sheet.FindCell(Row, Column)!.CellFormula!;
            element.FormulaType = S.CellFormulaValues.Array;
            element.Reference = Address;
        }
    }
}
