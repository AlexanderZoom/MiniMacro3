# MiniMacro 2 — инженерное ТЗ автономно разрабатываемой библиотеки

**Статус:** FROZEN CANDIDATE v1.0, проект, исходный код новой библиотеки НЕ реализован. Текст `01_LANGUAGE_SPEC.md` нормативен для синтаксиса и семантики; этот файл — архитектурные и проверочные обязательства. Архив пользователя старой реализации — вход для аудита совместимости, а не фундамент новой реализации. Не изменять `/FastFingersUpdate/` и не отвлекать его текущую разработку 119 задач.

## 0. Цель, продукт, границы

Создать отдельную библиотеку **MiniMacro2** для C#/.NET с собственным парсером, исполнителем, диагностикой, интерфейсами команд и тестовой инфраструктурой; обеспечить опциональную интеграцию с FastFingers 2.0 как второй движок (legacy не ломать). Минимальные требования — простой язык для автоматизации клавиатуры, мыши, ожиданий, Screen Rule, OCR и окон через инъекционные сервисы. Версионирование языка `2.0`; независимая версия пакета `0.x` до финального acceptance.

**Не делать:** визуальный конструктор, VAF-подобный язык, собственный OCR, собственную Screen Rule, исправление старого FastFingers, автоматическое обновление/замену legacy, необязательные плагины, GUI-диалоги, исполнитель произвольного кода, сетевые запросы к LLM. Не выполнять реальные ввод/клики при юнит-тестировании.

### Условия приёмки конечного результата

- Полный язык §1–14 `01_LANGUAGE_SPEC.md` реализован и проверен положительными/отрицательными тестами, в том числе `macro`, `proc`, параметры, возвращаемые значения, выражения, области видимости, ожидания, отмена, Screen Rule/функции через адаптер.
- Независимое ядро без WinForms/WPF/Windows API; целевая сборка **`netstandard2.0`** (или объективно доказанная равносильная цель, совместимая с **.NET Framework 4.8** и современной .NET; смена требует отдельного архитектурного решения и тестов).
- Демо/CLI для кроссплатформенного headless запуска на **.NET 8** с `MockHost`; Windows `net48` adapter/build для проверки совместимости с FastFingers, при наличии реального FastFingers — native host integration tests.
- Указанная проверка **запущена**, результаты сохранены, а не предполагаются. Отрицательные тесты ошибки, отмены, отсутствующих capability, конфликтов и ограничений обязательны.
- Документация и публичный API соответствуют реализации; все неработающие/неподтверждённые интеграции обозначены честно. Новая библиотека считается `CORE COMPLETE`, но **не `HOST INTEGRATION PASS`**, если полноценный исходный FastFingers отсутствует.
- Публикация в Library по immutable snapshot protocol и независимое восстановление проекта в новом чате проверены хотя бы раз. Переход в финальное состояние автоматически отключает только собственную почасовую задачу (см. `04_AUTONOMOUS_HOURLY_DEVELOPMENT.md`).

## 1. Структура решения

```text
MiniMacro2/
  src/MiniMacro2.Core/             # lexer, parser, AST, binder, evaluator, runtime; netstandard2.0
  src/MiniMacro2.Host.Abstractions/# interfaces, capability descriptors, result types; netstandard2.0
  src/MiniMacro2.FastFingers/      # optional host adapter (compile only where host contracts available)
  tools/MiniMacro2.Cli/            # headless validation, replay, examples; net8.0
  tests/MiniMacro2.UnitTests/      # lexer/parser/semantics
  tests/MiniMacro2.RuntimeTests/   # deterministic mock host / fake clock
  tests/MiniMacro2.CompatTests/    # legacy mappings / version marking
  tests/MiniMacro2.Integration/    # Windows native (when full host exists)
  examples/                        # executable sample scripts and expected traces
  docs/                            # user guide, API, grammar, compatibility
  Engineering/TASK_REGISTER.csv    # acceptance registry with unique task IDs
  Engineering/TEST_EVIDENCE.json   # actually executed commands/outcomes
  Engineering/CURRENT_STATE.json   # generated locally, published immutable
  Engineering/CHANGELOG.md
  MiniMacro2.sln
```

Названия файлов/проектов могут быть уточнены при bootstrap, но разделение **ядро ↔ хост ↔ CLI ↔ тесты** неизменно.

## 2. Слои реализации

