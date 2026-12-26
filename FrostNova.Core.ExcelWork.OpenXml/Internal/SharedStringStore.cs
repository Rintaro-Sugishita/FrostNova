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
            _items = new(() => _table.Elements<S.SharedStringItem>().ToList());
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

        /// <summary>Add a formatted text. It is never shared with others.</summary>
        public int Add(S.SharedStringItem item)
        {
            _table.AppendChild(item);
            _table.Count = null;
            _table.UniqueCount = null;
            _texts.Add(TextOf(item));
            return _texts.Count - 1;
        }

        public S.SharedStringItem? ItemAt(int index) => _items.Value.ElementAtOrDefault(index) ?? _table.Elements<S.SharedStringItem>().ElementAtOrDefault(index);

        // The items of the file; those added later are looked up one by one.
        private readonly Lazy<List<S.SharedStringItem>> _items;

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

        public string? ReadingOf(int index) => _table.Elements<S.SharedStringItem>().ElementAtOrDefault(index) is { } item ? ReadingOf(item) : "";

        /// <summary>The text with the parts that have a reading replaced by it, or null when it cannot be told.</summary>
        public static string? ReadingOf(OpenXmlCompositeElement item)
        {
            var text = TextOf(item);
            var runs = item.Elements<S.PhoneticRun>().OrderBy(r => r.BaseTextStartIndex?.Value).ToList();
            var kind = item.GetFirstChild<S.PhoneticProperties>()?.Type?.Value ?? S.PhoneticValues.FullWidthKatakana;
            var sb = new StringBuilder();
            int position = 0;
            foreach (var run in runs)
            {
                int start = (int)(run.BaseTextStartIndex?.Value ?? 0), end = (int)(run.EndingBaseIndex?.Value ?? 0);
                if (start < position || end < start || end > text.Length) return null;
                sb.Append(text, position, start - position).Append(Decode(run.Text?.Text ?? ""));
                position = end;
            }
            return InKana(sb.Append(text, position, text.Length - position).ToString(), kind);
        }

        /// <summary>Change the kana of a text, those written directly included, to the kind chosen for readings.</summary>
        private static string? InKana(string text, S.PhoneticValues kind)
        {
            if (kind == S.PhoneticValues.NoConversion) return text;
            // Rare letters and marks are treated in ways of their own.
            if (kind != S.PhoneticValues.FullWidthKatakana && Regex.IsMatch(text, "[ヴ-・ヽ-ヿ]")) return null;
            if (kind == S.PhoneticValues.Hiragana) return Regex.Replace(Widened(text), "[ァ-ン]", m => ((char)(m.Value[0] - 0x60)).ToString());
            text = Regex.Replace(text, "[ぁ-ん]", m => ((char)(m.Value[0] + 0x60)).ToString());
            if (kind == S.PhoneticValues.FullWidthKatakana) return Widened(text);
            return Regex.IsMatch(text, "[、。「」゛゜ヮヰヱ]") ? null : Regex.Replace(text, "[ァ-ンー]", m => Narrow.Value[m.Value[0]]);

            static string Widened(string s) => Regex.Replace(s, "[\uFF61-\uFF9F]+", m => m.Value.Normalize(NormalizationForm.FormKC));
        }

        private static readonly Lazy<Dictionary<char, string>> Narrow = new(() =>
        {
            var result = new Dictionary<char, string>();
            for (char c = '\uFF66'; c <= '\uFF9D'; c++)
            {
                foreach (var mark in new[] { "", "\uFF9E", "\uFF9F" })
                {
                    if ((c + mark).Normalize(NormalizationForm.FormKC) is [var wide]) result[wide] = c + mark;
                }
            }
            return result;
        });

        /// <summary>Escape characters XML cannot hold, using the _xHHHH_ notation of the file format.</summary>
        internal static string Encode(string text)
        {
            if (IsPlain(text)) return text;
            text = Regex.Replace(text, "_(?=x[0-9A-Fa-f]{4}_)", "_x005F_");
            return Regex.Replace(text, "[\x00-\x08\x0B-\x1F\uFFFE\uFFFF]|[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]",
                m => $"_x{(int)m.Value[0]:X4}_");
        }

        private static bool IsPlain(string text)
        {
            foreach (char c in text) if (c is '_' or < ' ' and not ('\t' or '\n') or >= '\uD800' and <= '\uDFFF' or >= '\uFFFE') return false;
            return true;
        }

        internal static string Decode(string text)
            => text.Contains("_x") ? Regex.Replace(text, "_x([0-9A-Fa-f]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString()) : text;
    }
}
