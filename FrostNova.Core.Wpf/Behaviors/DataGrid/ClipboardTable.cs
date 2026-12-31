using System.Text;

namespace FrostNova.Core.Wpf.Behaviors
{
    /// <summary>
    /// Splits tab separated text, as spreadsheets put it on the clipboard, into rows and cells.
    /// Empty rows and cells are kept, because every value has to stay in its place.
    /// </summary>
    internal static class ClipboardTable
    {
        public static List<List<string>> Parse(string text)
        {
            text = text.Replace("\r", "").TrimEnd('\0');
            // 最後の改行は行の終わりを示すだけで、空の行ではない
            if (text.EndsWith('\n')) text = text[..^1];

            var rows = new List<List<string>>();
            var row = new List<string>();
            int position = 0;
            while (true)
            {
                if (!TryReadQuoted(text, ref position, out var cell))
                {
                    int end = text.IndexOfAny(['\t', '\n'], position);
                    if (end < 0) end = text.Length;
                    cell = text[position..end];
                    position = end;
                }
                row.Add(cell);

                bool isLast = position >= text.Length;
                if (isLast || text[position] == '\n')
                {
                    rows.Add(row);
                    row = [];
                }
                if (isLast) return rows;
                position++;
            }
        }

        /// <summary>
        /// Reads a cell that contains a line break or a tab. Spreadsheets quote only these,
        /// so any other text in quotes is taken as it is.
        /// </summary>
        private static bool TryReadQuoted(string text, ref int position, out string cell)
        {
            cell = "";
            if (position >= text.Length || text[position] != '"') return false;

            var value = new StringBuilder();
            bool needsQuotes = false;
            for (int i = position + 1; i < text.Length; i++)
            {
                if (text[i] != '"')
                {
                    needsQuotes |= text[i] is '\t' or '\n';
                    value.Append(text[i]);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    value.Append('"');
                    i++;
                }
                else
                {
                    bool isEnd = i + 1 == text.Length || text[i + 1] is '\t' or '\n';
                    if (!isEnd || !needsQuotes) return false;
                    cell = value.ToString();
                    position = i + 1;
                    return true;
                }
            }
            return false;
        }
    }
}
