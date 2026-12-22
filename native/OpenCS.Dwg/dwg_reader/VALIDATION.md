# Проверки собственного DWG-reader,01.12.2026

Изолированный crate без runtime-зависимостей, отдельно от Mini FEM.

## Native

- `cargo fmt --manifest-path extra/dwg_reader/Cargo.toml --check` — passed.
- `cargo test --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader -j1 -- --include-ignored`
  с `DWG_READER_FIXTURES` — **75 passed, 0 failed, 0 ignored**. Общий `read_drawing`
  проверен на пяти версиях по точным мировым XYZ, единицам и имени слоя.
- `cargo build --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader -j1` — passed.
- `python extra/dwg_reader/scripts/fetch_fixtures.py target/dwg-research/fixtures`
  проверил SHA256/размеры 44 исходных закреплённых файлов; ещё 8 новых
  fixtures закреплены SHA256 и использованы в новых тестах. Скрипт также создаёт
  отдельный контролируемый CP29 fixture.

R2000: известные точные XYZ LINE0x1CA/layer0x10/modelspace по DXF/AutoCAD dump;
в example все68LINE/5ARC/1CIRCLE/11LWPOLYLINE,5слоёв/16блоков/10INSERT/INSUNITS4
и все мировые LINE по отдельному DXF-графу. Реальные PolyLine2D/3D с парными DXF:
handles/порядок/владельцы/XYZ/width/bulge/elevation и units/model root.
Modern PolyLine3D2007/2010/2013/2018 также совпали с исходным DXF по всем координатам,
handles/порядку/владельцам. Counted arrays проверены на duplicates/missing refs/
неверного владельца SEQEND/лимит. Modern2D vertex-ID layout реализован по ODA,
но нативного CAD-authored modern2D fixture пока нет.
OCS/bulge/transform/reflection/array,layer0/ByBlock/ByLayer/hidden/frozen/off,
циклы/XREF/отсутствующие ссылки и лимиты проверены отдельно.

Строгие CP1251/1252 без U+FFFD; undefined bytes/unknown codepages дают ошибку.
Производный CP29 wire fixture «Стены_Ёж»/«Блок1» с новыми CRC проходит весь
pipeline. Это не CAD-authored кириллический образец. TU проверен на кириллице,
surrogate pairs/invalid UTF-16/length bounds.

Modern:57логических секций Line2004/2010/2013/2018 совпали побайтно с независимым
oracle. Golden size/CRC32/SHA256 — `tests/data/modern_sections.tsv`.
LINE2010/2013/2018 и curves трёх версий плюс example2018 сверены с DXF:
14ARC/6CIRCLE/30LWPOLYLINE, все параметры/handles/вершины/width/bulge/OCS;
слои/имена/flags/ACI, блоки/базы и все10INSERT/2ownedATTRIB example2018.
Все мировые LINE example2007/2018 совпали с независимым DXF-графом.
Counted ownership исключает orphan и отвергает duplicate. ByBlock RGB наследуется отдельно от ACI.

HEADER INSUNITS/formats/root handles/INSBASE — по DXF. Cached EXTMIN/MAX
отличаются после пересохранения и отдельно сверены с decoder API
(`modern_header.tsv`). Header frame CRC/truncation/unsupported REQUIREDVERSIONS проверены.

Dynblocks2018:48 101объектов,45 316LINE/706ARC/113CIRCLE/605LWPOLYLINE,
69слоёв/76блоков/97INSERT. **Все45 316LINE** совпали с независимым API по
handles/layers/startXYZ/endXYZ, oracle record errors0. Canonical64-byte records:
CRC32 `4e25d7d2`, SHA256
`f89544a2acb0c3372a378bba157d247c13fd69795e572c2340bd561c64082a85`.
Это регрессия52страничной карты (включая length2035) и97страниц объектов.
Обход дал33 206поддержанных видимых экземпляров; их визуальная полнота не проверена.
DXF Dynblocks имеет другое число anonymous blocks и не служит точным golden сцены.

Oracle — отдельный исследовательский ezdwg-core0.22.0, commit
`1e66f0d853a785e9f984a6385a72b5bb16d96842`, вызываемый только через API.
Он не входит в зависимости/сборку собственного reader, его код не переносился.
Только для R2007 LZ добавлен исследовательский bridge к приватному декомпрессору
snapshot (точный append записан в `target/dwg-research/r21-oracle-bridge.json`).
На этом этапе его тело не читалось/не переносилось; сравнивались272байта выхода и CRC64.
Все13именованных логических секций Line2007 побайтно совпали с независимым API;
golden size/CRC32/SHA256 — `tests/data/r2007_sections.tsv`.

