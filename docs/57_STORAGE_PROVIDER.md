# MiniMacro2.Storage — optional files, JSON and persistent values

`MiniMacro2.Storage` is a separate opt-in `netstandard2.0` assembly.
`MiniMacro2.Core` does not reference it and never opens the filesystem.
Existing hosts gain no storage capability until they explicitly reference and
register this provider and advertise the corresponding runtime capabilities.

## Commands

| Command | Kind | Arguments | Result | Capability / host contract |
| --- | --- | --- | --- | --- |
| `file_exists(path)` | function | string | bool | `storage.files.read` + `IFileStorageActions` |
| `file_read(path)` | function | string | string | `storage.files.read` + `IFileStorageActions` |
| `file_write path, text` | action | string, string | unit | `storage.files.write` + `IFileStorageActions` |
| `file_append path, text` | action | string, string | unit | `storage.files.write` + `IFileStorageActions` |
| `json_parse(text)` | function | string | dynamic value | none; pure provider function |
| `json_stringify(value)` | function | value | string | none; pure provider function |
| `save_value name, value` | action | string, value | unit | `storage.values.write` + `IPersistentValueActions` |
| `load_value(name, default)` | function | string, value | stored/default value | `storage.values.read` + `IPersistentValueActions` |

The host owns path resolution and persistent namespaces.
`IFileStorageActions` must reject paths outside its allowed root. Its
`WriteTextAsync` implementation is responsible for safe replacement according
to host policy. `IPersistentValueActions` owns durability and isolation;
`SaveValueAsync` must not report completion before the host-defined safe commit
is complete. A null load means “missing” and causes `load_value` to return its
explicit default.

Registration can expose the full pack (`StorageProvider.RegisterAll`), only
groups supported by a particular runtime host (`StorageProvider.Register`), or
the host-independent JSON pair (`StorageProvider.RegisterJson`). Missing
capabilities/interfaces fail before the first storage effect.

## JSON contract

`json_parse` accepts standard JSON numbers, booleans, strings, arrays and
objects. Objects become ordinal string-keyed MiniMacro2 dictionaries and
duplicate keys are rejected. JSON `null` is rejected because MiniMacro2 has no
null value.

`json_stringify` accepts number/bool/string/array/dictionary. `duration` and
`unit` are rejected because standard JSON has no lossless native mapping for
them. Dictionary output is deterministic because MiniMacro2 dictionaries use
ordinal key ordering. Numbers use invariant round-trip formatting.

Input/output text is limited to 1 MiB UTF-8; JSON nesting is limited to 64 and
aggregate collection elements to 65,536. Invalid JSON raises catchable
`MM2-E-PROVIDER-STORAGE-JSON`; resource limits raise noncatchable
`MM2-E-PROVIDER-STORAGE-BUDGET`.

## File and persistent limits

Paths are nonempty strings up to 1024 UTF-16 characters / 4096 UTF-8 bytes.
Persistent names are nonempty strings up to 256 characters / 1024 UTF-8 bytes.
File text is bounded to 1 MiB UTF-8 at the provider boundary.

Persistent values accept every normal MiniMacro2 kind except `unit`, including
arrays, dictionaries and durations. One value is bounded to 1 MiB measured
retained weight, depth 64 and 65,536 collection elements. The provider does not
choose a process-global directory or store, so independent host instances can
use isolated roots and namespaces.

## Example

```minimacro
file_write "state/info.json", json_stringify({"ready": true, "count": 2})
local state = json_parse(file_read("state/info.json"))
save_value "lastState", state
local restored = load_value("lastState", {})
log text(restored["count"])
```

A host that does not register this provider continues to compile/run exactly as
before; the storage names are simply unknown commands/functions.


## Advanced file/storage surface (provider protocol v2)

The original `IFileStorageActions` interface is unchanged for source/binary
compatibility of existing hosts. Hosts that need the new operations implement
the additive `IAdvancedFileStorageActions : IFileStorageActions` contract.

| Command | Result | Capability |
| --- | --- | --- |
| `dir_exists(path)` | Bool | `storage.files.read` |
| `file_list(path)` | Array[String] | `storage.files.read` |
| `dir_list(path)` | Array[String] | `storage.files.read` |
| `path_combine(left,right)` | String | host interface only |
| `path_name(path)` | String | host interface only |
| `path_directory(path)` | String | host interface only |
| `path_extension(path)` | String (may be empty) | host interface only |
| `dir_create path` | unit | `storage.files.write` |
| `dir_delete path, recursive` | unit | `storage.files.write` |
| `file_copy source, destination, overwrite` | unit | `storage.files.write` |
| `file_move source, destination, overwrite` | unit | `storage.files.write` |
| `file_delete path` | unit | `storage.files.write` |

Path syntax is intentionally host-defined. MiniMacro2 does not impose Windows
or Unix path grammar. The host must confine every input path to its allowed
storage area; copy/move must authorize source and destination independently.
`recursive` and `overwrite` are explicit booleans, so destructive behavior
has no hidden default.

Listings are normalized at the provider boundary: at most 4096 entries and
1 MiB total UTF-8 returned path text, every path is individually bounded, and
the final Array is sorted ordinally for deterministic scripts. Host-returned
invalid/oversized data fails closed.

The Storage provider protocol version is **2** because its export surface grew.
A legacy host implementing only `IFileStorageActions` still receives the
original basic commands and is not required to implement the advanced interface.