1. **Lexer**: токены со `TextSpan(file,line,column,offset,length)`, строки/escape, duration, комментарии, окончания строк, регистрозависимые имена, внятные ошибки лексера. Стабильные lexer fixtures.
2. **Parser**: рекурсивный спуск или Pratt для выражений, AST со span каждого узла; парсинг без побочных эффектов; восстановление после ошибок для нескольких диагностик; единый parser для `main` и объявлений.
3. **Binder/Validator**: таблицы имён, определение/использование `local`, проверка повторов, циклов, количества аргументов, вызова возвращающего/невозвращающего блока, capabilities, неоднозначных ссылок, статических выражений значений по умолчанию. Недостаточно данных о типе допускается runtime guard.
4. **Runtime**: ограниченный стек вызовов, лексические области видимости, чёткий тип `Value`, AST-evaluator с коротким замыканием, отмена, контролируемый budget/limits, возвращаемое значение/исключение без повторного исполнения команд.
5. **Host registry**: action/function descriptor с именем, арностью, типами/семантикой параметров, capability ID, чистотой/побочными эффектами, политикой времени ожидания, документом помощи, делегатом; host должен явным образом реализовать/не реализовать capability.
6. **Scheduler integration**: независимый dispatcher в хосте запускает и останавливает конкретные session, policies `ignore`, `queue` либо `restart`. В ядро не внедрять scheduler/GUI.
7. **Diagnostics/trace**: compile errors и runtime faults со span, call stack, run ID, event tracing; значения переменных и `type`-строки по умолчанию не писать в журнал.

## 3. Публичный API (ориентир интерфейсов, обязательно сохранить смысл)

```csharp
public interface IMacroCompiler
{
    CompileResult Compile(SourceDocument source, IExternalMacroCatalog catalog,
                          IHostCapabilityCatalog capabilities);
}
public interface IMacroRuntime
{
    Task<MacroRunResult> RunAsync(CompiledProgram program, EntryPoint entry,
                                  IReadOnlyList<MacroValue> args,
                                  IMacroHost host, MacroExecutionOptions options,
                                  CancellationToken cancellationToken);
}
public interface IMacroHost
{
    IHostCapabilities Capabilities { get; }
    ValueTask<MacroValue> InvokeAsync(HostFunctionId function,
                                      IReadOnlyList<MacroValue> args,
                                      CancellationToken cancellationToken);
    ValueTask WaitAsync(TimeSpan duration, CancellationToken cancellationToken);
    ValueTask LogAsync(MacroLogEvent entry, CancellationToken cancellationToken);
}
public interface IExternalMacroCatalog
{
    // resolve by textual name at compile; capture stable ID + version/hash in compiled program
    MacroReference Resolve(string name);
}
```

Это **проект контрактов, а не готовые определения для копирования**. Класс `CompiledProgram` — immutable, повторное выполнение на разных sessions не делит значения; session хранит состояние отдельно. `CompileResult` содержит все ошибки и не допускает Run при ошибках. `MacroRunResult` — `Completed(value/unit)`, `Cancelled`, `Faulted(code,span,callstack)`, `BudgetExceeded`, `CapabilityMissing`, явно. Отмена — не обычный runtime error.

### Стабильные идентификаторы и переименования

`EntryPoint` должен иметь стабильный UUID, имя для UI и source span. Хост-хранилище может сохранять ID независимо от текста. Обращение `run Foo()` компилятор связывает с ID + проверяемой версией; при переименовании хост перестраивает связи и делает транзакционное рефакторинг-переименование исходников, иначе исходный текст после изменения не скомпилируется — нельзя обещать магическую стойкость сырого текста. Тесты: переименование, перемещение, удаление, коллизия, повторный запуск старого compiled snapshot.

## 4. Исполнение без блокировки и ограничение ресурсов