Локальный AC1021 «2021_10_14_Предварительный_конструктив_v2_Разрезы.dwg»:
4936объектов,2878LINE/16ARC,89слоёв,63блока,304INSERT,INSUNITS4.
Все2878LINE (handles/layers/XYZ) и все152имени таблиц (89слоёв/63блока) совпали
с независимыми public record/LINE/string-stream API. У88слоёв и52блоков имена
неASCII; декодирование строгое, без созданных replacement characters.
Oracle errors0; canonical LINE SHA256
`2b67746b6f0d8e7b1299ab2a9fe731c0520c39da4ffec1fbf11180398fdecf9c`.
Обход дал3804поддержанных видимых экземпляра. Визуальная полнота и все мировые
координаты этого пользовательского файла независимо не сверялись. В текущем
срезе TEXT/MTEXT/HATCH уже прочитаны — см. новые проверки ниже; остальные
неподдержанные типы остаются явно skipped. Локальные сравнения только в target/dwg-research,
пользовательский файл не менялся/не загружался наружу.

Локальный AC1032 «Блок для триангуляции» прочитан без изменения/загрузки наружу:
14секций,293объекта,7LWPOLYLINE,1слой,10блоков,1INSERT,INSUNITS1.
Нативного парного DXF/визуальной сверки этого файла нет; масштаб не применяется.

## WebAssembly

- `cargo check ... --target wasm32-unknown-unknown -j1` — passed.
- `cargo build ... --target wasm32-unknown-unknown -j1` — passed.
- Test-only `wasm_fixture --features fixture-check` — build passed.
- `node extra/dwg_reader/scripts/check_wasm.mjs target/dwg-own-reader/wasm32-unknown-unknown/debug/examples/wasm_fixture.wasm`
  — passed,Node24.22.3, **host imports0**.

Свежий WASM реально декодировал R2000 LINE/750-object model/legacy3D и R2018
LINE/example: exact XYZ,CP1251,curves/Unicode tables/INSUNITS/BLOCK+INSERT placement.
Также исполнен R2007 example: RS/LZ/CRC64,геометрия/таблицы/units и BLOCK+INSERT.
Общий facade `read_drawing` также реально выполнен для R2007 в свежем WASM.
Дополнительный WASM fixture R2018 PolyLine3D подтвердил точные XYZ и порядок
вершин относительно R2000 sample, counted ownership и успешный обход сцены.
Не нужны WASI/runtime filesystem/внешний exe/сервер. Это WebAssembly-исполнение,
не UI-тест браузера.

## Не проверялось и ограничения

UI интеграции добавлен в исходники; полные Mini FEM build/test/smoke/рендеринг
проверяет основной агент отдельно. Собственным DWG-агентом эти общие сборки не запускались. Визуальная
полнота CAD/все writers/codepages/динамические классы не проверены.
R2004 пока только контейнер. В R2007 нет исправления RS-ошибок; для encoding1
проверяются CRC64/checksum данных, его parity/padding и случайный контрольный
хвост header не интерпретируются. Initial-prefix LZ с length0 явно unsupported. Многие классы
skipped; modern2D legacy требует native fixture. Modern proxy graphics/associated data store/
nonzero REQUIREDVERSIONS — явный unsupported. HEADER сохраняет opaque suffixes;
layer XRECORD transparency не разрешается. Пиковая память пользовательских файлов
не измерялась. Приложения не закрывались, ПО/сервер/EXE/GitHub не менялись.
Лицензия проекта не менялась; Unicode notice сохранён, юридического аудита не было.

## Адаптер приложения

- `rustfmt --check --edition2021 --config skip_children=true` дляdwg_import.rs,
  app.rs,mod.rs,project_ui.rs,underlay_ui.rs,generator.rs — passed
  (в фактической команде `--edition 2021`).
- `python extra/dwg_reader/scripts/check_adapter.py` —6passed,1ignored.
  Проверены вертикальныйLINE рядом с обычным, отсутствие отрисовки
  неиспользуемого определения блока, ACI/truecolor, кириллица, скрытый слой,
  inches/unitless/неизвестные единицы, пустой результат, битая кодировка,
  R2004 и лимит32МиБ; скрытый INSERT с ребёнком на видимом слое; отражённая дуга и главные оси sheared окружности.
- `python extra/dwg_reader/scripts/check_adapter.py --ignored` с
  `DWG_READER_FIXTURES` —1passed: реальные LINE2000/2007/2018 с точными
  XY*25.4, обрезанные файлы отклонены, example_2000 сINSERT/скрытым слоем.
