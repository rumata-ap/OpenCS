# Хранение данных (SQLite, DatabaseService)

Источник правды по схеме — код, а не этот текст: `OpenCS.App/Utilites/DatabaseService.cs` (написание папки «Utilites» — как в репозитории). Актуальный список таблиц — в [`../registries.md`](../registries.md) (раздел «Таблицы БД», генерируется из `CREATE TABLE`).

- Стек: сырой SQLite через `Microsoft.Data.Sqlite` (ADO.NET), **не** EF Core. Все CRUD — в `DatabaseService`, запросы параметризованы.
- Вложенные объекты сериализуются JSON-колонками (Newtonsoft.Json) — контракты сериализации живут рядом со схемами таблиц в том же файле.
- ID сущностей — `int` (SQLite auto-increment), присваиваются после INSERT через `last_insert_rowid()`.
- Файл БД — `dbapp.db` в корне решения; в Git не коммитится (см. `.gitignore`).
- Схема эволюционирует миграциями внутри `DatabaseService.cs`: `CREATE TABLE IF NOT EXISTS ...` встречается повторно в миграционных блоках — поэтому в реестре таблицы дедуплицируются по первому появлению.
- Провайдеры отчётов результатов задач регистрируются не здесь, а в `OpenCS.Reporting` (`ReportProviderRegistry.CreateDefault`) — см. `registries.md`.

Что делать агенту: новую таблицу/колонку — только правкой `DatabaseService` (+миграция по существующему образцу в том же файле), список таблиц в реестре обновится сам при перегенерации базы знаний.
