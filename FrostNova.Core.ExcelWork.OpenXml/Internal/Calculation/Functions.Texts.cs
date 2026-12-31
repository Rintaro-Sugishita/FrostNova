using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FrostNova.Core.ExcelWork.Internal.Calculation
{
    // Texts, dates, information, lookup and dynamic arrays.
    internal static partial class Functions
    {
        #region texts

        private const string HalfKana = "ｦｧｨｩｪｫｬｭｮｯｰｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜﾝ｡｢｣､･ﾞﾟ";
        private const string FullKana = "ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン。「」、・゛゜";
        private const string Voiced = "ガギグゲゴザジズゼゾダヂヅデドバビブベボ", Unvoiced = "ｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾊﾋﾌﾍﾎ";
        private const string Plosive = "パピプペポ", Unplosive = "ﾊﾋﾌﾍﾎ";

        /// <summary>Full-width letters and katakana to half-width ones, as Japanese Excel does.</summary>
        private static string ToHalf(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c is >= '！' and <= '～') sb.Append(c == '＂' || c == '＇' ? c : (char)(c - 0xFEE0));
                else if (c == '\u3000') sb.Append(' ');
                else if (c == '￥') sb.Append('\\');
                else if (c == '’') sb.Append('\'');
                else if (c == '”') sb.Append('"');
                else if (c == '‘') sb.Append('`');
                else if (FullKana.IndexOf(c) is >= 0 and var i) sb.Append(HalfKana[i]);
                else if (Voiced.IndexOf(c) is >= 0 and var v) sb.Append(Unvoiced[v]).Append('ﾞ');
                else if (Plosive.IndexOf(c) is >= 0 and var p) sb.Append(Unplosive[p]).Append('ﾟ');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static string ToFull(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c == 'ﾞ' && sb.Length > 0 && Voiced.IndexOf((char)(sb[^1] + 1)) >= 0 && Unvoiced.Contains(ToHalf(sb[^1].ToString())[0])) sb[^1]++;
                else if (c == 'ﾟ' && sb.Length > 0 && "ハヒフヘホ".Contains(sb[^1])) sb[^1] += (char)2;
                else if (c == ' ') sb.Append('\u3000');
                else if (c == '\\') sb.Append('￥');
                else if (c == '\'') sb.Append('’');
                else if (c == '"') sb.Append('”');
                else if (c == '`') sb.Append('‘');
                else if (c is > ' ' and <= '~') sb.Append((char)(c + 0xFEE0));
                else if (HalfKana.IndexOf(c) is >= 0 and var i) sb.Append(FullKana[i]);
                else sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>The bytes a character takes in Japanese Excel.</summary>
        private static int Bytes(char c) => c is < '\u0080' or >= '｡' and <= 'ﾟ' ? 1 : 2;

        private static string CutBytes(string text, double skip, double take)
        {
            var sb = new StringBuilder();
            double position = 0;
            foreach (char c in text)
            {
                double end = position + Bytes(c);
                if (position >= skip && end <= skip + take) sb.Append(c);
                else if (end > skip && position < skip + take) throw new UnsupportedFormulaException("The text would be cut within a character.");
                position = end;
            }
            return sb.ToString();
        }

        private static string Separated(double number, double decimals, bool grouped)
        {
            if (decimals > 15 || Math.Abs(number) >= 1e15) throw new UnsupportedFormulaException("The number has too many digits.");
            var rounded = Round(number, (int)decimals, HalfAway);
            return Values.ToDecimal(rounded).ToString((grouped ? "N" : "F") + (int)Math.Max(decimals, 0), CultureInfo.InvariantCulture);
        }

        private static string InKanji(double number, int kind)
        {
            const string small = "〇一二三四五六七八九", legal = "〇壱弐参四伍六七八九";
            number = Round(number, 0, HalfAway);
            string digits = number.ToString("0", CultureInfo.InvariantCulture);
            if (kind == 3) return string.Concat(digits.Select(d => small[d - '0']));
            if (number == 0) return "〇";
            string names = kind == 1 ? small : legal, ten = kind == 1 ? "十" : "拾";
            string[] groups = kind == 1 ? ["", "万", "億", "兆"] : ["", "萬", "億", "兆"];
            var result = new StringBuilder();
            for (int g = 3; g >= 0; g--)
            {
                int part = (int)(Math.Floor(number / Math.Pow(10000, g)) % 10000);
                if (part == 0) continue;
                foreach (var (value, unit) in new[] { (1000, kind == 1 ? "千" : "阡"), (100, "百"), (10, ten), (1, "") })
                {
                    int d = part / value % 10;
                    if (d == 0) continue;
                    // In everyday notation a one is left out before 10, 100 and 1000.
                    if (d > 1 || value == 1 || kind == 2) result.Append(names[d]);
                    result.Append(unit);
                }
                result.Append(groups[g]);
            }
            return result.ToString();
        }

        #endregion

        #region dates

        private static (int Year, int Month, int Day) YearMonthDay(double serial, WorkbookContext book)
            => Values.DateParts(serial, book.Uses1904) is var d ? (d.Year, d.Month, d.Day) : default;

        private static double WholeDay(object? value) => Math.Floor(DateNumber(value));

        private static double Days360((int Year, int Month, int Day) a, (int Year, int Month, int Day) b, bool european, bool lastOfFebruary = false)
        {
            static bool EndsFebruary((int Year, int Month, int Day) d) => d.Month == 2 && d.Day == DateTime.DaysInMonth(d.Year, 2);
            int from = a.Day, to = b.Day;
            if (european) (from, to) = (Math.Min(from, 30), Math.Min(to, 30));
            else
            {
                if (lastOfFebruary && EndsFebruary(a) && EndsFebruary(b)) to = 30;
                if (EndsFebruary(a) || from == 31) from = 30;
                if (to == 31)
                {
                    if ((lastOfFebruary ? a.Day : from) >= 30) to = 30;
                    else if (!lastOfFebruary) { to = 1; b = b.Month == 12 ? (b.Year + 1, 1, 1) : (b.Year, b.Month + 1, 1); }
                }
            }
            return (b.Year - a.Year) * 360 + (b.Month - a.Month) * 30 + to - from;
        }

        private static object YearShare(double start, double end, int basis, WorkbookContext book)
        {
            if (start > end) (start, end) = (end, start);
            var (a, b) = (YearMonthDay(start, book), YearMonthDay(end, book));
            switch (basis)
            {
                case 0: return Days360(a, b, false, lastOfFebruary: true) / 360;
                case 4: return Days360(a, b, true) / 360;
                case 2: return (end - start) / 360;
                case 3: return (end - start) / 365;
                case 1:
                    if (start == end) return 0d;
                    static bool Leap(int year) => DateTime.IsLeapYear(year);
                    double length;
                    if (a.Year == b.Year) length = Leap(a.Year) ? 366 : 365;
                    else if (b.Year == a.Year + 1 && (b.Month, b.Day).CompareTo((a.Month, a.Day)) <= 0)
                        length = Leap(a.Year) && (a.Month, a.Day).CompareTo((2, 29)) <= 0 || Leap(b.Year) && (b.Month, b.Day).CompareTo((2, 29)) >= 0 ? 366 : 365;
                    else length = Enumerable.Range(a.Year, b.Year - a.Year + 1).Average(y => Leap(y) ? 366 : 365);
                    return (end - start) / length;
                default: return ExcelError.Num;
            }
        }

        private static object DateDifference(double start, double end, string unit, WorkbookContext book)
        {
            if (start > end) return ExcelError.Num;
            var (a, b) = (YearMonthDay(start, book), YearMonthDay(end, book));
            int months = (b.Year - a.Year) * 12 + b.Month - a.Month - (b.Day < a.Day ? 1 : 0);
            switch (unit.ToUpperInvariant())
            {
                case "Y": return (double)(months / 12);
                case "M": return (double)months;
                case "D": return end - start;
                case "YM": return (double)(months % 12);
                // Excel itself warns that these two are unreliable in some cases.
                case "MD" when b.Day >= a.Day: return (double)(b.Day - a.Day);
                case "MD" when a.Day <= 28: return end - Values.MonthSerial(b.Month == 1 ? b.Year - 1 : b.Year, b.Month == 1 ? 12 : b.Month - 1, book.Uses1904) - a.Day + 1;
                case "YD" when (b.Month, b.Day).CompareTo((a.Month, a.Day)) >= 0 && a.Year == b.Year: return end - start;
                case "MD" or "YD": throw new UnsupportedFormulaException($"DATEDIF with \"{unit}\" is unreliable for these dates.");
                default: return ExcelError.Num;
            }
        }

        /// <summary>Which weekdays from Monday to Sunday are free.</summary>
        private static bool[] Weekend(Invocation c, int i)
        {
            if (c.IsOmitted(i)) return [false, false, false, false, false, true, true];
            var value = Check(c.Value(i));
            if (value is string text) return text.Length == 7 && text.All(d => d is '0' or '1') ? text.Select(d => d == '1').ToArray() : throw Bad(ExcelError.Value);
            int kind = (int)Math.Truncate(Num(value));
            var free = new bool[7];
            // 1 is Saturday and Sunday, 2 Sunday and Monday, ...; 11 is Sunday only, 12 Monday only, ...
            if (kind is >= 1 and <= 7) free[(kind + 4) % 7] = free[(kind + 5) % 7] = true;
            else if (kind is >= 11 and <= 17) free[(kind - 5) % 7] = true;
            else throw Bad();
            return free;
        }

        private static HashSet<double> Holidays(Invocation c, int i)
            => c.IsOmitted(i) ? [] : c.ArrayExpression(i).Cast<object?>().Where(v => v != null).Select(WholeDay).ToHashSet();

        private static bool IsFree(double day, bool[] weekend, HashSet<double> holidays, WorkbookContext book)
            => weekend[(Values.DateParts(day, book.Uses1904).Weekday + 6) % 7] || holidays.Contains(day);

        private static double StrictNumber(Invocation c, int i, bool signed = false)
        {
            if (c.Raw(i) is CellRange { Area.IsSingleCell: false } || c.Value(i) is bool) throw Bad(ExcelError.Value);
            return signed ? c.Number(i) : DateNumber(c.Value(i));
        }

        private static object WorkingDays(Invocation c, bool[] weekend, int holidayArgument)
        {
            var book = c.Calculator.Book;
            double from = Math.Floor(StrictNumber(c, 0)), to = Math.Floor(StrictNumber(c, 1));
            var holidays = Holidays(c, holidayArgument);
            int sign = from <= to ? 1 : -1;
            if (sign < 0) (from, to) = (to, from);
            double count = 0;
            for (double d = from; d <= to; d++) if (!IsFree(d, weekend, holidays, book)) count++;
            return sign * count;
        }

        private static object WorkingDay(Invocation c, bool[] weekend, int holidayArgument)
        {
            var book = c.Calculator.Book;
            double day = Math.Floor(StrictNumber(c, 0)), left = Math.Truncate(StrictNumber(c, 1, signed: true));
            if (weekend.All(w => w)) return ExcelError.Value;
            var holidays = Holidays(c, holidayArgument);
            int step = Math.Sign(left);
            while (left != 0)
            {
                day += step;
                if (ValidDate(day, book.Uses1904) is ExcelError e) return e;
                if (!IsFree(day, weekend, holidays, book)) left -= step;
            }
            return day;
        }

        private static double IsoWeek(double serial, WorkbookContext book)
        {
            int weekday = (Values.DateParts(serial, book.Uses1904).Weekday + 6) % 7;
            double thursday = serial - weekday + 3;
            return Math.Floor((thursday - Values.MonthSerial(YearMonthDay(thursday, book).Year, 1, book.Uses1904)) / 7) + 1;
        }

        private static object WeekNumber(double serial, double kind, WorkbookContext book)
        {
            if (kind == 21) return IsoWeek(serial, book);
            // The weekday a week starts with; Sunday is 0.
            int first = kind switch { 1 or 17 => 0, 2 or 11 => 1, >= 12 and <= 16 => (int)kind - 10, _ => throw Bad() };
            double start = Values.MonthSerial(YearMonthDay(serial, book).Year, 1, book.Uses1904);
            int offset = (Values.DateParts(start, book.Uses1904).Weekday - first + 7) % 7;
            return Math.Floor((serial - start + offset) / 7) + 1;
        }

        #endregion

        #region lookup

        private static object? Indirect(Invocation c)
        {
            if (c.Has(1) && !c.Condition(1)) throw new UnsupportedFormulaException("INDIRECT with R1C1 references is not supported.");
            var text = Str(c.Value(0)).Trim();
            if (text == "") return ExcelError.Ref;
            if (text.Contains("[") && Regex.IsMatch(text, @"\][^\[\]]*!")) throw new UnsupportedFormulaException("References to other workbooks are not supported.");
            Node node;
            try { node = FormulaParser.Parse(text); }
            catch (UnsupportedFormulaException) { return ExcelError.Ref; }
            if (node is ReferenceNode { Sheet: { } sheet } && c.Calculator.Book.Find(sheet) == null) return ExcelError.Ref;
            if (node is not (ReferenceNode or NameNode or TableNode or BinaryNode { Operator: ":" })) return ExcelError.Ref;
            return c.Calculator.Evaluate(node, c.Scope) is CellRange range ? range : ExcelError.Ref;
        }

        private static object Offset(Invocation c)
        {
            var range = c.Range(0);
            var a = range.Area;
            double Part(int i, double fallback) => Math.Truncate(c.Number(i, fallback));
            double height = Part(3, a.Row2 - a.Row1 + 1), width = Part(4, a.Column2 - a.Column1 + 1);
            if (height == 0 || width == 0) return ExcelError.Ref;
            double row = a.Row1 + Part(1, 0), column = a.Column1 + Part(2, 0);
            // A negative size extends up or to the left.
            double lastRow = row + height - Math.Sign(height), lastColumn = column + width - Math.Sign(width);
            if (Math.Min(row, lastRow) < 1 || Math.Min(column, lastColumn) < 1 || Math.Max(row, lastRow) > ExcelOperator.MAX_ROW_COUNT || Math.Max(column, lastColumn) > ExcelOperator.MAX_COLUMN) return ExcelError.Ref;
            return range with { Area = new CellArea((int)Math.Min(row, lastRow), (int)Math.Min(column, lastColumn), (int)Math.Max(row, lastRow), (int)Math.Max(column, lastColumn)) };
        }

        private static object? PivotData(Invocation c)
        {
            if (c.Raw(0) is CellRange) throw new UnsupportedFormulaException("GETPIVOTDATA with the arguments of old versions of Excel is not supported.");
            if (c.Value(0) is ExcelError error) return error;
            if (c.Raw(1) is not CellRange table || c.Count % 2 != 0) return ExcelError.Ref;
            var pairs = new List<(string, object?)>();
            for (int i = 2; i < c.Count; i += 2)
            {
                if (c.Value(i) is ExcelError or null) return c.Value(i) ?? ExcelError.Ref;
                if (c.Value(i + 1) is ExcelError wrong) return wrong;
                pairs.Add((Str(c.Value(i)), c.Value(i + 1)));
            }
            if (PivotStore.Find(table.Sheet, table.Area.Row1, table.Area.Column1, Str(c.Value(0)), pairs) is not var (row, column)) return ExcelError.Ref;
            return c.Calculator.Scalar(table with { Area = new CellArea(row, column, row, column) }, c.Scope) ?? 0d;
        }

        private static object? LookupInOrder(Invocation c)
        {
            var source = c.RawArray(1);
            var keys = c.Calculator.Array(source is CellRange r ? Trim(c, r) : source, c.Scope);
            object? results = c.Has(2) ? c.RawArray(2) : source;
            bool vertical = keys.GetLength(0) >= keys.GetLength(1);
            if (c.Has(2) && Math.Min(keys.GetLength(0), keys.GetLength(1)) != 1) return ExcelError.NA;
            var list = c.Calculator.ListOf(Pick(c, source is CellRange s ? Trim(c, s) : source, vertical ? null : 0, vertical ? 0 : null), c.Scope);
            int index = Find(c.Value(0), list, 1, wildcards: false);
            if (index < 0) return ExcelError.NA;
            // The array form takes the last row or column of the same area; a separate result list has its own direction.
            var (rows, columns) = results is CellRange k ? (k.Area.Row2 - k.Area.Row1 + 1, k.Area.Column2 - k.Area.Column1 + 1) : results is object?[,] m ? (m.GetLength(0), m.GetLength(1)) : (1, 1);
            if (c.Has(2)) return c.Calculator.Scalar(rows == 1 ? Pick(c, results, 0, index) : Pick(c, results, index, 0), c.Scope);
            return c.Calculator.Scalar(vertical ? Pick(c, results, index, columns - 1) : Pick(c, results, rows - 1, index), c.Scope);
        }

        #endregion

        #region dynamic arrays

        private static object?[,] Lines(object?[,] source, IReadOnlyList<int> chosen, bool byRow)
        {
            var result = new object?[byRow ? chosen.Count : source.GetLength(0), byRow ? source.GetLength(1) : chosen.Count];
            for (int r = 0; r < result.GetLength(0); r++) for (int k = 0; k < result.GetLength(1); k++) result[r, k] = byRow ? source[chosen[r], k] : source[r, chosen[k]];
            return result;
        }

        private static ErrorResult NoItems => new(ExcelError.Calc);

        private static int CompareForSort(object? a, object? b, int order)
        {
            if (a is ExcelError || b is ExcelError) throw new UnsupportedFormulaException("Sorting errors is not supported.");
            // Blanks come last in either order.
            if (a == null || b == null) return (a == null ? 1 : 0) - (b == null ? 1 : 0);
            return Values.Compare(a, b) * order;
        }

        private static int Order(object? value) => (value == null ? 1 : Num(value)) switch { 1 => 1, -1 => -1, _ => throw Bad(ExcelError.Value) };

        private static object? Filter(Invocation c)
        {
            object?[,] source = c.ArrayExpression(0), include = c.ArrayExpression(1);
            bool byRow = include.GetLength(1) == 1 && include.GetLength(0) == source.GetLength(0);
            if (!byRow && !(include.GetLength(0) == 1 && include.GetLength(1) == source.GetLength(1))) return ExcelError.Value;
            var chosen = include.Cast<object?>().Select((v, i) => (v, i)).Where(p => (bool)Check(Values.Condition(p.v))!).Select(p => p.i).ToList();
            return chosen.Count > 0 ? Lines(source, chosen, byRow) : c.IsOmitted(2) ? throw NoItems : c.Raw(2);
        }

        private static object Unique(Invocation c)
        {
            var source = c.ArrayExpression(0);
            bool byRow = c.IsOmitted(1) || !c.Condition(1), once = !c.IsOmitted(2) && c.Condition(2);
            int count = source.GetLength(byRow ? 0 : 1), size = source.GetLength(byRow ? 1 : 0);
            object? Item(int line, int i) => byRow ? source[line, i] : source[i, line];
            bool Same(int a, int b) => Enumerable.Range(0, size).All(i => (Item(a, i), Item(b, i)) switch
            {
                (null, null) => true,
                (null, _) or (_, null) => false,
                (ExcelError x, var y) => x.Equals(y),
                (_, ExcelError) => false,
                var (x, y) => Values.AreEqual(x, y),
            });
            var groups = new List<(int first, int count)>();
            var known = new Dictionary<int, List<int>>();
            for (int line = 0; line < count; line++)
            {
                var hash = new HashCode();
                for (int i = 0; i < size; i++) hash.Add(Values.HashOf(Item(line, i)));
                int key = hash.ToHashCode();
                if (!known.TryGetValue(key, out var candidates)) known[key] = candidates = [];
                int found = candidates.FindIndex(g => Same(groups[g].first, line));
                if (found >= 0)
                {
                    var (first, times) = groups[candidates[found]];
                    groups[candidates[found]] = (first, times + 1);
                    continue;
                }
                candidates.Add(groups.Count);
                groups.Add((line, 1));
            }
            var chosen = groups.Where(g => !once || g.count == 1).Select(g => g.first).ToList();
            return chosen.Count > 0 ? Lines(source, chosen, byRow) : throw NoItems;
        }

        private static object? Let(Invocation c)
        {
            if (c.Count % 2 == 0) throw new UnsupportedFormulaException("LET has an unexpected number of arguments.");
            var scope = c.Scope;
            for (int i = 0; i + 1 < c.Count; i += 2)
            {
                if (c.Argument(i) is not NameNode { Sheet: null } name) throw new UnsupportedFormulaException("LET needs names.");
                var names = new Dictionary<string, object?>(scope.Names ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase);
                var value = c.Calculator.Evaluate(c.Argument(i + 1), scope);
                if (value is object?[,] && !scope.IsArrayFormula) throw new UnsupportedFormulaException("Arrays in LET need an array formula.");
                names[name.Name] = value;
                scope = scope with { Names = names };
            }
            return c.Calculator.Evaluate(c.Argument(c.Count - 1), scope);
        }

        #endregion

        private static void RegisterTexts()
        {
            const int Many = 255;

            // Texts. ASC, JIS and the functions counting bytes work as in Japanese Excel, like TRIM.
            Scalar("ASC", 1, 1, (v, _) => ToHalf(Str(v[0])));
            Scalar("DBCS", 1, 1, (v, _) => ToFull(Str(v[0])));
            Scalar("LENB", 1, 1, (v, _) => (double)Str(v[0]).Sum(Bytes));
            Scalar("LEFTB", 1, 2, (v, _) => Slot(Num(v, 1, 1)) is >= 0 and var n ? CutBytes(Str(v[0]), 0, n) : ExcelError.Value);
            Scalar("RIGHTB", 1, 2, (v, _) => Slot(Num(v, 1, 1)) is >= 0 and var n && Str(v[0]) is var s && s.Sum(Bytes) is var all ? CutBytes(s, Math.Max(0, all - n), n) : ExcelError.Value);
            Scalar("MIDB", 3, 3, (v, _) => Math.Floor(Num(v[1])) is >= 1 and var start && Math.Floor(Num(v[2])) is >= 0 and var n ? CutBytes(Str(v[0]), start - 1, n) : ExcelError.Value);
            Scalar("PROPER", 1, 1, (v, _) =>
            {
                var s = Str(v[0]).ToLowerInvariant().ToCharArray();
                for (int i = 0; i < s.Length; i++) if (i == 0 || !char.IsLetter(s[i - 1])) s[i] = char.ToUpperInvariant(s[i]);
                return new string(s);
            });
            Scalar("CLEAN", 1, 1, (v, _) => string.Concat(Str(v[0]).Where(ch => !char.IsControl(ch) || ch == '\u007f')));
            Scalar("CHAR", 1, 1, (v, _) => Math.Truncate(Num(v[0])) switch
            {
                >= 1 and <= 127 and var n => ((char)n).ToString(),
                >= 128 and <= 255 => throw new UnsupportedFormulaException("CHAR above 127 depends on the locale."),
                _ => ExcelError.Value,
            });
            Scalar("CODE", 1, 1, (v, _) => Str(v[0]) switch
            {
                "" => ExcelError.Value,
                [<= (char)127 and var ch, ..] => (double)ch,
                _ => throw new UnsupportedFormulaException("CODE of characters beyond ASCII depends on the locale."),
            });
            Scalar("UNICHAR", 1, 1, (v, _) => Math.Truncate(Num(v[0])) switch
            {
                0 or < 0 or > 1114111 => ExcelError.Value,
                >= 0xD800 and <= 0xDFFF => ExcelError.NA,
                0xFFFE or 0xFFFF => ExcelError.NA,
                var n => char.ConvertFromUtf32((int)n),
            });
            Scalar("UNICODE", 1, 1, (v, _) => Str(v[0]) is { Length: > 0 } s ? (double)char.ConvertToUtf32(s, 0) : ExcelError.Value);
            Scalar("FIXED", 1, 3, (v, _) => Separated(Num(v[0]), Digits(Num(v, 1, 2)), v.Length < 3 || v[2] == Omitted || !(bool)Check(Values.Condition(v[2]))!), passOmitted: true);
            Scalar("NUMBERVALUE", 1, 3, (v, _) =>
            {
                string text = Regex.Replace(Str(v[0]), @"\s", ""), point = v.Length > 1 ? Str(v[1]) : ".", group = v.Length > 2 ? Str(v[2]) : ",";
                if (point == "" || group == "" || point[0] == group[0]) return ExcelError.Value;
                if (text == "") return 0d;
                int percent = text.Length - text.TrimEnd('%').Length;
                text = text.TrimEnd('%');
                int decimals = text.IndexOf(point[0]);
                if (decimals >= 0 && text.IndexOf(group[0], decimals) >= 0) return ExcelError.Value;
                text = text.Replace(group[..1], "").Replace(point[0], '.');
                return Regex.IsMatch(text, @"^[+-]?([0-9]+\.?[0-9]*|\.[0-9]+)([eE][+-]?[0-9]+)?$") ? double.Parse(text, CultureInfo.InvariantCulture) / Math.Pow(100, percent) : ExcelError.Value;
            });
            Scalar("NUMBERSTRING", 2, 2, (v, _) => Num(v[0]) is >= 0 and < 1e15 and var n && Math.Truncate(Num(v[1])) is >= 1 and <= 3 and var kind ? InKanji(n, (int)kind) : ExcelError.Num);
            Scalar("ENCODEURL", 1, 1, (v, _) => Uri.EscapeDataString(Str(v[0])).Replace("~", "%7E"));
            General("HYPERLINK", 1, 2, c => c.Value(c.Count - 1) ?? 0d);

            // Dates
            Scalar("DATEVALUE", 1, 1, (v, _) => v[0] is not string text ? ExcelError.Value : Values.Date(text) is { } d ? Math.Floor(d) : text.Any(char.IsDigit) ? throw new UnsupportedFormulaException($"Reading '{text}' as a date depends on the locale.") : ExcelError.Value);
            Scalar("DATEDIF", 3, 3, (v, book) => DateDifference(WholeDay(v[0]), WholeDay(v[1]), Str(v[2]), book));
            Scalar("DAYS360", 2, 3, (v, book) => Days360(YearMonthDay(WholeDay(v[0]), book), YearMonthDay(WholeDay(v[1]), book), v.Length > 2 && (bool)Check(Values.Condition(v[2]))!));
            Scalar("YEARFRAC", 2, 3, (v, book) => v.Length > 2 && v[2] is double and (< 0 or >= 5) ? ExcelError.Num : YearShare(WholeDay(v[0]), WholeDay(v[1]), (int)Math.Truncate(Num(v, 2, 0)), book), passOmitted: true);
            Scalar("ISOWEEKNUM", 1, 1, (v, book) => IsoWeek(WholeDay(v[0]), book));
            Scalar("WEEKNUM", 1, 2, (v, book) => WeekNumber(WholeDay(v[0]), Math.Truncate(Num(v, 1, 1)), book), passOmitted: true);
            General("NETWORKDAYS", 2, 3, c => WorkingDays(c, [false, false, false, false, false, true, true], 2));
            General("NETWORKDAYS.INTL", 2, 4, c => WorkingDays(c, Weekend(c, 2), 3));
            General("WORKDAY", 2, 3, c => WorkingDay(c, [false, false, false, false, false, true, true], 2));
            General("WORKDAY.INTL", 2, 4, c => WorkingDay(c, Weekend(c, 2), 3));

            // Information
            Scalar("ISEVEN", 1, 1, (v, _) => v[0] is bool ? ExcelError.Value : Math.Truncate(Num(v[0]) + Math.Sign(Num(v[0])) / 4294967296d) % 2 == 0);
            Scalar("ISODD", 1, 1, (v, _) => v[0] is bool ? ExcelError.Value : Math.Truncate(Num(v[0]) + Math.Sign(Num(v[0])) / 4294967296d) % 2 != 0);
            Scalar("ERROR.TYPE", 1, 1, (v, _) => v[0] is ExcelError e && Array.IndexOf(["#NULL!", "#DIV/0!", "#VALUE!", "#REF!", "#NAME?", "#NUM!", "#N/A", "", "#SPILL!", "", "", "", "", "#CALC!"], e.Code) is >= 0 and var i ? i + 1d : ExcelError.NA, passErrors: true);
            General("TYPE", 1, 1, c => c.RawArray(0) switch
            {
                object?[,] when c.Argument(0) is CallNode { Function: "INDEX" } || c.Scope.IsArrayFormula => throw new UnsupportedFormulaException("TYPE of a calculated array is not supported."),
                object?[,] { Length: > 1 } or CellRange { Area.IsSingleCell: false } => 64d,
                var raw => c.Calculator.Scalar(raw, c.Scope) switch { string => 2d, bool => 4d, ExcelError => 16d, _ => 1d },
            });
            General("ISREF", 1, 1, c => c.Raw(0) is CellRange);
            General("ISFORMULA", 1, 1, c => c.Range(0) is var r && r.Sheet.Peek(r.Area.Row1, r.Area.Column1)?.CellFormula != null);
            General("SHEET", 0, 1, c =>
            {
                if (c.Count == 0) return c.Scope.Sheet == null ? ExcelError.NA : c.Calculator.Book.PositionOf(c.Scope.Sheet) + 1d;
                return c.Raw(0) switch
                {
                    CellRange r => c.Calculator.Book.PositionOf(r.Sheet) + 1d,
                    string name when c.Calculator.Book.Find(name) is { } sheet => c.Calculator.Book.PositionOf(sheet) + 1d,
                    _ => ExcelError.NA,
                };
            });
            General("SHEETS", 0, 1, c => c.Count == 0 ? c.Calculator.Book.Xml.Sheets!.ChildElements.Count : c.Range(0) is not null ? 1d : 0d);

            // Lookup
            General("INDIRECT", 1, 2, Indirect);
            General("OFFSET", 3, 5, c => Offset(c));
            General("GETPIVOTDATA", 2, 254, PivotData);
            General("LOOKUP", 2, 3, LookupInOrder);
            Scalar("ADDRESS", 2, 5, (v, _) =>
            {
                double row = Slot(Num(v[0])), column = Slot(Num(v[1])), kind = Slot(Num(v, 2, 1));
                if (row is < 1 or > ExcelOperator.MAX_ROW_COUNT || column is < 1 or > ExcelOperator.MAX_COLUMN || kind is < 1 or > 4) return ExcelError.Value;
                if (v.Length > 3 && v[3] != Omitted && !(bool)Check(Values.Condition(v[3]))!) throw new UnsupportedFormulaException("ADDRESS with R1C1 references is not supported.");
                var cell = (kind is 1 or 3 ? "$" : "") + ExcelFunctions.GetColumnName((int)column) + (kind is 1 or 2 ? "$" : "") + (int)row;
                return v.Length < 5 ? cell : (v[4] == Omitted || v[4] is null or "" ? "" : FormulaRewriter.QuoteSheet(Str(v[4]))) + "!" + cell;
            }, passOmitted: true);
            General("TRANSPOSE", 1, 1, c =>
            {
                if (!c.Scope.IsArrayFormula) return ExcelError.Value;
                var source = c.ArrayExpression(0);
                var result = new object?[source.GetLength(1), source.GetLength(0)];
                for (int r = 0; r < result.GetLength(0); r++) for (int k = 0; k < result.GetLength(1); k++) result[r, k] = source[k, r];
                return result;
            });

            // Dynamic arrays
            General("FILTER", 2, 3, Filter);
            General("UNIQUE", 1, 3, Unique);
            General("SORT", 1, 4, c =>
            {
                var source = c.ArrayExpression(0);
                bool byRow = c.IsOmitted(3) || !c.Condition(3);
                int size = source.GetLength(byRow ? 1 : 0);
                var keys = (c.IsOmitted(1) ? [1d] : c.ArrayExpression(1).Cast<object?>().Select(Num)).Select(k => (int)k - 1).ToList();
                var orders = c.IsOmitted(2) ? [1] : c.ArrayExpression(2).Cast<object?>().Select(Order).ToList();
                if (keys.Any(k => k < 0 || k >= size) || orders.Count != 1 && orders.Count != keys.Count) return ExcelError.Value;
                var lines = Enumerable.Range(0, source.GetLength(byRow ? 0 : 1)).ToList();
                object? Item(int line, int k) => byRow ? source[line, k] : source[k, line];
                return Lines(source, Sorted(lines, (a, b) => keys.Select((k, i) => CompareForSort(Item(a, k), Item(b, k), orders[orders.Count == 1 ? 0 : i])).FirstOrDefault(o => o != 0)), byRow);
            });
            General("SORTBY", 2, Many, c =>
            {
                var source = c.ArrayExpression(0);
                var keys = new List<(object?[] values, int order)>();
                bool? byRow = null;
                for (int i = 1; i < c.Count; i += 2)
                {
                    var key = c.ArrayExpression(i);
                    bool rows = key.GetLength(1) == 1 && key.GetLength(0) == source.GetLength(0);
                    if (!rows && !(key.GetLength(0) == 1 && key.GetLength(1) == source.GetLength(1)) || byRow != null && byRow != rows) return ExcelError.Value;
                    byRow = rows;
                    keys.Add((key.Cast<object?>().ToArray(), c.IsOmitted(i + 1) ? 1 : Order(c.Value(i + 1))));
                }
                var lines = Enumerable.Range(0, source.GetLength(byRow!.Value ? 0 : 1)).ToList();
                return Lines(source, Sorted(lines, (a, b) => keys.Select(k => CompareForSort(k.values[a], k.values[b], k.order)).FirstOrDefault(o => o != 0)), byRow.Value);
            });
            General("SEQUENCE", 1, 4, c =>
            {
                double rows = Math.Truncate(c.Number(0, 1)), columns = Math.Truncate(c.Number(1, 1)), start = c.Number(2, 1), step = c.Number(3, 1);
                if (rows < 0 || columns < 0) return ExcelError.Value;
                if (rows == 0 || columns == 0) throw NoItems;
                if (rows * columns > 1_000_000) throw new UnsupportedFormulaException("The sequence is too long.");
                var result = new object?[(int)rows, (int)columns];
                for (int r = 0; r < rows; r++) for (int k = 0; k < columns; k++) result[r, k] = start + (r * columns + k) * step;
                return result;
            });
            General("LET", 3, Many, Let);

            static List<int> Sorted(List<int> lines, Func<int, int, int> compare) => lines.OrderBy(i => i, Comparer<int>.Create((a, b) => compare(a, b))).ToList();
        }
    }
}
