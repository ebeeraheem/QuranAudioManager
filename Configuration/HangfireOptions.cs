namespace QuranAudioManager.Configuration;

public sealed class HangfireOptions
{
    public const string SectionName = "Hangfire";

    public bool Enabled { get; init; } = true;

    public bool DashboardEnabled { get; init; }

    public int WorkerCount { get; init; } = 1;

    public TimeSpan QueuePollInterval { get; init; } = TimeSpan.FromSeconds(15);
}
