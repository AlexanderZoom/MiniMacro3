using System;
using System.Collections.Generic;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Storage
{
    internal static class StorageEditorMetadata
    {
        internal static void Apply(List<CommandDescriptor> exports)
        {
            for (int i = 0; i < exports.Count; i++)
                exports[i] = exports[i].WithEditorMetadata(Create(exports[i].SourceName));
        }

        private static CommandEditorMetadata Create(string name)
        {
            switch (name)
            {
                case "file_exists": return M("file_exists(path)", "file_exists(\"state/info.txt\")", "log text(file_exists(\"state/info.txt\"))\n");
                case "file_read": return M("file_read(path)", "file_read(\"state/info.txt\")", "file_write \"state/info.txt\", \"hello\"\nlog file_read(\"state/info.txt\")\n");
                case "file_write": return M("file_write path, text", "file_write \"state/info.txt\", \"hello\"", "file_write \"state/info.txt\", \"hello\"\n");
                case "file_append": return M("file_append path, text", "file_append \"state/info.txt\", \"more\"", "file_append \"state/info.txt\", \"more\"\n");
                case "json_parse": return M("json_parse(text)", "json_parse(\"{\\\"x\\\":1}\")", "log text(json_parse(\"{\\\"x\\\":1}\"))\n");
                case "json_stringify": return M("json_stringify(value)", "json_stringify({\"x\": 1})", "log json_stringify({\"x\": 1})\n");
                case "save_value": return M("save_value name, value", "save_value \"settings\", {\"x\": 1}", "save_value \"settings\", {\"x\": 1}\n");
                case "load_value": return M("load_value(name, default)", "load_value(\"settings\", {})", "log text(load_value(\"settings\", {}))\n");
                case "dir_exists":
                    return R("dir_exists(path)", "dir_exists(\"data\")",
                    "log text(dir_exists(\"data\"))\n", "path: scoped String", "Bool",
                    "STORAGE-DATA/BUDGET or host failure");
                case "file_list":
                    return R("file_list(path)", "file_list(\"data\")",
                    "log text(file_list(\"data\"))\n", "path: scoped String",
                    "Array of scoped file paths, ordinally sorted", "STORAGE-DATA/BUDGET or host failure");
                case "dir_list":
                    return R("dir_list(path)", "dir_list(\"data\")",
                    "log text(dir_list(\"data\"))\n", "path: scoped String",
                    "Array of scoped directory paths, ordinally sorted", "STORAGE-DATA/BUDGET or host failure");
                case "path_combine":
                    return R("path_combine(left, right)",
                    "path_combine(\"data\", \"file.txt\")",
                    "log path_combine(\"data\", \"file.txt\")\n",
                    "left, right: scoped path Strings", "String using host path semantics",
                    "STORAGE-DATA/BUDGET or host failure");
                case "path_name":
                    return R("path_name(path)", "path_name(\"data/file.txt\")",
                    "log path_name(\"data/file.txt\")\n", "path: scoped String",
                    "String final component", "STORAGE-DATA/BUDGET or host failure");
                case "path_directory":
                    return R("path_directory(path)",
                    "path_directory(\"data/file.txt\")",
                    "log path_directory(\"data/file.txt\")\n", "path: scoped String",
                    "String directory component", "STORAGE-DATA/BUDGET or host failure");
                case "path_extension":
                    return R("path_extension(path)",
                    "path_extension(\"data/file.txt\")",
                    "log path_extension(\"data/file.txt\")\n", "path: scoped String",
                    "String extension, possibly empty", "STORAGE-DATA/BUDGET or host failure");
                case "dir_create":
                    return R("dir_create path", "dir_create \"data\"",
                    "dir_create \"data\"\n", "path: scoped String", "unit",
                    "storage.files.write + host contract; STORAGE-DATA/BUDGET or host failure");
                case "dir_delete":
                    return R("dir_delete path, recursive",
                    "dir_delete \"data\", false", "dir_create \"data\"\ndir_delete \"data\", false\n",
                    "path: scoped String; recursive: Bool", "unit",
                    "storage.files.write + host contract; STORAGE-DATA/BUDGET or host failure");
                case "file_copy":
                    return R("file_copy source, destination, overwrite",
                    "file_copy \"copy-source.txt\", \"copy-target.txt\", false",
                    "file_write \"copy-source.txt\", \"x\"\nfile_copy \"copy-source.txt\", \"copy-target.txt\", false\n",
                    "source, destination: scoped String; overwrite: Bool", "unit",
                    "storage.files.write + host contract; host validates both paths");
                case "file_move":
                    return R("file_move source, destination, overwrite",
                    "file_move \"move-source.txt\", \"move-target.txt\", false",
                    "file_write \"move-source.txt\", \"x\"\nfile_move \"move-source.txt\", \"move-target.txt\", false\n",
                    "source, destination: scoped String; overwrite: Bool", "unit",
                    "storage.files.write + host contract; host validates both paths");
                case "file_delete":
                    return R("file_delete path", "file_delete \"delete-me.txt\"",
                    "file_write \"delete-me.txt\", \"x\"\nfile_delete \"delete-me.txt\"\n",
                    "path: scoped String", "unit",
                    "storage.files.write + host contract; STORAGE-DATA/BUDGET or host failure");
                default: throw new InvalidOperationException("Bundled storage command is missing editor metadata: " + name);
            }
        }

        private static CommandEditorMetadata M(string syntax, string insert, string example)
            => new CommandEditorMetadata(syntax, insert, example);

        private static CommandEditorMetadata R(string syntax, string insert, string example,
            string arguments, string returns, string errors)
            => new CommandEditorMetadata(syntax, insert, example, arguments, returns, errors);
    }
}
