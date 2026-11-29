namespace Fssp.Labs.Messaging;

/// <summary>
/// Настройки подключения и топологии RabbitMQ (секция RabbitMq).
/// Локальные guest/guest — только для учебного контейнера из deploy/docker-compose.yml.
/// </summary>
public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string Exchange { get; set; } = "fssp.imports";
    public string Queue { get; set; } = "fssp.imports";
    public string RoutingKey { get; set; } = "csv";
    public string DeadExchange { get; set; } = "fssp.imports.dead";
    public string ErrorQueue { get; set; } = "fssp.imports.errors";
}