- `python extra/dwg_reader/scripts/check_adapter.py --wasm` —passed
  (`cargo check --target wasm32-unknown-unknown --tests -j1 --offline`).

Это проверка фактического адаптера и извлечённых фактическихDTO приложения
в маленьком временном crate безGUI; UI/контроллер не подменяются доказательством
этого теста. КомпиляциюUI и локальный native/Web выпуск выполняет основной агент.

## Текущий production-срез TEXT/MTEXT/ELLIPSE/HATCH

Полный crate-прогон с public fixtures: **75 passed, 0 failed, 0 ignored**,
лог `target/dwg-research/production-final-reader-tests.log`. `cargo fmt --check`,
native `cargo build -j1 --offline`, WASM `cargo check --tests -j1 --offline` и
WASM `cargo build -j1 --offline` прошли. Общие FEM/Web сборки выполняет основной
агент отдельно; эти команды собирали только маленький reader.

- 100 TEXT/MTEXT из example пяти версий проверены по handles/layers/styles,
  UTF8/эквивалентным CAD escapes, insertion/axis/normal, размерам и выравниванию.
  Для R2010/R2013 используется общий source example-2007.dxf со стабильными
  handles, а не отдельный экспорт этих версий. Ещё 2 MTEXT сверены с Text-2007.dxf.
- 167 ELLIPSE по paired/source DXF: raw параметры/слои и аналитические точки;
  все 162 handles Dynblocks совпали. Общую anonymous-block сцену этого DXF
  не считаем полным oracle для DWG.
- Fixed HATCH: 9 объектов пяти версий и Dynblocks; 109 независимых DXF-строк
  проверяют ordered loops/vertices/LINE/ARC, bulge, handles, patterns, seeds.
- Single-pass read_drawing: новые vectors и skipped counts, точные координаты,
  кодировка, atomic input truncation, text/HATCH budgets. Отдельно R2000/R2018
  подтверждают новые PrimitiveRef в INSERT, counted ownership, layer0/ByBlock/RGB,
  source transparency, invisibility и отсутствие unused definitions.
- Топология: nested holes/islands, Normal/Outer/Ignore, reversed rings, disjoint
  regions, ambiguous intersections/touches, caps, OCS/units/reflection/shear.
- Pattern clipping: площадь-сумма длин 88/84/100 для Normal/Outer/Ignore при spacing1;
  dash phase через holes, staggered tangent offset, negative cycles, dot descriptors,
  все resource caps, никакого укрупнения density. Настоящий ANSI31 читает family90°
  и spacing1.25 при global45°/scale10, не удваивая преобразование.
- Неподдержанный optional record пропускается целиком с причиной; CRC/structure/
  invalid encoding и limits остаются fatal. Отдельный policy test это проверяет.

Видимые modelspace counts public example2000/2007/2018 одинаковы:
Text2, MText1(handle179), Ellipse1, Hatch1(handle24F, ANGLE pattern).
Остальные17 MTEXT — определения/размерные блоки; они не рисуются без поддержанного
INSERT/DIMENSION. Dynblocks modelspace: MText1(C1AE), Ellipse0, Hatch4, включая
BD42 solid/style0 с отверстиями и три patterned. Определения raw и видимые
экземпляры не смешиваются в отчёте.

Пользовательский AC1021: 600 MTEXT совпали с независимым public exact API по raw
UTF8/handles/layers/styles и геометрическим параметрам (0 расхождений), отчёт
`target/dwg-research/local-cut-mtext-comparison.json`. Все 600 normalizer-строк
совпали с прежним DXF helper; 196 содержат кириллицу, 119 font и 119 width commands
отмечены явно. Все 489 HATCH проходят raw reader и topology: 584 отдельных regions,
в фактическом containment holes0; patterned449/double0. Итоговый общий обход4935
видимых экземпляров. Пользовательские данные не добавлены в repo-тесты, файл
не менялся и не передавался наружу. Полный визуальный CAD match не заявляется.

Новый `scene_wasm` реально исполнен Node: единый read_drawing на пяти версиях,
100 TEXT/MTEXT, точные start/quarter ELLIPSE точки, HATCH topology, настоящий
pattern clipping, новый modelspace registry и Unicode. Host/WASI imports0.
Это выполнение pure-Rust WebAssembly, не UI-тест браузера.

Ограничения: полный font/layout/SHX, annotative/columns/background edge coverage,
class-based HATCH, spline boundary tessellation и user-defined double1 ещё не
подтверждены. Градиенты не заменяются solid и пока пропускаются приложением явно.
Сложные пересекающиеся HATCH loops дают unsupported; слишком плотный pattern —
LimitExceeded целой штриховки, без частичных линий/масштабирования.