- Все ожидания возвращают управление, не вызывают `Thread.Sleep` в UI; для .NET 4.8 надо корректно избежать deadlock synchronization context (`ConfigureAwait(false)` в ядре); UI marshal делает хост.
- CancellationToken проверяется **до** побочного действия и после ожиданий, на каждой итерации цикла и вызове хост-функции; хост имеет контракт отмены I/O. Cancelled гарантирует попытку release захваченных клавиш/кнопок.
- По умолчанию headless policy: call depth 64, максимум 1_000_000 исполняемых шагов, wall-clock 10 минут на запуск, не более 16 параметров на функцию, максимальная строка 1 МБ, исходный текст до 4 МБ, 1000 сообщений/мин в журнал, `waituntil` poll не чаще чем 10 мс; ограничения конфигурируемы только в более строгую сторону при запуске недоверенных сценариев. Значения — **дизайн-дефолты**, их надо валидировать эксплуатационными тестами; хост может установить меньшие.
- Для вызовов OCR/Screen Rule предел частоты/параллелизма определяется хостом; нельзя бесконечно сканировать область при коротком interval. Поддерживается event-based wakeup без потери событий.
- `waituntil`: упорядоченные проверки времени через monotonic clock, действие только при истинном условии, тесты на границе тайм-аута, отсутствие busy spin, отмена не сводится к `false`.
- Один скомпилированный script может исполняться одновременно в нескольких sessions без разделяемого mutable state; внутри одной session выполнение детерминировано по порядку команд и значений хоста.

## 5. Точность чисел и временных значений

Реализовать `number` как конечное double; integer-required operations (`click` coords, `repeat`, `for`, `random` bounds) требуют целочисленного значения, точного представления в диапазоне ±2^53, иначе controlled error. Операторы исключают `NaN`, `Infinity`, деление на ноль, переполнение значений. Строковые операции не используют текущую локаль ОС; преобразование `number(text)` invariant-culture, вывод `text(number)` invariant (кроме явно запрошенной локализации UI).

Длительности отдельного типа, арифметика длительностей в v1: `duration + duration`, `duration - duration` при неотрицательном результате, сравнение duration, без умножения на числа пока нет доказанной потребности. Использование `number` как миллисекунд в новом `wait` запрещено, даже если старый legacy принимает число. Форматирование показаний unit, ошибки не молчаливые.

## 6. Платформа, системные действия и безопасность

- Ядро не имеет прямых зависимостей от файловой системы, реестра, сети, UI, P/Invoke, привилегий администратора и clipboard. Windows adapter — только по явно предоставленному интерфейсу/набору разрешённых команд.
- Хост предварительно выдаёт capability для тестируемого профиля; во время unattended разработки **никаких модальных MessageBox, OpenDialog, UAC-запросов или диалогов подтверждения**. API, требующее новых разрешений, помечается `BLOCKED_PERMISSION` и не обходится обходными методами.
- Не эмулировать согласие пользователя и не отключать политики безопасности. Любая операция, требующая интерфейсного подтверждения платформы, не выполняется в фоне; её заменяет тест двойником/фейком или явно выделенный ручной smoke вне почасового цикла.
- Изменения исходников и библиотечных папок допускаются в пределах уже выданных полномочий проектной задачи. Не менять глобальные настройки компьютера или учётной записи без отдельного запроса пользователя.
- В основном релизе `msgbox`, `opendialog`, `launch`, shell, clipboard не являются встроенными функциями; расширение должно быть отдельно рассмотрено с capabilities и ограничениями.
- Произвольный файл макроса нельзя интерпретировать как trusted; хост задаёт доступные действия до запуска и показывает разрешённые возможности в UI при сохранении/импорте, не во время unattended CI.

## 7. Обязательный реестр приёмки — контрольные наборы

`TASK_REGISTER.csv` минимум: `id,title,area,priority,status,acceptance,tests,evidence,commit`; единственно допустимые состояния `NOT_STARTED`, `IN_PROGRESS`, `DONE`, `BLOCKED`. `DONE` только после исполнения соответствующих тестов/критерия, не по наличию файла. Ниже первичный реестр, развёрнутый в `06_ACCEPTANCE_MATRIX.csv`:

- LEX-01..LEX-08: UTF8, строки, duration, комментарии, идентификаторы, лексические ошибки, source spans, whitespace/multiline.
- PAR-01..PAR-12: top-level, macro/proc, параметры/default, run, if/else, while/repeat/for, expressions, precedence, break/continue, return, recovery/diagnostics, bracket/empty-block edge.
- SEM-01..SEM-12: scope/shadowing, lexical variables, bool coercion, numeric finite policy, strings, comparisons, defaults, arguments, return/unit, name binding, ambiguity, recursive depth, static errors.
- EXE-01..EXE-12: actions, call stack, entry selection, determinism, cancellation, timeouts, waituntil edge, budgets, host errors, error metadata, multi-session, release pressed inputs.
- HOST-01..HOST-10: mock actions, key mapping, mouse coords/DPI, rule current state, sr execute/result, OCR capability, pixel, windows capability, missing capability errors, host GUI isolation.
- CMP-01..CMP-08: legacy default, versioned documents, old source unmodified, separate DLL loading, event bridge, interaction traces, rename/refactor, migration guard.
- OPS-01..OPS-08: Linux/Windows build claims separated, SHA manifest, Git history, immutable Library state, recovery in new chat, no dialogs, no false PASS, terminal auto-stop.
- DOC-01..DOC-06: beginner guide, syntax reference, cookbooks, API documentation, errors, copy-paste examples synced with runnable tests.

