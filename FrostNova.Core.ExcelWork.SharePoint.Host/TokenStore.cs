namespace FrostNova.Core.ExcelWork.SharePoint.Host
{
    /// <summary>No access token was given.</summary>
    internal sealed class TokenException(string message) : Exception(message);

    /// <summary>Keeps the access token, and asks the other side for one when there is none or it is about to expire.</summary>
    internal sealed class TokenStore(Action ask, TimeProvider time)
    {
        private static readonly TimeSpan _patience = TimeSpan.FromMinutes(2), _margin = TimeSpan.FromMinutes(1);

        private readonly Lock _lock = new();
        private string? _token;
        private DateTimeOffset _expires;
        private TaskCompletionSource<string>? _asked;
        private bool _closed;

        public async Task<string> GetAsync(CancellationToken cancel)
        {
            Task<string> answer;
            bool isFirst = false;
            lock (_lock)
            {
                if (_token != null && _expires - time.GetUtcNow() > _margin) return _token;
                if (_closed) throw Missing();
                if (_asked == null)
                {
                    _asked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    isFirst = true;
                }
                answer = _asked.Task;
            }
            if (isFirst) ask();
            try
            {
                return await answer.WaitAsync(_patience, cancel).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The next request asks again.
                lock (_lock) if (_asked?.Task == answer) _asked = null;
                throw Missing();
            }
        }

        public void Set(string token, DateTimeOffset? expires)
        {
            lock (_lock)
            {
                (_token, _expires) = (token, expires ?? DateTimeOffset.MaxValue);
                _asked?.TrySetResult(token);
                _asked = null;
            }
        }

        /// <summary>The server did not accept the token.</summary>
        public void Forget()
        {
            lock (_lock) _token = null;
        }

        /// <summary>Nobody will answer any more.</summary>
        public void Close()
        {
            lock (_lock)
            {
                _closed = true;
                _asked?.TrySetException(Missing());
                _asked = null;
            }
        }

        private static TokenException Missing() => new("An access token is needed. Send it with \"setToken\".");
    }
}
