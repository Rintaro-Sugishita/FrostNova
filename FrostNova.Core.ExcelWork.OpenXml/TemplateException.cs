namespace FrostNova.Core.ExcelWork
{
    /// <summary>A template cannot be filled. All mistakes of a sheet are reported together.</summary>
    public class TemplateException(IReadOnlyList<string> errors) : Exception(string.Join(Environment.NewLine, errors))
    {
        /// <summary>What is wrong, each with the cell it was found in.</summary>
        public IReadOnlyList<string> Errors { get; } = errors;
    }
}
