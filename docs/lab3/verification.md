# Лабораторная №3 — RabbitMQ: материалы для отчёта

## Архитектура

Схема обмена: **FileWatcherService → fssp.imports → RabbitConsumerService → IEtlPipeline**.

```
 incoming/*.csv
      │  FileWatcherService (наблюдатель, лаб. №2 + публикация)
      ▼  persistent JSON ImportMessage, routing key «csv»
 exchange fssp.imports (direct, durable)
      ▼
 queue fssp.imports (durable, DLX = fssp.imports.dead)
      │  RabbitConsumerService (auto-ack отключён, prefetch 1)
      ▼  читает файл из data/queued, вызывает
 IEtlPipeline.ProcessAsync (лаб. №1–2, дедупликация по SHA-256)
      │
      ├─ успех: файл → processed, BasicAckAsync
      └─ сбой:  файл → failed, BasicNackAsync(requeue: false)
                                       │ dead-letter
                                       ▼
                        exchange fssp.imports.dead (direct, durable)
                                       ▼
                        queue fssp.imports.errors (durable)
```

- **`Messaging/ImportMessage.cs`** — сообщение о найденном файле.
- **`Messaging/RabbitMqOptions.cs`** — секция `RabbitMq` (хост, порт, имена
  обменов/очередей). Локальные `guest`/`guest` — только для учебного контейнера.
- **`Messaging/RabbitTopology.cs`** — идемпотентное объявление топологии
  (выполняется и издателем, и потребителем): direct exchange `fssp.imports`,
  queue `fssp.imports` с ключом `csv` и аргументами
  `x-dead-letter-exchange=fssp.imports.dead`, `x-dead-letter-routing-key=csv`;
  dead-letter exchange `fssp.imports.dead` и очередь ошибок
  `fssp.imports.errors`. Все обмены и очереди durable.
- **`Messaging/RabbitPublisher.cs`** — singleton: сериализует сообщение в JSON
  и публикует persistent-сообщением (`delivery_mode = 2`), `mandatory: true`.
- **`Services/FileWatcherService.cs`** — больше не вызывает ETL: считает
  SHA-256, публикует сообщение, после успешной публикации перемещает файл из
  `incoming` в `queued`. При недоступном брокере файл остаётся в `incoming`
  и отправляется повторно следующим циклом; повторная загрузка отсекается
  хешем в ETL.
- **`Messaging/RabbitConsumerService.cs`** — потребитель с ручными
  подтверждениями и циклом переподключения (см. ниже).
- **`deploy/docker-compose.yml`** — брокер `rabbitmq:4-management`, порты
  `5672` (AMQP) и `15672` (Management UI/API), именованный volume
  `rabbitmq-data`, healthcheck `rabbitmq-diagnostics -q ping`.

## JSON-сообщение ImportMessage

```json
{
  "fileName": "proceedings_rabbitmq.csv",
  "detectedAt": "2026-11-28T23:24:54.6791138+04:00",
  "filePath": "C:\\Users\\t0wer\\Desktop\\FSSP КорпИС\\data\\queued\\proceedings_rabbitmq.csv",
  "fileHash": "ba9502a91978c7d55fa2891a7888b02898c6e16fc2eee623a67eca2c5f81040d"
}
```

`filePath` указывает на файл уже в `queued`; `fileHash` — SHA-256 содержимого
(окончательная дедупликация выполняется ETL-пайплайном по `ImportBatches.FileHash`).

## Правила ack/nack

| Исход обработки | Файл | Подтверждение |
|---|---|---|
| `Completed`, `CompletedWithErrors`, дубликат по SHA-256 | `queued` → `processed` | `BasicAckAsync` |
| Статус `Failed` (например, неизвестный формат CSV) | `queued` → `failed` | `BasicNackAsync(requeue: false)` → DLX |
| Неожиданное исключение (БД недоступна и т.п.) | `queued` → `failed` | `BasicNackAsync(requeue: false)` → DLX |

Строки с ошибками валидации не считаются сбоем сообщения: файл со статусом
`CompletedWithErrors` подтверждается. Поскольку requeue отключён, отклонённые
сообщения брокер переносит через `fssp.imports.dead` в `fssp.imports.errors`
(подтверждено заголовком `x-death: reason=rejected` в сообщении).

Открытие файла выполняется с коротким повтором (3 попытки, 400 мс): издатель
сначала публикует сообщение и только потом перемещает файл в `queued`, поэтому
в узком окне между этими действиями файла по `filePath` может ещё не быть.

## Устойчивость к недоступности брокера

В RabbitMQ.Client 7.x нет встроенного автоматического восстановления, поэтому
потребитель сам следит за событиями `ConnectionShutdownAsync` /
`ChannelShutdownAsync` и уходит на переподключение: пауза 5 с между попытками,
хост при этом продолжает работу (наблюдатель и HTTP-эндпоинты не затронуты).
При недоступном брокере публикация из наблюдателя завершается ошибкой, файл
остаётся в `incoming` и будет отправлен после восстановления брокера —
двойной загрузки нет благодаря дедупликации по SHA-256.

