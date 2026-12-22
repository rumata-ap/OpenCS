# Собственный DWG reader

Для Python доступен отдельный пакет [rconcretedwg](python/README.md) с тем же парсером. Он принимает путь к DWG или байты и возвращает слои, исходные сущности и размещения блоков.

`mini_fem_dwg_reader` — отдельный экспериментальный crate Mini FEM без внешних
зависимостей. Принимает `&[u8]`; читает **AC1015 / R2000: LINE, ARC, CIRCLE,
LWPOLYLINE, legacy POLYLINE/VERTEX 2D/3D, TEXT/MTEXT, ELLIPSE, HATCH,
слои, INSUNITS, BLOCK_HEADER, INSERT/MINSERT**.
Общий `read_drawing` читает проверенное подмножество R2000/R2007/R2010/R2013/R2018;
R2004 пока имеет только контейнер секций. Отдельные API доступны для диагностики.
В Mini FEM подключён отдельным адаптером `src/plan_trace/dwg_import.rs`: кнопка
«Импорт *.DWG», общее дерево «DXF / DWG» и тот же источник геометрии для узлов,
что у DXF. Сам crate остаётся независимым от UI. Полная поддержка DWG не заявляется.

```rust
use mini_fem_dwg_reader::{read_drawing, Limits};
# fn example(bytes: &[u8]) -> Result<(), mini_fem_dwg_reader::Error> {
let drawing = read_drawing(bytes, &Limits::default())?;
for line in &drawing.lines {
    // Исходные XYZ в единицах чертежа. Масштаб в миллиметры не назначается.
    println!("{}: {:?} -> {:?}", line.handle, line.start, line.end);
}
# Ok(())
# }
```

Читаются таблица секций, карта объектов с несколькими страницами, длины записей,
геометрия и handles. Дуги сохраняют углы в радианах, полилинии — bulge,
замыкание/plinegen, ширины, elevation/extrusion. `geometry::Ocs` переводит OCS в WCS;
`LwPolyline::segment` строит аналитическую дугу с правильным знаком bulge.
Проверяются CRC заголовка файла, HEADER VARIABLES, карты и каждой записи,
включая пропускаемые типы. Ссылки `Model` / `Paper` / `OwnedBy(handle)` сохраняются.

`Drawing::modelspace_instances(&Limits)` раскрывает поддержанные видимые
примитивы по ссылкам BLOCK/INSERT, сохраняет исходный handle, путь вставок,
эффективный слой/цвет и affine-преобразование. Учитываются layer0, ByBlock/ByLayer,
frozen/off/invisible, базовая точка, поворот, OCS, отрицательные/неравномерные
масштабы и MINSERT-массивы. Круг после неравномерного масштаба не выдаётся за круг:
исходная аналитическая геометрия и affine-преобразование остаются раздельными.
Цикл/отсутствующая ссылка/превышение лимита/внешний XREF дают явную ошибку.

`drawing.header.units.insunits` хранит исходный код. `millimeters_per_unit`
возвращает явный масштаб для кодов1–17; для0 и прочих кодов — `None`.
Автоматического умножения координат нет. `CadText` хранит исходные байты кодовой
страницы без терминального NUL; `as_ascii` — только для ASCII. Современные TU-строки
читаются строгим UTF-16; адаптер общего Drawing хранит их нормализованным UTF-8
с внутренним marker65001 (это не on-wire индекс DWG codepage). `to_utf8` строго
декодирует DWG29/Windows-1251 и DWG30/Windows-1252; неизвестная не-ASCII кодировка
и неопределённые байты дают явную ошибку. Подстановка U+FFFD не используется.
Необработанные типы перечислены в `skipped_object_types`, включая таблицы и
служебные объекты; это не процент полноты геометрии.

`read` сохранён как R2000-only API; `read_drawing` выбирает проверенный reader
пяти версий и возвращает общий Drawing. R13/R14/R2004 geometry дают явный unsupported.
`open_modern_container` отдельно проверяет заголовок, карты/страницы, CRC/checksum
и распаковывает логические секции R2004/2010/2013/2018. `read_modern_lines` — узкий
API сырых LINE. `r2007_container::open_r2007_container` отдельно читает R2007.
`read_modern_primitives` R2007/R2010/R2013/R2018 также читает ARC/CIRCLE/
LWPOLYLINE (включая vertex IDs), Unicode LAYER/BLOCK_HEADER, INSERT/MINSERT,
owned ATTRIB handles и HEADER через INSUNITS и model/paper roots.
Также читаются counted legacy POLYLINE/VERTEX; реальные3D2007/2010/2013/2018
сверены с исходным DXF. Для modern2D нужен отдельный native fixture.
`ModernPrimitives::into_drawing` создаёт общий Drawing внутри этого crate:
проверяет counted block ownership и использует тот же ограниченный обход INSERT.
Ни один из этих API не подключён к приложению Mini FEM.

