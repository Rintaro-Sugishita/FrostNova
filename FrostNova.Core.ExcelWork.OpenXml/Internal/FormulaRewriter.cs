using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal
{
    /// <summary>
    /// Rewrites the cell references inside a formula while copying everything else verbatim.
    /// String literals, structured references, 3-D references and references to other workbooks are left alone.
    /// </summary>
    internal static class FormulaRewriter
    {
        /// <summary>
        /// Decides what becomes of one reference. <paramref name="sheet"/> is null when the formula names no sheet.
        /// Return null to turn the reference into #REF!.
        /// </summary>
        internal delegate (string? sheet, FormulaRef reference)? Visitor(string? sheet, FormulaRef reference);

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '$' or '\\' or '?';

        private static int WordEnd(string f, int i)
        {
            while (i < f.Length && IsWordChar(f[i])) i++;
            return i;
        }

        /// <summary>Index just past a quoted token starting at <paramref name="i"/> (doubled quotes are escapes).</summary>
        private static int QuotedEnd(string f, int i)
        {
            char quote = f[i++];
            while (i < f.Length)
            {
                if (f[i++] != quote) continue;
                if (i < f.Length && f[i] == quote) i++;
                else break;
            }
            return i;
        }

        /// <summary>Index just past a bracketed token (nested brackets, with ' as the escape character).</summary>
        private static int BracketEnd(string f, int i)
        {
            int depth = 0;
            for (; i < f.Length; i++)
            {
                if (f[i] == '\'') i++;
                else if (f[i] == '[') depth++;
                else if (f[i] == ']' && --depth == 0) return i + 1;
            }
            return f.Length;
        }

        /// <summary>Index just past the reference (or name) at <paramref name="i"/>.</summary>
        private static int ReferenceEnd(string f, int i, out FormulaRef? reference)
        {
            reference = null;
            int end = WordEnd(f, i);
            if (end < f.Length && f[end] == ':')
            {
                int second = WordEnd(f, end + 1);
                if (second > end + 1 && !(second < f.Length && f[second] is '(' or '!' or '[')
                    && FormulaRef.TryParse(f.AsSpan(i, second - i), out var range))
                {
                    reference = range;
                    return second;
                }
            }
            if (!(end < f.Length && f[end] is '(' or '[') && FormulaRef.TryParse(f.AsSpan(i, end - i), out var cell))
            {
                reference = cell;
            }
            return end;
        }

        /// <summary>Follow renamed sheets, also where they qualify a name (Sheet1!Tax) or bound a span (Sheet1:Sheet3!A1).</summary>
        /// <param name="bothEnds">Whether a span changes only when both of its ends do.</param>
        public static string RenameSheets(string formula, IReadOnlyDictionary<string, string> names, bool bothEnds = false)
        {
            if (!formula.Contains('!')) return formula;
            return Rewrite(formula, (sheet, r) => (sheet != null && names.TryGetValue(sheet, out var name) ? name : sheet, r), sheets =>
            {
                var renamed = sheets.Select(s => names.GetValueOrDefault(s)).ToArray();
                if (renamed.All(n => n == null) || bothEnds && renamed.Any(n => n == null)) return null;
                return renamed.Select((n, i) => n ?? sheets[i]).ToArray();
            });
        }

        /// <param name="rename">New names for the sheet of a defined name or both ends of a span, or null to keep them.</param>
        public static string Rewrite(string formula, Visitor visit, Func<string[], string[]?>? rename = null)
            => RewriteText(formula, (sheet, reference, _) =>
            {
                if (visit(sheet, reference) is not { } r) return "#REF!";
                if (r.sheet == sheet && r.reference == reference) return null;
                return (r.sheet != null ? QuoteSheet(r.sheet) + "!" : "") + r.reference;
            }, rename);

        /// <summary>Put any text in place of references. The callback also gets the position; null keeps the reference.</summary>
        public static string RewriteText(string formula, Func<string?, FormulaRef, int, string?> visit, Func<string[], string[]?>? rename = null)
        {
            var sb = new StringBuilder(formula.Length + 8);
            int i = 0;
            while (i < formula.Length)
            {
                char c = formula[i];
                int start = i;
                string? sheet = null;

                if (c == '"')
                {
                    i = QuotedEnd(formula, i);
                    sb.Append(formula, start, i - start);
                    continue;
                }
                if (c == '#')
                {
                    // Error literals such as #REF! must not be read as a sheet name; a lone "#" is the spill operator.
                    var error = Regex.Match(formula[i..], @"^#(REF!|N/A|DIV/0!|NAME\?|NULL!|NUM!|VALUE!|SPILL!|CALC!|GETTING_DATA)", RegexOptions.IgnoreCase);
                    i += error.Success ? error.Length : 1;
                    sb.Append(formula, start, i - start);
                    continue;
                }
                if (c == '[')
                {
                    // Structured reference, or an external workbook prefix such as [1]Sheet1!A1.
                    i = BracketEnd(formula, i);
                    int name = WordEnd(formula, i);
                    if (name < formula.Length && formula[name] == '!') i = ReferenceEnd(formula, name + 1, out _);
                    sb.Append(formula, start, i - start);
                    continue;
                }
                if (c == '\'')
                {
                    i = QuotedEnd(formula, i);
                    if (i >= formula.Length || formula[i] != '!')
                    {
                        sb.Append(formula, start, i - start);
                        continue;
                    }
                    sheet = formula[(start + 1)..(i - 1)].Replace("''", "'");
                    i++;
                    if (sheet.IndexOfAny(['[', ':']) >= 0)
                    {
                        int after = i;
                        i = ReferenceEnd(formula, i, out _);
                        if (!sheet.Contains('[') && rename?.Invoke(sheet.Split(':')) is { } ends)
                        {
                            sb.Append(QuoteSpan(ends)).Append(formula, after - 1, i - after + 1);
                            continue;
                        }
                        sb.Append(formula, start, i - start);
                        continue;
                    }
                }
                else if (IsWordChar(c))
                {
                    int end = WordEnd(formula, i);
                    if (end < formula.Length && formula[end] == '!')
                    {
                        sheet = formula[i..end];
                        i = end + 1;
                    }
                    else if (end < formula.Length && formula[end] == ':')
                    {
                        // Sheet1:Sheet3!A1 spans several sheets.
                        int last = WordEnd(formula, end + 1);
                        if (last > end + 1 && last < formula.Length && formula[last] == '!')
                        {
                            i = ReferenceEnd(formula, last + 1, out _);
                            if (rename?.Invoke([formula[start..end], formula[(end + 1)..last]]) is { } ends)
                            {
                                sb.Append(QuoteSpan(ends)).Append(formula, last, i - last);
                                continue;
                            }
                            sb.Append(formula, start, i - start);
                            continue;
                        }
                    }
                }
                else
                {
                    sb.Append(c);
                    i++;
                    continue;
                }

                int refStart = i;
                i = ReferenceEnd(formula, i, out var reference);
                if (reference is not { } found)
                {
                    // A function or a defined name: only its sheet qualifier can matter.
                    if (sheet != null && rename?.Invoke([sheet]) is { } renamed)
                    {
                        sb.Append(QuoteSheet(renamed[0])).Append(formula, refStart - 1, i - refStart + 1);
                        continue;
                    }
                    sb.Append(formula, start, Math.Max(i, refStart) - start);
                    continue;
                }

                if (visit(sheet, found, start) is { } text) sb.Append(text);
                else sb.Append(formula, start, i - start);
            }
            return sb.ToString();
        }

        private static string QuoteSpan(string[] ends)
            => ends.All(e => QuoteSheet(e) == e) ? string.Join(':', ends) : "'" + string.Join(':', ends).Replace("'", "''") + "'";

        /// <summary>Quote a sheet name when a formula requires it.</summary>
        public static string QuoteSheet(string name)
        {
            bool plain = Regex.IsMatch(name, @"^[\p{L}_][\p{L}\p{N}_.]*$")
                && !FormulaRef.TryParse(name, out _)
                && !Regex.IsMatch(name, @"^(R\d*C?\d*|C\d*|TRUE|FALSE)$", RegexOptions.IgnoreCase);
            return plain ? name : "'" + name.Replace("'", "''") + "'";
        }

        /// <summary>
        /// What makes a formula certainly invalid, or null. One such formula keeps Excel from opening the whole file.
        /// It is not a full syntax check; only what no version of Excel accepts is reported.
        /// </summary>
        public static string? FaultIn(string formula)
        {
            const string operators = "+-*/^&=<>";
            var open = new Stack<char>();
            char before = '('; // the character before this one, spaces aside
            int i = 0;
            while (i < formula.Length)
            {
                char c = formula[i];
                int start = i;
                if (char.IsWhiteSpace(c)) { i++; continue; }
                char previous = before;
                before = c;
                if (c is '"' or '\'')
                {
                    i = QuotedEnd(formula, i);
                    if (i - start < 2 || formula[start..i].Count(q => q == c) % 2 != 0) return $"the quotation mark at position {start + 1} is not closed";
                    continue;
                }
                if (c == '[')
                {
                    i = BracketEnd(formula, i);
                    if (formula[i - 1] != ']') return $"the bracket at position {start + 1} is not closed";
                    // At most one column or range of columns goes with the parts like #Headers.
                    if (formula[start..i].StartsWith("[[") && Regex.Replace(Regex.Replace(formula[(start + 1)..(i - 1)], "'.", "x"), @"\[(#?)[^\[\]]*\]", "$1").Split(',').Count(p => p.Trim() != "#") > 1) return $"the brackets at position {start + 1} name several separate columns";
                    continue;
                }
                bool afterOperator = operators.Contains(previous);
                if (c is '*' or '/' or '^' or '&' or '=' or '<' or '>' ? (afterOperator || previous is '(' or ',' or '{' or ';') && !(previous is '<' or '>' && formula[start - 1] == previous && (c == '=' || c == '>' && previous == '<'))
                    : c is ')' or ',' or '}' or ';' && afterOperator) return $"a value is missing before '{c}' at position {start + 1}";
                if (c is '(' or '{') open.Push(c);
                else if (c is ')' or '}')
                {
                    if (open.Count == 0 || open.Pop() != (c == ')' ? '(' : '{')) return $"'{c}' at position {start + 1} has no counterpart";
                }
                else if (c == ';' && !open.Contains('{')) return $"';' at position {start + 1} separates rows of arrays only; arguments are separated by ','";
                i++;
            }
            if (open.Count > 0) return $"'{open.Peek()}' is not closed";
            return operators.Contains(before) ? $"a value is missing after '{before}'" : null;
        }

        /// <summary>Move the relative references of a formula, as copying a cell does.</summary>
        public static string Translate(string formula, int rows, int columns)
        {
            if (rows == 0 && columns == 0) return formula;
            return Rewrite(formula, (sheet, r) =>
            {
                var a = r.Area;
                bool wholeColumns = r.Kind == FormulaRef.Notation.Columns, wholeRows = r.Kind == FormulaRef.Notation.Rows;
                var moved = new CellArea(
                    r.AbsRow1 || wholeColumns ? a.Row1 : a.Row1 + rows,
                    r.AbsCol1 || wholeRows ? a.Column1 : a.Column1 + columns,
                    r.AbsRow2 || wholeColumns ? a.Row2 : a.Row2 + rows,
                    r.AbsCol2 || wholeRows ? a.Column2 : a.Column2 + columns);
                if (Math.Min(moved.Row1, moved.Row2) < 1 || Math.Max(moved.Row1, moved.Row2) > ExcelOperator.MAX_ROW_COUNT
                    || Math.Min(moved.Column1, moved.Column2) < 1 || Math.Max(moved.Column1, moved.Column2) > ExcelOperator.MAX_COLUMN)
                {
                    return null;
                }
                return (sheet, r with { Area = moved });
            });
        }

        /// <summary>Convert R1C1 cell references (R1C1, R[1]C[-1], RC) to A1 for the given cell.</summary>
        public static string FromR1C1(string formula, int row, int column)
        {
            const string pattern = "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|(?<![\\p{L}\\p{N}_.])R(\\[-?\\d+\\]|\\d+)?C(\\[-?\\d+\\]|\\d+)?(?![\\p{L}\\p{N}_.(\\[])";
            return Regex.Replace(formula, pattern, m =>
            {
                if (m.Value[0] is '"' or '\'') return m.Value;
                static (int index, bool absolute) Part(Group g, int current)
                {
                    if (!g.Success) return (current, false);
                    return g.Value[0] == '[' ? (current + int.Parse(g.Value[1..^1]), false) : (int.Parse(g.Value), true);
                }
                var (r, absRow) = Part(m.Groups[1], row);
                var (c, absCol) = Part(m.Groups[2], column);
                if (r < 1 || c < 1 || r > ExcelOperator.MAX_ROW_COUNT || c > ExcelOperator.MAX_COLUMN) return "#REF!";
                return (absCol ? "$" : "") + ExcelFunctions.GetColumnName(c) + (absRow ? "$" : "") + r;
            }, RegexOptions.IgnoreCase);
        }

        // Functions newer than the file format must be stored with a prefix, or Excel shows #NAME?.
        private static readonly HashSet<string> Prefixed = new(StringComparer.OrdinalIgnoreCase)
        {
            "ACOT", "ACOTH", "AGGREGATE", "ARABIC", "ARRAYTOTEXT", "BASE", "BETA.DIST", "BETA.INV", "BINOM.DIST", "BINOM.DIST.RANGE",
            "BINOM.INV", "BITAND", "BITLSHIFT", "BITOR", "BITRSHIFT", "BITXOR", "BYCOL", "BYROW", "CEILING.MATH", "CEILING.PRECISE",
            "CHISQ.DIST", "CHISQ.DIST.RT", "CHISQ.INV", "CHISQ.INV.RT", "CHISQ.TEST", "CHOOSECOLS", "CHOOSEROWS", "COMBINA", "CONCAT",
            "CONFIDENCE.NORM", "CONFIDENCE.T", "COT", "COTH", "COVARIANCE.P", "COVARIANCE.S", "CSC", "CSCH", "DAYS", "DECIMAL", "DROP",
            "ERF.PRECISE", "ERFC.PRECISE", "EXPAND", "EXPON.DIST", "F.DIST", "F.DIST.RT", "F.INV", "F.INV.RT", "F.TEST", "FILTERXML",
            "FLOOR.MATH", "FLOOR.PRECISE", "FORECAST.ETS", "FORECAST.ETS.CONFINT", "FORECAST.ETS.SEASONALITY", "FORECAST.ETS.STAT",
            "FORECAST.LINEAR", "FORMULATEXT", "GAMMA", "GAMMA.DIST", "GAMMA.INV", "GAMMALN.PRECISE", "GAUSS", "GROUPBY", "HSTACK",
            "HYPGEOM.DIST", "IFNA", "IFS", "IMCOSH", "IMCOT", "IMCSC", "IMCSCH", "IMSEC", "IMSECH", "IMSINH", "IMTAN", "ISFORMULA",
            "ISOMITTED", "ISOWEEKNUM", "LAMBDA", "LET", "LOGNORM.DIST", "LOGNORM.INV", "MAKEARRAY", "MAP", "MAXIFS", "MINIFS", "MODE.MULT",
            "MODE.SNGL", "MUNIT", "NEGBINOM.DIST", "NORM.DIST", "NORM.INV", "NORM.S.DIST", "NORM.S.INV", "NUMBERVALUE", "PDURATION",
            "PERCENTILE.EXC", "PERCENTILE.INC", "PERCENTRANK.EXC", "PERCENTRANK.INC", "PERMUTATIONA", "PHI", "PIVOTBY", "POISSON.DIST",
            "QUARTILE.EXC", "QUARTILE.INC", "RANDARRAY", "RANK.AVG", "RANK.EQ", "REDUCE", "RRI", "SCAN", "SEC", "SECH", "SEQUENCE",
            "SHEET", "SHEETS", "SKEW.P", "SORTBY", "STDEV.P", "STDEV.S", "SWITCH", "T.DIST", "T.DIST.2T", "T.DIST.RT", "T.INV", "T.INV.2T",
            "T.TEST", "TAKE", "TEXTAFTER", "TEXTBEFORE", "TEXTJOIN", "TEXTSPLIT", "TOCOL", "TOROW", "UNICHAR", "UNICODE", "UNIQUE",
            "VALUETOTEXT", "VAR.P", "VAR.S", "VSTACK", "WEBSERVICE", "ENCODEURL", "WEIBULL.DIST", "WRAPCOLS", "WRAPROWS", "XLOOKUP",
            "XMATCH", "XOR", "Z.TEST",
        };

        // Functions whose result is a list, which a formula in one cell is not meant to cut down to its first item.
        private static readonly Regex Lists = new("(?<![\\p{L}\\p{N}_.])(?:_xlfn\\.ANCHORARRAY|(?:_xlfn\\.)?(?:_xlws\\.)?(?:FILTER|SORT|SORTBY|UNIQUE|SEQUENCE|RANDARRAY|VSTACK|HSTACK|TOCOL|TOROW|WRAPROWS|WRAPCOLS|CHOOSEROWS|CHOOSECOLS|TAKE|DROP|EXPAND|TEXTSPLIT|MAP|BYROW|BYCOL|SCAN|MAKEARRAY|GROUPBY|PIVOTBY))\\(", RegexOptions.IgnoreCase);

        // Texts, quoted names and brackets, in which nothing is an operator.
        private const string Closed = """
            "(?:[^"]|"")*"|'(?:[^']|'')*'|\[(?:'.|[^\[\]']|(?<open>\[)|(?<-open>\]))*(?(open)(?!))\]
            """;

        private static readonly Regex Spilled = new("(?<![\\p{L}\\p{N}_.$!'])(?<cell>(?:(?:'(?:[^']|'')*'|[\\p{L}\\p{N}_.]+)!)?\\$?[A-Za-z]{1,3}\\$?[0-9]{1,7})#(?![A-Za-z/])|" + Closed.Trim());
        private static readonly Regex Literals = new(Closed.Trim());
        private static readonly Regex StoredSpill = new("(?:_xlfn\\.)?ANCHORARRAY\\((?<cell>(?:'(?:[^']|'')*'!)?[^()'\"]*)\\)|" + Closed.Trim(), RegexOptions.IgnoreCase);

        /// <summary>Whether a formula uses functions that return lists.</summary>
        public static bool ReturnsArray(string formula) => Lists.IsMatch(Literals.Replace(formula, "\"\""));

        /// <summary>The cells filled by a formula, as in SUM(A1#), are stored as a function.</summary>
        public static string StoreSpills(string formula)
            => !formula.Contains('#') ? formula : Spilled.Replace(formula, m => m.Groups["cell"].Success ? $"_xlfn.ANCHORARRAY({m.Groups["cell"].Value})" : m.Value);

        /// <summary>
        /// Store the sign for a single value, as in @A1:A9: as a function in dynamic formulas, while in others it goes
        /// without saying.
        /// </summary>
        public static string StoreIntersections(string formula, bool isDynamic)
        {
            if (!formula.Contains('@')) return formula;
            var sb = new StringBuilder();
            for (int i = 0; i < formula.Length;)
            {
                if (Literals.Match(formula, i) is { Success: true } literal && literal.Index == i)
                {
                    sb.Append(literal.Value);
                    i += literal.Length;
                    continue;
                }
                int end = formula[i] == '@' ? OperandEnd(formula, i + 1) : i;
                if (end <= i + 1)
                {
                    sb.Append(formula[i++]);
                    continue;
                }
                var operand = StoreIntersections(formula[(i + 1)..end], isDynamic);
                sb.Append(isDynamic ? $"_xlfn.SINGLE({operand})" : operand);
                i = end;
            }
            return sb.ToString();
        }

        /// <summary>The end of a reference, a name, or a call with its arguments.</summary>
        private static int OperandEnd(string formula, int i)
        {
            int depth = 0;
            for (; i < formula.Length; i++)
            {
                if (Literals.Match(formula, i) is { Success: true } literal && literal.Index == i) i += literal.Length - 1;
                else if (formula[i] == '(') depth++;
                else if (formula[i] == ')')
                {
                    if (depth == 0) return i;
                    if (--depth == 0) return i + 1;
                }
                else if (depth == 0 && !(char.IsLetterOrDigit(formula[i]) || formula[i] is '_' or '.' or '$' or ':' or '!' or '\\')) return i;
            }
            return i;
        }

        /// <summary>The opposite of <see cref="StoreSpills"/> and <see cref="StoreIntersections"/>.</summary>
        public static string ShowSpills(string formula)
        {
            const string single = "_xlfn.SINGLE(";
            if (!formula.Contains("_xlfn.")) return formula;
            formula = StoredSpill.Replace(formula, m => m.Groups["cell"].Success ? m.Groups["cell"].Value + "#" : m.Value);
            for (int i = formula.IndexOf(single, StringComparison.OrdinalIgnoreCase); i >= 0; i = formula.IndexOf(single, i + 1, StringComparison.OrdinalIgnoreCase))
            {
                int open = i + single.Length - 1, end = OperandEnd(formula, open);
                formula = $"{formula[..i]}@{formula[(open + 1)..(end - 1)]}{formula[end..]}";
            }
            return formula;
        }

        /// <summary>The opposite of <see cref="AddFunctionPrefixes"/>.</summary>
        public static string RemoveFunctionPrefixes(string formula)
            => !formula.Contains("_xl") ? formula : Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|_xlfn\\.(?:_xlws\\.)?|_xlpm\\.", m => m.Value[0] is '"' or '\'' ? m.Value : "");

        /// <summary>Add the storage prefixes of newer functions, e.g. XLOOKUP becomes _xlfn.XLOOKUP.</summary>
        public static string AddFunctionPrefixes(string formula)
        {
            // The names LET defines need a prefix of their own.
            foreach (var name in Calculation.FormulaParser.LocalNames(formula))
            {
                formula = Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|(?<![\\p{L}\\p{N}_.\\[])" + Regex.Escape(name) + "(?![\\p{L}\\p{N}_.(!\\[])",
                    m => m.Value[0] is '"' or '\'' ? m.Value : "_xlpm." + m.Value, RegexOptions.IgnoreCase);
            }
            return Regex.Replace(formula, "\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|(?<![\\p{L}\\p{N}_.])([A-Za-z][A-Za-z0-9.]*)(?=\\()", m =>
            {
                if (!m.Groups[1].Success) return m.Value;
                if (m.Value.ToUpperInvariant() is "FILTER" or "SORT") return "_xlfn._xlws." + m.Value;
                // The Japanese names of two functions have others in files.
                if (m.Value.Equals("JIS", StringComparison.OrdinalIgnoreCase)) return "DBCS";
                if (m.Value.Equals("YEN", StringComparison.OrdinalIgnoreCase)) return "DOLLAR";
                return Prefixed.Contains(m.Value) ? "_xlfn." + m.Value : m.Value;
            });
        }

        // A string, a quoted sheet name, or a table name with its brackets, which may be nested; "!" follows a workbook name.
        private static readonly Regex TableReferences = new("""
            "(?:[^"]|"")*"|'(?:[^']|'')*'|(?<table>[\p{L}\p{N}_.\\]*)\[(?<item>(?:'.|[^\[\]']|(?<open>\[)|(?<-open>\]))*)(?(open)(?!))\](?<external>[\p{L}\p{N}_.]*!)?
            """.Trim(), RegexOptions.Singleline);

        /// <summary>
        /// Bring structured references into their storage form. What Excel shows as [@Price] or Items[@Price] is
        /// stored as Items[[#This Row],[Price]], always with the table name.
        /// </summary>
        /// <param name="table">The table around the formula, or null.</param>
        public static string StoreTableReferences(string formula, string? table)
            => TableReferences.Replace(formula, m =>
            {
                if (!m.Groups["item"].Success || m.Groups["external"].Success) return m.Value;
                var item = m.Groups["item"].Value.Trim();
                var name = m.Groups["table"].Value;
                if (name == "") name = table ?? throw new ArgumentException($"'{m.Value}' needs a table name, because the cell is not inside a table.", nameof(formula));
                if (item == "@") item = "#This Row";
                else if (item.StartsWith('@')) item = "[#This Row]," + (item[1..].TrimStart() is ['[', ..] columns ? columns : $"[{item[1..].Trim()}]");
                return $"{name}[{item}]";
            });

        /// <summary>A table name on its own is stored with empty brackets, as in VLOOKUP(A1,Items[],2,FALSE); otherwise Excel shows #NAME?.</summary>
        public static string StoreTableNames(string formula, IEnumerable<string> tables)
        {
            var names = tables.Where(t => formula.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
            if (names.Count == 0) return formula;
            names.RemoveAll(n => Calculation.FormulaParser.LocalNames(formula).Contains(n, StringComparer.OrdinalIgnoreCase));
            return TableNames.Replace(formula, m => names.Find(n => n.Equals(m.Groups["name"].Value, StringComparison.OrdinalIgnoreCase)) is { } name ? name + "[]" : m.Value);
        }

        // Strings, sheet names and brackets are passed over; what remains are the words that are not functions, sheets or tables with a column.
        private static readonly Regex TableNames = new("""
            "(?:[^"]|"")*"|'(?:[^']|'')*'|\[(?:'.|[^\[\]']|(?<open>\[)|(?<-open>\]))*(?(open)(?!))\](?:[\p{L}\p{N}_.]*!)?|(?<![\p{L}\p{N}_.\\!])(?<name>[\p{L}_\\][\p{L}\p{N}_.\\]*)(?![\p{L}\p{N}_.\\(!\[])
            """.Trim(), RegexOptions.Singleline);

        /// <summary>Follow renamed columns of a table.</summary>
        public static string RenameColumns(string formula, string table, IReadOnlyDictionary<string, string> names)
            => TableReferences.Replace(formula, m =>
            {
                if (!m.Groups["item"].Success || m.Groups["external"].Success || !string.Equals(m.Groups["table"].Value, table, StringComparison.OrdinalIgnoreCase)) return m.Value;
                string Renamed(string column) => names.TryGetValue(Regex.Replace(column, "'(.)", "$1"), out var name) ? Regex.Replace(name, @"[\[\]#'@]", "'$0") : column;
                var item = m.Groups["item"].Value;
                item = item.StartsWith('[') ? Regex.Replace(item, @"\[((?:[^\[\]']|'.)*)\]", c => $"[{Renamed(c.Groups[1].Value)}]") : Renamed(item);
                return $"{m.Groups["table"].Value}[{item}]";
            });
    }
}
