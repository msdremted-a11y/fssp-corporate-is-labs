# Лабораторная №4 — Логирование (Serilog): материалы для отчёта

## Инструмент и пакеты

Логирование переведено на **Serilog** (структурное логирование для .NET);
компоненты по-прежнему используют `ILogger<T>`, поэтому их код менялся только
в части новых событий. Подключённые пакеты (`src/Fssp.Labs/Fssp.Labs.csproj`):

| Пакет | Версия | Назначение |
|---|---|---|
| `Serilog.AspNetCore` | 9.0.0 | интеграция с хостом ASP.NET Core (`UseSerilog`), чтение конфигурации из `appsettings.json` |
| `Serilog.Sinks.Console` | 6.1.1 | вывод в консоль |
| `Serilog.Sinks.File` | 7.0.0 | вывод в файл с ежедневным rollover |

Версия `Serilog.AspNetCore` закреплена на 9.0.0: свежая линейка 11.x тянет
зависимости .NET 10 и выдаёт предупреждения о неподдерживаемой платформе
на `net9.0`.

## Конфигурация

`appsettings.json`, секция `Serilog`:

- `MinimumLevel.Default = Debug`, переопределения `Microsoft`/`System` = `Warning`
  (отсекает шум EF Core и ASP.NET Core);
- sink **Console** — уровень от `Information`, шаблон
  `[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}`;
- sink **File** — `logs/fssp-.log`, `rollingInterval: Day` (ежедневный файл
  `logs/fssp-ггггММдд.log`), уровень от `Debug`, полный шаблон с датой и зоной
  `[{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} ...]`.

Timestamp присутствует в каждом событии автоматически (его добавляет Serilog).
Относительный путь файлового sink в `Program.cs` разрешается от корня
репозитория через `TransportPaths.Resolve` — так же, как транспортные каталоги
`data/`, поэтому лог всегда лежит в `<репозиторий>/logs/` независимо от рабочего
каталога процесса. Каталог `logs/` игнорируется git, кроме маркера
`logs/.gitkeep` (см. `.gitignore`).

## Таблица точек логирования

| Компонент | Событие | Уровень | Ключевые свойства |
|---|---|---|---|
| `FileWatcherService` | запуск наблюдателя | Information | каталог, интервал опроса |
| `FileWatcherService` | начало проверки каталога | Debug | каталог |
| `FileWatcherService` | результат проверки (файлы найдены) | Information | каталог, найдено, опубликовано |
| `FileWatcherService` | результат проверки (пусто) | Debug | каталог |
| `FileWatcherService` | ошибка доступа к каталогу | Error | каталог, stack trace |
| `FileWatcherService` | файл опубликован и перемещён в queued | Information | файл, целевой путь |
| `RabbitConsumerService` | запуск потребителя / переподключение | Information / Warning | очередь, попытка, пауза |
| `RabbitConsumerService` | получено сообщение | Debug | тег доставки, FileName, FileHash |
| `RabbitConsumerService` | ack / nack отправлены | Debug | тег доставки |
| `RabbitConsumerService` | итог обработки файла | Information | FileName, BatchId, Status, счётчики |
| `RabbitConsumerService` | статус Failed / необработанное исключение | Error | FileName, BatchId, stack trace |
| `EtlPipeline` | начало обработки | Information | BatchId, FileName, размер |
| `EtlPipeline` | дубликат по SHA-256 | Information | BatchId, FileName, Status |
| `EtlPipeline` | ошибка валидации строки | Warning | BatchId, FileName, RowNumber, FieldName, сообщение |
| `EtlPipeline` | критическая ошибка CSV | Error | BatchId, FileName, причина |
| `EtlPipeline` | конец обработки (в т.ч. Failed) | Information | BatchId, FileName, Status, длительность, TotalRows, LoadedRows, ErrorRows |
| `EtlPipeline` | необработанное исключение | Error | BatchId, FileName, stack trace |
| `ApiLoggingMiddleware` | завершённый HTTP-запрос | Information | дата/время (timestamp), метод, путь + query, тело запроса, код ответа, тело ответа |

`ApiLoggingMiddleware` (`Logging/ApiLoggingMiddleware.cs`) включает буферизацию
тела запроса (`EnableBuffering`, чтение UTF-8, возврат `Body.Position = 0`),
перехватывает ответ через временный `MemoryStream` и копирует его обратно
в исходный поток; одно завершающее событие пишется в `finally`. Ограничение
размера тел не вводится (учебные CSV/JSON/HTML). Строки подключения и секреты
через API не передаются; проверка `grep -ciE "password|server=|connection"` по
файлу лога даёт 0 совпадений.

## Команды демонстрации

