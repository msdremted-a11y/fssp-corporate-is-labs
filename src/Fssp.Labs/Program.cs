using Fssp.Labs.Api;
using Fssp.Labs.Data;
using Fssp.Labs.Etl;
using Fssp.Labs.Messaging;
using Fssp.Labs.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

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

app.MapImportEndpoints();

app.Run();
