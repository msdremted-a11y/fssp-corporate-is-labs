# Лабораторная №2 — Транспортные файлы: материалы для отчёта

## Архитектура

- **`Services/TransportFileOptions.cs`** — настройки секции `TransportFiles`:
  `IncomingDirectory`, `QueuedDirectory`, `ProcessedDirectory`, `FailedDirectory`
  (относительные пути разрешаются от корня репозитория — двумя уровнями выше
  `ContentRootPath` = `src/Fssp.Labs`), `PollIntervalSeconds`.
- **`Services/FileWatcherService.cs`** — `BackgroundService` на `PeriodicTimer`:
  каждый цикл перечисляет только `*.csv` верхнего уровня `incoming`. Файл сначала
  открывается `FileStream` с `FileShare.None` — недокопированный (занятый другим
  процессом) файл открыть не удаётся, и он подбирается следующим циклом. Затем в
  отдельном DI-scope (`IServiceScopeFactory`, т.к. `FsspDbContext` scoped)
  вызывается `IEtlPipeline.ProcessAsync`. Успех (`Completed`/`CompletedWithErrors`
  или дубликат) — файл перемещается в `processed`; ошибка — в `failed`
  (`MoveToUnique` добавляет метку времени при совпадении имён). Каталог `queued`
  создаётся, но зарезервирован под RabbitMQ (лабораторная №3). Отдельный Windows
  Service, Quartz и Hangfire не используются.
- **`Etl/EtlPipeline.cs`** (лабораторная №1, без изменений) — вычисляет SHA-256
  содержимого и проверяет его по `ImportBatches.FileHash`: завершённый пакет с
  таким хешем → `IsDuplicate=true`, содержимое повторно не загружается. Поэтому
  одинаковые файлы под разными именами считаются одним файлом, а разное
  содержимое под одним именем — новым файлом.
- **`Data/FsspDbContext.cs`** — без изменений: хеш хранится в колонке
  `ImportBatches.FileHash char(64)`, добавленной ещё в лабораторной №1.
- **`Program.cs`** — `Configure<TransportFileOptions>` (секция `TransportFiles`)
  + `AddHostedService<FileWatcherService>()`.

## Настройка частоты опроса

```json
"TransportFiles": {
  "IncomingDirectory": "data/incoming",
  "QueuedDirectory": "data/queued",
  "ProcessedDirectory": "data/processed",
  "FailedDirectory": "data/failed",
  "PollIntervalSeconds": 10
}
```

При старте служба журналирует фактический интервал:
`Наблюдение за транспортными файлами запущено: ...\data\incoming, интервал опроса 10 с.`

## Команды демонстрации

```bash
# Сборка
dotnet build Fssp.Labs.sln

# Справочные документы 3-5003/2026 и 3-5004/2026 (идемпотентно)
sqlcmd -S GUNDONE\SQLEXPRESS -d ФССП -E -f 65001 -i src/Fssp.Labs/Data/seed_reference.sql

# Запуск (наблюдатель стартует вместе с приложением)
dotnet run --project src/Fssp.Labs --urls http://localhost:5000

# Новый файл: обрабатывается и перемещается в data/processed
cp samples/proceedings_second.csv data/incoming/

# Повтор содержимого под другим именем: дубликат по SHA-256,
# новых производств нет, файл тоже уходит в processed
cp samples/proceedings_second.csv data/incoming/proceedings_second_copy.csv
```

## Результаты проверки (PollIntervalSeconds временно = 2)

- Стартовый лог: «интервал опроса 2 с.» — значение читается из конфигурации.
- `proceedings_second.csv` скопирован в 22:52:58, обработан к 22:53:00
  (один цикл опроса), перемещён в `processed`. Пакет `a331f900-…`:
  `Completed`, строк 2, загружено 2, отклонено 0.
  `Исполнительное_производство`: 14 → 16 (+2, документы 3-5003/2026 и 3-5004/2026).
- `proceedings_second_copy.csv` (то же содержимое, другое имя):
  «дубликат по SHA-256 (пакет a331f900-…), производства не создаются»,
  `ImportBatches` и `Исполнительное_производство` не изменились.
- После перезапуска приложения `after_restart_copy.csv` с тем же содержимым
  снова распознан дубликатом того же пакета — хеш хранится в БД.
- Файл, удерживаемый другим процессом (`FileShare.None` из PowerShell),
  два цикла опроса оставался в `incoming` и был обработан только после
  освобождения — недокопированный файл не читается.
- Путь ошибки: файл, чьё содержимое ранее не загружалось и не проходит
  ограничения БД, переводится пакетом в `Failed` и перемещается в `failed/`
  (см. примечание в отчёте задачи о `samples/proceedings_mixed.csv`).

После проверки `PollIntervalSeconds` возвращён к 10.