```bash
# Брокер RabbitMQ (Docker Desktop)
docker compose -f deploy/docker-compose.yml up -d
docker inspect -f '{{.State.Health.Status}}' fssp-rabbitmq   # healthy

# Сборка (0 ошибок, 0 предупреждений) и запуск
dotnet build Fssp.Labs.sln
dotnet run --project src/Fssp.Labs --urls http://localhost:5280

# API: POST дубликата CSV (без новых производств) и GET результата
curl -X POST -H "Content-Type: text/csv" -H "X-File-Name: proceedings_rabbitmq.csv" \
     --data-binary @samples/proceedings_rabbitmq.csv http://localhost:5280/api/imports
curl "http://localhost:5280/api/imports/94f441e7-a83a-420a-bae0-26c7bb426e24?verbose=true"
curl "http://localhost:5280/imports/94f441e7-a83a-420a-bae0-26c7bb426e24"   # HTML-страница

# Автоматический цикл наблюдателя: валидный файл (успех + ack) и битый файл (Failed + nack)
head -1 samples/proceedings_mixed.csv > data/incoming/header_only_lab4.csv
cp samples/proceedings_broken.csv data/incoming/proceedings_broken_lab4d.csv
cp samples/proceedings_mixed.csv data/incoming/proceedings_mixed_lab4.csv   # ошибки строк + исключение БД

# Необработанная ошибка разбора сообщения (stack trace, сообщение не теряется)
curl -u guest:guest -X POST -H "content-type: application/json" \
     -d '{"properties":{"delivery_mode":2},"routing_key":"csv","payload":"{not valid json","payload_encoding":"string"}' \
     http://localhost:15672/api/exchanges/%2F/fssp.imports/publish

# Просмотр журнала
cat logs/fssp-$(date +%Y%m%d).log
curl -u guest:guest http://localhost:15672/api/queues/%2F/fssp.imports.errors   # сообщения не потеряны
```

## Реальные фрагменты лога (`logs/fssp-20261129.log`)

### 1. Проверка файлов (дата, результат)

```text
[2026-11-29 10:42:55.494 +04:00 DBG] Fssp.Labs.Services.FileWatcherService Проверка каталога C:\Users\t0wer\Desktop\FSSP КорпИС\data\incoming началась.
[2026-11-29 10:42:55.569 +04:00 INF] Fssp.Labs.Services.FileWatcherService Проверка каталога C:\Users\t0wer\Desktop\FSSP КорпИС\data\incoming завершена: найдено файлов 2, опубликовано 2.
[2026-11-29 10:43:05.497 +04:00 DBG] Fssp.Labs.Services.FileWatcherService Проверка каталога C:\Users\t0wer\Desktop\FSSP КорпИС\data\incoming завершена: новых файлов не найдено.
```

### 2. Начало обработки (BatchId, FileName)

```text
[2026-11-29 10:46:53.084 +04:00 DBG] Fssp.Labs.Messaging.RabbitConsumerService Получено сообщение (тег доставки 1): файл header_only_lab4.csv, SHA-256 58cb76c80c3a699214d1064c69577fcd124b31595e6704e117025506035fdcd7.
[2026-11-29 10:46:53.210 +04:00 INF] Fssp.Labs.Etl.EtlPipeline Начата обработка: пакет "cb39d558-eecb-43f0-9fbc-bc3e61e4f091", файл header_only_lab4.csv, размер 249 байт.
```

### 3. Ошибки строк (номер строки, поле)

```text
[2026-11-29 10:42:55.864 +04:00 WRN] Fssp.Labs.Etl.EtlPipeline Пакет "ee20df59-0dc8-4a9c-aae0-3734e471c1b4" (proceedings_mixed_lab4.csv): строка 4, поле Предмет исполнения: Поле «Предмет исполнения» обязательно..
[2026-11-29 10:42:55.864 +04:00 WRN] Fssp.Labs.Etl.EtlPipeline Пакет "ee20df59-0dc8-4a9c-aae0-3734e471c1b4" (proceedings_mixed_lab4.csv): строка 5, поле Дата возбуждения: Некорректная дата «30.02.2026». Ожидается формат дд.ММ.гггг..
[2026-11-29 10:53:22.820 +04:00 ERR] Fssp.Labs.Etl.EtlPipeline Пакет "c0eb7805-527e-47e2-86fd-4a51e06d0911" (proceedings_broken_lab4d.csv): критическая ошибка чтения CSV — Неизвестный формат CSV: отсутствуют колонки: Номер дела, Дата возбуждения, ...
```

### 4. Конец обработки (статус, длительность, счётчики) и ack/nack

