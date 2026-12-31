using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using FrostNova.Core.Wpf.AttachedProperties;
using FrostNova.Core.Wpf.InputValidation;
using Microsoft.Xaml.Behaviors;

namespace FrostNova.Core.Wpf.Behaviors
{
    /// <summary>
    /// Provides a behavior for <see cref="TextBox"/> controls that enforces input formatting and value constraints for
    /// numeric and date/time data entry.
    /// </summary>
    /// <remarks><para> <b>TextBoxEditLimitBehavior</b> enables validation and formatting of user input in a
    /// <see cref="TextBox"/> based on the configured input type, such as integer, decimal, or date/time. It restricts
    /// invalid keystrokes, handles paste operations, and automatically formats the text when the control loses focus.
    /// </para> <para> This behavior is typically attached to a <see cref="TextBox"/> using XAML or code, and works in
    /// conjunction with attached properties (such as those provided by <c>TextBoxInput</c>) to determine the expected
    /// input format and constraints (e.g., maximum digits, decimal places, or date/time format). </para> <para> For
    /// date/time input, users can quickly enter the current date or time using keyboard shortcuts: <see
    /// langword="Ctrl"/>+<c>;</c> inserts today's date, and <see langword="Ctrl"/>+<see langword="Shift"/>+<c>;</c>
    /// inserts the current date and time. </para> <para> Text that can never become valid is rejected while typing. Text
    /// that is still incomplete when the control loses focus or Enter is pressed is reverted to the last committed
    /// text, and a number outside <c>TextBoxInput.Minimum</c> and <c>TextBoxInput.Maximum</c> becomes the nearest limit.
    /// Full-width alphanumeric characters are normalized to half-width. </para> <para> This behavior is not thread-safe and should be
    /// used only on the UI thread. </para></remarks>
    public class TextBoxInputLimitBehavior : Behavior<TextBox>
    {
        #region fields

        private bool _isInternalUpdate;
        private bool _isImeComposing;
        private bool _isImeDisabledByBehavior;

        // The IME as it was before this behavior switched it on.
        private (InputMethodState State, ImeConversionModeValues Mode)? _imeBefore;

        // The last text accepted while editing. Rejected edits return to this text.
        private string _lastAcceptedText = string.Empty;

        // The last text that was a finished value. Incomplete input returns to this text on commit.
        private string _committedText = string.Empty;

        #endregion

        #region initialize and finalize

        /// <inheritdoc />
        protected override void OnAttached()
        {
            base.OnAttached();

            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
            AssociatedObject.PreviewTextInput += OnPreviewTextInput;
            AssociatedObject.TextChanged += OnTextChanged;
            AssociatedObject.GotKeyboardFocus += OnGotKeyboardFocus;
            AssociatedObject.LostKeyboardFocus += OnLostKeyboardFocus;
            AssociatedObject.LostFocus += OnLostFocus;
            DataObject.AddPastingHandler(AssociatedObject, OnPaste);
            TextCompositionManager.AddPreviewTextInputStartHandler(AssociatedObject, OnTextInputStart);
            TextCompositionManager.AddPreviewTextInputUpdateHandler(AssociatedObject, OnTextInputUpdate);
            TextCompositionManager.AddPreviewTextInputHandler(AssociatedObject, OnTextInputCompleted);

            _lastAcceptedText = AssociatedObject.Text;
            _committedText = AssociatedObject.Text;
        }

        /// <inheritdoc />
        protected override void OnDetaching()
        {
            AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
            AssociatedObject.PreviewTextInput -= OnPreviewTextInput;
            AssociatedObject.TextChanged -= OnTextChanged;
            AssociatedObject.GotKeyboardFocus -= OnGotKeyboardFocus;
            AssociatedObject.LostKeyboardFocus -= OnLostKeyboardFocus;
            AssociatedObject.LostFocus -= OnLostFocus;
            DataObject.RemovePastingHandler(AssociatedObject, OnPaste);
            TextCompositionManager.RemovePreviewTextInputStartHandler(AssociatedObject, OnTextInputStart);
            TextCompositionManager.RemovePreviewTextInputUpdateHandler(AssociatedObject, OnTextInputUpdate);
            TextCompositionManager.RemovePreviewTextInputHandler(AssociatedObject, OnTextInputCompleted);
            TurnBackIme();
            RestoreIme(AssociatedObject);

            base.OnDetaching();
        }

        #endregion

        #region events

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.ImeProcessed)
                return;

            // A key that the IME does not process means that no composition is active, even if it was cancelled.
            _isImeComposing = false;

