using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    public enum SheetVisibility
    {
        Visible,
        /// <summary>Hidden; the user can show it again.</summary>
        Hidden,
        /// <summary>Hidden, and not offered to the user for showing.</summary>
        VeryHidden,
    }

    /// <summary>What the user may still do on a protected sheet.</summary>
    [Flags]
    public enum SheetPermissions
    {
        None = 0,
        SelectLockedCells = 1,
        SelectUnlockedCells = 1 << 1,
        FormatCells = 1 << 2,
        FormatColumns = 1 << 3,
        FormatRows = 1 << 4,
        InsertColumns = 1 << 5,
        InsertRows = 1 << 6,
        InsertHyperlinks = 1 << 7,
        DeleteColumns = 1 << 8,
        DeleteRows = 1 << 9,
        Sort = 1 << 10,
        AutoFilter = 1 << 11,
        PivotTables = 1 << 12,
        EditObjects = 1 << 13,
        EditScenarios = 1 << 14,
        /// <summary>Selecting cells only, as Excel suggests.</summary>
        Default = SelectLockedCells | SelectUnlockedCells,
        All = (1 << 15) - 1,
    }

    public partial class Sheet
    {
        #region view

        /// <summary>Keep the first rows and columns in place while scrolling. Zero for both releases them.</summary>
        public void FreezePanes(int rows, int columns)
        {
            if (rows is < 0 or >= ExcelOperator.MAX_ROW_COUNT) throw new ArgumentOutOfRangeException(nameof(rows), rows, "The number of rows is outside the sheet.");
            if (columns is < 0 or >= ExcelOperator.MAX_COLUMN) throw new ArgumentOutOfRangeException(nameof(columns), columns, "The number of columns is outside the sheet.");
            var view = _sheet.View;
            var active = view.Elements<S.Selection>().LastOrDefault();
            string cell = active?.ActiveCell?.Value ?? "A1", selected = active?.SequenceOfReferences?.InnerText ?? cell;
            view.RemoveAllChildren<S.Pane>();
            view.RemoveAllChildren<S.Selection>();
            S.Selection Selection() => new() { ActiveCell = cell, SequenceOfReferences = new ListValue<StringValue> { InnerText = selected } };
            if (rows == 0 && columns == 0)
            {
                view.AddChild(Selection());
                return;
            }
            // The frozen part starts at the first cell, wherever the sheet was scrolled to.
            view.TopLeftCell = null;
            var corner = rows > 0 && columns > 0 ? S.PaneValues.BottomRight : rows > 0 ? S.PaneValues.BottomLeft : S.PaneValues.TopRight;
            view.AddChild(new S.Pane
            {
                HorizontalSplit = columns > 0 ? columns : null,
                VerticalSplit = rows > 0 ? rows : null,
                TopLeftCell = ExcelFunctions.GetColumnName(columns + 1) + (rows + 1),
                ActivePane = corner,
                State = S.PaneStateValues.Frozen,
            });
            if (rows > 0 && columns > 0)
            {
                view.AddChild(new S.Selection { Pane = S.PaneValues.TopRight });
                view.AddChild(new S.Selection { Pane = S.PaneValues.BottomLeft });
            }
            var last = Selection();
            last.Pane = corner;
            view.AddChild(last);
        }

        public int FrozenRows => _sheet.View.Pane is { } pane && IsFrozen(pane) ? (int)(pane.VerticalSplit?.Value ?? 0) : 0;
        public int FrozenColumns => _sheet.View.Pane is { } pane && IsFrozen(pane) ? (int)(pane.HorizontalSplit?.Value ?? 0) : 0;
        private static bool IsFrozen(S.Pane pane) => pane.State?.InnerText is "frozen" or "frozenSplit";

        /// <summary>The magnification on screen in percent, from 10 to 400.</summary>
        public int Zoom
        {
            get => (int)(_sheet.View.ZoomScale?.Value ?? 100);
            set
            {
                if (value is < 10 or > 400) throw new ArgumentOutOfRangeException(nameof(value), value, "The zoom must be from 10 to 400.");
                _sheet.View.ZoomScale = (uint)value;
                _sheet.View.ZoomScaleNormal = (uint)value;
            }
        }

        /// <summary>Whether grid lines are shown on screen. For printing see <see cref="PageSetup.PrintsGridLines"/>.</summary>
        public bool ShowsGridLines { get => _sheet.View.ShowGridLines?.Value != false; set => _sheet.View.ShowGridLines = value ? null : false; }

        /// <summary>Whether row numbers and column letters are shown on screen.</summary>
        public bool ShowsHeadings { get => _sheet.View.ShowRowColHeaders?.Value != false; set => _sheet.View.ShowRowColHeaders = value ? null : false; }

        public bool ShowsZeros { get => _sheet.View.ShowZeros?.Value != false; set => _sheet.View.ShowZeros = value ? null : false; }

        /// <summary>Whether column A is on the right.</summary>
        public bool IsRightToLeft { get => _sheet.View.RightToLeft?.Value == true; set => _sheet.View.RightToLeft = value ? true : null; }

        /// <summary>The color of the sheet's tab, or null for none.</summary>
        public Color? TabColor
        {
            get => _sheet.Book.Styles.Resolve(_sheet.Xml.SheetProperties?.TabColor);
            set
            {
                if (value == null && _sheet.Xml.SheetProperties == null) return;
                (_sheet.Xml.SheetProperties ??= new S.SheetProperties()).TabColor = value is { } color ? new S.TabColor { Rgb = StyleStore.Argb(color) } : null;
            }
        }

        public SheetVisibility Visibility
        {
            get => _sheet.Entry.State?.InnerText switch { "hidden" => SheetVisibility.Hidden, "veryHidden" => SheetVisibility.VeryHidden, _ => SheetVisibility.Visible };
            set
            {
                if (value == Visibility) return;
                if (value != SheetVisibility.Visible)
                {
                    var next = _sheet.Entry.ElementsAfter().Concat(_sheet.Entry.ElementsBefore().Reverse()).OfType<S.Sheet>().FirstOrDefault(s => s.State == null || s.State.InnerText == "visible")
                        ?? throw new InvalidOperationException("A workbook must keep at least one visible sheet.");
                    // Excel shows the active sheet even if it is hidden, so another one has to take over.
                    if ((_sheet.Book.Xml.BookViews?.GetFirstChild<S.WorkbookView>()?.ActiveTab?.Value ?? 0) == _sheet.Book.PositionOf(_sheet)
                        && _sheet.Book.Sheets.FirstOrDefault(s => s.Entry == next) is { } other) _sheet.Book.Activate(other);
                }
                _sheet.Entry.State = value switch { SheetVisibility.Hidden => S.SheetStateValues.Hidden, SheetVisibility.VeryHidden => S.SheetStateValues.VeryHidden, _ => null };
            }
        }

        /// <summary>The 1-based position among all sheets. Setting it moves the sheet.</summary>
        public int Index
        {
            get => _sheet.Book.PositionOf(_sheet) + 1;
            set
            {
                int count = _sheet.Book.Xml.Sheets!.ChildElements.Count;
                if (value < 1 || value > count) throw new ArgumentOutOfRangeException(nameof(value), value, $"The position must be from 1 to {count}.");
                _sheet.Book.MoveSheet(_sheet, value - 1);
            }
        }

        #endregion

        #region rows and columns

        public void HideRow(int row, int count = 1) => SetRows(row, count, r => r.Hidden = true);
        public void ShowRow(int row, int count = 1) => SetRows(row, count, r => r.Hidden = null, onlyExisting: true);
        public bool IsRowHidden(int row) => _sheet.FindRow(row)?.Hidden?.Value == true;

        public void HideColumn(int column, int count = 1) => SetColumns(column, count, c => c.Hidden = true);
        public void ShowColumn(int column, int count = 1) => SetColumns(column, count, c => c.Hidden = null, onlyExisting: true);
        public bool IsColumnHidden(int column) => _sheet.FindColumn(column)?.Hidden?.Value == true;

        private void SetRows(int row, int count, Action<S.Row> set, bool onlyExisting = false)
        {
            _sheet.Anchors.Remember();
            for (int r = row; r < row + count; r++)
            {
                if (onlyExisting && _sheet.FindRow(r) == null) continue;
                set(_sheet.GetOrCreateRow(r));
            }
            _sheet.Book.Touch(); // SUBTOTAL may leave hidden rows out
        }

        private void SetColumns(int column, int count, Action<S.Column> set, bool onlyExisting = false)
        {
            if (column < 1 || column + count - 1 > ExcelOperator.MAX_COLUMN) throw new ArgumentOutOfRangeException(nameof(column), column, "Column is outside the sheet.");
            _sheet.Anchors.Remember();
            for (int c = column; c < column + count; c++)
            {
                if (onlyExisting && _sheet.FindColumn(c) == null) continue;
                set(_sheet.GetOrCreateColumn(c));
            }
        }

        private const int MaxOutline = 7;

        /// <summary>Group rows so that they can be folded, up to seven levels deep.</summary>
        public void GroupRows(int row, int count, bool collapsed = false)
        {
            if (Enumerable.Range(row, count).Any(r => _sheet.FindRow(r)?.OutlineLevel?.Value >= MaxOutline)) throw new InvalidOperationException($"Rows can be grouped {MaxOutline} levels deep.");
            SetRows(row, count, r =>
            {
                r.OutlineLevel = (byte)((r.OutlineLevel?.Value ?? 0) + 1);
                if (collapsed) r.Hidden = true;
            });
            if (collapsed) _sheet.GetOrCreateRow(SummaryPosition(_sheet.Xml.SheetProperties?.OutlineProperties?.SummaryBelow, row, count)).Collapsed = true;
            SyncOutline();
        }

        /// <summary>Take rows out of their innermost group. Folded rows stay hidden; see <see cref="ShowRow"/>.</summary>
        public void UngroupRows(int row, int count)
        {
            SetRows(row, count, r => r.OutlineLevel = r.OutlineLevel?.Value > 1 ? (byte)(r.OutlineLevel.Value - 1) : null, onlyExisting: true);
            if (_sheet.FindRow(SummaryPosition(_sheet.Xml.SheetProperties?.OutlineProperties?.SummaryBelow, row, count)) is { } summary) summary.Collapsed = null;
            SyncOutline();
        }

        /// <summary>Group columns so that they can be folded, up to seven levels deep.</summary>
        public void GroupColumns(int column, int count, bool collapsed = false)
        {
            if (Enumerable.Range(column, count).Any(c => _sheet.FindColumn(c)?.OutlineLevel?.Value >= MaxOutline)) throw new InvalidOperationException($"Columns can be grouped {MaxOutline} levels deep.");
            SetColumns(column, count, c =>
            {
                c.OutlineLevel = (byte)((c.OutlineLevel?.Value ?? 0) + 1);
                if (collapsed) c.Hidden = true;
            });
            if (collapsed) _sheet.GetOrCreateColumn(SummaryPosition(_sheet.Xml.SheetProperties?.OutlineProperties?.SummaryRight, column, count)).Collapsed = true;
            SyncOutline();
        }

        public void UngroupColumns(int column, int count)
        {
            SetColumns(column, count, c => c.OutlineLevel = c.OutlineLevel?.Value > 1 ? (byte)(c.OutlineLevel.Value - 1) : null, onlyExisting: true);
            if (_sheet.FindColumn(SummaryPosition(_sheet.Xml.SheetProperties?.OutlineProperties?.SummaryRight, column, count)) is { } summary) summary.Collapsed = null;
            SyncOutline();
        }

        /// <summary>The row or column with the button of a group: the one after it unless set otherwise.</summary>
        private static int SummaryPosition(BooleanValue? after, int first, int count) => after?.Value == false && first > 1 ? first - 1 : first + count;

        /// <summary>Tell Excel how much room the outline symbols need.</summary>
        private void SyncOutline()
        {
            var format = _sheet.Xml.SheetFormatProperties ??= new S.SheetFormatProperties { DefaultRowHeight = _sheet.DefaultRowHeight };
            byte rows = _sheet.Data.Elements<S.Row>().Select(r => r.OutlineLevel?.Value ?? 0).DefaultIfEmpty((byte)0).Max();
            byte columns = (_sheet.Xml.GetFirstChild<S.Columns>()?.Elements<S.Column>() ?? []).Select(c => c.OutlineLevel?.Value ?? 0).DefaultIfEmpty((byte)0).Max();
            format.OutlineLevelRow = rows > 0 ? rows : null;
            format.OutlineLevelColumn = columns > 0 ? columns : null;
        }

        #endregion

        #region protection

        public bool IsProtected => _sheet.Xml.GetFirstChild<S.SheetProtection>()?.Sheet?.Value == true;

        /// <summary>
        /// Protect the sheet against changes in Excel; this library can still edit it. This prevents mistakes, but the
        /// content stays readable. To keep a file secret, save it with a password.
        /// </summary>
        public void Protect(string password = "", SheetPermissions permissions = SheetPermissions.Default)
        {
            _sheet.Xml.RemoveAllChildren<S.SheetProtection>();
            // The file states what is forbidden; most things are unless it says otherwise.
            BooleanValue? Locked(SheetPermissions permission) => permissions.HasFlag(permission) ? false : null;
            BooleanValue? Forbidden(SheetPermissions permission) => permissions.HasFlag(permission) ? null : true;
            var protection = new S.SheetProtection
            {
                Sheet = true,
                Objects = Forbidden(SheetPermissions.EditObjects),
                Scenarios = Forbidden(SheetPermissions.EditScenarios),
                SelectLockedCells = Forbidden(SheetPermissions.SelectLockedCells),
                SelectUnlockedCells = Forbidden(SheetPermissions.SelectUnlockedCells),
                FormatCells = Locked(SheetPermissions.FormatCells),
                FormatColumns = Locked(SheetPermissions.FormatColumns),
                FormatRows = Locked(SheetPermissions.FormatRows),
                InsertColumns = Locked(SheetPermissions.InsertColumns),
                InsertRows = Locked(SheetPermissions.InsertRows),
                InsertHyperlinks = Locked(SheetPermissions.InsertHyperlinks),
                DeleteColumns = Locked(SheetPermissions.DeleteColumns),
                DeleteRows = Locked(SheetPermissions.DeleteRows),
                Sort = Locked(SheetPermissions.Sort),
                AutoFilter = Locked(SheetPermissions.AutoFilter),
                PivotTables = Locked(SheetPermissions.PivotTables),
            };
            if (!string.IsNullOrEmpty(password))
            {
                var (salt, hash) = HashPassword(password);
                protection.AlgorithmName = "SHA-512";
                protection.SaltValue = salt;
                protection.HashValue = hash;
                protection.SpinCount = SpinCount;
            }
            _sheet.AddElement(protection);
        }

        /// <summary>Remove the protection. No password is needed.</summary>
        public void Unprotect() => _sheet.Xml.RemoveAllChildren<S.SheetProtection>();

        internal const uint SpinCount = 100000;

        internal static (string salt, string hash) HashPassword(string password)
        {
            if (password.Length > PackageEncryption.MaxPasswordLength) throw new ArgumentException($"Excel accepts passwords of up to {PackageEncryption.MaxPasswordLength} characters.", nameof(password));
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = SHA512.HashData([.. salt, .. Encoding.Unicode.GetBytes(password)]);
            var input = new byte[hash.Length + 4];
            for (int i = 0; i < SpinCount; i++)
            {
                hash.CopyTo(input, 0);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(hash.Length), i);
                SHA512.HashData(input, hash);
            }
            return (Convert.ToBase64String(salt), Convert.ToBase64String(hash));
        }

        #endregion
    }
}
