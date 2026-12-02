using System.Text;
using MiniMacro2.Automation;
using MiniMacro2.Compatibility;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

/// <summary>Passive historical trace verification; these fixtures are SYNTHETIC, not real legacy evidence.</summary>
internal static class LegacyTraceWitnessTests
{
    private static readonly byte[] HistoricalDocument = Encoding.UTF8.GetBytes(
        "<?xml version='1.0'?><Macro><Main>KEYPRESS F1</Main></Macro>");

    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("CMP-06 synthetic witness binary roundtrip and defensive snapshots", () =>
        {
            var source = (byte[])HistoricalDocument.Clone();
            var entries = new List<string> { "KEY:F1:press", "LOG:привет\r\nмир" };
            var witness = LegacyTraceFixture.Capture(source, "synthetic-test-001", entries);
            byte[] encoded = witness.ToPortableBytes();
            // Golden vector computed independently by tools/check_legacy_trace.py.
            Must(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(encoded))
                .Equals("D52CFA7693A64A76B3F4EB36EDD88A5D80599F4F60B1FE8F58D31C7795B4D8A6",
                    StringComparison.Ordinal), "cross-language fixture wire format");
            source[0] = 0;
            entries[0] = "TAMPERED";
            Must(witness.Events[0] == "KEY:F1:press", "input snapshot");
            byte[] received = LegacyTraceFixture.FromPortableBytes(encoded).ToPortableBytes();
            Must(encoded.SequenceEqual(received), "canonical portable byte identity");
            var checkedWitness = LegacyTraceFixture.FromPortableBytes(encoded);
            Must(checkedWitness.Compare(HistoricalDocument, new[] {
                "KEY:F1:press", "LOG:привет\r\nмир"
            }).Matches, "exact UTF-8, CRLF and sequence preservation");
            return Task.CompletedTask;
        });
        await check("CMP-06 captured event comparison with real modern mock runtime", async () =>
        {
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var program = new MacroCompiler().Compile("key 'F1'\nlog 'hello'\n", registry);
            Must(program.Success, "modern script compiled against declared capability set");
            var host = new MacroExtEventHost();
            var events = new List<string>();
            host.OnSendKeyboardKey += (keys, action) => events.Add("KEY:" + string.Join("+", keys) + ":" + action);
            // Keyboard capability requires the complete input callback contract.
            host.OnTypeText += text => events.Add("TYPE:" + text);
            host.OnTestOut += message => events.Add("LOG:" + message);
            var result = await new MacroRuntime().RunAsync(program.Program!, registry, host);
            Must(result.Status == MacroRunStatus.Completed, "modern runtime completed");
            var witness = LegacyTraceFixture.Capture(HistoricalDocument, "synthetic-not-legacy", new[] {
                "KEY:F1:press", "LOG:hello"
            });
            var comparison = witness.Compare(HistoricalDocument, events);
            Must(comparison.Matches && comparison.Code == "CMP-TRACE-MATCH" &&
                comparison.FirstDifference == -1 && comparison.ObservedCount == 2, "exact callback order");
        });
        await check("CMP-06 altered source order and event counts yield redacted differences", () =>
        {
            var witness = LegacyTraceFixture.Capture(HistoricalDocument, "synthetic", new[] {
                "KEY:PRIVATE_KEY", "LOG:PRIVATE_SECRET"
            });
            var swapped = witness.Compare(HistoricalDocument, new[] { "LOG:PRIVATE_SECRET", "KEY:PRIVATE_KEY" });
            Must(!swapped.Matches && swapped.Code == "CMP-TRACE-EVENT-MISMATCH" && swapped.FirstDifference == 0,
                "order mismatch diagnosed");
            var shorter = witness.Compare(HistoricalDocument, new[] { "KEY:PRIVATE_KEY" });
            Must(shorter.Code == "CMP-TRACE-COUNT-MISMATCH" && shorter.FirstDifference == 1, "count mismatch diagnosed");
            byte[] changed = Encoding.UTF8.GetBytes("<Macro><Main>KEYPRESS F2</Main></Macro>");
            var source = witness.Compare(changed, new[] { "KEY:PRIVATE_KEY", "LOG:PRIVATE_SECRET" });
            Must(source.Code == "CMP-TRACE-SOURCE-MISMATCH", "wrong fixture document blocked");
            string diagnostics = swapped.Code + shorter.Code + source.Code;
            Must(!diagnostics.Contains("PRIVATE_KEY") && !diagnostics.Contains("PRIVATE_SECRET"),
                "no captured payloads in diagnostics");
            return Task.CompletedTask;
        });
        await check("CMP-06 truncated corrupted forged or unknown fixture bytes reject", () =>
        {
            var witness = LegacyTraceFixture.Capture(HistoricalDocument, "synthetic", new[] { "LOG:private" });
            byte[] original = witness.ToPortableBytes();
            for (int end = 0; end < original.Length; end++)
                MustReject(original.Take(end).ToArray());
            var corrupt = (byte[])original.Clone();
            corrupt[10] ^= 1;
            MustReject(corrupt);
            var extra = original.Concat(new byte[] { 0 }).ToArray();
            MustReject(extra);
            var unknown = (byte[])original.Clone();
            unknown[0] = (byte)'X';
            unknown = Rehash(unknown);
            MustReject(unknown);
            return Task.CompletedTask;
        });
        await check("CMP-06 resource bounds provenance and unsafe XML deny any synthetic PASS", () =>
        {
            Reject(() => LegacyTraceFixture.Capture(HistoricalDocument, "invalid capture id", new[] { "LOG:a" }));
            Reject(() => LegacyTraceFixture.Capture(HistoricalDocument, "synthetic", Array.Empty<string>()));
            Reject(() => LegacyTraceFixture.Capture(HistoricalDocument, "synthetic", new[] { "" }));
            Reject(() => LegacyTraceFixture.Capture(HistoricalDocument, "synthetic", new[] {
                new string('X', LegacyTraceFixture.MaximumEventBytes + 1)
            }));
            Reject(() => LegacyTraceFixture.Capture(HistoricalDocument, "synthetic",
                Enumerable.Repeat("X", LegacyTraceFixture.MaximumEvents + 1)));
            Reject(() => LegacyTraceFixture.Capture(Encoding.UTF8.GetBytes(
                "<!DOCTYPE Macro [ <!ENTITY x 'x'> ]><Macro>&x;</Macro>"), "synthetic", new[] { "LOG:a" }));
            Reject(() => LegacyTraceFixture.Capture(Encoding.UTF8.GetBytes(
                "<Macro engineVersion='2'></Macro>"), "synthetic", new[] { "LOG:a" }));
            return Task.CompletedTask;
        });
    }

    private static byte[] Rehash(byte[] data)
    {
        byte[] digest = System.Security.Cryptography.SHA256.HashData(data.AsSpan(0, data.Length - 32));
        Array.Copy(digest, 0, data, data.Length - 32, digest.Length);
        return data;
    }

    private static void MustReject(byte[] bytes)
    {
        try
        {
            _ = LegacyTraceFixture.FromPortableBytes(bytes);
            throw new InvalidOperationException("Bad bytes were accepted");
        }
        catch (FormatException) { }
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
            throw new InvalidOperationException("Invalid fixture accepted");
        }
        catch (ArgumentException) { }
        catch (FormatException) { }
    }

    private static void Must(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