**Всего 76 acceptance IDs** из матрицы v1, если нумерация групп неизменна (8+12+12+12+10+8+8+6=76). Не подменять ими 119 задач основного FastFingers: это отдельный реестр MiniMacro2.

## 8. Приоритетный план сквозной реализации

**M0 — bootstrap и корпус тестов.** Создать Git-repo, проекты, скрипт восстановления/сборки, импортировать лицензионно допустимый референс как *read-only reference*, закрепить тесты и хеши. Никакой имитации `DONE` по созданным файлам.

**M1 — полностью работающий язык без Windows.** Lexer+parser+binder+AST evaluator+сессии; макросы, процедуры, аргументы/return, переменные, expressions, conditions/loops; CLI и unit/integration mock трассы. Один end-to-end: входной `.mm2` → диагностика → выполнение → лог.

**M2 — полноценный host adapter contract.** Key/mouse/log/wait и capability gating, отмена с release, tests с fake host и часами. Вторая сквозная цепочка: mock Screen Rule → waituntil → action, mock OCR → conditional action.

**M3 — compatibility integration.** Новая DLL/netstandard2.0 + optional net48 bridge, проверка старого XML/engine flag, Windows сборка. **Если актуального FastFingers source нет**, состояние `CORE COMPLETE; HOST INTEGRATION BLOCKED: host unavailable` без придуманных PASS; технические требования к адаптеру и тесты остаются воспроизводимыми.

**M4 — финальный acceptance.** Полный набор матрицы, adversarial/negative tests, отсутствие блокировок UI, manual/guide examples as tests, README/API, воспроизводимый пакет и SHA. Прогнать из чистой рабочей директории без кеша, сверить фиксированный FROZEN scope. При реальном доступе к FastFingers выполнить native smoke, только после этого `PROJECT COMPLETE`.

В каждом часовом прогоне реализовать максимальный **разумный сквозной пакет**, не один микрофикс. Не менять ядро спецификации только ради упрощения реализации. Новые зависимости должны быть обоснованы и закреплены.

## 9. Сборка, проверка и тестовые доказательства

Минимальные команды в репозитории (создать рабочие аналоги):

```bash
dotnet restore MiniMacro2.sln --locked-mode
dotnet build MiniMacro2.sln -c Release --no-restore
dotnet test MiniMacro2.sln -c Release --no-build --logger "trx;LogFileName=results.trx"
dotnet run --project tools/MiniMacro2.Cli -- validate examples/quickstart.mm2
dotnet run --project tools/MiniMacro2.Cli -- run examples/quickstart.mm2 --mock-host
```

CI обязан завершаться ненулевым exit code при провале теста и записывать машинный `TEST_EVIDENCE.json` (commit, время, ОС, runtime, команды, counts, failures, skipped, hash stdout/stderr). Нет .NET SDK — честный `NOT EXECUTED`, не «PASS» по Python source checks. Native Windows UI smoke учитывается отдельно от headless Windows net48 compilation.

Автогенерируемый набор fixtures проверяет:
- круглые скобки, комментарии, экранирование, Unicode, EOF, CRLF, идентификаторы, конфликт названий;
- `0ms`, `1ms`, `1.5s`, `1min`, неверные duration, число вместо duration;
- порядок операторов, короткое замыкание, деление на ноль, non-finite, number/text conversion;
- `macro/proc` forward declarations, optional params, literal defaults, неправильную арность, `unit` в выражении;
- теневая область, read undefined, invalid assignment, for loop bounds, zero repeats, runaway loops;
- пересечение cancel/timeout, отмену в пользовательской/вложенной процедуре, внезапную ошибку host action;
- точную mock-трассу нажатий/отпусканий, mouse coordinates, OCR/ScreenRule capability errors;
- два одновременных запуска независимы, команды после Cancel не исполняются;
- import legacy без engine flag остаётся на legacy; миграция не происходит автоматически.

