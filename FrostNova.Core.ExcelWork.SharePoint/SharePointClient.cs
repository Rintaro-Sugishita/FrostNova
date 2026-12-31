using System.Text.Json;
using FrostNova.Core.ExcelWork.SharePoint.Internal;

namespace FrostNova.Core.ExcelWork.SharePoint
{
    /// <summary>Finds and creates workbooks on SharePoint and OneDrive for Business. One client can be used for many files, also at the same time.</summary>
    public sealed class SharePointClient : IDisposable
    {
        private readonly GraphConnection _graph;

        /// <param name="getToken">Returns an access token for Microsoft Graph. It is called for every request, so it should keep the
        /// token until it expires, as the libraries of Microsoft do.</param>
        public SharePointClient(Func<CancellationToken, Task<string>> getToken, SharePointOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(getToken);
            _graph = new GraphConnection(getToken, options ?? new SharePointOptions());
        }

        /// <summary>The file behind an address: a link from "Copy link" or the address of the file.</summary>
        public async Task<SharePointFile> GetFileAsync(string url, CancellationToken cancel = default) => new(_graph, await SharedAsync(url, cancel).ConfigureAwait(false));

        /// <summary>A file of a site by its path.</summary>
        /// <param name="siteUrl">For example "https://contoso.sharepoint.com/sites/Sales".</param>
        /// <param name="path">The path within the library, for example "Reports/2026.xlsx".</param>
        /// <param name="library">The library by its name or by its part of the address; null for the default one of the site.</param>
        public async Task<SharePointFile> GetFileAsync(string siteUrl, string path, string? library = null, CancellationToken cancel = default)
        {
            var drive = await DriveAsync(siteUrl, library, cancel).ConfigureAwait(false);
            return new SharePointFile(_graph, await _graph.SendAsync(HttpMethod.Get, $"{drive}/root:/{PathOf(path)}", cancel: cancel).ConfigureAwait(false));
        }

        /// <summary>Saves a workbook as a file in a folder, which is given by a link or its address.</summary>
        /// <param name="overwrite">Replaces an existing file; without it <see cref="SharePointConflictException"/> is thrown.</param>
        public async Task<SharePointFile> CreateFileAsync(string folderUrl, string name, ExcelOperator excel, bool overwrite = false, string password = "", CancellationToken cancel = default)
        {
            ArgumentNullException.ThrowIfNull(excel);
            CheckName(name);
            return await CreateFileAsync(folderUrl, name, SharePointFile.ContentOf(excel, password), overwrite, cancel).ConfigureAwait(false);
        }

        internal async Task<SharePointFile> CreateFileAsync(string folderUrl, string name, byte[] content, bool overwrite, CancellationToken cancel)
        {
            CheckName(name);
            var folder = await SharedAsync(folderUrl, cancel).ConfigureAwait(false);
            if (GraphConnection.Get(folder, "folder").ValueKind != JsonValueKind.Object) throw new ArgumentException("The address does not belong to a folder.", nameof(folderUrl));
            return await CreateAsync($"{SharePointFile.PathOf(folder)}:/{Uri.EscapeDataString(name)}:", content, overwrite, cancel).ConfigureAwait(false);
        }

        /// <summary>Saves a workbook as a file of a site. Folders that do not exist are created by SharePoint. See
        /// <see cref="GetFileAsync(string, string, string?, CancellationToken)"/> for the parameters.</summary>
        public async Task<SharePointFile> CreateFileAsync(string siteUrl, string path, string? library, ExcelOperator excel, bool overwrite = false, string password = "", CancellationToken cancel = default)
        {
            ArgumentNullException.ThrowIfNull(excel);
            return await CreateFileAsync(siteUrl, path, library, SharePointFile.ContentOf(excel, password), overwrite, cancel).ConfigureAwait(false);
        }

        internal async Task<SharePointFile> CreateFileAsync(string siteUrl, string path, string? library, byte[] content, bool overwrite, CancellationToken cancel)
        {
            var drive = await DriveAsync(siteUrl, library, cancel).ConfigureAwait(false);
            return await CreateAsync($"{drive}/root:/{PathOf(path)}:", content, overwrite, cancel).ConfigureAwait(false);
        }

        public void Dispose() => _graph.Dispose();

        private Task<SharePointFile> CreateAsync(string target, byte[] content, bool overwrite, CancellationToken cancel) =>
            SharePointFile.WaitForLockAsync(_graph, async () => new SharePointFile(_graph, await Uploader.UploadAsync(_graph, target, content, null, overwrite, null, cancel).ConfigureAwait(false)), cancel);

        private Task<JsonElement> SharedAsync(string url, CancellationToken cancel)
        {
            CheckUrl(url);
            return _graph.SendAsync(HttpMethod.Get, $"shares/{GraphConnection.ShareToken(url)}/driveItem", cancel: cancel);
        }

        private async Task<string> DriveAsync(string siteUrl, string? library, CancellationToken cancel)
        {
            var url = CheckUrl(siteUrl);
            var path = url.AbsolutePath.Trim('/');
            var site = await _graph.SendAsync(HttpMethod.Get, path == "" ? $"sites/{url.Host}" : $"sites/{url.Host}:/{path}", cancel: cancel).ConfigureAwait(false);
            var siteId = GraphConnection.Text(site, "id") ?? throw new SharePointException("The site was not found.");
            if (library == null)
            {
                var drive = await _graph.SendAsync(HttpMethod.Get, $"sites/{siteId}/drive", cancel: cancel).ConfigureAwait(false);
                return "drives/" + GraphConnection.Text(drive, "id");
            }
            var names = new List<string>();
            for (string? next = $"sites/{siteId}/drives"; next != null;)
            {
                var page = await _graph.SendAsync(HttpMethod.Get, next, cancel: cancel).ConfigureAwait(false);
                foreach (var drive in GraphConnection.Get(page, "value").EnumerateArray())
                {
                    var name = GraphConnection.Text(drive, "name") ?? "";
                    var part = Uri.UnescapeDataString((GraphConnection.Text(drive, "webUrl") ?? "").TrimEnd('/').Split('/')[^1]);
                    if (GraphConnection.Is(name, library) || GraphConnection.Is(part, library)) return "drives/" + GraphConnection.Text(drive, "id");
                    names.Add(name);
                }
                next = GraphConnection.Text(page, "@odata.nextLink");
            }
            throw new SharePointException($"The site has no library \"{library}\". It has: {string.Join(", ", names)}.", 404);
        }

        private static Uri CheckUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri
            : throw new ArgumentException("The address must begin with https://.", nameof(url));

        private static string PathOf(string path)
        {
            var result = GraphConnection.EscapePath(path);
            return result != "" ? result : throw new ArgumentException("The path of the file is missing.", nameof(path));
        }

        private static void CheckName(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name.Contains('\\')) throw new ArgumentException("A file name without a path is needed.", nameof(name));
        }
    }
}
