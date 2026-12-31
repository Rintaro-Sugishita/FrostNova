namespace FrostNova.Core.ExcelWork
{
    /// <summary>A file is protected with a password that was not given or is not correct.</summary>
    public sealed class ExcelPasswordException(string message) : IOException(message);
}
