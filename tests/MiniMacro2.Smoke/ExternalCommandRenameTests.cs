using MiniMacro2.Core.Hosting;
using MiniMacro2.Core.Runtime;
using MiniMacro2.Core.Semantics;

internal static class ExternalCommandRenameTests
{
    public static async Task RunAsync(Func<string, Func<Task>, Task> check)
    {
        await check("CMP-07 stable action identity rename preserves comments strings CRLF", async () =>
        {
            var events = new List<string>();
            var before = Register("audio_play", "audio_ready", events);
            var after = Register("speaker_play", "audio_ready", events);
            string original = "# audio_play in comment\r\nmacro Main {\r\n" +
                "  audio_play 'audio_play'\r\n  if audio_ready('x') {\r\n" +
                "    audio_play 'second'\r\n  }\r\n}\r\nrun Main()\r\n";
            var rewrite = ExternalCommandRenamer.Propose(original, before, after,
                "example.audio", "play", CommandKind.Action);
            Require(rewrite.Success && rewrite.Replacements == 2, "two precise action callsites");
            Require(rewrite.Source!.Contains("# audio_play in comment\r\n") &&
                rewrite.Source.Contains("'audio_play'") &&
                rewrite.Source.Contains("speaker_play 'second'\r\n"), "preserve bytes outside spans");
            Require(original.Contains("audio_play 'second'"), "caller-owned original remains unchanged");
            var host = new RecordingHost();
            var result = await new MacroRuntime().RunAsync(rewrite.Compilation!.Program!, after, host);
            Require(result.Status == MacroRunStatus.Completed &&
                events.SequenceEqual(new[] { "PLAY:audio_play", "READY:x", "PLAY:second" }),
                "new compiled program uses renamed callback exactly twice");
        });
        await check("CMP-07 stable function rename walks nested calls literal defaults and args", async () =>
        {
            var events = new List<string>();
            var before = Register("audio_play", "audio_ready", events);
            var after = Register("audio_play", "speaker_ready", events);
            string source = "proc Test(x = true) {\n" +
                "  if audio_ready('conditional') { audio_play text(x) }\n" +
                "  log text(audio_ready('third'))\n" +
                "}\nrun Test(audio_ready('actual'))\n";
            var rewrite = ExternalCommandRenamer.Propose(source, before, after,
                "example.audio", "ready", CommandKind.Function);
            Require(rewrite.Success && rewrite.Replacements == 3, "function calls including defaults");
            Require(rewrite.Source!.Contains("speaker_ready('third')") &&
                rewrite.Source.Contains("speaker_ready('conditional')") &&
                rewrite.Source.Contains("Test(speaker_ready('actual'))"), "only function identifiers changed");
            var result = await new MacroRuntime().RunAsync(rewrite.Compilation!.Program!, after,
                new RecordingHost());
            Require(result.Status == MacroRunStatus.Completed &&
                events.SequenceEqual(new[] { "READY:actual", "READY:conditional", "PLAY:true", "READY:third" }),
                "execution trace through argument, procedure, predicate");
        });
        await check("CMP-07 stable ID missing or incompatible version signature capabilities blocks proposal", () =>
        {
            var events = new List<string>();
            var before = Register("audio_play", "audio_ready", events);
            var absent = new CommandRegistry();
            string source = "audio_play 'hi'\n";
            Reject(ExternalCommandRenamer.Propose(source, before, absent,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-ID-MISSING");
            Reject(ExternalCommandRenamer.Propose(source, before,
                Register("speaker_play", "audio_ready", events, "2.0"),
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-CONTRACT-CHANGED");
            var changedCapability = new CommandRegistry();
            changedCapability.Register(new CommandDescriptor("example.audio", "1.0", "play",
                "speaker_play", CommandKind.Action, 1, 1, "audio",
                (args, token) => Task.FromResult(MacroValue.Unit)));
            Reject(ExternalCommandRenamer.Propose(source, before, changedCapability,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-CONTRACT-CHANGED");
            Require(events.Count == 0, "no callbacks on rejected proposal");
            return Task.CompletedTask;
        });
        await check("CMP-07 binding collision or invalid old source never publishes partial rename", () =>
        {
            var events = new List<string>();
            var before = Register("audio_play", "audio_ready", events);
            var after = Register("Echo", "audio_ready", events);
            Reject(ExternalCommandRenamer.Propose(
                "proc Echo() { return }\naudio_play 'good'\n", before, after,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-RECOMPILE-FAILED");
            Reject(ExternalCommandRenamer.Propose(
                "audio_play 'good'\nunknown_action 'bad'\n", before, after,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-SOURCE-INVALID");
            Reject(ExternalCommandRenamer.Propose("log 'audio_play'\n", before, after,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-NO-REFERENCES");
            Reject(ExternalCommandRenamer.Propose("audio_play 'x'\n", before, before,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-UNCHANGED");
            Require(events.Count == 0, "failed proposals cannot perform effects");
            return Task.CompletedTask;
        });
        await check("CMP-07 source name equality does not substitute for stable provider ID", () =>
        {
            var events = new List<string>();
            var before = Register("audio_play", "audio_ready", events);
            var after = new CommandRegistry();
            after.Register(new CommandDescriptor("different.provider", "1.0", "play",
                "speaker_play", CommandKind.Action, 1, 1, "",
                (args, token) => Task.FromResult(MacroValue.Unit)));
            Reject(ExternalCommandRenamer.Propose("audio_play 'hi'\n", before, after,
                "example.audio", "play", CommandKind.Action), "MM2-E-REFACTOR-ID-MISSING");
            return Task.CompletedTask;
        });
    }

    private static CommandRegistry Register(string actionName, string functionName,
        List<string> events, string version = "1.0")
    {
        var registry = new CommandRegistry();
        registry.RegisterProvider(new[] {
            new CommandDescriptor("example.audio", version, "play", actionName,
                CommandKind.Action, 1, 1, "", (args, token) => {
                    events.Add("PLAY:" + args[0].AsString());
                    return Task.FromResult(MacroValue.Unit);
                }, argumentTypes: new[] { MacroValueKind.String }),
            new CommandDescriptor("example.audio", version, "ready", functionName,
                CommandKind.Function, 1, 1, "", (args, token) => {
                    events.Add("READY:" + args[0].AsString());
                    return Task.FromResult(MacroValue.From(true));
                }, argumentTypes: new[] { MacroValueKind.String },
                resultKind: MacroValueKind.Bool, hasEffects: false)
        });
        return registry;
    }
    private static void Reject(ExternalCommandRenameResult outcome, string code)
        => Require(!outcome.Success && outcome.Source == null && outcome.Compilation == null &&
            outcome.Replacements == 0 && outcome.RejectionCode == code, "fail closed: " + code);
    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
