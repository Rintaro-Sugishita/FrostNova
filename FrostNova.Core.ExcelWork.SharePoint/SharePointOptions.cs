namespace FrostNova.Core.ExcelWork.SharePoint
{
    /// <summary>Settings of a <see cref="SharePointClient"/>.</summary>
    public sealed class SharePointOptions
    {
        /// <summary>The address of Microsoft Graph. Only national clouds need another one.</summary>
        public Uri Endpoint { get; set; } = new("https://graph.microsoft.com/v1.0/");

        /// <summary>The client to send with, for a proxy for example. It is not disposed. By default one is created.</summary>
        public HttpClient? HttpClient { get; set; }

        /// <summary>How long saving waits for a file that is locked. Zero fails at once.</summary>
        public TimeSpan LockTimeout { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>How often <see cref="SharePointFile.EditAsync(Action{ExcelOperator}, string, CancellationToken)"/> starts again because somebody else saved in between.</summary>
        public int ConflictRetries { get; set; } = 5;

        /// <summary>How often a request is repeated when the server is busy or the connection fails.</summary>
        public int RequestRetries { get; set; } = 5;

        /// <summary>The clock used for waiting.</summary>
        public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
    }

    /// <summary>SharePoint refused a request or did not answer.</summary>
    public class SharePointException : Exception
    {
        internal SharePointException(string message, int status = 0, string code = "", Exception? inner = null) : base(message, inner)
        {
            StatusCode = status;
            Code = code;
        }

        /// <summary>The HTTP status, or 0 when there was no answer.</summary>
        public int StatusCode { get; }

        /// <summary>The most specific error code of Microsoft Graph, or an empty text.</summary>
        public string Code { get; }

        /// <summary>True when the connection failed at a point where the change may or may not have been made. Look at the file before repeating it.</summary>
        public bool IsOutcomeUnknown { get; internal init; }
    }

    /// <summary>Somebody else changed the file since it was read, or a file of that name exists already. Nothing was saved.</summary>
    public sealed class SharePointConflictException : SharePointException
    {
        internal SharePointConflictException(string message, int status = 0, string code = "") : base(message, status, code) { }
    }

    /// <summary>The file is locked: open in Excel or another program, or checked out by somebody else. Nothing was saved. <see cref="SharePointFile.OpenLiveAsync"/> can write cells while a workbook is open in Excel.</summary>
    public sealed class SharePointLockedException : SharePointException
    {
        internal SharePointLockedException(string message, int status = 0, string code = "") : base(message, status, code) { }
    }
}
