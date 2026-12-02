using System.Reflection;
using MiniMacro2.Automation;
using MiniMacro2.Compatibility;
using MiniMacro2.Coordination;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Semantics;
using MiniMacro2.Storage;

internal static class VersionMetadataTests
{
    private const string PackageVersion = "3.0.2";
    private const string StableAssemblyVersion = "1.0.0.0";

    internal static Task RunAsync(Func<string, Func<Task>, Task> check)
        => check("Package version is synchronized without changing compatibility contracts", () =>
        {
            var assemblies = new[]
            {
                typeof(MacroCompiler).Assembly,
                typeof(AutomationProvider).Assembly,
                typeof(StorageProvider).Assembly,
                typeof(CoordinationProvider).Assembly,
                typeof(MacroEngineRouter).Assembly
            };

            foreach (Assembly assembly in assemblies)
            {
                string name = assembly.GetName().Name ?? "<unknown>";
                Assert(assembly.GetName().Version?.ToString() == StableAssemblyVersion,
                    name + " AssemblyVersion changed");

                string? fileVersion = assembly
                    .GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
                Assert(fileVersion == PackageVersion + ".0",
                    name + " FileVersion is not synchronized");

                string? informational = assembly
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                Assert(informational != null &&
                    (informational == PackageVersion ||
                     informational.StartsWith(PackageVersion + "+", StringComparison.Ordinal)),
                    name + " InformationalVersion is not synchronized");
            }

            Assert(MacroEngineRouter.Select("2") == MacroEngineSelection.MiniMacro2,
                "language engine routing version changed");

            Assert(AutomationProvider.CreateDescriptors().All(
                    descriptor => descriptor.ProviderVersion == "1"),
                "Automation provider protocol version changed with package version");

            Assert(StorageProvider.CreateDescriptors().All(
                    descriptor => descriptor.ProviderVersion == "2"),
                "Storage provider protocol version is not the approved next-stage contract");

            var coordination = new CoordinationStore("version-test");
            string[] coordinationVersions = CoordinationProvider.CreateDescriptors(coordination)
                .Select(descriptor => descriptor.ProviderVersion)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            Assert(coordinationVersions.Length == 1 &&
                    coordinationVersions[0].StartsWith("1-", StringComparison.Ordinal) &&
                    coordinationVersions[0].Length == 26,
                "Coordination scope-bound provider version is invalid");

            var shared = new SharedDataStore("version-test");
            string[] sharedVersions = SharedDataProvider.CreateDescriptors(shared)
                .Select(descriptor => descriptor.ProviderVersion)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            Assert(sharedVersions.Length == 1 &&
                    sharedVersions[0].StartsWith("2-", StringComparison.Ordinal) &&
                    sharedVersions[0].Length == 26,
                "Shared Data scope-bound provider version changed with package version");

            return Task.CompletedTask;
        });

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
