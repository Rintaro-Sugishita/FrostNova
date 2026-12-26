using System.Drawing;
using System.Globalization;
using DocumentFormat.OpenXml;
using FrostNova.Core.ExcelWork.Internal;
using A = DocumentFormat.OpenXml.Drawing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using X = DocumentFormat.OpenXml.Drawing.Spreadsheet;

namespace FrostNova.Core.ExcelWork
{
    /// <summary>The form controls of Excel, found there under Developer, Insert.</summary>
    public enum FormControlType
    {
        /// <summary>Runs a macro.</summary>
        Button,
        CheckBox,
        /// <summary>One of several choices. Those inside the same <see cref="GroupBox"/>, or outside all of them, belong together.</summary>
        OptionButton,
        /// <summary>A frame with a title. It keeps the option buttons that lie entirely inside it apart from others.</summary>
        GroupBox,
        DropDown,
        ListBox,
        Label,
        ScrollBar,
        Spinner,
    }

    public enum CheckState
    {
        Unchecked,
        Checked,
        /// <summary>Neither on nor off. The linked cell then holds #N/A.</summary>
        Mixed,
    }

    /// <summary>How many items of a list box can be chosen.</summary>
    public enum ListSelection
    {
        Single,
        /// <summary>Each click chooses an item or takes it back.</summary>
        Multiple,
        /// <summary>Several with Shift and Ctrl.</summary>
        Extended,
    }

    /// <summary>
    /// A form control. Its state is that of the linked cell, if there is one: reading it reads the cell, and setting it
    /// writes there, over a formula too, as a click in Excel does.
    /// </summary>
    public sealed class FormControl : ExcelDrawing
    {
        private readonly FormControlStore.Entry _entry;

        internal FormControl(SheetContext sheet, FormControlStore.Entry entry) : base(sheet, entry.Shape) => _entry = entry;

        private FormControlStore Store => Sheet.FormControls;

        public FormControlType Type => _entry.Type;

        private void Require(string member, params FormControlType[] types)
        {
            if (!types.Contains(Type)) throw new InvalidOperationException($"{member} is not available for '{Name}', which is a {Type}.");
        }

        private S.ControlProperties Look => (S.ControlProperties?)_entry.Look ?? _entry.Control.AppendChild(new S.ControlProperties());

        #region text

        /// <summary>The caption, "" for controls without one.</summary>
        public string Text
        {
            get => _entry.Text;
            set
            {
                Require(nameof(Text), FormControlType.Button, FormControlType.CheckBox, FormControlType.OptionButton, FormControlType.GroupBox, FormControlType.Label);
                SheetContext.CheckText(value);
                Sheet.Book.Touch();
                ReplaceText(_entry.Shape.TextBody ??= new X.TextBody(new A.BodyProperties(), new A.ListStyle(), new A.Paragraph()), value);
            }
        }

        /// <summary>Set the font of a button. Excel has no such setting for the other controls. What is left out stays.</summary>
        public void SetFont(string? name = null, double? size = null, bool? bold = null, bool? italic = null, Color? color = null)
        {
            Require(nameof(SetFont), FormControlType.Button);
            if (size is <= 0 or > 409) throw new ArgumentOutOfRangeException(nameof(size), size, null);
            foreach (var run in _entry.Shape.TextBody?.Descendants<A.Run>() ?? [])
            {
                var properties = run.RunProperties ??= new A.RunProperties();
                if (size is { } s) properties.FontSize = (int)Math.Round(s * 100);
                if (bold != null) properties.Bold = bold;
                if (italic != null) properties.Italic = italic;
                if (color is { } c)
                {
                    properties.RemoveAllChildren<A.SolidFill>();
                    properties.AddChild(new A.SolidFill(new A.RgbColorModelHex { Val = $"{c.R:X2}{c.G:X2}{c.B:X2}" }));
                }
                if (name == null) continue;
                properties.RemoveAllChildren<A.LatinFont>();
                properties.RemoveAllChildren<A.EastAsianFont>();
                properties.AddChild(new A.LatinFont { Typeface = name });
                properties.AddChild(new A.EastAsianFont { Typeface = name });
            }
        }

        #endregion

        #region state

