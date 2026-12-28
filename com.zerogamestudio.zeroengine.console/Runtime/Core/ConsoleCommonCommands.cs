using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace ZeroEngine.Console
{
    public static class ConsoleCommonCommands
    {
        public static IDisposable Register(ConsoleSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            const string module = "ze.console";
            return session.Registry.Register(module, new[]
            {
                new ConsoleBinding(new ConsoleCommand("ze.console.help", "ze-help", module,
                    "List available commands or filter their names and descriptions (支持中文描述搜索).",
                    new[] { new ConsoleParameter("filter", typeof(string), optional: true, defaultValue: "") },
                    environments: ConsoleEnvironment.All, examples: new[] { "ze-help", "ze-help session" },
                    effect: ConsoleCommandEffect.ReadOnly),
                    (context, args, token) =>
                    {
                        string filter = args.Get<string>(0) ?? string.Empty;
                        var commands = session.GetCommands(context.Caller).Where(command =>
                            command.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            command.Description.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            command.Aliases.Any(alias => alias.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
                        foreach (var command in commands)
                        {
                            string parameters = string.Join(" ", command.Parameters.Select(parameter =>
                                (parameter.IsOptional ? "[" : "<") + parameter.Name + (parameter.IsVariadic ? "..." : "") +
                                (parameter.IsOptional ? "]" : ">")));
                            context.Write(command.Name + (parameters.Length == 0 ? "" : " " + parameters) + " — " + command.Description);
                        }
                        return Task.FromResult(ConsoleResult.Success(commands.Length + " commands", commands));
                    }),
                new ConsoleBinding(new ConsoleCommand("ze.console.clear", "ze-clear", module,
                    "Clear the bounded session output (清空控制台输出).", environments: ConsoleEnvironment.All,
                    effect: ConsoleCommandEffect.MutatesSession),
                    (context, args, token) => { session.ClearOutput(); return Task.FromResult(ConsoleResult.Success()); }),
                new ConsoleBinding(new ConsoleCommand("ze.console.session", "ze-session", module,
                    "Read this console session's environment and installed command modules (查看当前会话环境与模块).",
                    environments: ConsoleEnvironment.All,
                    effect: ConsoleCommandEffect.ReadOnly),
                    (context, args, token) =>
                    {
                        string[] modules = session.GetCommands(context.Caller).Select(command => command.Module).Distinct(StringComparer.Ordinal)
                            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        context.Write("environment=" + context.Caller.Environment + "; caller=" + context.Caller.Identity);
                        context.Write("modules=" + string.Join(", ", modules));
                        return Task.FromResult(ConsoleResult.Success(data: modules));
                    }),
                new ConsoleBinding(new ConsoleCommand("ze.console.snapshot", "ze-snapshot", module,
                    "Capture a unified read-only runtime state snapshot from all registered providers (获取运行态结构化状态快照).",
                    new[] { new ConsoleParameter("section", typeof(string), "Optional snapshot section name.", optional: true, defaultValue: "") },
                    environments: ConsoleEnvironment.All,
                    examples: new[] { "ze-snapshot", "ze-snapshot gameplay" },
                    effect: ConsoleCommandEffect.ReadOnly),
                    (context, args, token) =>
                    {
                        string section = (args.Get<string>(0) ?? string.Empty).Trim();
                        if (!string.IsNullOrEmpty(section))
                        {
                            if (!session.Snapshots.TryCaptureSection(section, context.Caller, out object sectionData, out string error))
                                return Task.FromResult(ConsoleResult.Failure("unknown-snapshot-section", error));
                            return Task.FromResult(ConsoleResult.Success("snapshot[" + section + "]", sectionData));
                        }

                        var captured = session.Snapshots.CaptureAll(context.Caller, out var errors);
                        var payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["_meta"] = new Dictionary<string, object>
                            {
                                ["environment"] = context.Caller.Environment.ToString(),
                                ["caller"] = context.Caller.Identity,
                                ["sections"] = session.Snapshots.GetSections(),
                                ["errorCount"] = errors.Count
                            }
                        };
                        foreach (var pair in captured) payload[pair.Key] = pair.Value;
                        if (errors.Count > 0) payload["_errors"] = errors;

                        string summary = captured.Count == 0
                            ? "snapshot: 0 sections registered"
                            : "snapshot(" + captured.Count + "): " + string.Join(", ", captured.Keys);
                        if (errors.Count > 0)
                            context.Write("snapshot errors: " + string.Join("; ", errors.Select(e => e.Key + "=" + e.Value)), ConsoleOutputLevel.Warning);
                        return Task.FromResult(ConsoleResult.Success(summary, payload));
                    },
                    (context, token) => Task.FromResult<IReadOnlyList<ConsoleCompletionItem>>(session.Snapshots.GetSectionCompletions()))
            });
        }
    }
}
