namespace QuranAudioManager.Storage;

public sealed class RuntimeStorageInitializer(ILocalStoragePaths localStoragePaths) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        localStoragePaths.EnsureRuntimeDirectories();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