        /// <summary>Whether a check box or option button is on.</summary>
        public CheckState State
        {
            get => Store.StateOf(_entry) as CheckState? ?? CheckState.Unchecked;
            set
            {
                Require(nameof(State), FormControlType.CheckBox, FormControlType.OptionButton);
                if (!Enum.IsDefined(value) || value == CheckState.Mixed && Type != FormControlType.CheckBox) throw new ArgumentOutOfRangeException(nameof(value), value, null);
                Store.SetCheck(_entry, value);
            }
        }

        /// <summary>Whether a check box or option button is on. Turning on an option button turns off the others of its group.</summary>
        public bool IsChecked
        {
            get => State == CheckState.Checked;
            set => State = value ? CheckState.Checked : CheckState.Unchecked;
        }

        /// <summary>
        /// The cell that holds the state, such as "C5" or "Data!C5", or null. It holds TRUE or FALSE for a check box, the number
        /// of the chosen item or option button counted from 1, or the value of a scroll bar or spinner. Setting it writes
        /// the present state to the cell. Option buttons of a group share the cell.
        /// </summary>
        public string? LinkedCell
        {
            get => Store.LinkOf(_entry) is { Length: > 0 } link ? link : null;
            set
            {
                Require(nameof(LinkedCell), FormControlType.CheckBox, FormControlType.OptionButton, FormControlType.DropDown, FormControlType.ListBox, FormControlType.ScrollBar, FormControlType.Spinner);
                Sheet.Book.Touch();
                Store.SetLink(_entry, Checked(value, single: true));
            }
        }

        private string? Checked(string? reference, bool single)
        {
            if (string.IsNullOrWhiteSpace(reference)) return null;
            reference = reference.Trim().TrimStart('=');
            if (Store.RangeOf(reference) is not { } cells) throw new ArgumentException($"'{reference}' does not refer to cells of this workbook.");
            if (single && !cells.Area.IsSingleCell) throw new ArgumentException($"'{reference}' is more than one cell.");
            return reference;
        }

        #endregion

        #region lists

        private void RequireList(string member) => Require(member, FormControlType.DropDown, FormControlType.ListBox);

        /// <summary>The cells with the items of a drop-down or list box, such as "$H$1:$H$5" or "Data!A2:A20", or null.</summary>
        public string? ListRange
        {
            get => _entry["fmlaRange"] is { Length: > 0 } range ? range : null;
            set
            {
                RequireList(nameof(ListRange));
                _entry["fmlaRange"] = Checked(value, single: false);
                _entry.Properties.Child("itemLst")?.Remove();
            }
        }

        /// <summary>The items of a drop-down or list box, as the cells of <see cref="ListRange"/> show them.</summary>
        public IReadOnlyList<string> Items => Store.ItemsOf(_entry);

        /// <summary>Give a drop-down or list box fixed items instead of cells.</summary>
        public void SetItems(params string[] items)
        {
            RequireList(nameof(SetItems));
            foreach (var item in items) SheetContext.CheckText(item);
            ListRange = null;
            if (items.Length == 0) return;
            var list = new DocumentFormat.OpenXml.Office2010.Excel.ListItems();
            foreach (var item in items) list.AppendChild(new DocumentFormat.OpenXml.Office2010.Excel.ListItem { Val = item });
            _entry.Properties.PrependChild(list);
        }

        /// <summary>
        /// The chosen item of a drop-down or list box, counted from 0, or -1 for none. The linked cell, in contrast, counts
        /// from 1. In a list box for several items this is the first chosen one.
        /// </summary>
        public int SelectedIndex
        {
            get => FormControlStore.IsMultiple(_entry) ? SelectedIndices.Select(i => (int?)i).FirstOrDefault() ?? -1 : Type is FormControlType.DropDown or FormControlType.ListBox && Store.StateOf(_entry) is int n ? n - 1 : -1;
            set
            {
                RequireList(nameof(SelectedIndex));
                if (value < -1 || value >= Items.Count) throw new ArgumentOutOfRangeException(nameof(value), value, $"The list has {Items.Count} items.");
                if (FormControlStore.IsMultiple(_entry)) SelectedIndices = value < 0 ? [] : [value];
                else Store.SetNumber(_entry, value + 1);
            }
        }

        /// <summary>The text of the chosen item, or null.</summary>
        public string? SelectedItem => SelectedIndex is >= 0 and var i && i < Items.Count ? Items[i] : null;

