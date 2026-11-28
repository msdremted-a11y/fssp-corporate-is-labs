namespace Fssp.Labs.Services;

public sealed class TransportFileOptions
{
    public const string SectionName = "TransportFiles";

    public string IncomingDirectory { get; set; } = "data/incoming";
    public string QueuedDirectory { get; set; } = "data/queued";
    public string ProcessedDirectory { get; set; } = "data/processed";
    public string FailedDirectory { get; set; } = "data/failed";
    public int PollIntervalSeconds { get; set; } = 10;
}