## Воспроизводимость Text-escape-2000

`make_text_escape_fixture.py` перенесён в `scripts` и подключён к общему
`fetch_fixtures.py`. Полный fetch-проход выполнен дважды в новой папке
`target/dwg-research/fresh-text-escape-fixtures-20261201`. Её начальные
52 публичных файла взяты из проверенного локального кэша hardlink-ами;
сетевой urlopen заменён запретом, поэтому повторных загрузок **0**.
Оба производных образца созданы, text-escape SHA256 совпал на двух запусках.
Исходник не изменился; неправильный source и одинаковые source/destination
отклонены без записи. Standalone CLI проверен из другого cwd.

Уже собранный reader успешно прочитал свежий производный DWG с CRC-проверкой:
modelspace Text2/MText1/Ellipse1/Hatch1, MTEXT179 содержит Unicode escape.
Это controlled derived encoding fixture с прежними cached extents, не
native-CAD-authored образец. JSON-подтверждение и fetch log находятся в новой
папке. Reader/src и Cargo.toml проверены по freeze SHA256 — изменений нет;
Rust/FEM/Web пересборок для этой правки не выполнялось.

## MTEXT background BD: reserved BL opcode (01.12.2026)

Сбой `InvalidEncoding offset786521 reserved BL opcode` локализован в
MTEXT0x2E02, object-section offset786344, background CMC. Читался масштаб
фона как BL по опечатке ODA5.4.1 §20.4.46 p149; фактическое поле — BD,
значение1.25. В самой таблице ODA указан default1.5, несовместимый с BL.
[Официальный MTEXT DXF group45](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-5E5DB93B-F8D3-4433-ADF7-E92E250D2BAB.htm)
и [double-тип диапазона40–59](https://help.autodesk.com/cloudhelp/2020/ENU/AutoCAD-DXF/files/GUID-2553CF98-44F6-4828-82DD-FE3BC7448113.htm)
подтверждают дробную семантику. Wire-тип BD проверен полным окончанием
data/string/handle streams, а не альтернативным поиском следующего поля.

Минимальное исправление: `Background.scale:u32` → `f64`, чтение BL → BD.
Сам BL-кодек, reserved opcode, CRC и политика атомарной ошибки не изменены.
Новый always-on unit test содержит12 комбинаций fractional scale/flags1,3,0x10;
проверяет CMC RGB, Unicode color/book names, raw transparency, R2018 redundant
layout, STYLE/APPID и все побайтные усечения; NaN остаётся InvalidEncoding.
Это собственный synthetic wire test, не native-CAD-authored fixture.

Полный внешний readonly fixture:966082 bytes, SHA256
`27f746b3fdbc08e4d873812bbb7addea5f7a4187ef1f1cd9e0c45ee2d0c64df9`.
Он не включён в репозиторий и не передавался сервисам. Native test получает
его путь из `DWG_BACKGROUND_FIXTURE` и проверяет19279 objects,1479 MTEXT,
261 HATCH,11328 modelspace placements, flags3/scale1.25 у0x2E02 и отсутствие
unsupported optional records. Это не подтверждение всех19279 типов объектов:
прочие типы по-прежнему перечисляются в skipped_object_types.

Выполнены77 native tests,0 failed,0 ignored (прежние75+2 новых),
`cargo fmt --check`, native build. Log:
`target/dwg-research/mtext-background-native-tests.log`.
Изолированный WASM с этим же входом реально исполнен Node, все указанные
counts/placement/scale совпали, host imports0. Артефакт с приватными байтами
остаётся только локальным в target и не опубликован. Публичный `scene_wasm`
пяти версий также пересобран/исполнен:100 TEXT/MTEXT, ellipse points,
HATCH topology/pattern, registry и Unicode, host imports0.

```powershell
$env:DWG_READER_FIXTURES='<папка публичных SHA-проверенных fixtures>'
$env:DWG_BACKGROUND_FIXTURE='<путь к внешнему readonly DWG>'
cargo test --offline --manifest-path extra/dwg_reader/Cargo.toml -j1 -- --include-ignored
```

Если внешнего файла нет, публичный прогон выполняется с дополнительным
`--skip external_r2018_fractional_mtext_background_preserves_complete_drawing`.
Полные FEM/Web builds и визуальная проверка приложения выполняются отдельно
основным агентом. На уровне HATCH topology данного файла254 records проходят,
7 имеют `unordered/disconnected HATCH boundary edges`; их границы не
исправлялись эвристически и поддержка не объявлена.