        /// <summary>All chosen items of a list box, counted from 0. A list box for several items has no linked cell in Excel.</summary>
        public IReadOnlyList<int> SelectedIndices
        {
            get
            {
                if (!FormControlStore.IsMultiple(_entry)) return SelectedIndex is >= 0 and var i ? [i] : [];
                return (_entry["multiSel"] ?? "").Split(',').Select(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n - 1 : -1).Where(n => n >= 0).Order().ToList();
            }
            set
            {
                RequireList(nameof(SelectedIndices));
                var chosen = value.Distinct().Order().ToList();
                if (!FormControlStore.IsMultiple(_entry))
                {
                    if (chosen.Count > 1) throw new InvalidOperationException($"Only one item can be chosen in '{Name}'. See {nameof(Selection)}.");
                    SelectedIndex = chosen.Count == 0 ? -1 : chosen[0];
                    return;
                }
                if (chosen.Count > 0 && (chosen[0] < 0 || chosen[^1] >= Items.Count)) throw new ArgumentOutOfRangeException(nameof(value), $"The list has {Items.Count} items.");
                _entry["multiSel"] = chosen.Count == 0 ? null : string.Join(", ", chosen.Select(i => i + 1));
            }
        }

        /// <summary>How many items of a list box can be chosen. Changing it keeps the chosen items as far as possible.</summary>
        public ListSelection Selection
        {
            get => _entry["seltype"] switch { "multi" => ListSelection.Multiple, "extended" => ListSelection.Extended, _ => ListSelection.Single };
            set
            {
                Require(nameof(Selection), FormControlType.ListBox);
                if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, null);
                var chosen = SelectedIndices;
                if (value != ListSelection.Single) _entry["fmlaLink"] = null;
                _entry["seltype"] = value switch { ListSelection.Multiple => "multi", ListSelection.Extended => "extended", _ => null };
                (_entry["multiSel"], _entry["sel"]) = (null, "0");
                SelectedIndices = value == ListSelection.Single ? chosen.Take(1).ToList() : chosen;
            }
        }

        /// <summary>The number of lines a drop-down shows when open.</summary>
        public int DropDownLines
        {
            get => FormControlStore.IntOf(_entry, "dropLines", 8);
            set
            {
                Require(nameof(DropDownLines), FormControlType.DropDown);
                if (value is < 1 or > 30000) throw new ArgumentOutOfRangeException(nameof(value), value, null);
                _entry["dropLines"] = value.ToString(CultureInfo.InvariantCulture);
            }
        }

        #endregion

        #region scroll bars and spinners

        private int Get(string setting, int fallback) => FormControlStore.IntOf(_entry, setting, fallback);

