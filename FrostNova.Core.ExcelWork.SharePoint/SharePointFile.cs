using System.Text.Json;
using FrostNova.Core.ExcelWork.SharePoint.Internal;

namespace FrostNova.Core.ExcelWork.SharePoint
{
    /// <summary>A workbook on SharePoint or OneDrive for Business. The properties are those of the last request.</summary>
    public sealed class SharePointFile
    {
        private readonly GraphConnection _graph;

        internal SharePointFile(GraphConnection graph, JsonElement item)
        {
            _graph = graph;
            Path = PathOf(item);
            if (GraphConnection.Get(item, "folder").ValueKind == JsonValueKind.Object) throw new SharePointException("The address belongs to a folder, not to a file.");
            Item = item;
        }

        internal JsonElement Item { get; private set; }

        internal string Path { get; }

        public string Name => GraphConnection.Text(Item, "name") ?? "";

        /// <summary>The address that opens the file in the browser.</summary>
        public string WebUrl => GraphConnection.Text(Item, "webUrl") ?? "";

        /// <summary>The size in bytes.</summary>
        public long Size => GraphConnection.Get(Item, "size") is { ValueKind: JsonValueKind.Number } size ? size.GetInt64() : 0;

        public DateTimeOffset? LastModified => GraphConnection.Get(Item, "lastModifiedDateTime") is { ValueKind: JsonValueKind.String } time && time.TryGetDateTimeOffset(out var value) ? value : null;

        /// <summary>The name of the person or app that saved last, when SharePoint tells it.</summary>
        public string? LastModifiedBy => GraphConnection.Get(Item, "lastModifiedBy") is var by && GraphConnection.Text(GraphConnection.Get(by, "user"), "displayName") is { } user ? user
            : GraphConnection.Text(GraphConnection.Get(by, "application"), "displayName");

        /// <summary>Changes with every change of the content.</summary>
        public string ContentVersion => ContentVersionOf(Item);

        /// <summary>Reads the properties again.</summary>
        public async Task RefreshAsync(CancellationToken cancel = default) => Item = await _graph.SendAsync(HttpMethod.Get, Path, cancel: cancel).ConfigureAwait(false);

        /// <summary>
        /// Reads the workbook, lets it be edited and saves it. When somebody else saves in between, the new version is read
        /// and <paramref name="edit"/> runs again on it, so it must take what it needs from the workbook it is given.
        /// </summary>
        public Task EditAsync(Action<ExcelOperator> edit, string password = "", CancellationToken cancel = default)
        {
            ArgumentNullException.ThrowIfNull(edit);
            return EditAsync(excel =>
            {
                edit(excel);
                return Task.CompletedTask;
            }, password, cancel);
        }

