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
                new ConsoleBinding(ConsoleCommand.Create("ze.console.help", "ze-help", module,
                    "List available commands or filter their names and descriptions (支持中文描述搜索).",
                    ConsoleCommandEffect.ReadOnly,
                    new[] { new ConsoleParameter("filter", typeof(string), optional: true, defaultValue: "") },
                    environments: ConsoleEnvironment.All, examples: new[] { "ze-help", "ze-help session" }),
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
                new ConsoleBinding(ConsoleCommand.Create("ze.console.clear", "ze-clear", module,
                    "Clear the bounded session output (清空控制台输出).",
                    ConsoleCommandEffect.MutatesSession,
                    environments: ConsoleEnvironment.All),
                    (context, args, token) => { session.ClearOutput(); return Task.FromResult(ConsoleResult.Success()); }),
                new ConsoleBinding(ConsoleCommand.Create("ze.console.session", "ze-session", module,
                    "Read this console session's environment and installed command modules (查看当前会话环境与模块).",
                    ConsoleCommandEffect.ReadOnly,
                    environments: ConsoleEnvironment.All),
                    (context, args, token) =>
                    {
                        string[] modules = session.GetCommands(context.Caller).Select(command => command.Module).Distinct(StringComparer.Ordinal)
                            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        context.Write("environment=" + context.Caller.Environment + "; caller=" + context.Caller.Identity);
                        context.Write("modules=" + string.Join(", ", modules));
                        return Task.FromResult(ConsoleResult.Success(data: modules));
                    }),
                new ConsoleBinding(ConsoleCommand.Create("ze.console.snapshot", "ze-snapshot", module,
                    "Capture a unified read-only runtime state snapshot from all registered providers (获取运行态结构化状态快照).",
                    ConsoleCommandEffect.ReadOnly,
                    new[] { new ConsoleParameter("section", typeof(string), "Optional snapshot section name.", optional: true, defaultValue: "") },
                    environments: ConsoleEnvironment.All,
                    examples: new[] { "ze-snapshot", "ze-snapshot gameplay" }),
                    (context, args, token) =>
                    {
                        string section = (args.Get<string>(0) ?? string.Empty).Trim();
                        if (!string.IsNullOrEmpty(section))
                        {
                            var single = session.Snapshots.CaptureSection(section, context.Caller);
                            if (single.Status == ConsoleSnapshotSectionStatus.NotFound)
                                return Task.FromResult(ConsoleResult.Failure("unknown-snapshot-section", single.Error));
                            if (single.Status == ConsoleSnapshotSectionStatus.AccessDenied)
                                return Task.FromResult(ConsoleResult.Failure("snapshot-access-denied", single.Error));
                            if (single.Status == ConsoleSnapshotSectionStatus.Failed)
                                return Task.FromResult(ConsoleResult.Failure("snapshot-provider-failed", single.Error));
                            if (single.Data == null)
                                context.Write("snapshot[" + single.Section + "]: (null)");
                            return Task.FromResult(ConsoleResult.Success(data: single.Data));
                        }

                        var batch = session.Snapshots.CaptureAllDetailed(context.Caller);
                        var payload = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["_meta"] = new Dictionary<string, object>
                            {
                                ["environment"] = context.Caller.Environment.ToString(),
                                ["caller"] = context.Caller.Identity,
                                ["sections"] = batch.Sections,
                                ["capturedCount"] = batch.CapturedCount,
                                ["errorCount"] = batch.ErrorCount,
                                ["partial"] = batch.Partial
                            }
                        };
                        foreach (var pair in batch.Data) payload[pair.Key] = pair.Value;
                        if (batch.ErrorCount > 0) payload["_errors"] = batch.Errors;

                        if (batch.ErrorCount > 0)
                            context.Write("snapshot errors: " + string.Join("; ", batch.Errors.Select(e => e.Key + "=" + e.Value)), ConsoleOutputLevel.Warning);

                        if (batch.ErrorCount > 0 && batch.CapturedCount == 0)
                            return Task.FromResult(ConsoleResult.Failure("snapshot-capture-failed",
                                "All snapshot sections failed (" + batch.ErrorCount + "): " + string.Join(", ", batch.Errors.Keys)));

                        string summary = batch.Sections.Length == 0
                            ? "snapshot: 0 sections registered"
                            : batch.Partial
                                ? "snapshot(partial " + batch.CapturedCount + "/" + batch.Sections.Length + "): " + string.Join(", ", batch.Data.Keys)
                                : "snapshot(" + batch.CapturedCount + "): " + string.Join(", ", batch.Data.Keys);
                        return Task.FromResult(ConsoleResult.Success(summary, payload));
                    },
                    (context, token) => Task.FromResult(session.Snapshots.GetSectionCompletions(context.Caller)))
            });
        }
    }
}
