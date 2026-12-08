# clarabel_ffi — обёртка Clarabel для CSlimit

Нативная библиотека с одной функцией `clarabel_lp_solve` вокруг крейта [`clarabel`](https://crates.io/crates/clarabel) 0.11.1 (Apache 2.0): задача ЛП в форме min qᵀx, Ax + s = b, s ∈ {0}ⁿᶻ × ℝ₊ⁿⁿ, матрица A — CSC. Вызывается из `CSlimit/Lp/ClarabelLinearProgramSolver.cs`.

Готовая сборка лежит в `CSlimit/native/win-x64/clarabel_ffi.dll` и копируется в выход как `runtimes\win-x64\native\clarabel_ffi.dll`. Пересобирать нужно только при правке `src/lib.rs` или смене версии крейта.

## Контракт

`info_out`: [статус, цель, собственное время решения, с, итерации]. Статус: 1 — решено, 2 — несовместна, 3 — неограничена, 4 — решено с пониженной точностью, прочее — сбой. Возврат функции: 0 — вызов прошёл, −1 — паника внутри Rust (перехвачена `catch_unwind`). `method`: 0 — QDLDL, 1 — faer (`max_threads` = 0 — по числу ядер).

## Сборка (Windows x64)

Нужен Rust (rustup). Компонент C++ Visual Studio не нужен: сборка идёт GNU-тулчейном.

```powershell
rustup toolchain install stable-x86_64-pc-windows-gnu --profile minimal
cd CSlimit\native\clarabel_ffi
cargo +stable-x86_64-pc-windows-gnu build --release --locked
copy target\release\clarabel_ffi.dll ..\win-x64\clarabel_ffi.dll
```

- `--locked` — версии зависимостей строго по `Cargo.lock`.
- Опцию `default-features` у `clarabel` не отключать: без неё крейт не собирается (нужен `serde`).
- Опция `faer-sparse` включена ради выбора `method = 1`; на плитах QDLDL быстрее, он по умолчанию.
- Получившаяся DLL зависит только от системных библиотек Windows (проверка: `objdump -p clarabel_ffi.dll | findstr "DLL Name"`).
- Каталог `target/` в Git не попадает.

После замены DLL: `dotnet test CSlimit.Tests` (тесты `ClarabelLinearProgramSolverTests` и перекрёстная проверка с HiGHS).

## Лицензии

Clarabel и его зависимости — см. `THIRD-PARTY-NOTICES.md` в корне репозитория.