            KeyDownForNow(AssociatedObject, e);

            // Enter is not marked as handled so that line breaks and default buttons keep working.
            if (e.Key == Key.Enter && !AssociatedObject.AcceptsReturn)
                Commit(AssociatedObject, true);
        }

        private void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            var tb = AssociatedObject;
            var type = TextBoxInput.GetFormatType(tb);

            // Enter and Escape also arrive here as control characters.
            if (type == InputFormatType.None || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0]))
                return;

            if (Validate(tb, type, GetNextText(tb, Normalize(e.Text))) == TextInputState.Invalid)
                e.Handled = true;
        }

        private void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInternalUpdate)
                return;

            var tb = AssociatedObject;
            var type = TextBoxInput.GetFormatType(tb);

            if (type == InputFormatType.None)
            {
                if (!_isImeComposing)
                    ApplyCharacterFilter(tb);
                return;
            }

            var normalized = Normalize(tb.Text);
            var state = Validate(tb, type, normalized);
            bool isExternal = IsExternalChange(tb);

            // Deleting is always possible, otherwise a field in the middle could not be cleared and retyped.
            bool isDeletion = e.Changes.Count > 0 && e.Changes.All(c => c.AddedLength == 0);

            if (state == TextInputState.Invalid && !isExternal && !isDeletion)
            {
                int caret = tb.CaretIndex - (tb.Text.Length - _lastAcceptedText.Length);
                ReplaceText(tb, _lastAcceptedText, caret);
                return;
            }

            // The text of an external change is left alone because it reflects the bound value.
            if (!isExternal && tb.Text != normalized)
                ReplaceText(tb, normalized, tb.CaretIndex);

            _lastAcceptedText = tb.Text;
            if (isExternal || (!tb.IsKeyboardFocusWithin && state == TextInputState.Complete))
                _committedText = tb.Text;
        }

        private void OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, true))
            {
                e.CancelCommand();
                return;
            }

            var tb = AssociatedObject;
            var original = e.SourceDataObject.GetData(DataFormats.UnicodeText, true) as string ?? string.Empty;
            var type = TextBoxInput.GetFormatType(tb);
            string text;

            if (type == InputFormatType.None)
            {
                text = CreateCharacterRule(tb).Filter(original);
            }
            else
            {
                // Cells copied from a spreadsheet end with a line break.
                text = Normalize(original).Trim();
                if (Validate(tb, type, GetNextText(tb, text)) == TextInputState.Invalid)
                {
                    e.CancelCommand();
                    return;
                }
            }

            if (text != original)
                e.DataObject = new DataObject(DataFormats.UnicodeText, text);
        }

        private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => UpdateIme();

        private void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => TurnBackIme();

        /// <summary>Sets the IME up for the format and the allowed characters. Call while the text box has the focus.</summary>
        internal void UpdateIme()
        {
            // Numbers and dates consist of ASCII characters only. Rewriting text during a composition breaks the IME.
            if (TextBoxInput.GetFormatType(AssociatedObject) == InputFormatType.None)
            {
                RestoreIme(AssociatedObject);
                TurnOnIme(AssociatedObject);
                return;
            }

            TurnBackIme();
            if (InputMethod.GetIsInputMethodEnabled(AssociatedObject))
            {
                InputMethod.SetIsInputMethodEnabled(AssociatedObject, false);
                _isImeDisabledByBehavior = true;
            }
        }

        private void OnLostFocus(object sender, RoutedEventArgs e)
        {
            _isImeComposing = false;
            Commit(AssociatedObject, false);
        }

        #endregion

        #region commit

        /// <summary>
        /// Formats a finished value, or reverts input that never became one.
        /// </summary>
        private void Commit(TextBox tb, bool updateSource)
        {
            // A bound value that was not edited stays as it is. Merely passing through the field must not change it.
            // The binding may already have received the number outside the limits.
            if (tb.Text != _committedText && ClampNumber(tb))
                updateSource |= !IsExplicitBinding(tb);

            if (TextBoxInput.GetFormatType(tb) == InputFormatType.None)
            {
                ApplyCharacterFilter(tb);
            }
            else if (!string.IsNullOrWhiteSpace(tb.Text) && !ApplyFormat(tb) && tb.Text != _committedText)
            {
                ReplaceText(tb, _committedText, _committedText.Length);

                // The binding may already have received the incomplete text.
                updateSource |= !IsExplicitBinding(tb);
            }

            if (updateSource)
            {
                BindingOperations.GetBindingExpressionBase(tb, TextBox.TextProperty)?.UpdateSource();

                // Updating the source can write the unformatted value back to the text box.
                ApplyFormat(tb);
            }

            _lastAcceptedText = tb.Text;
            _committedText = tb.Text;
        }

        /// <summary>Moves a number outside the limits to the nearest one. Returns true when the text changed.</summary>
        private bool ClampNumber(TextBox tb)
        {
            if (TextBoxInput.GetFormatType(tb) is not (InputFormatType.Integer or InputFormatType.Decimal)
                || !CreateNumberRule(tb).TryClamp(Normalize(tb.Text), out var clamped))
                return false;

            ReplaceText(tb, clamped, clamped.Length);
            return true;
        }

        /// <summary>Formats the text. Returns false when it is not a finished value.</summary>
        private bool ApplyFormat(TextBox tb)
        {
            string formatted;
            bool success;

            switch (TextBoxInput.GetFormatType(tb))
            {
                case InputFormatType.Integer:
                case InputFormatType.Decimal:
                    success = CreateNumberRule(tb).TryFormat(Normalize(tb.Text), out formatted);
                    break;

                case InputFormatType.DateTime:
                    success = DateTimeInputRule.TryFormat(Normalize(tb.Text), TextBoxInput.GetDateTimeFormat(tb), out formatted);
                    break;

                default:
                    return true;
            }

            if (success && tb.Text != formatted)
                ReplaceText(tb, formatted, tb.CaretIndex);

            return success;
        }

        /// <summary>Gets the format used to display a value.</summary>
        public static string GetDisplayFormat(DateTimeFormatType type) => DateTimeInputRule.GetDisplayFormat(type);

        /// <summary>Gets the formats accepted when a value is committed.</summary>
        public static string[] BuildParseFormats(DateTimeFormatType type) => DateTimeInputRule.GetParseFormats(type);

        #endregion

        #region validation

        private static TextInputState Validate(TextBox tb, InputFormatType type, string text) => type switch
        {
            InputFormatType.Integer or InputFormatType.Decimal => CreateNumberRule(tb).Validate(text),
            InputFormatType.DateTime => DateTimeInputRule.Validate(text, TextBoxInput.GetDateTimeFormat(tb)),
            _ => TextInputState.Complete
        };

        private static NumberInputRule CreateNumberRule(TextBox tb)
        {
            bool isInteger = TextBoxInput.GetFormatType(tb) == InputFormatType.Integer;
            return new NumberInputRule(
                TextBoxInput.GetIntegerDigits(tb),
                isInteger ? 0 : TextBoxInput.GetDecimalDigits(tb),
                TextBoxInput.GetUseSeparator(tb),
                GetTextCulture(tb),
                TextBoxInput.GetMinimum(tb),
                TextBoxInput.GetMaximum(tb),
                TextBoxInput.GetNumberFormat(tb));
        }

        private static CharacterInputRule CreateCharacterRule(TextBox tb)
            => new(TextBoxInput.GetAllowedCharTypes(tb),
                TextBoxInput.GetAllowedChars(tb),
                TextBoxInput.GetDeniedChars(tb),
                tb.AcceptsReturn,
                tb.AcceptsTab);

        /// <summary>
        /// Gets the culture that converts the text to a value. A binding uses its own culture or the language of the
        /// element, not the current culture, so formatting must follow it.
        /// </summary>
        private static CultureInfo GetTextCulture(TextBox tb)
        {
            if (BindingOperations.GetBindingExpression(tb, TextBox.TextProperty) is not { } expression)
                return CultureInfo.CurrentCulture;

            return expression.ParentBinding.ConverterCulture ?? tb.Language.GetSpecificCulture();
        }

        /// <summary>
        /// Determines whether the text came from the binding source rather than from the user.
        /// </summary>
        private static bool IsExternalChange(TextBox tb)
            => BindingOperations.GetBindingExpression(tb, TextBox.TextProperty) is { } expression
               && (!tb.IsKeyboardFocusWithin
                   || (!expression.IsDirty
                       && expression.ParentBinding.UpdateSourceTrigger != UpdateSourceTrigger.PropertyChanged));

        private static bool IsExplicitBinding(TextBox tb)
            => BindingOperations.GetBindingExpression(tb, TextBox.TextProperty)?.ParentBinding.UpdateSourceTrigger
               == UpdateSourceTrigger.Explicit;

        private static string Normalize(string text) => CharacterInputRule.ToHalfWidth(text);

        private static string GetNextText(TextBox tb, string input)
            => tb.Text.Remove(tb.SelectionStart, tb.SelectionLength).Insert(tb.SelectionStart, input);

        /// <summary>Removes characters that are not allowed and keeps the caret at the same place.</summary>
        private void ApplyCharacterFilter(TextBox tb)
        {
            var rule = CreateCharacterRule(tb);
            var original = tb.Text;
            var filtered = rule.Filter(original);

            if (original != filtered)
            {
                int caret = rule.Filter(original[..tb.CaretIndex]).Length;
                ReplaceText(tb, filtered, caret);

                // The editor moves the caret once more after an IME commit.
                tb.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (tb.Text == filtered)
                        tb.CaretIndex = caret;
                });
            }

            _lastAcceptedText = filtered;
        }

        /// <summary>
        /// Replaces the text without validating it again. Bindings stay intact because the current value is set.
        /// </summary>
        private void ReplaceText(TextBox tb, string text, int caret)
        {
            _isInternalUpdate = true;
            try
            {
                tb.SetCurrentValue(TextBox.TextProperty, text);
                tb.CaretIndex = Math.Clamp(caret, 0, tb.Text.Length);
            }
            finally
            {
                // Validation would stay disabled for good if this flag were not reset.
                _isInternalUpdate = false;
            }
        }

        #endregion

        #region Now

        private void KeyDownForNow(TextBox tb, KeyEventArgs e)
        {
            if (e.Key != Key.OemSemicolon
                || tb.IsReadOnly
                || TextBoxInput.GetFormatType(tb) != InputFormatType.DateTime
                || !TextBoxInput.GetEnableNowDateInput(tb))
                return;

            DateTime value;
            if (Keyboard.Modifiers == ModifierKeys.Control)
                value = DateTime.Today;
            else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                value = DateTime.Now;
            else
                return;

            var text = DateTimeInputRule.Format(value, TextBoxInput.GetDateTimeFormat(tb));
            ReplaceText(tb, text, text.Length);
            _lastAcceptedText = text;
            e.Handled = true;
        }

        #endregion

        #region IME

        private void RestoreIme(TextBox tb)
        {
            if (!_isImeDisabledByBehavior)
                return;

            InputMethod.SetIsInputMethodEnabled(tb, true);
            _isImeDisabledByBehavior = false;
        }

        /// <summary>
        /// Switches the IME on when letters are not allowed but Japanese is. Every key would be rejected otherwise.
        /// </summary>
        private void TurnOnIme(TextBox tb)
        {
            if (GetImeMode(TextBoxInput.GetAllowedCharTypes(tb)) is not { } mode
                || !InputMethod.GetIsInputMethodEnabled(tb)
                || InputMethod.GetPreferredImeState(tb) != InputMethodState.DoNotCare)
            {
                TurnBackIme();
                return;
            }

            var ime = InputMethod.Current;
            _imeBefore ??= (ime.ImeState, ime.ImeConversionMode);

            // Keep how the user types kana: with romaji or with the kana keys.
            ime.ImeState = InputMethodState.On;
            ime.ImeConversionMode = mode | (ime.ImeConversionMode & ImeConversionModeValues.Roman);
        }

        /// <summary>Leaves the IME to the next control as it was found.</summary>
        private void TurnBackIme()
        {
            if (_imeBefore is not { } before)
                return;

            _imeBefore = null;
            InputMethod.Current.ImeConversionMode = before.Mode;
            InputMethod.Current.ImeState = before.State;
        }

        /// <summary>Gets the mode that types the allowed characters, or null when the IME is not needed for them.</summary>
        internal static ImeConversionModeValues? GetImeMode(AllowedCharTypes types)
        {
            if ((types & AllowedCharTypes.Alpha) != 0)
                return null;
            if ((types & (AllowedCharTypes.Hiragana | AllowedCharTypes.FullWidth)) != 0)
                return ImeConversionModeValues.Native | ImeConversionModeValues.FullShape;
            if ((types & AllowedCharTypes.Katakana) != 0)
                return ImeConversionModeValues.Native | ImeConversionModeValues.Katakana | ImeConversionModeValues.FullShape;
            if ((types & AllowedCharTypes.HalfKana) != 0)
                return ImeConversionModeValues.Native | ImeConversionModeValues.Katakana;
            return null;
        }

        private void OnTextInputStart(object sender, TextCompositionEventArgs e) => _isImeComposing = true;

        private void OnTextInputUpdate(object sender, TextCompositionEventArgs e) => _isImeComposing = true;

        private void OnTextInputCompleted(object sender, TextCompositionEventArgs e) => _isImeComposing = false;

        #endregion
    }
}