## Команды демонстрации

```bash
# Брокер (Docker Desktop должен быть запущен)
docker compose -f deploy/docker-compose.yml up -d
docker inspect -f '{{.State.Health.Status}}' fssp-rabbitmq   # healthy

# Сборка и запуск
dotnet build Fssp.Labs.sln
dotnet run --project src/Fssp.Labs --urls http://localhost:5000

# Справочные документы 3-5005/2026 и 3-5006/2026 (идемпотентно)
sqlcmd -S GUNDONE\SQLEXPRESS -d ФССП -E -f 65001 -i src/Fssp.Labs/Data/seed_reference.sql

# Новый файл → processed; дубликат содержимого → processed без новых строк;
# битый файл → failed + сообщение в fssp.imports.errors
cp samples/proceedings_rabbitmq.csv data/incoming/
cp samples/proceedings_rabbitmq.csv data/incoming/proceedings_rabbitmq_copy.csv
cp samples/proceedings_broken.csv data/incoming/

# Проверки через Management HTTP API (Management UI: http://localhost:15672)
curl -s -u guest:guest http://localhost:15672/api/overview
curl -s -u guest:guest http://localhost:15672/api/queues
curl -s -u guest:guest http://localhost:15672/api/queues/%2F/fssp.imports.errors
curl -s -u guest:guest -X POST -H "content-type: application/json" \
  -d '{"count":1,"ackmode":"reject_requeue_true","encoding":"auto"}' \
  http://localhost:15672/api/queues/%2F/fssp.imports.errors/get
```

## Результаты проверки (реальный прогон 2026-11-28)

- Контейнер `fssp-rabbitmq` в состоянии `healthy`; `/api/overview` вернул
  RabbitMQ 4.4.1. Seed применён дважды — документы `3-5005/2026`,
  `3-5006/2026` вставлены один раз (идемпотентность).
- `proceedings_rabbitmq.csv`: лог «Опубликовано в fssp.imports (ключ csv)…» →
  файл в `queued` → «пакет 94f441e7-a83a-420a-bae0-26c7bb426e24, статус
  Completed, строк 2, загружено 2, отклонено 0» → файл в `processed`.
  `Исполнительное_производство`: 16 → **18** (+2).
- `proceedings_rabbitmq_copy.csv` (то же содержимое, другое имя): «дубликат
  по SHA-256 (пакет 94f441e7-…, статус Completed), производства не создаются»,
  файл в `processed`, ack отправлен, счётчик остался **18**.
- `proceedings_broken.csv`: «пакет c0eb7805-… завершился статусом Failed,
  файл в failed, сообщение — в fssp.imports.errors». Файл в `failed`;
  в `fssp.imports.errors` появилось сообщение: `delivery_mode: 2`,
  `content_type: application/json`, `x-death: {reason: rejected,
  queue: fssp.imports, exchange: fssp.imports}`, payload — JSON выше.
- Статистика очередей после прогона (`/api/queues`):

  | Очередь | durable | messages | publish | deliver_get | ack |
  |---|---|---|---|---|---|
  | `fssp.imports` | true | 0 | 3 | 3 | 2 |
  | `fssp.imports.errors` | true | 1 | 0 | 0 | 0 |

  ack=2 при publish=3: третье сообщение отклонено (nack) и ушло в очередь
  ошибок — сходится. Обмены: `fssp.imports` и `fssp.imports.dead` — direct,
  durable.

Скриншоты веб-консоли: `docs/lab3/rabbitmq-queues.png` (обе очереди) и
`docs/lab3/rabbitmq-errors-queue.png` (детали очереди ошибок).

### Повторная проверка после правок по ревью

- **Брокер остановлен при старте приложения** (`docker stop fssp-rabbitmq`):
  хост остался жив (`curl http://localhost:5000/` → HTTP 404 — Kestrel
  отвечает), потребитель каждые 5 с журналирует «Потребитель RabbitMQ
  отключён (попытка N)… хост продолжает работу».
- **Брокер запущен** (`docker start fssp-rabbitmq`): без перезапуска
  приложения — «Потребитель запущен: очередь fssp.imports…».
- **Нормальный поток**: `proceedings_recheck.csv` (документы `3-5007/2026`,
  `3-5008/2026`) → `processed`, пакет `4f8ab4e5-…` Completed, +2 производства
  (18 → **20**); копия под другим именем → дубликат, `processed`, счётчик
  остался **20**; `proceedings_broken_recheck.csv` → `failed`, в
  `fssp.imports.errors` стало 2 сообщения (демонстрационное сохранено).
- **Перезапуск брокера на ходу** (`docker restart fssp-rabbitmq` при
  работающем приложении): в логе разрыв («Потребитель RabbitMQ отключён…»),
  затем повторное «Потребитель запущен»; `/api/queues/%2F/fssp.imports`
  показывает `consumers: 1`. Файл, отправленный после перезапуска,
  обработан (дубликат, ack, `processed`, БД без изменений) — приложение не
  перезапускалось. Durable-очередь `fssp.imports.errors` сохранила оба
  сообщения через перезапуск контейнера.