## 10. Минимальный fake FastFingers для автономной разработки

Создать `RecordingHost` с коллекцией событий (`KeyPressed`, `MouseClicked`, `Moved`, `Typed`, `Log`, `ScreenRuleExecuted`), словарями `RuleStates`, `OcrTexts`, `PixelColors`, `WindowState`, управляемым `FakeClock`/`ManualScheduler` и `CancellationTokenSource`. Тесты задают последовательность состояний на таймлайне и сравнивают ожидаемые трассы (строго, без системных побочных эффектов). Host capabilities явно перечисляются. Replay фиксирует seed генератора случайных чисел и локаль invariant.

## 11. API/UX интеграция с FastFingers

Хост сохраняет `engineVersion`, `scriptText`, entryPoint ID, каталог внешних макросов и ограничения выполнения. Старый XML читается и исполняется через Legacy; новый синтаксис доступен как новый тип макроса без изменения старых записей. UI валидирует перед сохранением, подсвечивает строки ошибок, позволяет прервать/пошагово отладить, но GUI код лежит в приложении, не в Core. Компиляция при изменении источника; выполнение всегда из **immutably compiled snapshot**. Ошибка не оставляет частично зарегистрированные macros/functions. Экспорт/импорт сохраняют версию движка.

`FastFingers` владеет глобальными горячими клавишами, screen capture, OCR движком, Screen Rule, input injection, DPI-масштабированием, журналом, UI. MiniMacro2 не вправе самостоятельно создавать эти подсистемы. Если в актуальном исходнике FastFingers нет нужной службы, адаптер обязан вернуть `CapabilityMissing` вместо симуляции успеха.

## 12. Точность документации и запрет фиктивной готовности

Каждый пример в `03_USER_GUIDE.md` и `EXAMPLES/` должен быть compile/run-validated на mock host. Все ожидаемые outputs/step traces закреплены тестами. Если инженерная реализация выявит противоречие между учебным примером и нормативной грамматикой — исправить совместно язык/spec/examples/test и задокументировать решение. В конце выдать реальную сборку и предсказуемую последовательность подключения, не просто отчёт о документах.


### Ограничение отдельных лексических элементов (RUN000084)

Даже если общее число токенов не превышает 200 000, компилятор ограничивает
длину **одного** идентификатора и десятичного числа/длительности 4 096 кодовыми
единицами UTF-16, а декодированной строки — 1 048 576 кодовыми единицами.
Граничные длины допустимы; превышение приводит к статической диагностике
`MM2-E-IDENTIFIER-BUDGET` или `MM2-E-LITERAL-BUDGET` и не запускает макрос.
Число с суффиксом `ms`, `s` или `min` проверяется **до** десятичного умножения
и без выделения большого временного числового буфера. Строки с `\uXXXX`
учитывают декодированные символы, а не длину исходного escape-текста.
После ошибки лексер пропускает оставшуюся часть токена и продолжает
диагностику следующих строк. Прямое использование публичного `Lexer` также отклоняет исходники длиннее
4 194 304 кодовых единиц (`MM2-E-SOURCE-BUDGET`) до сканирования;
`MacroCompiler` дополнительно проверяет предел в 4 MiB **UTF-8 байт**.
Это ограничение ресурсов компиляции, отдельное
от ограничений памяти и времени при выполнении.

### Контракт внешних коллекций Syntax API (RUN000085)

Публичные `ScriptParser` и AST-конструкторы принимают `IReadOnlyList`, в том
числе реализованные сторонним хостом. Нельзя доверять их `GetEnumerator()`
или дважды читать изменяемые данные при валидации. Требуется однократный
ограниченный снимок по индексам, затем проверка EOF/типов/диапазонов уже
снятых токенов, проверка суммарной длины и неизменяемая передача в AST.
Недопустимы `null`-элементы публичных AST-списков. Некорректные входные данные
завершаются безопасным `ArgumentException`, не результатом выполнения.
Регрессии: malicious enumerable, огромный/отрицательный Count, ошибка
индексатора, повреждённые литералы, изменение после снимка, CoreConsumer
без Automation и исполнимый позитивный mock-host E2E.
