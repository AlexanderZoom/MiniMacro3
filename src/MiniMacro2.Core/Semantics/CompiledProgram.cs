using System.Collections.Generic;
using System;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Syntax;

namespace MiniMacro2.Core.Semantics
{
    public sealed class CompiledProgram
    {
        // Indexed once at compilation: large catalogs must not require a linear
        // declaration scan on every procedure call or entry dispatch.
        private readonly IReadOnlyDictionary<string, NamedBlock> _declarations;
        private readonly object _requirementsGate = new object();
        private readonly Dictionary<string, IReadOnlyList<CommandUse>> _entryRequirements =
            new Dictionary<string, IReadOnlyList<CommandUse>>(StringComparer.Ordinal);
        private IReadOnlyList<CommandUse>? _scriptRequirements;

        internal CompiledProgram(ScriptDocument ast, CommandCatalog catalog)
        {
            Ast = ast;
            Catalog = catalog;
            var index = new Dictionary<string, NamedBlock>(StringComparer.Ordinal);
            foreach (var declaration in ast.Declarations)
                index.Add(declaration.Name, declaration);
            _declarations = index;
        }

        public ScriptDocument Ast { get; }
        public CommandCatalog Catalog { get; }

        internal NamedBlock? FindDeclaration(string name)
            => _declarations.TryGetValue(name, out var declaration) ? declaration : null;

        internal NamedBlock? FindEntry(string name)
        {
            var declaration = FindDeclaration(name);
            return declaration != null && declaration.IsMacro ? declaration : null;
        }

        /// <summary>
        /// Entry-scoped requirements are stable for the lifetime of a compiled
        /// catalog. Cache only declared entry names: unknown user input cannot
        /// grow the cache. The lock also ensures safe concurrent first-run access.
        /// Every invocation still checks the actual host and registry revision.
        /// </summary>
        internal IReadOnlyList<CommandUse> HostCommandsFor(string? entryName)
        {
            lock (_requirementsGate)
            {
                if (entryName == null)
                    return _scriptRequirements ??= CommandRequirements.Collect(
                        Ast, Catalog, null, _declarations);
                if (!_declarations.ContainsKey(entryName))
                    return Array.Empty<CommandUse>();
                if (!_entryRequirements.TryGetValue(entryName, out var requirements))
                {
                    requirements = CommandRequirements.Collect(
                        Ast, Catalog, entryName, _declarations);
                    _entryRequirements.Add(entryName, requirements);
                }
                return requirements;
            }
        }
    }

    public sealed class CompilationResult
    {
        internal CompilationResult(CompiledProgram? program, IReadOnlyList<Diagnostic> diagnostics)
        {
            Program = program; Diagnostics = Array.AsReadOnly(new List<Diagnostic>(diagnostics).ToArray());
        }
        public CompiledProgram? Program { get; }
        public IReadOnlyList<Diagnostic> Diagnostics { get; }
        public bool Success => Program != null && Diagnostics.Count == 0;
    }
}