```text
[2026-11-29 10:46:53.242 +04:00 INF] Fssp.Labs.Etl.EtlPipeline Обработка завершена: пакет "cb39d558-eecb-43f0-9fbc-bc3e61e4f091", файл header_only_lab4.csv, статус Completed, длительность 97 мс, строк 0, загружено 0, отклонено 0.
[2026-11-29 10:46:53.245 +04:00 DBG] Fssp.Labs.Messaging.RabbitConsumerService Сообщение 1 подтверждено (ack).
[2026-11-29 10:53:22.847 +04:00 INF] Fssp.Labs.Etl.EtlPipeline Обработка завершена: пакет "c0eb7805-527e-47e2-86fd-4a51e06d0911", файл proceedings_broken_lab4d.csv, статус Failed, длительность 88 мс, строк 0, загружено 0, отклонено 1.
[2026-11-29 10:53:22.848 +04:00 ERR] Fssp.Labs.Messaging.RabbitConsumerService Файл proceedings_broken_lab4d.csv: пакет "c0eb7805-527e-47e2-86fd-4a51e06d0911" завершился статусом Failed, файл в failed, сообщение — в fssp.imports.errors.
[2026-11-29 10:53:22.849 +04:00 DBG] Fssp.Labs.Messaging.RabbitConsumerService Сообщение 1 отклонено (nack, requeue: false) — брокер перенесёт его в очередь ошибок.
```

### 5. Необработанная ошибка со stack trace (сообщение не потеряно)

Необработанное исключение БД при обработке `proceedings_mixed_lab4.csv`
(нарушение уникального индекса — документы уже загружены прошлыми лабораторными):

```text
[2026-11-29 10:42:55.919 +04:00 ERR] Fssp.Labs.Etl.EtlPipeline Пакет "ee20df59-0dc8-4a9c-aae0-3734e471c1b4" (proceedings_mixed_lab4.csv): необработанная ошибка обработки, пакет помечается статусом Failed.
Microsoft.EntityFrameworkCore.DbUpdateException: An error occurred while saving the entity changes. See the inner exception for details.
 ---> Microsoft.Data.SqlClient.SqlException (0x80131904): Не удается вставить повторяющуюся строку ключа в объект "dbo.Исполнительное_производство" с уникальным индексом "IX_Исполнительное_производство". Повторяющееся значение ключа: (16).
   at Microsoft.Data.SqlClient.SqlConnection.OnError(...)
   ...
[2026-11-29 10:42:55.931 +04:00 ERR] Fssp.Labs.Messaging.RabbitConsumerService Сообщение не обработано из-за ошибки, файл в failed, сообщение — в fssp.imports.errors.
```

Аналогично пишется stack trace при невалидном JSON-сообщении
(`System.Text.Json.JsonReaderException` в `RabbitConsumerService.HandleMessageAsync`).
Оба сообщения после nack оказались в `fssp.imports.errors` (глубина очереди
ошибок выросла с 2 до 8 за сеанс, основная очередь пуста) — сообщения не потеряны.

### 6. API: запрос (текст, дата) и ответ (текст, код)

```text
[2026-11-29 10:41:06.886 +04:00 INF] Fssp.Labs.Logging.ApiLoggingMiddleware API POST /api/imports: тело запроса [Номер дела;Дата возбуждения;Дата окончания;Предмет исполнения;Статус;Табельный номер;ИНН должника;ИНН взыскателя;Причина окончания
3-5005/2026;10.03.2026;;Взыскание задолженности по договору займа;Активно;0001;7701234567;7712345678;
3-5006/2026;12.03.2026;;Взыскание задолженности за услуги связи;Активно;0001;7712345678;7701234567;
]; код ответа 200; тело ответа [{"batchId":"94f441e7-a83a-420a-bae0-26c7bb426e24","status":"Completed","totalRows":2,"loadedRows":2,"errorRows":0,"isDuplicate":true,"errors":[]}]
[2026-11-29 10:41:11.447 +04:00 INF] Fssp.Labs.Logging.ApiLoggingMiddleware API GET /api/imports/94f441e7-a83a-420a-bae0-26c7bb426e24?verbose=true: тело запроса []; код ответа 200; тело ответа [{"batchId":"94f441e7-a83a-420a-bae0-26c7bb426e24","fileName":"proceedings_rabbitmq.csv",...}]
[2026-11-29 10:40:57.817 +04:00 INF] Fssp.Labs.Logging.ApiLoggingMiddleware API GET /api/imports/00000000-0000-0000-0000-000000000000: тело запроса []; код ответа 404; тело ответа [{"error":"Пакет 00000000-0000-0000-0000-000000000000 не найден."}]
```

GET `/imports/{id}` (HTML-страница) логируется так же — метод, путь, код 200 и
полный текст HTML в теле ответа.

## Проверка игнорирования логов

```text
$ git check-ignore -v logs/fssp-20261129.log
.gitignore:17:logs/*    logs/fssp-20261129.log
$ git check-ignore -v logs/.gitkeep
.gitignore:18:!logs/.gitkeep    logs/.gitkeep   (файл отслеживается)
```
