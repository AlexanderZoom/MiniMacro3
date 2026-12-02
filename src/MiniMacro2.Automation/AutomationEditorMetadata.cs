using System;
using System.Collections.Generic;
using MiniMacro2.Core.Hosting;

namespace MiniMacro2.Automation
{
    internal static class AutomationEditorMetadata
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
                case "key": return M("key keyName", "key \"F1\"", "key \"F1\"\n");
                case "click": return M("click x, y", "click 100, 200", "click 100, 200\n");
                case "rule": return M("rule(ruleName)", "rule(\"RuleName\")", "log text(rule(\"RuleName\"))\n");
                case "ocr": return M("ocr(areaName)", "ocr(\"AreaName\")", "log ocr(\"AreaName\")\n");
                case "keydown": return M("keydown keyName", "keydown \"Ctrl\"", "keydown \"Ctrl\"\nkeyup \"Ctrl\"\n");
                case "keyup": return M("keyup keyName", "keyup \"Ctrl\"", "keyup \"Ctrl\"\n");
                case "type": return M("type text", "type \"hello\"", "type \"hello\"\n");
                case "move": return M("move x, y", "move 100, 200", "move 100, 200\n");
                case "scroll": return M("scroll delta", "scroll -120", "scroll -120\n");
                case "pixel": return M("pixel(x, y)", "pixel(100, 200)", "log pixel(100, 200)\n");
                case "window_active": return M("window_active(title)", "window_active(\"Editor\")", "log text(window_active(\"Editor\"))\n");
                case "sr_execute": return M("sr_execute ruleName, commandName", "sr_execute \"RuleName\", \"CommandName\"", "sr_execute \"RuleName\", \"CommandName\"\n");
                case "sr_result": return M("sr_result(ruleName, boxName, commandName)", "sr_result(\"RuleName\", \"BoxName\", \"CommandName\")", "local result = sr_result(\"RuleName\", \"BoxName\", \"CommandName\")\nlog result\n");
                case "keystate": return M("keystate(keyName)", "keystate(\"F1\")", "log text(keystate(\"F1\"))\n");
                case "mousestate": return M("mousestate(button)", "mousestate(\"left\")", "log text(mousestate(\"left\"))\n");
                case "moverel": return M("moverel dx, dy", "moverel 10, -5", "moverel 10, -5\n");
                case "doubleclick": return M("doubleclick [button]", "doubleclick \"left\"", "doubleclick \"left\"\n");
                case "clickat": return M("clickat x, y[, button]", "clickat 100, 200, \"left\"", "clickat 100, 200, \"left\"\n");
                case "clipboard": return M("clipboard()", "clipboard()", "log clipboard()\n");
                case "screenwidth": return M("screenwidth()", "screenwidth()", "log text(screenwidth())\n");
                case "screenheight": return M("screenheight()", "screenheight()", "log text(screenheight())\n");
                case "window_exists": return M("window_exists(title)", "window_exists(\"Editor\")", "log text(window_exists(\"Editor\"))\n");
                case "window_activate": return M("window_activate title", "window_activate \"Editor\"", "window_activate \"Editor\"\n");
                case "window_title": return M("window_title()", "window_title()", "log window_title()\n");
                default: throw new InvalidOperationException("Bundled Automation command is missing editor metadata: " + name);
            }
        }

        private static CommandEditorMetadata M(string syntax, string insert, string example)
            => new CommandEditorMetadata(syntax, insert, example);
    }
}