Современный HEADER — явно частичные метаданные: сохраняются unread data/string/
handle bits и trailing_section_bytes после declared frame. CRC header frame и
checksum страниц проверяются. ACI и RGB хранятся раздельно, ByBlock RGB наследуется;
source transparency остаётся raw, layer XRECORD transparency не разрешается.
Неизвестные методы layer color дают UnsupportedFeature. Необработанные типы по-прежнему
перечислены; готовая геометрия подмножества не означает полноту CAD-чертежа.
При повреждении возвращается ошибка с контекстом/адресом, без частичной геометрии.
Нет поиска «правдоподобных» координат и догадок по смещению битового потока.
Пустая входная последовательность — ошибка; валидный файл без поддержанной
геометрии может дать пустые массивы с перечнем пропущенных типов.

## Ограничения и дальнейшие этапы

- Не читаются отдельные SPLINE, DIMENSION/ATTRIB-текст, 3D-тела и часть
  динамических классов. HATCH fixed-type0x4E прочитан; class-based варианты
  остаются skipped. Spline boundary может сохраняться как raw data, но не
  тесселируется: вся геометрическая операция над таким HATCH явно unsupported.
- Нет декодирования остальных кодовых страниц, загрузки XREF,
  графического UI внутри crate. Приложение использует отдельный CAD-адаптер.
- Атрибуты INSERT сохраняются Linked(first/last/SEQEND) для R2000 и counted
  Owned(handles/SEQEND) для modern, их текст не читается.
  BLOCK_RECORD проверяется по handle; короткие зарезервированные/anonymous имена
  (`*Paper_Space`, `*D`, `*T`) не подменяются суффиксами, которые добавляет DXF-выгрузка.
- EED и proxy graphics ограниченно пропускаются, без интерпретации их содержания.
- Нет записи DWG и UI. В R2007 проверяются RS-блоки системных/interleaved страниц,
  CRC64 и data checksum. В layout1 читаются непрерывные данные с CRC64/checksum;
  его parity/padding не проверяются, восстановления повреждённых RS-байтов нет.
  Случайный контрольный хвост file-header вне используемого RS-региона не интерпретируется.
  R2007 LZ initial-prefix с нулевой длиной пока явно unsupported. У modern LINE
  явный отказ для proxy graphics, associated data store и присутствующего потока
  строк у примитива без текстовых полей. Header REQUIREDVERSIONS пока только default0.
  У ENC сохраняются raw true-color/transparency/color-book reference; RGB и ACI
  не смешиваются. Полная визуальная интерпретация всех стилей не заявляется.
- Legacy POLYLINE сохраняет порядок по цепочке handles, 2D elevation/OCS/bulge
  и 3D WCS. Fitted/spline POLYLINE не аппроксимируется; при достижении в сцене
  выдаётся UnsupportedFeature. Mesh/polyface не прочитаны.
- После последних документированных handles HEADER VARIABLES AC1015 остаётся
  явное `opaque_suffix_bits`: суффикс разных CAD-писателей не интерпретируется.
  Размер, sentinel и CRC всего HEADER продолжают проверяться.
- Чтение строгое: ошибка CRC одного объекта отклоняет файл целиком. Нельзя
  принимать результат за визуальное/смысловое соответствие всего чертежа.
- Следующие этапы: modern2D edge fixtures, дополнительные классы/стили/R2004,
  расширение реального корпуса и дополнительные примитивы.

`Limits` ограничивает вход (64 МиБ), число объектов (1 млн), запись (16 МиБ),
EED (1 МиБ), proxy graphics (4 МиБ), reactors (4096), общий бюджет вершин
(1 млн), текст (8 МиБ), HATCH boundary/pattern items (1 млн), глубину вставок (32, жёсткий предел128), обход/экземпляры (200тыс.),
одну распакованную секцию (64МиБ), сумму логических секций (128МиБ), страницы
(1млн) и секции (256). Размеры и арифметика
проверяются до среза/пропуска/выделения памяти. Лимиты можно явно уменьшить.
Нет `unsafe`, файловой системы, процессов, сети или платформенных API в библиотеке.
Файловый ввод есть только в диагностических examples.

