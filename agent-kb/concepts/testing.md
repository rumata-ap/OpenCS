# Тесты: что запускать, а что — только по просьбе пользователя

## Проекты (список классов — в инвентарях `projects/*Tests.md`)

- `CScore.Tests` — xUnit, чистое доменное ядро. По умолчанию (~30 с) **без** долгих проверок поверхностей прочности/трещиностойкости: они помечены `Category=Slow` и отфильтрованы через `VSTestTestCaseFilter` в `Directory.Build.props`.
- `CSfea.Tests` — xUnit (с 2026-10-06), soft-check стиль: `TestHarness.Check`/`CheckRel` накапливают PASS/FAIL, атрибут `[HarnessChecks]` на классе после метода валит факт с полным списком FAIL; параллелизация тестов отключена; медленные прогоны паритета — под `CSFEA_SLOW=1` (`TestHarness.RunSlow`).
- `OpenCS.Tests`, `OpenCS.Gmsh.Tests`, `OpenCS.OpenSees.Tests`, `OpenCS.Reporting.Tests`, `CSlimit.Tests` — тесты соответствующих проектов.

## Жёсткие правила (указание пользователя 27–28.10.2026, для всех сессий)

- **Не запускать** `Category=Slow` (построение поверхностей прочности и трещиностойкости, ~18–19 мин): `-p:VSTestTestCaseFilter=` и `--filter Category=Slow` — только по явной просьбе.
- **Не запускать** весь `OpenCS.Tests` (~8 мин) без просьбы; только затронутые классы через `--filter`.
- «Полный прогон» в конце работы = `dotnet test CScore.Tests` (по умолчанию, без Slow) + тесты затронутых классов в остальных проектах.

## Стандартные команды

```powershell
dotnet test CScore.Tests
dotnet test CSfea.Tests
dotnet test CScore.Tests --filter "FullyQualifiedName~Sp63"   # пример точечного запуска
dotnet build OpenCS.sln
```

## Подводные камни

- `CSTriangulation` ссылается на вендорный `Triangle.dll`; exe-проекты, которым нужна та же DLL в рантайме (`OpenCS`, `CSfea.Tests`, `StrainTest`, `TriTest`), должны ссылаться на неё напрямую через тот же `HintPath`, иначе не попадёт в `.deps.json`.
- Порядок сборки важен: `CSmath → CSTriangulation → CScore → OpenCS`; `dotnet build` по решению решает сам.
- **Блокировка `testhost.exe` на Windows (`Win32Exception (5): Отказано в доступе`):** скопировать `bin\Debug\<tfm>` в свежую папку `%TEMP%`, удалить `testhost.exe` и запускать `dotnet vstest`:
  ```powershell
  $tmp = Join-Path $env:TEMP ("vstest_" + [guid]::NewGuid().ToString("N"))
  Copy-Item "CSground.Tests\bin\Debug\net10.0" $tmp -Recurse
  Remove-Item (Join-Path $tmp "testhost.exe") -ErrorAction SilentlyContinue
  dotnet vstest (Join-Path $tmp "CSground.Tests.dll") --TestCaseFilter:"FullyQualifiedName~Sp22"
  Remove-Item $tmp -Recurse -Force
  ```
- **Автопроверка WPF GUI через Windows UI Automation:** запускать через `dotnet OpenCS\bin\Debug\net10.0-windows\OpenCS.dll` (не `OpenCS.exe`, чтобы избежать `UnauthorizedAccessException` в `ProjectFile.IsInUse`); полная инструкция — в навыке `opencs-wpf-ui-automation`.
