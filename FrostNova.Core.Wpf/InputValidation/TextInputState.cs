namespace FrostNova.Core.Wpf.InputValidation
{
    /// <summary>
    /// Describes how far a piece of user input satisfies the configured format.
    /// </summary>
    internal enum TextInputState
    {
        /// <summary>The text can never become valid by typing more characters.</summary>
        Invalid,

        /// <summary>The text is not a value yet, but can become one by typing more characters.</summary>
        Intermediate,

        /// <summary>The text is a value that can be committed.</summary>
        Complete
    }
}
