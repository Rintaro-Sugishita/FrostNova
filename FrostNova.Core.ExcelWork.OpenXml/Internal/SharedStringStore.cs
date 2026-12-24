using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>Reads and appends shared strings. Existing entries (rich text included) are never modified.</summary>
    internal sealed class SharedStringStore
    {
        private readonly S.SharedStringTable _table;
        private readonly List<string> _texts = new();
        private readonly Dictionary<string, int> _plain = new();

        public SharedStringStore(WorkbookPart workbook)
        {
            var part = workbook.SharedStringTablePart ?? workbook.AddNewPart<SharedStringTablePart>();
            _table = part.SharedStringTable ??= new S.SharedStringTable();
            foreach (var item in _table.Elements<S.SharedStringItem>())
            {
                var text = TextOf(item);
                // Rich text and items with a reading must not be reused for a plain string.
                if (item.ChildElements.Count == 1 && item.Text != null) _plain.TryAdd(text, _texts.Count);
                _texts.Add(text);
            }
        }

        public string this[int index] => index >= 0 && index < _texts.Count ? _texts[index] : "";

        public int Add(string text)
        {
            if (_plain.TryGetValue(text, out int index)) return index;
            index = _texts.Count;
            _table.AppendChild(new S.SharedStringItem(new S.Text(Encode(text)) { Space = SpaceProcessingModeValues.Preserve }));
            // The totals are optional; drop them rather than keep stale ones.
            _table.Count = null;
            _table.UniqueCount = null;
            _texts.Add(text);
            return _plain[text] = index;
        }

        /// <summary>The displayed text of a string item, without phonetic readings (furigana).</summary>
        public static string TextOf(OpenXmlCompositeElement item)
        {
            var sb = new StringBuilder();
            foreach (var child in item.ChildElements)
            {
                if (child is S.Text text) sb.Append(text.Text);
                else if (child is S.Run run) sb.Append(run.Text?.Text);
            }
            return Decode(sb.ToString());
        }

        /// <summary>Escape characters XML cannot hold, using the _xHHHH_ notation of the file format.</summary>
        internal static string Encode(string text)
        {
            text = Regex.Replace(text, "_(?=x[0-9A-Fa-f]{4}_)", "_x005F_");
            return Regex.Replace(text, "[\x00-\x08\x0B-\x1F\uFFFE\uFFFF]|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]",
                m => $"_x{(int)m.Value[0]:X4}_");
        }

        internal static string Decode(string text)
            => text.Contains("_x") ? Regex.Replace(text, "_x([0-9A-Fa-f]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()) : text;
    }
}