        private void Set(string member, string setting, int value, int least = 0)
        {
            Require(member, FormControlType.ScrollBar, FormControlType.Spinner);
            if (value < least || value > 30000) throw new ArgumentOutOfRangeException(member, value, $"Excel allows {least} to 30000.");
            _entry[setting] = value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The value of a scroll bar or spinner. It lies between <see cref="Minimum"/> and <see cref="Maximum"/>.</summary>
        public int Value
        {
            get => Type is FormControlType.ScrollBar or FormControlType.Spinner && Store.StateOf(_entry) is int n ? n : 0;
            set
            {
                Require(nameof(Value), FormControlType.ScrollBar, FormControlType.Spinner);
                if (value < Minimum || value > Maximum) throw new ArgumentOutOfRangeException(nameof(value), value, $"'{Name}' goes from {Minimum} to {Maximum}.");
                Store.SetNumber(_entry, value);
            }
        }

        /// <summary>The lowest value, 0 or more. A higher <see cref="Maximum"/> may have to be set first.</summary>
        public int Minimum
        {
            get => Get("min", 0);
            set
            {
                if (value > Maximum) throw new ArgumentOutOfRangeException(nameof(value), value, $"The maximum is {Maximum}.");
                Set(nameof(Minimum), "min", value);
                Store.SetNumber(_entry, Value);
            }
        }

        /// <summary>The highest value, up to 30000.</summary>
        public int Maximum
        {
            get => Get("max", 100);
            set
            {
                if (value < Minimum) throw new ArgumentOutOfRangeException(nameof(value), value, $"The minimum is {Minimum}.");
                Set(nameof(Maximum), "max", value);
                Store.SetNumber(_entry, Value);
            }
        }

        /// <summary>How far a click on an arrow goes.</summary>
        public int Step
        {
            get => Get("inc", 1);
            set => Set(nameof(Step), "inc", value);
        }

        /// <summary>How far a click between the arrows of a scroll bar goes.</summary>
        public int PageStep
        {
            get => Get("page", 10);
            set
            {
                Require(nameof(PageStep), FormControlType.ScrollBar);
                Set(nameof(PageStep), "page", value);
            }
        }

        /// <summary>Whether a scroll bar lies on its side. Change the size along with it.</summary>
        public bool IsHorizontal
        {
            get => _entry["horiz"] is "1" or "true";
            set
            {
                Require(nameof(IsHorizontal), FormControlType.ScrollBar);
                _entry["horiz"] = value ? "1" : null;
            }
        }

        #endregion

        #region behavior

        /// <summary>
        /// The macro a click runs, or null. The macro itself has to be in the workbook (.xlsm) already or in another open one,
        /// as in "Book.xlsm!Macro".
        /// </summary>
        public string? Macro
        {
            get => _entry.Look.Get("macro") is { Length: > 0 } macro ? macro : null;
            set => FormControlStore.Set(Look, "macro", string.IsNullOrWhiteSpace(value) ? null : value.Trim());
        }

        /// <summary>Whether the control is printed. Buttons are not at first, all others are.</summary>
        public bool IsPrinted
        {
            get => _entry.Look.Get("print") is not ("0" or "false");
            set
            {
                Look.Print = value ? null : false;
                if (Client is { } client) client.PrintWithSheet = value ? null : false;
            }
        }

        /// <summary>
        /// Whether the control can neither be moved nor changed while the sheet is protected. It can still be clicked, if its
        /// linked cell is not locked.
        /// </summary>
        public bool IsLocked
        {
            get => _entry.Look.Get("locked") is not ("0" or "false");
            set
            {
                Look.Locked = value ? null : false;
                if (Client is { } client) client.LockWithSheet = value ? null : false;
            }
        }

        private X.ClientData? Client => Element.Ancestors().FirstOrDefault(e => e is X.TwoCellAnchor or X.OneCellAnchor or X.AbsoluteAnchor)?.GetFirstChild<X.ClientData>();

        /// <summary>Whether check boxes, option buttons, group boxes and lists look sunken ("3-D shading").</summary>
        public bool Is3D
        {
            get => _entry["noThreeD"] is not ("1" or "true") && Type is FormControlType.CheckBox or FormControlType.OptionButton or FormControlType.GroupBox or FormControlType.DropDown or FormControlType.ListBox;
            set
            {
                Require(nameof(Is3D), FormControlType.CheckBox, FormControlType.OptionButton, FormControlType.GroupBox, FormControlType.DropDown, FormControlType.ListBox);
                _entry["noThreeD"] = value ? null : "1";
            }
        }

        /// <summary>Remove the control. The linked cell keeps its value.</summary>
        public override void Delete()
        {
            Store.Remove(_entry);
            base.Delete();
            Sheet.Book.Touch();
        }

        #endregion
    }

    public partial class Sheet
    {
        /// <summary>All form controls of the sheet, from the back to the front.</summary>
        public IReadOnlyList<FormControl> GetFormControls() => _sheet.FormControls.All().Select(c => new FormControl(_sheet, c)).ToList();

        /// <summary>Find a form control by the name shown in Excel's name box.</summary>
        public FormControl GetFormControl(string name) => ByName(GetFormControls(), name);

        /// <summary>Add a form control at B2 in a usual size, or over the given cells.</summary>
        /// <param name="text">The caption. Drop-downs, list boxes, scroll bars and spinners have none.</param>
        /// <param name="cells">
        /// Cells to cover, as with <see cref="ExcelDrawing.AnchorTo"/>. The control then moves with them but keeps its size.
        /// </param>
        public FormControl AddFormControl(FormControlType type, string text = "", Range? cells = null)
        {
            if (!Enum.IsDefined(type)) throw new ArgumentOutOfRangeException(nameof(type), type, null);
            SheetContext.CheckText(text);
            if (text.Length > 0 && !FormControlStore.HasText(type)) throw new ArgumentException($"A {type} has no text.", nameof(text));
            if (cells != null && cells.SheetContext != _sheet) throw new ArgumentException("The cells must be on the sheet of the control.", nameof(cells));
            var control = new FormControl(_sheet, _sheet.FormControls.Add(type, GetOrCreateDrawings));
            if (text.Length > 0) control.Text = text;
            if (cells != null) control.AnchorTo(cells, DrawingPlacement.MoveOnly);
            return control;
        }
    }
}
