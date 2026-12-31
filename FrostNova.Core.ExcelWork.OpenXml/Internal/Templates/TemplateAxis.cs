namespace FrostNova.Core.ExcelWork.Internal.Templates
{
    /// <summary>Rows (or columns) of the template that are repeated together.</summary>
    internal sealed class Band(Tag tag, string place, int from)
    {
        public Tag Tag { get; } = tag;

        /// <summary>The cell with the mark, for messages.</summary>
        public string Place { get; } = place;
        public int From { get; } = from;
        public int To { get; set; } = from;
        public Band? Parent { get; set; }
        public List<Band> Children { get; } = new();

        /// <summary>Whether a blank copy stays when there is no data, because a table needs one.</summary>
        public bool KeepsOne { get; set; }

        public IEnumerable<Band> Upwards()
        {
            for (var b = this; b != null; b = b.Parent) yield return b;
        }
    }

    /// <summary>One copy of a band.</summary>
    internal sealed class Copy(Band band, Copy? parent, Scope scope, int index)
    {
        public Band Band { get; } = band;
        public Copy? Parent { get; } = parent;
        public Scope Scope { get; } = scope;
        public int Index { get; } = index;

        /// <summary>The lines it takes in the result. An empty one ends before it begins.</summary>
        public int First { get; set; }
        public int Last { get; set; }
    }

    /// <summary>
    /// Where the rows (or columns) of the template go. "Room" is the sheet with space for all copies, before the lines
    /// nobody needs are taken away; that is what positions refer to.
    /// </summary>
    internal sealed class TemplateAxis(string name)
    {
        public List<Band> Bands { get; } = new();

        private readonly Dictionary<Band, List<(int template, Copy? copy)>> _lines = new();
        private readonly Dictionary<int, List<(int line, Copy copy)>> _copies = new();
        private readonly Dictionary<Band, List<Copy>> _instances = new();
        private readonly Dictionary<(int, int), List<(int from, int to)>> _known = new();
        private Dictionary<int, Band> _deepest = new();

        /// <summary>Check that bands do not overlap, and sort them.</summary>
        public void Close(List<string> errors)
        {
            void Order(List<Band> bands)
            {
                bands.Sort((a, b) => a.From.CompareTo(b.From));
                for (int i = 1; i < bands.Count; i++)
                {
                    if (bands[i].From <= bands[i - 1].To) errors.Add($"{bands[i].Place}: '{bands[i].Tag.Expression!.Text}' and '{bands[i - 1].Tag.Expression!.Text}' share a {name}; whole {name}s are repeated, so put them one after the other");
                }
                foreach (var band in bands) Order(band.Children);
            }
            Order(Bands);
            void Mark(List<Band> bands)
            {
                foreach (var band in bands)
                {
                    for (int i = band.From; i <= band.To; i++) _deepest[i] = band;
                    Mark(band.Children);
                }
            }
            Mark(Bands);
        }

        /// <summary>Repeat the bands for the data.</summary>
        public void Build(Func<Band, Scope, List<Scope>> expand, Scope root)
        {
            int shift = 0;
            foreach (var top in Bands)
            {
                var lines = _lines[top] = new List<(int, Copy?)>();
                int start = top.From + shift;
                Repeat(top, null, root);
                shift += Math.Max(lines.Count, Size(top)) - Size(top);

                void Repeat(Band band, Copy? parent, Scope scope)
                {
                    int index = 0;
                    foreach (var one in expand(band, scope))
                    {
                        var copy = new Copy(band, parent, one, index++) { First = start + lines.Count };
                        int line = band.From;
                        foreach (var child in band.Children)
                        {
                            for (; line < child.From; line++) Add(line, copy);
                            Repeat(child, copy, one);
                            line = child.To + 1;
                        }
                        for (; line <= band.To; line++) Add(line, copy);
                        copy.Last = start + lines.Count - 1;
                        if (!_instances.TryGetValue(band, out var all)) _instances[band] = all = new();
                        all.Add(copy);
                    }
                }

                void Add(int template, Copy copy)
                {
                    if (!_copies.TryGetValue(template, out var all)) _copies[template] = all = new();
                    all.Add((start + lines.Count, copy));
                    lines.Add((template, copy));
                }
            }
        }

        public int MostCopies => _instances.Values.Select(i => i.Count).DefaultIfEmpty(1).Max();

        public static int Size(Band band) => band.To - band.From + 1;
        public List<(int template, Copy? copy)> LinesOf(Band top) => _lines[top];
        public Band? BandAt(int template) => _deepest.GetValueOrDefault(template);
        public List<(int line, Copy copy)> CopiesOf(int template) => _copies.GetValueOrDefault(template) ?? [];
        public List<Copy> InstancesOf(Band band) => _instances.GetValueOrDefault(band) ?? [];

        /// <summary>The place in the room of a line outside of all bands, or of the first copy of one within.</summary>
        public int Place(int template)
        {
            int shift = 0;
            foreach (var band in Bands)
            {
                if (band.To >= template) break;
                shift += Math.Max(_lines[band].Count, Size(band)) - Size(band);
            }
            return template + shift;
        }

        /// <summary>The line of the template at a place in the room, where lines were inserted after each band.</summary>
        public int Original(int place)
        {
            int shift = 0;
            foreach (var band in Bands)
            {
                if (place - shift <= band.To) break;
                int extra = Math.Max(0, _lines[band].Count - Size(band));
                if (place - shift <= band.To + extra) return band.To;
                shift += extra;
            }
            return place - shift;
        }

        /// <summary>Whether lines of the template lie in a band at either end, so that a reference to them changes.</summary>
        public bool Touches(int from, int to) => BandAt(from) != null || BandAt(to) != null;

        /// <summary>The copies of a span, one for each copy of the innermost band that holds all of it; otherwise the span as it has grown.</summary>
        public List<(int from, int to, Copy? copy)> Spread(int from, int to)
        {
            if (Common(from, to) is not { } band) return [(Edge(from, null, first: true), Edge(to, null, first: false), null)];
            return InstancesOf(band).Where(c => c.First <= c.Last).Select(c => (from: Edge(from, c, true), to: Edge(to, c, false), copy: (Copy?)c)).Where(s => s.from <= s.to).ToList();
        }

        private Band? Common(int from, int to)
        {
            if (BandAt(from) is not { } a || BandAt(to) is not { } b) return null;
            var others = b.Upwards().ToHashSet();
            return a.Upwards().FirstOrDefault(others.Contains);
        }

        /// <summary>The first or last copy of a line, within one copy of a band or anywhere.</summary>
        private int Edge(int template, Copy? within, bool first)
        {
            if (BandAt(template) == null) return Place(template);
            var all = CopiesOf(template);
            // The copies are in order, so those within are next to each other.
            int low = 0, high = all.Count;
            if (within != null)
            {
                low = Search(all, within.First);
                high = Search(all, within.Last + 1);
            }
            if (low < high) return first ? all[low].line : all[high - 1].line;
            // Nothing is left of the line: the span begins after it, or ends before.
            return within != null ? first ? within.First : within.Last : Place(template);
        }

        private static int Search(List<(int line, Copy copy)> all, int line)
        {
            int low = 0, high = all.Count;
            while (low < high)
            {
                int middle = (low + high) / 2;
                if (all[middle].line < line) low = middle + 1; else high = middle;
            }
            return low;
        }

        /// <summary>
        /// What a reference to lines of the template means in the result: from the same copy when it is seen from there,
        /// otherwise in all copies. Absolute lines always mean all copies, and half absolute ones those up to the own one.
        /// </summary>
        /// <param name="host">The copy that holds the formula, or null outside of all bands.</param>
        /// <param name="isDrawing">Whether it belongs to a chart or shape, whose references are always absolute and mean no more by it.</param>
        public List<(int from, int to)> Resolve(int from, int to, bool isFirstAbsolute, bool isLastAbsolute, Copy? host, bool isDrawing = false)
        {
            if (isDrawing) isFirstAbsolute = isLastAbsolute = false;
            else if (from == to && !isFirstAbsolute)
            {
                // The line above is the previous copy's, as when a cell is copied downwards.
                for (var c = host; c != null; c = c.Parent) if (from == c.Band.From - 1) return [(c.First - 1, c.First - 1)];
            }
            if (!Touches(from, to)) return [(Place(from), Place(to))];
            if (Common(from, to) is not { } band) return [(Edge(from, null, true), Edge(to, null, false))];

            var shared = host;
            while (shared != null && !band.Upwards().Contains(shared.Band)) shared = shared.Parent;
            if (shared != null && shared.Band == band && !(isFirstAbsolute && isLastAbsolute))
            {
                return [(Edge(from, isFirstAbsolute ? null : shared, true), Edge(to, isLastAbsolute ? null : shared, false))];
            }
            if (isFirstAbsolute && isLastAbsolute) shared = null;
            if (shared == null && _known.TryGetValue((from, to), out var known)) return known;

            var result = new List<(int from, int to)>();
            foreach (var copy in InstancesOf(band))
            {
                if (copy.First > copy.Last || shared != null && (copy.First < shared.First || copy.Last > shared.Last)) continue;
                var span = (from: Edge(from, copy, true), to: Edge(to, copy, false));
                if (span.from > span.to || from == to && !Has(from, copy)) continue;
                if (result.Count > 0 && result[^1].to + 1 == span.from) result[^1] = (result[^1].from, span.to);
                else result.Add(span);
            }
            if (shared == null) _known[(from, to)] = result;
            return result;
        }

        private bool Has(int template, Copy copy)
        {
            var all = CopiesOf(template);
            int i = Search(all, copy.First);
            return i < all.Count && all[i].line <= copy.Last;
        }

    }
}
