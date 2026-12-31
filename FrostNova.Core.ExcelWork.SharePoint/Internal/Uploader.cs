using System.Net.Http.Headers;
using System.Text.Json;

namespace FrostNova.Core.ExcelWork.SharePoint.Internal
{
    /// <summary>Uploads a file in an upload session, the only way of uploading for which a condition on the version is documented.</summary>
    internal static class Uploader
    {
        /// <summary>A multiple of 320 KiB, as required.</summary>
        public const int FragmentSize = 32 * 320 * 1024;

        /// <param name="target">The item, or the folder with the name: what "/createUploadSession" is added to.</param>
        /// <param name="etag">The version that is replaced; null to ask for none.</param>
        /// <param name="replace">False to fail when the file exists.</param>
        /// <param name="isUnchanged">Whether the file still has the content the new one is based on; null when there is no such file.</param>
        /// <returns>The item after the upload.</returns>
        public static async Task<JsonElement> UploadAsync(GraphConnection graph, string target, byte[] content, string? etag, bool replace, Func<Task<bool>>? isUnchanged, CancellationToken cancel)
        {
            var body = GraphConnection.Json(w =>
            {
                w.WriteStartObject("item");
                w.WriteString("@microsoft.graph.conflictBehavior", replace ? "replace" : "fail");
                w.WriteEndObject();
            });
            for (int restart = 0; ; restart++)
            {
                var session = await graph.SendAsync(HttpMethod.Post, target + "/createUploadSession", body, cancel, true, etag == null ? [] : [("If-Match", etag)]).ConfigureAwait(false);
                var url = new Uri(GraphConnection.Text(session, "uploadUrl") ?? throw new SharePointException("The server did not name an address to upload to."));
                bool finished = false;
                try
                {
                    var item = await SendFragmentsAsync(graph, url, content, etag == null ? null : isUnchanged, isUnchanged, cancel).ConfigureAwait(false);
                    finished = true;
                    if (item is { } done) return done;
                }
                finally
                {
                    if (!finished) await CancelAsync(graph, url).ConfigureAwait(false);
                }
                if (restart >= graph.Options.RequestRetries) throw GraphConnection.NoAnswer(null);
                await graph.BackOffAsync(restart, null, cancel).ConfigureAwait(false);
            }
        }

        /// <summary>The new item, or null when the session is gone and nothing was saved.</summary>
        private static async Task<JsonElement?> SendFragmentsAsync(GraphConnection graph, Uri url, byte[] content, Func<Task<bool>>? condition, Func<Task<bool>>? isUnchanged, CancellationToken cancel)
        {
            long start = 0;
            int failures = 0;
            while (true)
            {
                int length = (int)Math.Min(FragmentSize, content.Length - start);
                bool last = start + length == content.Length;
                // The condition was checked when the session began. Sending the fragments before this one took a while.
                if (last && start > 0 && condition != null && !await condition().ConfigureAwait(false)) throw Changed();
                HttpResponseMessage? response = null;
                Exception? error = null;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = new ByteArrayContent(content, (int)start, length) };
                    request.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, start + length - 1, content.Length);
                    response = await graph.SendWithoutTokenAsync(request, cancel).ConfigureAwait(false);
                }
                catch (Exception e) when (GraphConnection.IsNetworkError(e, cancel))
                {
                    error = e;
                }
                using (response)
                {
                    int status = (int?)response?.StatusCode ?? 0;
                    if (status is 200 or 201) return await GraphConnection.ReadJsonAsync(response!, cancel).ConfigureAwait(false);
                    if (status == 202)
                    {
                        start = NextStart(await GraphConnection.ReadJsonAsync(response!, cancel).ConfigureAwait(false));
                        failures = 0;
                        continue;
                    }
                    if (status == 404) return null;
                    if (status != 0 && status != 416 && status < 500 && status != 429) throw await GraphConnection.ErrorAsync(response!, cancel).ConfigureAwait(false);
                    if (failures++ >= graph.Options.RequestRetries) throw last ? GraphConnection.Unknown(error) : GraphConnection.NoAnswer(error);
                    await graph.BackOffAsync(failures - 1, response, cancel).ConfigureAwait(false);
                }
                // The answer is lost or says nothing: ask how far the server got.
                if (await StatusAsync(graph, url, cancel).ConfigureAwait(false) is { } state)
                {
                    start = NextStart(state);
                    continue;
                }
                // The session is gone. Either it is complete or it was given up.
                if (last && (isUnchanged == null || !await isUnchanged().ConfigureAwait(false))) throw GraphConnection.Unknown(error);
                return null;
            }
        }

        private static async Task<JsonElement?> StatusAsync(GraphConnection graph, Uri url, CancellationToken cancel)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    using var response = await graph.SendWithoutTokenAsync(request, cancel).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return await GraphConnection.ReadJsonAsync(response, cancel).ConfigureAwait(false);
                    if ((int)response.StatusCode is 404 or 410) return null;
                    if (attempt >= graph.Options.RequestRetries) throw GraphConnection.Unknown(null);
                    await graph.BackOffAsync(attempt, response, cancel).ConfigureAwait(false);
                }
                catch (Exception e) when (GraphConnection.IsNetworkError(e, cancel))
                {
                    if (attempt >= graph.Options.RequestRetries) throw GraphConnection.Unknown(e);
                    await graph.BackOffAsync(attempt, null, cancel).ConfigureAwait(false);
                }
            }
        }

        private static long NextStart(JsonElement state)
        {
            if (GraphConnection.Get(state, "nextExpectedRanges") is { ValueKind: JsonValueKind.Array } ranges && ranges.GetArrayLength() > 0
                && long.TryParse(ranges[0].GetString()?.Split('-')[0], out var start)) return start;
            throw new SharePointException("The server did not say which part of the file it expects.");
        }

        private static async Task CancelAsync(GraphConnection graph, Uri url)
        {
            try
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var request = new HttpRequestMessage(HttpMethod.Delete, url);
                using var response = await graph.SendWithoutTokenAsync(request, limit.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The session ends by itself later; the reason for giving up matters more.
            }
        }

        public static SharePointConflictException Changed() => new("The file was changed by somebody else since it was read. Nothing was saved.");
    }
}
