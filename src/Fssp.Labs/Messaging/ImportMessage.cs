namespace Fssp.Labs.Messaging;

/// <summary>
/// Сообщение об обнаруженном транспортном CSV-файле (лабораторная №3).
/// Публикуется FileWatcherService в обмен fssp.imports как persistent JSON;
/// FilePath указывает на файл уже в каталоге queued, куда наблюдатель
/// перемещает файл сразу после успешной публикации. Повторная обработка
/// того же содержимого отсекается ETL-пайплайном по SHA-256 (FileHash).
/// </summary>
public sealed record ImportMessage
{
    public required string FileName { get; init; }
    public required DateTimeOffset DetectedAt { get; init; }
    public required string FilePath { get; init; }
    public required string FileHash { get; init; }
}
