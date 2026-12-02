# RUN000010 architecture and maintainability review

Core owns CommandRegistry candidate validation and atomic publish, API `RegisterProvider` and `ReplaceProvider` with explicit session lease refusal. No core plugin loader. Automation exports its base and optional packs through a single atomic registry commit. Independent consumer exercises provider commands and refusal to partially replace. Compiled snapshots remain stable and force recompile after successful mutation.

Source input is strict UTF-8 at public Core entry via `CompileUtf8(byte[], ...)`, rejecting malformed sequences/BOM only at start, enforcing 4 MiB bytes prior to decoding. CLI routes through same decoder and preserves error exit code 2. No new GUI/Windows dependency.

Limits: cancellation cooperation still depends on host; absence of dotnet format means QUALITY_GATE remains NOT_PASSED. All 76 IDs persist, 9 accepted only with verifiable specific evidence. No paid Actions / quota bypass.
