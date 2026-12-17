# Конвейер расчётных задач (TaskRunner)

Точка входа: `OpenCS.App/Tasks/TaskRunner.cs`, статический класс `TaskRunner`.

## Как устроено

- Реестр видов задач — словарь `Handlers: Dictionary<string, ITaskHandler>` в том же файле: `"kind" = new Handler()`. Актуальный список (67 видов на 17.12.2026) — в [`../registries.md`](../registries.md); не ищите виды задач по коду заново.
- `TaskRunner.Run(task, section, item, settings, ctx)` **никогда не бросает**: ошибки упаковки возвращаются `CalcResult` со статусом `error`, неприменимость — `not_applicable` (с `reason_code` в `DataJson`).
- До диспетчеризации стоят три жёстких guard-а (примеры именно в `Run`): снятый вид `steel_torsion`; идеализированное параметрическое армирование неподдерживаемых видов (`ParametricRebarApplicability`); область сечения со ссылкой на удалённый материал (иначе интегралы молча теряют область).
- Неизвестный `Kind` → `error` с `reason_code: "unknown_kind"`.
- Батч-варианты (`*_batch`) — параллельные обработчики поверх одиночных (образец: `StrainStateBatchHandler`).

## Куда смотреть при работе с задачами

- Интерфейс обработчика и контекст запуска: файлы рядом с `TaskRunner.cs` в `OpenCS.App/Tasks/`.
- Параметры задачи — JSON в `CalcTask` (см. `concepts/persistence.md`); старые проекты без новых полей должны читаться (поля с дефолтами).
- Результат без провайдера отчёта не собирается: регистрация — `OpenCS.Reporting` (`ReportProviderRegistry.CreateDefault`), список — в `registries.md`.
- Для `steel_check_batch` ход определяющей строки хранится в `governing_detail` результата пакета. В отличие от остальных общих пакетов WPF не пересчитывает эту строку при экспорте. Если поле отсутствует, доступна сводка. В одиночном результате СП 16 для подстановок используются `details[].variables` и `properties`. Геометрия на рисунке берётся из текущей модели.
