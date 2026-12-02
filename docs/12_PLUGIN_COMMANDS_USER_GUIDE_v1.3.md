# MiniMacro 2 — использование команд приложений и плагинов (дополнение к руководству)

**Статус:** планируемый синтаксис и сценарии проверки, не утверждение о готовой DLL или существующих плагинах. Полный основной учебник: `03_USER_GUIDE.md`, нормативный контракт: `10_FASTFINGERS_PLUGIN_COMMAND_BRIDGE_v1.3.md`.

## Одна простая модель

У MiniMacro 2 есть **конструкции языка** (`macro`, `proc`, `local`, `if`, `while`, `repeat`, `run`) и **команды**, которые предоставляет программа (`key`, `click`, `ocr` либо команда плагина). Для тебя как автора макроса запись остаётся одинаково простой — не надо подключать модуль из текста скрипта.

```minimacro
# Клавиатура: доступна, только если хост зарегистрировал Automation.Input
key "F1"
wait 150ms

# Пример сторонней команды — существует только при наличии соответствующего плагина
audio_play "alert.wav"
```

Если приложение не загрузило плагин `audio` или не предоставило нужную capability, MiniMacro 2 выдаст диагностику, а не выполнит команду «как будто удалось».

## Действия и функции

**Действие** исполняется как отдельная команда, например `audio_play "alert.wav"`. **Функция** возвращает значение для условия или переменной:

```minimacro
macro Notify {
    if audio_ready("Speakers") {
        audio_play "alert.wav"
    } else {
        log "Аудио не доступно"
    }
}
```

Действие не требует `run`; `run` используют для твоих собственных `proc`/`macro`. `audio_*` — **условные названия** из учебных примеров, а не список существующих поставляемых функций.

## Условия и ожидания с плагином

```minimacro
if waituntil(audio_ready("Speakers"), 3s) {
    audio_play "alert.wav"
} else {
    log "Истёк тайм-аут"
}
```

`waituntil` — конструкция ядра. `audio_ready` — функция, которую хост предоставляет отдельно. Движок вызывает зарегистрированную функцию при проверке условия, не создавая для неё нового синтаксиса.

## Что происходит, если плагин отсутствует или обновился

- Нет зарегистрированной команды — ошибка при компиляции с указанием имени.
- Команда есть, но приложение не разрешило нужную операцию — `CapabilityMissing` при проверке/выполнении согласно контракту; без имитации результата.
- Имя предоставляют два плагина — конфликт, а не случайный выбор.
- Плагин удалён или несовместимо обновлён — макросу нужна повторная проверка/компиляция. Уже выполняющийся сценарий безопасно останавливается либо выгрузка плагина откладывается.
- Установленные плагины и разрешённые возможности определяет **приложение**, а не текст `.mm2`; MiniMacro 2 не устанавливает и не загружает DLL самостоятельно.

## Для разработчика другой программы

Чтобы создать собственное действие вроде `beep "ok"`, приложение регистрирует в общедоступном CommandRegistry дескриптор (stable provider/command IDs, имя, сигнатура, capabilities и обработчик). При создании runtime оно передаёт соответствующий host. MiniMacro 2 Core при этом не меняется, а пакет Desktop Automation можно вообще не подключать.

Ниже описан существующий C# API исходников и его примеры. Новые изменения требуют реальной сборки и выполнения тестов, поэтому неподтверждённые нативные проверки не считаются PASS.

## Диагностика вызовов плагина (RUN000024, UNTESTED)

Хост может включить `captureTrace: true` в `MacroRuntime.RunAsync`. `MacroTraceEvent` показывает `ActionAttempt/ActionCompleted` или `FunctionAttempt/FunctionCompleted` и стабильные `ProviderId/CommandId`, но не аргументы и не текст исключений. Если вызов завершился ошибкой, в трассе может остаться только `Attempt`: внешнее действие при этом могло частично выполниться. Проверки `MacroRunResult.Usage.HostOperations` и `TraceTruncated` помогают анализировать лимиты и усечённые журналы. Нативная проверка новой функции пока не выполнена.

### Атомарная загрузка нескольких независимых плагинов (RUN000029)

Хост, загружающий несколько поставщиков команд за одну операцию, может вызвать
`CommandRegistry.RegisterProviders(IEnumerable<IEnumerable<CommandDescriptor>>)`.
Каждая внутренняя последовательность — один provider и одна версия. Все пакеты
проверяются до публикации каталога; конфликт имени, stable ID, версии или
переполнение общего лимита отклоняет всю транзакцию. Пустая транзакция,
повторный provider ID и пустой пакет запрещены. Ни один плагин не увидит
частично опубликованный набор команд.

