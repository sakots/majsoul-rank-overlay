using System.Buffers;
using Velopack.Sources;

namespace RankOverlay.Windows;

internal sealed class UpdateDownloader(CancellationToken checkToken, TimeSpan idleTimeout) : HttpClientFileDownloader
{
    // Velopack's release metadata methods don't take a cancellation token.
    public override async Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout)
    {
        using var client = CreateHttpClient(headers, timeout);
        return await client.GetStringAsync(url, checkToken).ConfigureAwait(false);
    }

    public override async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout)
    {
        using var client = CreateHttpClient(headers, timeout);
        return await client.GetByteArrayAsync(url, checkToken).ConfigureAwait(false);
    }

    // GitHub's asset URLs are case-sensitive; don't retry a failed request with a different URL.
    protected override Task<T> TryDownloadThenLowercase<T>(Func<string, Task<T>> downloadFunc, string url) => downloadFunc(url);

    protected override async Task DownloadToStreamInternal(HttpClient client, string requestUri, Stream destination,
        Action<int>? progress = null, CancellationToken cancelToken = default)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
        var token = idle.Token;
        idle.CancelAfter(idleTimeout);
        try
        {
            // HttpClient.Timeout no longer applies to body reads after ResponseHeadersRead.
            using var response = await client.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                long total = 0;
                int lastPercent = 0;
                var length = response.Content.Headers.ContentLength;
                while (true)
                {
                    idle.CancelAfter(idleTimeout);
                    int count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (count == 0) break;
                    await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    total += count;
                    if (length is > 0)
                    {
                        int percent = (int)Math.Min(100, 100.0 * total / length.Value);
                        if (percent > lastPercent)
                        {
                            lastPercent = percent;
                            progress?.Invoke(percent);
                        }
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        catch (OperationCanceledException error) when (!cancelToken.IsCancellationRequested && idle.IsCancellationRequested)
        {
            throw new TimeoutException("No data received while downloading the update.", error);
        }
    }
}
