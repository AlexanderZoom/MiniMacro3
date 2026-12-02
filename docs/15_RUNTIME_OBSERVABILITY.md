# MiniMacro2 — наблюдаемость независимого Core (RUN000024, нативная проверка ожидается)

## Публичный API

`MacroRuntime.RunAsync(..., captureTrace: true)` включает ограниченную трассировку **одной** сессии. По умолчанию `captureTrace=false`, а `MacroRunResult.Trace` пуст. Независимый consumer не должен ссылаться на `MiniMacro2.Automation` или FastFingers.

```csharp
var result = await new MacroRuntime().RunAsync(compiled.Program!, registry, host,
    captureTrace: true, maxHostOperations: 20);
Console.WriteLine($"{result.RunId}: {result.Status} / {result.ErrorCode}");
Console.WriteLine($"steps={result.Usage.Steps}, hostOps={result.Usage.HostOperations}, "
    + $"requestedWait={result.Usage.RequestedWait}");
foreach (var item in result.Trace)
    Console.WriteLine($"{item.Kind} {item.Span} {item.ProviderId}/{item.CommandId}");
```

`MacroRunResult.Usage` всегда доступен, даже если трассировка выключена. `Steps` — реально пройденные контрольные точки (включая шаг, превысивший лимит), `HostOperations` — зарезервированные обращения к хосту (в том числе завершившиеся ошибкой), `RequestedWait` — суммарная запрошенная длительность ожиданий, **не фактическое wall-clock время**. Если preflight или проверка аргументов остановили запуск до создания сессии, все три счётчика равны нулю.

`MacroRunResult.Trace` — неизменяемый снимок `IReadOnlyList<MacroTraceEvent>`. События: `RunStart`, `EntryStart`, `ActionAttempt`, `ActionCompleted`, `FunctionAttempt`, `FunctionCompleted`, `WaitAttempt`, `WaitCompleted`, `LogAttempt`, `LogCompleted`, `RunCompleted`, `RunStopped`. Они упорядочены по выполнению в пределах одной сессии; события `Attempt` появляются **после** проверки лимита и отмены, непосредственно перед вызовом хоста. `Completed` означает успешное завершение и проверку контракта результата. Отсутствие `Completed` после `Attempt` означает ошибку/отмену/истечение срока, но не гарантирует отсутствие внешнего побочного действия.

**Ограничение:** не более 256 событий на запуск; при переполнении `TraceTruncated=true`, дальнейшие события не сохраняются, но само выполнение и полные счётчики продолжаются. Никакого совместного глобального журнала между сессиями. Трассировка не записывает аргументы, возвращаемые значения, пользовательские строки, содержимое `log` или сообщения исключений плагинов. Метаданные (путь файла в SourceSpan, provider/command IDs) могут содержать имена, заданные приложением: хост решает, кому их показывать. Это диагностическая функция, **не песочница для недоверенных DLL**.

## CLI

`minimacro2 example.mm2 [entryName] --trace` выводит безопасные строки `TRACE ...` и итоговую `TRACE_SUMMARY events=N truncated=... steps=... hostOps=... waitTicks=...`. `--trace --trace` и неизвестные опции отклоняются до чтения файла с `MM2-E-CLI-ARG` (exit 2). Обычный вывод `log` при этом остаётся обычным пользовательским выводом и может содержать явно переданные сценарием данные — **не смешивать его с безопасной TRACE-метаинформацией**.

## Проверки и ограничения доказательств

Добавлены положительные, отрицательные, конкурентные, quota, privacy, cancellation и truncation smoke-сценарии, независимый CoreConsumer и CLI gate. Пока .NET SDK в окружении недоступен, **все новые нативные тесты имеют статус NOT_EXECUTED**. Статический аудит и проверка целостности исходников не доказывают компиляцию или работоспособность.

## Live-memory peaks (RUN000028 source, native pending)

`MacroRunResult.Usage.PeakLiveBindings` and `PeakLiveStringBytes` report
per-run maximum retained lexical reservations even without `captureTrace`.
String values and exception payloads are never included in the safe trace.
CLI `--trace` adds `peakBindings` and `peakStringBytes` fields to
`TRACE_SUMMARY`. This measures conservative binding retention, not process RSS.

## Host reservation/completion breakdown (source checkpoint RUN000047)

`MacroRunResult.Usage` additionally reports `CompletedHostOperations`,
`ActionAttempts`, `FunctionAttempts`, `WaitAttempts`, and `LogAttempts`.
`HostOperations` is the **reserved** total and is exactly the sum of the four
attempt counters. `CompletedHostOperations` counts only host calls that returned,
passed the result contract and the post-call cancellation check. It can be
smaller than the reserved count after cancellation, a callback fault, an
invalid provider result, or a failed host service. An operation rejected by
quota or preflight is not reserved. Cleanup is deliberately excluded from
both totals: safety cleanup must never be denied by the effect quota.

All counters are per-run, independent of `captureTrace`, and contain no user
strings or callback exception payloads. CLI `--trace` prints `hostCompleted`,
`actions`, `functions`, `waits`, and `logs` after existing summary fields;
existing output prefixes are retained. These metrics are **not** proof that
an external device actually performed an effect: a callback may have side
effects before returning an error or before observing cancellation. The new
Smoke/CoreConsumer/CLI assertions remain `NOT_EXECUTED` pending native .NET.