`ReplaceProviders(...)` аналогично обновляет **уже установленные** провайдеры
единым поколением каталога. При ошибке любой замены остаются прежние
обработчики и ранее скомпилированные скрипты. После успешной замены прежние
скомпилированные скрипты требуют повторной компиляции. Обе операции запрещены,
пока есть активная сессия; загрузку и выгрузку контролирует приложение-хост.

Это API только Core, не требует Automation и не загружает плагины с диска.

### Полная атомарная пересборка каталога и групповая выгрузка (P1, нативные тесты ожидаются)

Для конфигурационного reload хост может вызвать `registry.ReplaceCatalog(providers)`.
Это **полная замена** каталога: один вызов одновременно добавляет новые плагины,
обновляет существующие и удаляет отсутствующие. В отличие от `ReplaceProviders`,
входной список — **весь** желаемый набор, а не только обновляемые провайдеры.
Пустая коллекция означает намеренную выгрузку всех команд. Каждая внутренняя
коллекция обязана содержать хотя бы один экспорт одного провайдера одной версии;
дублирование provider ID, имени или stable command ID отклоняет транзакцию.
Суммарный объём **всей подготавливаемой транзакции** ограничен 4096 экспортами,
а не 4096 на каждый из потенциально многих пакетов.

Для выгрузки только части каталога доступен `registry.RemoveProviders(providerIds)`.
Все перечисленные провайдеры должны существовать; пустой список, повторный ID
или неизвестный ID приводят к ошибке **без частичного удаления**. Старый метод
`RemoveProvider` сохраняет своё прежнее поведение при отсутствующем ID.

Оба метода отказывают при активной сессии и не меняют состояние до завершения
проверок. После успешного изменения каталога прежние `CompiledProgram`
недействительны, даже если часть имён и версий не изменилась: их следует
перекомпилировать. Смена конфигурации capabilities остаётся ответственностью
хоста; Core повторно проверяет их до побочных эффектов. Внешняя загрузка DLL,
подписи плагинов и разрешения находятся вне Core.

Новый API покрыт mock-host smoke и независимым CoreConsumer, но статус
`PASS` появится только после фактического выполнения .NET тестов.

### Сохранение Automation при полной пересборке каталога

Поскольку `ReplaceCatalog` удаляет **все отсутствующие** провайдеры, хост должен
включить и штатный пакет Automation в новую конфигурацию, если он по-прежнему
нужен. Для этого `MiniMacro2.Automation.AutomationProvider` предоставляет
`CreateDescriptors()` (все группы команд, без привязки к конкретному хосту)
и `CreateDescriptors(IAutomationActions service)` (только группы, поддерживаемые
интерфейсами хоста). Обе фабрики возвращают read-only snapshot и **не**
регистрируют команды самостоятельно; вызовы привязываются к фактическому
`IExecutionHost` во время запуска.

```csharp
var registry = new CommandRegistry();
registry.ReplaceCatalog(new IEnumerable<CommandDescriptor>[]
{
    AutomationProvider.CreateDescriptors(),
    myPluginExports // IEnumerable<CommandDescriptor> одного провайдера
});
```

Этот пример предполагает, что хост заранее создал `myPluginExports`, выбрал
capabilities и предоставляет нужные интерфейсы. Это не встроенный загрузчик
DLL и не разрешение на автоматический доступ к клавиатуре или экрану.

### Host catalog transactions (independent C# integration)

For multiple plugin managers, obtain `registry.Snapshot().Revision`, construct a
`ProviderCatalogChanges(additions, replacements, removals)` and call
`registry.TryApplyChanges(revision, changes)`. This installs/removes/replaces
several providers in **one atomic generation**. A `false` result means the host
observed an obsolete revision: refresh the catalog and retry after rebuilding the
transaction. Invalid provider IDs, collisions and missing required providers throw
without publishing a partial catalog. A live macro session prevents mutation;
finish/cancel the session before unloading its callbacks. A full reload is available
through `TryReplaceCatalog(revision, providers)`. No FastFingers dependency is
required; the host remains responsible for permissions, DLL lifetime and isolation.


For the callback-free provider inventory and atomic two-phase host update API, see `17_PROVIDER_CATALOG_PLANNING.md`. This API does not load plugins.


### Provider-owned metadata snapshot safety

The public `CommandDescriptor` validates and freezes `argumentTypes` and
`additionalCapabilities` from their bounded `IReadOnlyList` indexers at
construction. A provider must supply consistent `Count` and indexed values;
the host must not rely on subsequent mutations or a separate enumerator to
change required capabilities or parameter types. The actual frozen metadata
controls compiler binding, preflight permission checks, and runtime dispatch.
Invalid indexed enum values, duplicate/invalid capabilities, and excessive
list lengths are rejected before a descriptor can enter the registry.
This protects a host's catalog contract, but does not isolate untrusted
plugin binaries; plugin loading and process isolation remain host-owned.
