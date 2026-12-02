using System.Text;
using MiniMacro2.Automation;
using MiniMacro2.Compatibility;
using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;

/// <summary>Compatibility routing tests; no historical engine is claimed to run in CI.</summary>
internal static class CompatibilityMatrixTests
{
    internal static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("CMP-01 unmarked XML always routes to original legacy delegate", async () =>
        {
            byte[] original = Encoding.UTF8.GetBytes("<?xml version='1.0'?>\r\n<Macro>\r\n<Main>WAIT 200\nGOTO A</Main>\r\n</Macro>");
            var doc = VersionedMacroDocument.FromStoredXml(original);
            Must(doc.Engine == MacroEngineSelection.Legacy && doc.ContainsOriginalXml, "default Legacy");
            int oldCalls = 0, newCalls = 0;
            await MacroDocumentDispatcher.DispatchAsync(doc, (raw, token) =>
            {
                oldCalls++;
                Must(raw.SequenceEqual(original), "source byte-exact");
                raw[0] = 0; // callback must not mutate the held immutable source.
                return Task.CompletedTask;
            }, (modern, token) => { newCalls++; return Task.CompletedTask; });
            Must(oldCalls == 1 && newCalls == 0 && doc.GetOriginalXmlCopy().SequenceEqual(original),
                "legacy delegation, no accidental new-parser invocation");
        });
        await check("CMP-02 explicitly versioned source invokes only modern runner", async () =>
        {
            var doc = VersionedMacroDocument.FromModernSource("log 'new-only'\n");
            int oldCalls = 0, modernCalls = 0;
            await MacroDocumentDispatcher.DispatchAsync(doc,
                (xml, token) => { oldCalls++; return Task.CompletedTask; },
                async (modern, token) =>
                {
                    modernCalls++;
                    var reg = new CommandRegistry();
                    var result = modern.CompileModern(reg);
                    Must(result.Success, "new script compiles");
                    var host = new RecordingHost();
                    var execution = await new MacroRuntime().RunAsync(result.Program!, reg, host,
                        cancellationToken: token);
                    Must(execution.Status == MacroRunStatus.Completed &&
                        host.Trace.SequenceEqual(new[] { "LOG:new-only" }), "new script executes");
                });
            Must(oldCalls == 0 && modernCalls == 1, "strict engine dispatch");
            byte[] modernXml = Encoding.UTF8.GetBytes("<Macro engineVersion='2'><Main>log 'hello'</Main></Macro>");
            var stored = VersionedMacroDocument.FromStoredXml(modernXml);
            Must(stored.Engine == MacroEngineSelection.MiniMacro2, "explicit version marker");
            try { stored.CompileModern(new CommandRegistry()); throw new Exception("XML compiled as modern script"); }
            catch (InvalidOperationException) { }
        });
        await check("CMP-03 stored XML remains exactly preserved across routing and copies", () =>
        {
            var xml = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(
                "<Macro engine='legacy'>\r\n  <Main>WAIT 200&#10;KEYPRESS F1</Main>\r\n</Macro>")).ToArray();
            var d = VersionedMacroDocument.FromStoredXml(xml, "legacy");
            xml[0] = 0;
            var held = d.GetOriginalXmlCopy();
            Must(held[0] == 0xEF, "input mutation cannot alter envelope");
            held[0] = 0;
            Must(d.GetOriginalXmlCopy()[0] == 0xEF, "output mutation cannot alter envelope");
            Must(MacroEngineRouter.Select(null) == MacroEngineSelection.Legacy, "null metadata");
            Must(MacroEngineRouter.Select("") == MacroEngineSelection.Legacy, "empty metadata");
            Must(MacroEngineRouter.Select("minimacro2") == MacroEngineSelection.MiniMacro2, "explicit new mode");
            return Task.CompletedTask;
        });
        await check("CMP-02 unknown versions conflicting metadata and unsafe XML fail closed", () =>
        {
            var inputs = new[] {
                "<Macro engineVersion='unknown'/>",
                "<Macro engine='legacy' engineVersion='2'/>",
                "<Macro engine='legacy'><Main>WAIT 5</Macro>",
                "<!DOCTYPE Macro [ <!ENTITY secret 'unsafe'> ]><Macro>&secret;</Macro>",
                "<Macro/><Other/>",
            };
            foreach (string input in inputs)
            {
                try
                {
                    _ = VersionedMacroDocument.FromStoredXml(Encoding.UTF8.GetBytes(input));
                    throw new Exception("malformed/ambiguous XML accepted");
                }
                catch (FormatException) { }
            }
            try
            {
                _ = VersionedMacroDocument.FromStoredXml(
                Encoding.UTF8.GetBytes("<Macro engine='legacy'/>"), "2");
                throw new Exception("record/XML disagreement accepted");
            }
            catch (FormatException) { }
            try { _ = MacroEngineRouter.Select("MINIMACRO2"); throw new Exception("version guessed"); }
            catch (FormatException) { }
            try
            {
                _ = VersionedMacroDocument.FromStoredXml(new byte[VersionedMacroDocument.MaximumStoredXmlBytes + 1]);
                throw new Exception("oversize input accepted");
            }
            catch (ArgumentException) { }
            return Task.CompletedTask;
        });
        await check("CMP-04 compatibility DLL has no reverse Automation or legacy dependencies", () =>
        {
            var refs = typeof(VersionedMacroDocument).Assembly.GetReferencedAssemblies().Select(x => x.Name).ToArray();
            Must(refs.Contains("MiniMacro2.Core") && !refs.Any(x => x != null &&
                (x.Contains("FastFingers") || x.Contains("MiniMacro2.Automation") || x == "MiniMacro")),
                "independent compatibility assembly dependency boundary");
            return Task.CompletedTask;
        });
        await check("CMP-05 standalone MacroExt event args and redacted failing callback", async () =>
        {
            var trace = new List<string>();
            var host = new MacroExtEventHost();
            host.OnSendKeyboardKey += (keys, action) => trace.Add("KEY:" + string.Join("+", keys) + ":" + action);
            host.OnTypeText += text => trace.Add("TYPE:" + text);
            host.OnRuleState += name => name == "Ready";
            host.OnScreenRuleExecute += (name, action) => trace.Add("SR:" + name + ":" + action);
            host.OnScreenRuleResult += (name, box, command) =>
            {
                trace.Add("SRRESULT:" + name + ":" + box + ":" + command);
                return "ready";
            };
            host.OnTestOut += text => trace.Add("LOG:" + text);
            var registry = new CommandRegistry();
            AutomationProvider.RegisterAll(registry);
            var program = new MiniMacro2.Core.Semantics.MacroCompiler().Compile(
                "key 'F1'\nsr_execute 'Rule A','start'\nlog sr_result('Rule A','Box B','get')\n", registry);
            Must(program.Success, "event bridge compilation");
            var run = await new MacroRuntime().RunAsync(program.Program!, registry, host);
            Must(run.Status == MacroRunStatus.Completed && trace.SequenceEqual(new[] {
                "KEY:F1:press", "SR:Rule A:start", "SRRESULT:Rule A:Box B:get", "LOG:ready"
            }), "standalone synthetic MacroExt shape");
            var broken = new MacroExtEventHost();
            broken.OnSendKeyboardKey += (keys, action) => { throw new InvalidOperationException("PRIVATE_KEYBOARD_DATA"); };
            broken.OnTypeText += text => trace.Add("UNEXPECTED:" + text);
            trace.Clear();
            var invalid = new MiniMacro2.Core.Semantics.MacroCompiler().Compile("key 'F2'\n", registry);
            Must(invalid.Success, "broken host program compiles");
            var fault = await new MacroRuntime().RunAsync(invalid.Program!, registry, broken);
            Must(fault.Status == MacroRunStatus.Faulted &&
                !fault.ErrorMessage.Contains("PRIVATE_KEYBOARD_DATA") && trace.Count == 0,
                "callback failure cannot leak data or execute later side effects");
        });
        await check("CMP-08 deterministic WAIT and conservative F-key candidate require approval", async () =>
        {
            var review = LegacyMigrationReview.Analyze("WAIT 200\r\nKEYPRESS F1\nWAIT 1\rKEYPRESS F12");
            Must(review.CanCreateCopy && review.Issues.Count == 0, "strict tiny subset");
            try { review.CreateModernCopy(false); throw new Exception("silent migration approved"); }
            catch (InvalidOperationException) { }
            var modern = review.CreateModernCopy(true);
            var registry = new CommandRegistry();
            var host = new RecordingHost();
            AutomationProvider.Register(registry, host);
            var compiled = modern.CompileModern(registry);
            Must(compiled.Success, "migrated standalone copy compiles");
            var executed = await new MacroRuntime().RunAsync(compiled.Program!, registry, host);
            Must(executed.Status == MacroRunStatus.Completed && host.WaitCount == 2 &&
                host.Elapsed == TimeSpan.FromMilliseconds(201) &&
                host.Trace.SequenceEqual(new[] { "KEY:F1", "KEY:F12" }),
                "deterministic converted trace and wait units");
        });
        await check("CMP-08 GOTO dialogs globals coordinates and partial conversion blocked", () =>
        {
            string[] snippets = {
                "WAIT 2\nGOTO Again", "LABEL Again", "MSGBOX Hi", "OPENDIALOG name",
                "VAR n = 4", "STR s = hello", "MOUSECLICK left", "MOUSEMOVE 100 200",
                "SR Rule start", "PIXEL 1 2", "WAIT 1 20", "WAIT -1", "KEYPRESS Ctrl+F1",
                "KEYPRESS F13", "IF x", "WAIT 9999999999", "UNKNOWN foo"
            };
            foreach (string s in snippets)
            {
                var r = LegacyMigrationReview.Analyze(s);
                Must(!r.CanCreateCopy && r.Issues.Count > 0, "unsafe migration refused");
                try { r.CreateModernCopy(true); throw new Exception("unsafe conversion returned"); }
                catch (InvalidOperationException) { }
                Must(r.Issues.All(i => i.Line >= 1 && i.Code.StartsWith("CMP-", StringComparison.Ordinal)),
                    "stable bounded diagnostic codes");
            }
            var large = LegacyMigrationReview.Analyze(new string('Z', LegacyMigrationReview.MaximumSourceCharacters + 1));
            Must(!large.CanCreateCopy && large.Issues[0].Line == 0, "oversize source rejected");
            return Task.CompletedTask;
        });
        await check("CMP-01 cancelling a dispatch prevents either runner callback", async () =>
        {
            var document = VersionedMacroDocument.FromStoredXml(Encoding.UTF8.GetBytes("<Macro/>"));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            int attempts = 0;
            try
            {
                await MacroDocumentDispatcher.DispatchAsync(document,
                    (raw, token) => { attempts++; return Task.CompletedTask; },
                    (modern, token) => { attempts++; return Task.CompletedTask; }, cts.Token);
                throw new Exception("cancellation ignored");
            }
            catch (OperationCanceledException) { }
            Must(attempts == 0, "no engine started after cancellation");
        });
    }

    private static void Must(bool condition, string explanation)
    {
        if (!condition) throw new InvalidOperationException(explanation);
    }
}
