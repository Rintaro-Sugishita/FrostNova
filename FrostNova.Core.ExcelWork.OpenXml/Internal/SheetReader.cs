using System.Globalization;
using System.Text;
using System.Xml;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>Reads the XML of a sheet from start to end without building elements, so that its size does not matter.</summary>
    internal static class SheetReader
    {
        private static readonly XmlReaderSettings Settings = new() { IgnoreComments = true, IgnoreProcessingInstructions = true };

        /// <summary>The texts of the shared string part.</summary>
        public static List<string> Texts(Stream stream)
        {
            var texts = new List<string>();
            using var reader = XmlReader.Create(stream, Settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si") texts.Add(ReadText(reader));
            }
            return texts;
        }

        /// <summary>The text of the element the reader is at, without phonetic readings. The reader ends at its end.</summary>
        private static string ReadText(XmlReader reader)
        {
            if (reader.IsEmptyElement) return "";
            int depth = reader.Depth;
            string? first = null;
            StringBuilder? more = null;
            bool isText = false;
            while (reader.Read() && reader.Depth > depth)
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element when reader.LocalName == "rPh":
                        if (reader.IsEmptyElement) break;
                        int inner = reader.Depth;
                        while (reader.Read() && reader.Depth > inner) { }
                        break;
                    case XmlNodeType.Element: isText = reader.LocalName == "t" && !reader.IsEmptyElement; break;
                    case XmlNodeType.EndElement: isText = false; break;
                    case XmlNodeType.Text or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace or XmlNodeType.CDATA when isText:
                        if (first == null) first = reader.Value;
                        else (more ??= new StringBuilder(first)).Append(reader.Value);
                        break;
                }
            }
            return SharedStringStore.Decode(more?.ToString() ?? first ?? "");
        }

        /// <summary>The rows that hold a value.</summary>
        public static IEnumerable<SheetRow> Rows(Stream stream, IReadOnlyList<string> texts, WorkbookContext book, int fromRow)
        {
            var dates = new Dictionary<int, bool>();
            bool uses1904 = book.Uses1904;
            using var reader = XmlReader.Create(stream, Settings);
            int row = 0;
            var values = new List<(object?, bool)>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "row") continue;
                row = int.TryParse(reader.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out int r) ? r : row + 1;
                if (reader.IsEmptyElement) continue;
                int depth = reader.Depth, column = 0;
                values.Clear();
                while (reader.Read() && reader.Depth > depth)
                {
                    if (row < fromRow || reader.NodeType != XmlNodeType.Element || reader.LocalName != "c") continue;
                    column = ColumnOf(reader.GetAttribute("r")) ?? column + 1;
                    string? type = reader.GetAttribute("t"), style = reader.GetAttribute("s");
                    if (reader.IsEmptyElement) continue;
                    var value = ReadCell(reader, type, texts);
                    if (value == null) continue;
                    bool isDate = false;
                    if (value is double && style != null && int.TryParse(style, NumberStyles.None, CultureInfo.InvariantCulture, out int s) && !dates.TryGetValue(s, out isDate)) dates[s] = isDate = book.Styles.IsDate((uint)s);
                    while (values.Count < column) values.Add(default);
                    values[column - 1] = (value, isDate);
                }
                if (values.Count > 0) yield return new SheetRow(row, values.ToArray(), uses1904);
            }
        }

        private static object? ReadCell(XmlReader reader, string? type, IReadOnlyList<string> texts)
        {
            int depth = reader.Depth;
            string? raw = null, inline = null;
            bool isValue = false;
            while (reader.Read() && reader.Depth > depth)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.LocalName == "is") inline = ReadText(reader);
                    else isValue = reader.LocalName == "v" && !reader.IsEmptyElement;
                }
                else if (reader.NodeType == XmlNodeType.EndElement) isValue = false;
                else if (isValue) raw += reader.Value;
            }
            if (type == "inlineStr") return inline;
            if (raw == null) return null;
            switch (type)
            {
                case "s": return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < texts.Count ? texts[index] : "";
                case "str": return SharedStringStore.Decode(raw);
                case "b": return raw is "1" or "true";
                case "e": return null;
                case "d": return DateTime.Parse(raw, CultureInfo.InvariantCulture);
                default: return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
            }
        }

        private static int? ColumnOf(string? reference)
        {
            if (reference == null) return null;
            int column = 0;
            foreach (char c in reference)
            {
                if (c is < 'A' or > 'Z') break;
                column = column * 26 + c - 'A' + 1;
            }
            return column is > 0 and <= ExcelOperator.MAX_COLUMN ? column : null;
        }
    }
}
