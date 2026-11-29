namespace Fssp.Labs.Services;

/// <summary>
/// Общие операции с транспортными каталогами: разрешение относительных путей
/// (data/...) от корня репозитория — двумя уровнями выше ContentRootPath
/// (src/Fssp.Labs) — и перемещение файлов с защитой от коллизий имён.
/// Используется наблюдателем (FileWatcherService) и потребителем RabbitMQ.
/// </summary>
public static class TransportPaths
{
    public static string Resolve(IHostEnvironment environment, string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);

        var repoRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", ".."));
        return Path.GetFullPath(Path.Combine(repoRoot, path));
    }

    public static string UniqueTarget(string directory, string fileName)
    {
        var target = Path.Combine(directory, fileName);
        if (File.Exists(target))
        {
            var stamped = string.Concat(
                Path.GetFileNameWithoutExtension(fileName),
                "-", DateTime.Now.ToString("yyyyMMddHHmmss"),
                Path.GetExtension(fileName));
            target = Path.Combine(directory, stamped);
        }
        return target;
    }

    public static void MoveToUnique(string path, string directory)
        => File.Move(path, UniqueTarget(directory, Path.GetFileName(path)));
}