## Происхождение реализации

Основной источник — публичная
[Open Design Specification for .dwg files, v5.4.1](https://static.opendesign.com/files/guestdownloads/OpenDesign_Specification_for_.dwg_files.pdf).
Номера страниц ниже — напечатанные номера PDF, не смещения строк.
Реализация написана для этого проекта по описанию формата и наблюдениям над
публичными файлами. C/Rust-функции сторонних DWG-библиотек сюда не переносились;
образцы исходного кода из PDF тоже не копировались. CRC вычисляется собственным
битовым циклом со стандартным полиномом, без таблицы/функции из PDF.

Это **не заявление о формальной clean-room процедуре**: до этого этапа агент
исследовал исходники LibreDWG и ezdwg. Сборка этого crate не использует их код,
API, зависимости или ранее созданный `target/dwg-research/probe`.
Лицензия Mini FEM этим этапом не менялась; независимый лицензионный аудит не выполнен.

| Модуль | Источник | Подтверждение |
| --- | --- | --- |
| `version.rs` | §3.2.1, стр.19 | все перечисленные сигнатуры, явный отказ декодировать прочие версии |
| `bits.rs` | §§2.2–2.10, 2.13, стр.7–15 | собственные численные/битовые векторы, DD0/4/6/8, unaligned/EOF, handles/overflow |
| `crc.rs` | §2.14.1, стр.15–16 | CRC-16/ARC `123456789`, CRC реальных записей и повреждённого входа |
| `r2000.rs` | §§3.2.5–3.2.6, стр.20–21; §23.1, стр.243; §20.4.1, стр.106 | два DWG, несколько страниц карты, запись, truncation/CRC/лимиты |
| `line.rs` | §§20.4.1–20.4.2, стр.106–108; §20.4.21, стр.120; §28, стр.261 | известный AutoCAD dump, точные XYZ/handles независимых ASCII DXF |
| `common.rs` | §§20.1–20.2, стр.100–103; §§20.4.1–20.4.2, стр.106–108; §28, стр.261 | R2000 и modern common entity streams, identity/end bounds |
| `curves.rs` | §§20.4.18/20.4.20, стр.118–120; §20.4.85, стр.204–205 | все ARC/CIRCLE/LWPOLYLINE, параметры и вершины по DXF |
| `geometry.rs` | документация Autodesk OCS/Arbitrary Axis/GetBulge, ссылки ниже | аналитические оси/отражение/полуокружность/четверть окружности и bulge обоих знаков |
| `header_vars.rs` | §9, стр.70–80 | последовательное чтение без поиска сигнатуры, INSUNITS/handles по DXF |
| `tables.rs`, `text.rs` | §20.1, стр.100–101; §§20.4.52/54, стр.158–162; TV §2 | все5слоёв и16блоков, параметры/базы/handles и логические имена |
| `insert.rs`, `placement.rs` | §§20.4.9–10, стр.112–114; §20.4.52, стр.158–160; Autodesk INSERT/OCS | все10INSERT, независимый DXF-граф мировых LINE, аналитические transform/array, cycles/bounds/layers |
| `legacy_polyline.rs` | §§20.4.11–12, стр.114–115; §§20.4.16–17, стр.116–118 | реальные пары 2D/3D DWG+DXF: handles/порядок/владелец/вершины/ширины/bulge |
| `codepages.rs`, `text.rs` | ODA §3.2.5; официальные Unicode mappings и Bricsys/DraftSight codepage IDs, `codepages.sources.json` | strict CP1251/1252, undefined bytes; отдельный изменённый wire fixture кириллицы |
| `modern_container.rs` | §§4.1–4.6, стр.22–31; §§6–8, стр.67–69 |57 логических секций четырёх версий совпали с независимым oracle; CRC/payload/лимиты |
| `r2004_lz.rs` | §4.7, стр.32–34 | собственные literal/overlap/дальний offset векторы, реальные секции |
| `r2007_ecc.rs`, `r2007_lz.rs` | §§5.10/5.13, стр.53–57/65–66 | оба GF, parity/corruption, nested literal blocks/overlap, реальные header/секции |
| `r2007_crc.rs`, `r2007_header.rs`, `r2007_container.rs` | §§5.2–5.4/5.11–5.12, стр.36–52/58–65 | header+maps/data CRC64,checksum,13 именованных секций по независимому oracle |
| `modern_objects.rs` | §2.12, стр.13–14; §§20.1–20.2, стр.100–103; §§20.4.1–2, стр.106–108; §20.4.21, стр.120 | полные XYZ/handles LINE R2010/2013/2018 по опубликованному DXF, CRC/identity/bounds |
| `modern_header.rs` | §9, стр.70–80 | последовательный HEADER, INSUNITS/formats/roots по DXF, cached extents по независимому API |
| `object_streams.rs`, `modern_tables.rs` | TU §2 стр.6; §20.1 стр.100–101; §§20.4.52/54 стр.158–162 | strict UTF-16/surrogates/lengths, реальные имена/базы/flags/handles |
| `modern_scene.rs` | собственный адаптер общего Drawing | все мировые LINE example2018 по независимому DXF-графу, orphan/duplicate ownership |
| `error.rs`, `lib.rs` | собственные API/политика ошибок и лимитов | неверный вход, unsupported, лимиты, полный проход двух образцов |

Уточнения §23.1 проверены на данных `example_2000.dwg`, а не перенесены из
чужого читателя: первая пара каждой страницы абсолютная; вторая страница
начинается с handle2983/address200836. Размер страницы включает двухбайтовый
префикс: встречается length2033. В Dynblocks2018 встречается length2035: writer дописывает целую пару MC перед
flush. Применён ограниченный допуск одной пары (до20байт) сверх номинала2032
плюс префикс2; каждый MC/CRC/диапазон проверяется отдельно. Все интерпретации
проверены реальными картами, а не взяты из чужой реализации.

В современных записях константа Nolinks=1 не сериализована отдельным битом;
это уточнение неоднозначного §20.4.1 закреплено точными XYZ трёх файлов, без
пробного разбора альтернативных смещений. У R2004 allocation последней страницы
page-map может включать не записанный в EOF padding: исключение разрешено только
самой странице карты по её ID+адресу, её фактические header/payload ограничены
и проверены checksum. Остальные физические диапазоны проверяются полностью.

Unicode mapping tables — данные из официальных CP1251.TXT/CP1252.TXT; их SHA256
и URL записаны отдельно. Уведомление Unicode Licensev3 сохранено в
`third_party/UNICODE-LICENSE.txt`, лицензия проекта не изменена.

R2007 уточнения из CRC-проверенных данных и независимых выходных bytes:
имена секций имеют byte-length с UTF16 NUL; `Max size` — целевой размер,
страница может превысить его ради целого объекта. Поле Page Size — capacity hint,
а фактические границы берутся из physical-page map. Literal sub-blocks2/3/16
переставляются вложенно, а не копируются raw. CRC seeds карт декодируются из
bit positions59,53,...,5. Shadow flag3 содержит дополнительный handle
(example2007 SEQEND0x41B), сохраняемый без интерпретации CAD shadow rendering.
Отдельный research bridge вызвал приватный R21 codec oracle для сравнения272байт;
это не исходный public API. На этом этапе тело реализации не читалось/не переносилось,
append и SHA256 snapshot записаны в `target/dwg-research/r21-oracle-bridge.json`.

Геометрические определения дополнительно сверялись с официальной документацией
Autodesk: [OCS](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-D99F1509-E4E4-47A3-8691-92EA07DC88F5.htm),
[Arbitrary Axis Algorithm](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-E19E5B42-0CC7-4EBA-B29F-5E1D595149EE.htm),
[GetBulge](https://help.autodesk.com/cloudhelp/2026/DEU/AutoCAD-ActiveX-Reference/files/GUID-6AC9CF99-7230-4333-859A-1CBACB57B5BA.htm),
[INSERT](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-28FA4CFB-9D5E-4880-9F11-36C97578252F.htm),
[INSUNITS](https://help.autodesk.com/cloudhelp/2026/ENU/AutoCAD-LT/files/GUID-A58A87BB-482B-4042-A00A-EEF55A2B4FD8.htm).
Тексты/программные примеры этих страниц не переносились в реализацию.

## Реальные образцы

Бинарники и DXF не включены в этот crate. Источники закреплены в
`fixtures.lock.json` (официальное зеркало LibreDWG, commit
`d21b25ed90f6abd066422ee5219159ab3ea4b167`), проверяются SHA256 и размер.
Используются только публичные данные, без копирования реализации читателя.
Права на сами образцы не объявляются правами этого проекта.

- `Line-2000.dwg`: 222 объекта, LINE handle`1CA`, слой handle`10`, modelspace.
  AutoCAD COM dump от18.06.2014 публикует округлённые координаты; `Line.dxf`
  того же образца, сохранённого как R2007, содержит полные десятичные XYZ.
- `example_2000.dwg` и одноимённый ASCII DXF: 750 объектов, 68LINE, 5ARC,
  1CIRCLE, 11LWPOLYLINE, 5слоёв, 16BLOCK_HEADER и10INSERT. Сравниваются все
  поддержанные сырые параметры/handles. Независимый тестовый DXF-граф сравнивает
  мировые endpoints всех раскрытых видимых LINE; есть реальная зеркальная
  неравномерная вставка с поворотом. Это проверка подмножества, не всего DWG.
- `PolyLine2D/3D.dwg` с парными DXF: вершины/порядок/width/bulge/владельцы,
  modelspace root и INSUNITS. Неиспользованные определения arrowhead-блоков
  2D не становятся геометрией modelspace.
- `Cyrillic-2000.dwg` — отдельная воспроизводимая модификация публичного R2000
  с CP29 и именами «Стены_Ёж»/«Блок1», пересчитанными CRC. Это проверка wire
  pipeline, **не CAD-authored кириллический образец**; исходник не изменяется.
- `Line-2004/2010/2013/2018.dwg`: контейнеры сравнивались побайтно по57 секциям
  с логическими размерами независимого oracle ezdwg-core0.22.0
  (commit1e66f0d853a785e9f984a6385a72b5bb16d96842), только через его публичный API
  в отдельном исследовательском инструменте. Код/зависимость oracle не входят
  в crate. `tests/data/modern_sections.tsv` хранит независимые размеры/CRC32/SHA256.
  Сырые LINE последних трёх версий сверены с полным опубликованным DXF.
- Arc/circle/Polyline/Polygon 2010/2013/2018 и example2018: геометрия/handles/
  параметры/слои по парным опубликованным DXF. Все10INSERT и2ownedATTRIB,
  базовые точки/имена блоков example2018; все раскрытые мировые LINE по отдельному
  DXF-графу. Сохранённые EXTMIN/MAX могут отличаться от DXF после пересохранения,
  поэтому их golden получен отдельно через независимый API (modern_header.tsv).
- Dynblocks2018:48 101объектов; все45 316LINE совпали по handles/layers/XYZ с
  независимым decoder API (`dynblocks_lines.tsv`, oracle errors0). Его DXF имеет
  другое число anonymous block definitions и не используется как точный golden.
  Динамические constraints/actions не интерпретируются.
- R2007:13именованных секций Line2007 совпали побайтно с независимым API;
  `r2007_sections.tsv` хранит CRC32/SHA256. Curves/таблицы/единицы и все мировые
  LINE example2007 проверены по отдельному DXF; legacy3D проверен в четырёх версиях.
- Локальный R2007 пользовательский образец:2878LINE и152имени слоёв/блоков
  совпали с независимыми record/LINE/string-stream API, включая кириллицу.
  Сырые результаты остаются в target, пользовательский файл не менялся/не загружался.

## Проверки и воспроизведение

Из корня репозитория, Windows PowerShell:

```powershell
python extra/dwg_reader/scripts/fetch_fixtures.py target/dwg-research/fixtures
$env:DWG_READER_FIXTURES = "$PWD/target/dwg-research/fixtures"
cargo fmt --manifest-path extra/dwg_reader/Cargo.toml --check
cargo test --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader -j1 -- --include-ignored
cargo build --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader -j1
cargo check --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader --target wasm32-unknown-unknown -j1
cargo build --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader --target wasm32-unknown-unknown -j1
```

Без `--include-ignored` тесты с внешними образцами пропускаются явно; это
позволяет обычным скалярным тестам работать без сети. Сами тесты ничего не скачивают.
`scripts/fetch_fixtures.py` только получает закреплённые публичные данные.

Отдельная проверка реального исполнения в WebAssembly (тестовый модуль,
не входит в обычную сборку и не используется приложением):

```powershell
$env:DWG_READER_WASM_FIXTURE = "$PWD/target/dwg-research/fixtures/Line-2000.dwg"
$env:DWG_READER_WASM_MODEL = "$PWD/target/dwg-research/fixtures/example_2000.dwg"
$env:DWG_READER_WASM_LEGACY = "$PWD/target/dwg-research/fixtures/PolyLine3D.dwg"
$env:DWG_READER_WASM_MODERN = "$PWD/target/dwg-research/fixtures/Line-2018.dwg"
$env:DWG_READER_WASM_MODERN_MODEL = "$PWD/target/dwg-research/fixtures/example-2018.dwg"
$env:DWG_READER_WASM_MODERN_LEGACY = "$PWD/target/dwg-research/fixtures/PolyLine3D-2018.dwg"
$env:DWG_READER_WASM_R2007_MODEL = "$PWD/target/dwg-research/fixtures/example-2007.dwg"
cargo build --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader --target wasm32-unknown-unknown --example wasm_fixture --features fixture-check -j1
node extra/dwg_reader/scripts/check_wasm.mjs target/dwg-own-reader/wasm32-unknown-unknown/debug/examples/wasm_fixture.wasm
```

WASM harness проверяет точные XYZ/handle/слой/пространство малого sample и
геометрию/таблицы/размещение большого sample, legacy POLYLINE, CP1251, R2018 LINE и R2018 example со сценой блоков,
без файлового ввода во время
исполнения. Проверка host imports/WASI выполняется скриптом. Это не UI-тест браузера.
Диагностическое чтение файла: `cargo run --manifest-path extra/dwg_reader/Cargo.toml
--target-dir target/dwg-own-reader --example inspect -j1 -- <file.dwg>`.

Фактически выполненные проверки и текущий результат записаны в `VALIDATION.md`.

## Адаптер подложки Mini FEM

Native и WASM используют `read_drawing` и один `dwg_import::from_bytes`.
Сначала полностью проверяются файл и преобразование, затем добавляется подложка
`Data::Dxf`: ошибка, R2004 и пустая геометрия не меняют проект. Выбор браузера
проходит через `platform::ready`/`project_ui::poll_browser_files`, расширение
нормализуется в нижний регистр. Native CLI: `--dwg <path>`, в том числе со
`--smoke-test`; этот CLI-хук сам по себе не подтверждает запуск smoke.

Приложение ограничивает файл32МиБ, объекты250тыс., исходные вершины500тыс.,
экземпляры/обход100тыс., суммарно500тыс. точек путей и привязок,8192 сегмента
на дугу. Пределы секций64/128МиБ и глубинаINSERT32 наследуются от crate.
INSUNITS переводится в миллиметры, код0 явно предупреждает о принятом1мм/ед.,
неизвестный ненулевой код даёт ошибку. OCS, WCS и составныеINSERT преобразуются
до проекцииXY. Вырожденные проекции пропускаются с диагностикой.

Круговые дуги сохраняются как `Curve::Arc`, окружности после аффинного размещения
— как эллипсы с главными полуосями. Открытые эллиптические дуги и bulge при
некруговой проекции дают отрезки с погрешностью не более0,25мм при текущем
преобразовании DWG. Дальнейшее масштабирование подложки масштабирует и эту
погрешность. Width/thickness, прозрачность и color-book не воспроизводятся
полностью, предупреждения добавляются в «Диагностика импорта». Truecolor/ACI
и исходная видимость слоёв сохраняются. Определения блоков безINSERT не рисуются.
Содержимое выключенного/замороженногоINSERT пропускается с диагностикой,
чтобы ребёнок на другом видимом слое не проявился вопреки скрытой вставке.
Такие ветви не возвращаются переключателем слоя; обычные скрытые слои
сохранены и доступны для включения.

Отчёт показывает число добавленных примитивов каждого вида, экземпляры черезINSERT,
слои, масштаб и skipped object types (последние включают служебные объекты и не
являются оценкой полноты рисунка). Reader теперь отдаёт TEXT/MTEXT, ELLIPSE
и HATCH общему адаптеру; его рендеринг и проверки выполняются отдельно.
Ограничения шрифтов, градиентов и неподдержанных классов должны оставаться
явными в диагностике приложения.

Лёгкая проверка реального production-адаптера без графического стека:

```powershell
python extra/dwg_reader/scripts/check_adapter.py
$env:DWG_READER_FIXTURES = "$PWD/target/dwg-research/fixtures"
python extra/dwg_reader/scripts/check_adapter.py --ignored
python extra/dwg_reader/scripts/check_adapter.py --wasm
```

Скрипт извлекает актуальныеDTO/Curve/Color из исходников приложения, включает
реальный `dwg_import.rs`, создаёт временный Cargo-проект только вtarget и
проверяет его с одним процессом. Он проверяет адаптер и сериализуемые типы,
но не компилирует app.rs/диалоги и не заменяет native/Web проверку приложения.

## Тексты, эллипсы и штриховки: единый проход

`read_drawing` и `read_modern_primitives` читают новые типы в том же object loop.
Дополнительной распаковки контейнера для TEXT/MTEXT/ELLIPSE/HATCH нет.
`Drawing` содержит `texts`, `mtexts`, `ellipses`, `hatches`; `PrimitiveRef` имеет
соответствующие варианты. У всех сохраняется `EntityInfo`, поэтому пространство,
handles, невидимость, слои, ByLayer/ByBlock, ACI/RGB/color-book и INSERT traversal
работают через общий механизм. Определения без INSERT и paper-space не появляются
в modelspace. `skipped_features` объясняет пропуски целых неподдержанных optional
records; CRC, повреждённые данные и ресурсные лимиты остаются atomic error.

- `Text`: insertion/alignment и elevation в OCS, extrusion, rotation, width,
  oblique, generation/justification, исходный `CadText` и STYLE handle.
  `world_insertion()` / `world_alignment()` дают WCS.
- `MText`: insertion, normal и x-axis в WCS, attachment/direction, размеры,
  line spacing, исходный текст, STYLE и дополнительные R2018 metadata.
  R2018 plain-layout version4 подтверждён реальным sample (ODA печатает default0).
- `Ellipse`: WCS center/major, normal, ratio, параметры; `point(t)`, `sweep()`
  и `placed_axes(Affine3)`. Повторно применять OCS к WCS оси нельзя.
- `Hatch`: OCS elevation/normal, исходные loops/edges/bulge, style0/1/2,
  solid/pattern/gradient различаются; сохраняются pattern angle/scale, линии,
  origins/offsets/dashes, seeds и boundary object handles.

`plain_text::normalize` возвращает строку и warnings. Поддержаны CAD Unicode,
суррогатные пары, paragraphs/CRLF, escaped braces/backslash, %%symbols/nnn,
основные inline style commands. Неизвестные команды сохраняются буквально;
битые последовательности и превышение caps дают ошибку. Это plain text, не
точный layout SHX/TrueType. Форматирование, которое не воспроизводится, отмечается.
Background/columns/annotative edge fixtures ещё нужны; графические ограничения
приложения отдельно от правильности чтения raw metadata.

### HATCH geometry и pattern API

`h.boundary_rings(transform, unit_mm, &BoundaryLimits)` даёт замкнутые XY кольца
в миллиметрах после OCS/INSERT. `h.boundary_rings_ocs(&limits)` даёт исходные OCS
кольца для pattern clipping; в этом методе tolerance fields задаются в исходных
единицах. Индексы колец совпадают с `h.paths`.
`hatch_topology::classify(rings, style, &TopologyLimits)` возвращает parents/depths
и regions с outer/holes: Normal — odd parity и островки, Outer — без островков,
Ignore — без отверстий. Пересечения/касания/self-intersections не подменяются
независимыми solid-полигонами, а дают явный unsupported.

`h.pattern_segments(rings_ocs, topology, &PatternLimits)` возвращает отрезки OCS.
Затем вызывающий применяет OCS/elevation, INSERT и mm/unit. `[p,p]` означает точку
нулевого dash. Положительные/отрицательные/нулевые длины, отрицательные индексы
циклов, tangential offset и фаза через отверстия сохраняются. Дескрипторы pattern
должны храниться отдельно от расчётных paths, чтобы генератор не создавал из них стены.

Stored definition уже содержит конечные angle/spacing/scale/origin: глобальные
`Pattern.angle/scale` нельзя применять повторно. Это проверено по paired DXF:
ANGLE scale2 уже имеет offset13.97/dashes10.16,-3.81; ANSI31 global45°/scale10
хранит family90°/spacing1.25. У user-defined double=1 пока явный unsupported
без догадки о serialized expansion; у predefined/custom double-флаг игнорируется
по ObjectARX. Доступные реальные patterned fixtures и все 449 patterned HATCH
пользовательского разреза имеют double=0. **Градиент не заменяется solid**:
содержимое сохранено raw, приложение пока пропускает gradient с диагностикой.

Caps: BoundaryLimits — 500тыс. точек, 8192 сегмента на дугу, 0.25мм tolerance;
TopologyLimits — 4096 колец, 2млн проверок, depth32; PatternLimits — 256 семейств,
50тыс. candidate lines, 100тыс. output descriptors, 2млн clip tests, 1млн dash events.
Все caps дают целую ошибку без частичного Vec и без укрупнения рисунка.
В OCS tolerance следует разделить на mm/unit и верхнюю оценку масштаба INSERT;
Frobenius norm матрицы — безопасная верхняя оценка. Возвращаемых descriptors
не больше `max_segments`, включая точки; каждый содержит ровно две координаты.

### Проверка нового единого WASM-прохода

```powershell
$env:DWG_SCENE_WASM_R2000 = "$PWD/target/dwg-research/fixtures/example_2000.dwg"
$env:DWG_SCENE_WASM_R2007 = "$PWD/target/dwg-research/fixtures/example-2007.dwg"
$env:DWG_SCENE_WASM_R2010 = "$PWD/target/dwg-research/fixtures/example-2010.dwg"
$env:DWG_SCENE_WASM_R2013 = "$PWD/target/dwg-research/fixtures/example-2013.dwg"
$env:DWG_SCENE_WASM_R2018 = "$PWD/target/dwg-research/fixtures/example-2018.dwg"
$env:DWG_SCENE_WASM_DYN = "$PWD/target/dwg-research/fixtures/Dynblocks-2018.dwg"
cargo build --manifest-path extra/dwg_reader/Cargo.toml --target-dir target/dwg-own-reader --target wasm32-unknown-unknown --example scene_wasm --features fixture-check -j1
node extra/dwg_reader/scripts/check_scene_wasm.mjs target/dwg-own-reader/wasm32-unknown-unknown/debug/examples/scene_wasm.wasm
```

Новые module sources: ODA5.4.1 §20.4.3 pp108–109, §20.4.39 p136,
§20.4.46 pp148–150, §20.4.75 pp188–191; собственная математика топологии/clipping.
[Autodesk text formatting](https://help.autodesk.com/cloudhelp/2025/ENU/AutoCAD-Core/files/GUID-7D8BB40F-5C4E-4AE5-BD75-9ED7112E5967.htm),
[Pattern Data](https://help.autodesk.com/cloudhelp/2016/ENU/AutoCAD-DXF/files/GUID-7C05C0EC-B0FB-4A86-A164-B9E5C6C03990.htm),
[ObjectARX double/scale/spacing](https://help.autodesk.com/cloudhelp/2018/ENU/OARX-RefGuide/files/OREF-__MEMBERTYPE_Methods_AcDbHatch.html).
Сторонний research-only exact API использовался для сравнения фактического выхода;
его декодирующие функции на этом этапе не читались и не переносились.

### Воспроизводимый controlled text-escape fixture

`fetch_fixtures.py` после проверки публичных файлов создаёт оба производных
образца: `Cyrillic-2000.dwg` и `Text-escape-2000.dwg`. Второй воспроизводится
скриптом `scripts/make_text_escape_fixture.py` только из SHA-проверенного
`example_2000.dwg`. У размещённого MTEXT0x179 семь ASCII-байт заменяются на
семибайтный CAD Unicode escape; исходный файл, адреса и длины не меняются,
CRC изменённого record пересчитывается. Ожидаемая надпись начинается с
«Яgranda…» и содержит переносы строк.

Это controlled derived wire/normalization fixture, **не native-CAD-authored
кириллический чертёж**. Cached text extents относятся к прежнему тексту;
образец не доказывает точность CAD layout. SHA256 результата:
`b0243656cdca8c56cc283078fd7d273029056fbb42c633abf334083daabaaaea`.
Генератор отвергает другой исходник и совпадение source/destination. Его можно
запустить отдельно из любого рабочего каталога, задав пути аргументами.

### Дробный масштаб фона MTEXT

`Background.scale` имеет тип `f64` и читается как DWG BD. В ODA5.4.1 p149
это поле ошибочно обозначено BL при указанном default1.5; его DXF-аналог —
double group45. Чтение BL смещало CMC и давало `reserved BL opcode` на
обычном R2018 MTEXT с фоном. Исправление подтверждено дробным1.25 в полном
реальном файле и отдельными wire-тестами, с сохранением CRC/границ потоков.
Само рисование фона/прозрачности MTEXT в задачу reader не входит.
