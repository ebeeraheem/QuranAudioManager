using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;
using ConfigR2Options = QuranAudioManager.Configuration.R2Options;

namespace QuranAudioManager.Jobs;

public sealed class BackgroundOperationThrottles
{
    private readonly SemaphoreSlim _downloadSlots;
    private readonly SemaphoreSlim _uploadSlots;

    public BackgroundOperationThrottles(
        IOptions<QuranicAudioOptions> quranicAudioOptions,
        IOptions<ConfigR2Options> r2Options)
    {
        _downloadSlots = new SemaphoreSlim(quranicAudioOptions.Value.DownloadConcurrency);
        _uploadSlots = new SemaphoreSlim(r2Options.Value.UploadConcurrency);
    }

    public async Task<IDisposable> WaitForDownloadSlotAsync(CancellationToken cancellationToken)
    {
        await _downloadSlots.WaitAsync(cancellationToken);
        return new SemaphoreReleaser(_downloadSlots);
    }

    public async Task<IDisposable> WaitForUploadSlotAsync(CancellationToken cancellationToken)
    {
        await _uploadSlots.WaitAsync(cancellationToken);
        return new SemaphoreReleaser(_uploadSlots);
    }

    private sealed class SemaphoreReleaser(SemaphoreSlim semaphore) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            semaphore.Release();
            _disposed = true;
        }
    }
}
