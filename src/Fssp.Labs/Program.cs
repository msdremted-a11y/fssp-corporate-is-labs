using Fssp.Labs.Api;
using Fssp.Labs.Data;
using Fssp.Labs.Etl;
using Fssp.Labs.Logging;
using Fssp.Labs.Messaging;
using Fssp.Labs.Services;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Лабораторная №4: Serilog читает конфигурацию из appsettings.json (console +
// ежедневный файл logs/fssp-.log). Относительный путь файлового sink, как и
// транспортные каталоги data/, разрешаем от корня репозитория, чтобы лог
// не зависел от рабочего каталога процесса.
var logFilePath = builder.Configuration["Serilog:WriteTo:1:Args:path"];
if (!string.IsNullOrWhiteSpace(logFilePath))
    builder.Configuration["Serilog:WriteTo:1:Args:path"] =
        TransportPaths.Resolve(builder.Environment, logFilePath);
builder.Host.UseSerilog((context, configuration) =>
    configuration.ReadFrom.Configuration(context.Configuration));

var connectionString = builder.Configuration.GetConnectionString("Fssp");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException(
        "Строка подключения не задана. Укажите ConnectionStrings:Fssp через " +
        "\"dotnet user-secrets set\" или переменную окружения ConnectionStrings__Fssp.");
}

builder.Services.AddDbContext<FsspDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddScoped<IEtlPipeline, EtlPipeline>();

builder.Services.Configure<TransportFileOptions>(
    builder.Configuration.GetSection(TransportFileOptions.SectionName));
builder.Services.AddHostedService<FileWatcherService>();

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IRabbitPublisher, RabbitPublisher>();
builder.Services.AddHostedService<RabbitConsumerService>();

var app = builder.Build();

app.UseMiddleware<ApiLoggingMiddleware>();

app.MapImportEndpoints();

app.Run();