        /// <inheritdoc cref="EditAsync(Action{ExcelOperator}, string, CancellationToken)"/>
        public async Task EditAsync(Func<ExcelOperator, Task> edit, string password = "", CancellationToken cancel = default)
        {
            ArgumentNullException.ThrowIfNull(edit);
            for (int attempt = 0; ; attempt++)
            {
                using var workbook = await OpenAsync(password, cancel).ConfigureAwait(false);
                await edit(workbook.Excel).ConfigureAwait(false);
                try
                {
                    await workbook.SaveAsync(false, password, cancel).ConfigureAwait(false);
                    return;
                }
                catch (SharePointConflictException) when (attempt < _graph.Options.ConflictRetries)
                {
                    // Not in step with another program that does the same.
                    await _graph.WaitAsync(TimeSpan.FromMilliseconds(Random.Shared.Next(200, 1000) * (attempt + 1)), cancel).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Reads the workbook, to look at it or to save it later with <see cref="SharePointWorkbook.SaveAsync"/>.</summary>
        public async Task<SharePointWorkbook> OpenAsync(string password = "", CancellationToken cancel = default)
        {
            // The version first: if the file changes before it is read, saving finds a conflict that is none, never the reverse.
            await RefreshAsync(cancel).ConfigureAwait(false);
            var version = Item;
            using var content = new MemoryStream(await _graph.DownloadAsync(Path + "/content", cancel).ConfigureAwait(false));
            var excel = new ExcelOperator();
            try
            {
                excel.Open(content, password);
            }
            catch
            {
                excel.Dispose();
                throw;
            }
            return new SharePointWorkbook(this, excel, version);
        }

        /// <summary>Opens the workbook on the server, to read and write cells while others have it open.</summary>
        public Task<LiveWorkbook> OpenLiveAsync(CancellationToken cancel = default) => LiveWorkbook.OpenAsync(_graph, Path + "/workbook", cancel);

        /// <summary>Keeps others from editing the file until <see cref="CheckInAsync"/> or <see cref="DiscardCheckOutAsync"/>.</summary>
        public Task CheckOutAsync(CancellationToken cancel = default) => _graph.SendAsync(HttpMethod.Post, Path + "/checkout", cancel: cancel);

        /// <summary>Makes the changes since the check-out visible to others.</summary>
        public Task CheckInAsync(string comment = "", CancellationToken cancel = default) =>
            _graph.SendAsync(HttpMethod.Post, Path + "/checkin", GraphConnection.Json(w => w.WriteString("comment", comment)), cancel);

        /// <summary>Gives up the changes since the check-out.</summary>
        public Task DiscardCheckOutAsync(CancellationToken cancel = default) => _graph.SendAsync(HttpMethod.Post, Path + "/discardCheckout", cancel: cancel);

        /// <summary>The file as it is, with the version to pass to <see cref="SaveContentAsync"/>.</summary>
        internal async Task<(byte[] Content, string Version)> DownloadAsync(CancellationToken cancel)
        {
            // The version first, as in OpenAsync.
            await RefreshAsync(cancel).ConfigureAwait(false);
            var version = ContentVersion;
            return (await _graph.DownloadAsync(Path + "/content", cancel).ConfigureAwait(false), version);
        }

        /// <param name="basedOn">The <see cref="ContentVersion"/> the content is based on, or null to replace whatever is there.</param>
        internal async Task SaveContentAsync(byte[] content, string? basedOn, CancellationToken cancel)
        {
            if (basedOn != null)
            {
                await RefreshAsync(cancel).ConfigureAwait(false);
                if (ContentVersion != basedOn) throw Uploader.Changed();
            }
            await UploadAsync(content, basedOn == null ? null : Item, cancel).ConfigureAwait(false);
        }

        /// <param name="version">The item the content is based on, or null to replace whatever is there.</param>
        internal Task<JsonElement> UploadAsync(byte[] content, JsonElement? version, CancellationToken cancel)
        {
            var etag = version is { } v ? GraphConnection.Text(v, "eTag") ?? throw new SharePointException("The server did not name the version of the file.") : null;
            var basis = version is { } b ? ContentVersionOf(b) : "";
            return WaitForLockAsync(_graph, async () =>
            {
                if (etag == null) await RefreshAsync(cancel).ConfigureAwait(false);
                var expected = etag == null ? ContentVersion : basis;
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        return Item = await Uploader.UploadAsync(_graph, Path, content, etag, true, IsUnchangedAsync, cancel).ConfigureAwait(false);
                    }
                    catch (SharePointConflictException) when (etag != null)
                    {
                        // Renaming the file or changing a column of the library also makes a new version, with the same content.
                        if (!await IsUnchangedAsync().ConfigureAwait(false) || attempt >= _graph.Options.ConflictRetries) throw Uploader.Changed();
                        etag = GraphConnection.Text(Item, "eTag");
                    }
                }

                async Task<bool> IsUnchangedAsync()
                {
                    await RefreshAsync(cancel).ConfigureAwait(false);
                    return ContentVersion == expected;
                }
            }, cancel);
        }

        internal static async Task<T> WaitForLockAsync<T>(GraphConnection graph, Func<Task<T>> action, CancellationToken cancel)
        {
            var time = graph.Options.TimeProvider;
            long start = time.GetTimestamp();
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return await action().ConfigureAwait(false);
                }
                catch (SharePointLockedException)
                {
                    var left = graph.Options.LockTimeout - time.GetElapsedTime(start);
                    if (left <= TimeSpan.Zero) throw;
                    var delay = TimeSpan.FromSeconds(Math.Min(15, 2 << Math.Min(attempt, 4)));
                    await graph.WaitAsync(delay < left ? delay : left, cancel).ConfigureAwait(false);
                }
            }
        }

        internal static byte[] ContentOf(ExcelOperator excel, string password)
        {
            using var stream = new MemoryStream();
            excel.SaveAs(stream, password);
            return stream.ToArray();
        }

        internal static string PathOf(JsonElement item) =>
            GraphConnection.Text(item, "id") is { } id && GraphConnection.Text(GraphConnection.Get(item, "parentReference"), "driveId") is { } drive
                ? $"drives/{drive}/items/{id}" : throw new SharePointException("The server did not name the file.");

        private static string ContentVersionOf(JsonElement item) => GraphConnection.Text(item, "cTag") ?? GraphConnection.Text(item, "eTag") ?? "";
    }

    /// <summary>A workbook that was read from SharePoint.</summary>
    public sealed class SharePointWorkbook : IDisposable
    {
        private JsonElement _version;

        internal SharePointWorkbook(SharePointFile file, ExcelOperator excel, JsonElement version)
        {
            File = file;
            Excel = excel;
            _version = version;
        }

        public SharePointFile File { get; }

        /// <summary>The workbook. Changes stay in memory until <see cref="SaveAsync"/>.</summary>
        public ExcelOperator Excel { get; }

        /// <summary>
        /// Saves to SharePoint. When the file was changed since it was read, nothing is saved and
        /// <see cref="SharePointConflictException"/> is thrown.
        /// </summary>
        /// <param name="overwrite">Replaces the changes of others. They remain in the version history when the library keeps one.</param>
        /// <param name="password">Encrypts the file; it is not remembered from opening.</param>
        public async Task SaveAsync(bool overwrite = false, string password = "", CancellationToken cancel = default)
        {
            var content = SharePointFile.ContentOf(Excel, password);
            _version = await File.UploadAsync(content, overwrite ? null : _version, cancel).ConfigureAwait(false);
        }

        public void Dispose() => Excel.Dispose();
    }
}
