# Лабораторная №1 — ETL для базы: материалы для отчёта

## Схема Extract → Transform → Load

- **Extract** — `Etl/CsvProceedingReader.cs`: читает CSV (UTF-8, разделитель `;`,
  культура `ru-RU`), сохраняет номер исходной строки (`LineNumber`),
  ошибки формата возвращает как понятное сообщение, а не исключение.
- **Transform** — `Etl/ProceedingValidator.cs` + `Etl/ProceedingTransformer.cs`:
  обязательность полей, дата `дд.ММ.гггг`, допустимый статус
  (`Активно`, `Приостановлено`, `Окончено`), должник ≠ взыскатель,
  дубликаты бизнес-ключа (номер дела + дата возбуждения) внутри файла;
  обрезка пробелов и поиск ровно одной записи справочника по номеру дела,
  табельному номеру и ИНН.
  Нормализация статуса (без учёта регистра, после обрезки пробелов):
  `в работе`/`активно` → `Активно`, `завершено`/`окончено` → `Окончено`;
  канонические статусы не меняются, неизвестные — ошибка строки.
- **Load** — `Etl/EtlPipeline.cs`: SHA-256 файла, запись `ImportBatches`,
  загрузка корректных строк в `Исполнительное_производство`, ошибки строк в
  `ImportRowErrors`, одна транзакция; статусы `Completed` /
  `CompletedWithErrors` / `Failed`. Повтор файла распознаётся по хешу
  (`isDuplicate: true`), повторные производства не создаются.

## Команды проверки

```bash
# Сборка
dotnet build Fssp.Labs.sln        # Ошибок: 0

# Схема служебных таблиц (идемпотентно, повторный запуск не пересоздаёт)
sqlcmd -S GUNDONE\SQLEXPRESS -d ФССП -E -i src/Fssp.Labs/Data/schema_etl.sql

# Справочные документы без производств (для загрузки)
sqlcmd -S GUNDONE\SQLEXPRESS -d ФССП -E -f 65001 -i src/Fssp.Labs/Data/seed_reference.sql

# Запуск API
dotnet run --project src/Fssp.Labs/Fssp.Labs.csproj --urls http://localhost:5000

# Загрузка CSV
curl --data-binary @samples/proceedings_mixed.csv -H "Content-Type: text/csv" \
  -H "X-File-Name: proceedings_mixed.csv" http://localhost:5000/api/imports
```

## Результат загрузки `samples/proceedings_mixed.csv` (8 строк)

```json
{
  "batchId": "220d3f31-dc30-492f-957c-bbde378f2397",
  "status": "CompletedWithErrors",
  "totalRows": 8,
  "loadedRows": 2,
  "errorRows": 6,
  "isDuplicate": false
}
```

Отклонённые строки (все 6 типовых ошибок):

| Строка | Поле | Причина |
|---|---|---|
| 4 | Предмет исполнения | Поле обязательно |
| 5 | Дата возбуждения | Некорректная дата «30.02.2026» |
| 6 | Табельный номер | Сотрудник «9999» не найден в справочнике |
| 7 | Номер дела | Документ «9-9999/2099» не найден в справочнике |
| 8 | ИНН должника | Фигурант с ИНН «0000000001» не найден в справочнике |
| 9 | Номер дела | Дубликат бизнес-ключа внутри файла |

Повторная отправка того же файла:

```json
{"batchId": "220d3f31-dc30-492f-957c-bbde378f2397", "status": "CompletedWithErrors", "isDuplicate": true}
```

## SQL-результат выгрузки

```sql
SELECT COUNT(*) FROM dbo.Исполнительное_производство;  -- было 12, стало 14 (+2)
SELECT ID, Дата_Возбуждения, Статус, FK_Документ
FROM dbo.Исполнительное_производство WHERE ID >= 17;
-- 17 | 15.01.2026 | Активно        | 16  (документ 3-5001/2026)
-- 18 | 20.01.2026 | Приостановлено | 17  (документ 3-5002/2026)
SELECT Status, TotalRows, LoadedRows, ErrorRows FROM dbo.ImportBatches;
-- CompletedWithErrors | 8 | 2 | 6
SELECT COUNT(*) FROM dbo.ImportRowErrors;  -- 6
```

## Визуализация

`GET http://localhost:5000/imports/220d3f31-dc30-492f-957c-bbde378f2397` —
HTML-страница без JavaScript: сводка пакета (статус, всего/загружено/отклонено),
таблица загруженных производств и таблица отклонённых строк с причинами.
Весь текст из CSV HTML-кодируется. JSON-вариант: `GET /api/imports/{id}`.

Скриншот визуализации: `docs/lab1/import-visualization.png`.

Строка подключения задаётся через пользовательские секреты:

```bash
dotnet user-secrets set "ConnectionStrings:Fssp" \
  "Server=GUNDONE\SQLEXPRESS;Database=ФССП;Trusted_Connection=True;TrustServerCertificate=True" \
  --project src/Fssp.Labs
```

или через переменную окружения `ConnectionStrings__Fssp`.

## Проверка нормализации статусов (samples/proceedings_status_normalization.csv)

Файл содержит 2 корректные строки со статусами-синонимами `в работе` и `окончено`
(документы `3-5009/2026`, `3-5010/2026` добавлены `Data/seed_reference.sql`,
скрипт применён дважды — идемпотентно).

```bash
curl --data-binary @samples/proceedings_status_normalization.csv \
  -H "Content-Type: text/csv" -H "X-File-Name: proceedings_status_normalization.csv" \
  http://localhost:5000/api/imports
```

Результат: `{"status": "Completed", "totalRows": 2, "loadedRows": 2, "errorRows": 0}`.

Сохранённые статусы — канонические, а не исходные синонимы (сравнение с бинарным
 collation `Cyrillic_General_BIN`):

```text
ID 27 (3-5009/2026): BINARY-EXACT-Активно   0x10043A044204380432043D043E04
ID 28 (3-5010/2026): BINARY-EXACT-Окончено  0x1E043A043E043D04470435043D043E04
```

Неизвестный статус по-прежнему отклоняется: строка со статусом
`на рассмотрении` → ошибка «Недопустимый статус «на рассмотрении».
Допустимые: Активно, Приостановлено, Окончено.»
