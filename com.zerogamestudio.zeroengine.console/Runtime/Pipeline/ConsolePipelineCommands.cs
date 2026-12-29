using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Unity.Pipeline.Commands;
using UnityEngine;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.Pipeline
{
    /// <summary>
    /// Optional Unity Pipeline CLI bridge exposing the active ConsoleHost to external CLI tools and AI agents
    /// in both Unity Editor and Development Player builds without script compilation or domain reloads.
    /// </summary>
    internal static class ConsolePipelineCommands
    {
        private const string Group = "ze.console";
        private const double MinTimeoutSeconds = 0.1d;
        private const double MaxTimeoutSeconds = 300d;

        [CliGroupCommand(Group, "Inspect PlayMode and active ConsoleHost readiness without mutating state.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Status(CommandContext cmd)
        {
            var hosts = ConsoleHost.GetActiveHosts();
            ConsoleHost.TryGetActive(out var host);
            var session = host != null ? host.Session : null;
            int commandCount = session != null ? session.GetCommands(host.CreateCaller()).Length : 0;
            int outputCount = session != null ? session.GetOutput().Length : 0;
            string[] snapshotSections = session != null ? session.Snapshots.GetSections(host.CreateCaller()) : Array.Empty<string>();

            cmd.Result.Write(new
            {
                isPlaying = Application.isPlaying,
                isEditor = Application.isEditor,
                isDebugBuild = Debug.isDebugBuild,
                hasActiveHost = host != null,
                hostCount = hosts.Length,
                hostName = host != null ? host.name : string.Empty,
                startupMode = host != null ? host.StartupMode.ToString() : string.Empty,
                initialized = session != null,
                isRunning = session != null && session.IsRunning,
                commandCount,
                outputCount,
                snapshotSections
            });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "List commands registered on the active ConsoleHost with structured parameter schemas.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode List(CommandContext cmd,
            [CliArg("filter", "Case-insensitive substring filter over command name, alias, or description.")] string filter = "",
            [CliArg("module", "Exact module ID filter.")] string module = "",
            [CliArg("read-only-only", "Return only commands explicitly marked ReadOnly (default false).")] bool readOnlyOnly = false,
            [CliArg("initialize", "Initialize an OnDemand ConsoleHost when no session exists yet (default true).")] bool initialize = true)
        {
            if (!TryResolveHost(initialize, out var host, out var code, out var message))
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code,
                    message,
                    count = 0,
                    commands = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            string normalizedFilter = filter ?? string.Empty;
            string normalizedModule = module ?? string.Empty;
            var commands = host.Session.GetCommands(host.CreateCaller())
                .Where(c => !readOnlyOnly || c.IsReadOnly)
                .Where(c => string.IsNullOrEmpty(normalizedModule)
                    || string.Equals(c.Module, normalizedModule, StringComparison.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrEmpty(normalizedFilter)
                    || ConsoleFuzzyMatcher.ScoreCommand(normalizedFilter, c.Name, c.Description) != ConsoleFuzzyMatcher.NoMatch
                    || c.Aliases.Any(a => ConsoleFuzzyMatcher.ScoreCommand(normalizedFilter, a, c.Description) != ConsoleFuzzyMatcher.NoMatch))
                .Select(BuildCommandSchema)
                .ToArray();

            cmd.Result.Write(new
            {
                succeeded = true,
                hostName = host.name,
                count = commands.Length,
                commands
            });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Request live command and argument completions plus parameter hints from the active ConsoleHost.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static async Task<ExitCode> Complete(CommandContext cmd,
            [CliArg("line", "Partial command line to complete (e.g. 'dev-world-tp-anchor ').", Required = true)] string line,
            [CliArg("caret", "Caret position within line (-1 defaults to end of line).")] int caret = -1,
            [CliArg("limit", "Maximum completion items to return (1 to 128, default 32).")] int limit = 32,
            [CliArg("initialize", "Initialize an OnDemand ConsoleHost when no session exists yet (default true).")] bool initialize = true)
        {
            if (limit < 1 || limit > 128)
            {
                cmd.Log.Error("limit must be between 1 and 128.");
                return ExitCode.InvalidUsage;
            }

            if (!TryResolveHost(initialize, out var host, out var code, out var message))
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code,
                    message,
                    count = 0,
                    items = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            string source = line ?? string.Empty;
            int effectiveCaret = caret < 0 || caret > source.Length ? source.Length : caret;
            var completions = await host.CompleteAsync(source, effectiveCaret, cmd.CancellationToken, limit);

            object hintPayload = null;
            if (completions.Hint != null)
            {
                hintPayload = new
                {
                    command = completions.Hint.Command?.Name ?? string.Empty,
                    signature = completions.Hint.Signature ?? string.Empty,
                    parameterIndex = completions.Hint.ParameterIndex,
                    parameterName = completions.Hint.Parameter?.Name ?? string.Empty,
                    detail = completions.Hint.Detail ?? string.Empty
                };
            }

            var items = completions.Items.Select(item => new
            {
                id = item.Id,
                value = item.Value,
                label = item.Label,
                description = item.Description
            }).ToArray();

            cmd.Result.Write(new
            {
                succeeded = true,
                line = source,
                caret = effectiveCaret,
                start = completions.Start,
                length = completions.Length,
                hint = hintPayload,
                count = items.Length,
                items
            });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Execute a ZE Console command line on the active ConsoleHost and return structured status, message, structured data, formatted data, and emitted output.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.Unspecified)]
        internal static async Task<ExitCode> Exec(CommandContext cmd,
            [CliArg("line", "Command line to execute (same syntax as NativeConsole input).", Required = true)] string line,
            [CliArg("timeout", "Execution timeout in seconds (0.1 to 300, default 30).")] double timeout = 30d,
            [CliArg("require-play-mode", "Fail closed if Application.isPlaying is false (default false).")] bool requirePlayMode = false,
            [CliArg("read-only-only", "Enforce at execution time that the resolved command binding is declared ReadOnly (default false).")] bool readOnlyOnly = false,
            [CliArg("strict-success", "Require Succeeded status instead of accepting completed legacy Unconfirmed/Started outcomes (default false).")] bool strictSuccess = false)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                cmd.Log.Error("A non-empty command line is required.");
                return ExitCode.InvalidUsage;
            }

            if (!IsValidTimeout(timeout))
            {
                cmd.Log.Error($"timeout must be between {MinTimeoutSeconds} and {MaxTimeoutSeconds} seconds.");
                return ExitCode.InvalidUsage;
            }

            if (requirePlayMode && !Application.isPlaying)
            {
                cmd.Result.Write(BuildExecFailure("play-mode-required", "Unity is not currently in Play Mode."));
                return ExitCode.Failed;
            }

            if (!TryResolveHost(initialize: true, out var host, out var code, out var message))
            {
                cmd.Result.Write(BuildExecFailure(code, message));
                return ExitCode.Failed;
            }

            var priorSnapshot = host.Session.GetOutputSnapshot();
            var result = readOnlyOnly
                ? await host.ExecuteReadOnlyAsync(line, cmd.CancellationToken, TimeSpan.FromSeconds(timeout))
                : await host.ExecuteAsync(line, cmd.CancellationToken, TimeSpan.FromSeconds(timeout));

            var postSession = host.Session;
            var emitted = postSession != null
                ? ConsoleBatch.SliceDeltaOutputs(priorSnapshot, postSession.GetOutputSnapshot())
                : Array.Empty<ConsoleOutput>();
            var projectedData = ConsoleDataProjection.ToSerializable(result.Data, out bool truncated);

            bool completedOk = strictSuccess ? result.IsSuccess : !result.IsFailure;
            cmd.Result.Write(new
            {
                succeeded = result.IsSuccess,
                completed = !result.IsFailure,
                failed = result.IsFailure,
                status = result.Status.ToString(),
                code = result.Code,
                message = result.Message,
                data = projectedData,
                truncated,
                formattedData = FormatResultData(result.Data, postSession?.ResultFormatter),
                position = result.Position,
                outputs = FormatOutputs(emitted)
            });

            return completedOk ? ExitCode.Success : ExitCode.Failed;
        }

        [CliGroupCommand(Group, "Execute a multi-line batch of ZE Console commands sequentially on the active ConsoleHost.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.Unspecified)]
        internal static async Task<ExitCode> Batch(CommandContext cmd,
            [CliArg("script", "Newline-separated ZE Console command lines (blank lines and // comments are ignored).", Required = true)] string script,
            [CliArg("stop-on-error", "Stop executing remaining steps after the first failure (default true).")] bool stopOnError = true,
            [CliArg("timeout", "Per-step execution timeout in seconds (0.1 to 300, default 30).")] double timeout = 30d,
            [CliArg("require-play-mode", "Fail closed if Application.isPlaying is false (default false).")] bool requirePlayMode = false,
            [CliArg("read-only-only", "Enforce at execution time that every resolved command binding is declared ReadOnly (default false).")] bool readOnlyOnly = false,
            [CliArg("strict-success", "Require Succeeded status for every step instead of accepting completed legacy Unconfirmed/Started outcomes (default false).")] bool strictSuccess = false)
        {
            var lines = ConsoleBatch.ParseScript(script);
            if (lines.Length == 0)
            {
                cmd.Log.Error("script must contain at least one non-empty command line.");
                return ExitCode.InvalidUsage;
            }

            if (!IsValidTimeout(timeout))
            {
                cmd.Log.Error($"timeout must be between {MinTimeoutSeconds} and {MaxTimeoutSeconds} seconds.");
                return ExitCode.InvalidUsage;
            }

            if (requirePlayMode && !Application.isPlaying)
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code = "play-mode-required",
                    message = "Unity is not currently in Play Mode.",
                    executedCount = 0,
                    totalCount = lines.Length,
                    steps = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            if (!TryResolveHost(initialize: true, out var host, out var code, out var message))
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code,
                    message,
                    executedCount = 0,
                    totalCount = lines.Length,
                    steps = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            var batchResult = readOnlyOnly
                ? await host.ExecuteBatchReadOnlyAsync(lines, stopOnError, cmd.CancellationToken, TimeSpan.FromSeconds(timeout), strictSuccess)
                : await host.ExecuteBatchAsync(lines, stopOnError, cmd.CancellationToken, TimeSpan.FromSeconds(timeout), strictSuccess);

            var formatter = host.Session?.ResultFormatter;
            var steps = batchResult.Steps.Select(step =>
            {
                var stepData = ConsoleDataProjection.ToSerializable(step.Result.Data, out bool stepTruncated);
                return new
                {
                    index = step.Index,
                    line = step.Line,
                    succeeded = step.Result.IsSuccess,
                    completed = !step.Result.IsFailure,
                    failed = step.Result.IsFailure,
                    status = step.Result.Status.ToString(),
                    code = step.Result.Code,
                    message = step.Result.Message,
                    data = stepData,
                    truncated = stepTruncated,
                    formattedData = FormatResultData(step.Result.Data, formatter),
                    position = step.Result.Position,
                    outputs = FormatOutputs(step.Outputs)
                };
            }).ToArray();

            cmd.Result.Write(new
            {
                succeeded = batchResult.Succeeded,
                executedCount = batchResult.ExecutedCount,
                totalCount = batchResult.TotalCount,
                steps
            });
            return batchResult.Succeeded ? ExitCode.Success : ExitCode.Failed;
        }

        [CliGroupCommand(Group, "Read recent output lines from the active ConsoleHost session.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Output(CommandContext cmd,
            [CliArg("limit", "Maximum trailing output entries to return (1 to 256, default 64).")] int limit = 64)
        {
            if (limit < 1 || limit > 256)
            {
                cmd.Log.Error("limit must be between 1 and 256.");
                return ExitCode.InvalidUsage;
            }

            if (!ConsoleHost.TryGetActive(out var host) || host.Session == null)
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code = "no-active-session",
                    message = "No initialized ConsoleHost session is available.",
                    revision = 0L,
                    count = 0,
                    entries = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            var snapshot = host.Session.GetOutputSnapshot();
            int start = Math.Max(0, snapshot.Entries.Count - limit);
            var entries = new List<object>(snapshot.Entries.Count - start);
            for (int i = start; i < snapshot.Entries.Count; i++)
            {
                var entry = snapshot.Entries[i];
                entries.Add(new
                {
                    invocationId = entry.InvocationId,
                    level = entry.Level.ToString(),
                    message = entry.Message
                });
            }

            cmd.Result.Write(new
            {
                succeeded = true,
                revision = snapshot.Revision,
                count = entries.Count,
                entries
            });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Capture the unified read-only runtime state snapshot from all registered providers (or a single section).",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Snapshot(CommandContext cmd,
            [CliArg("section", "Optional registered snapshot section name; omit to capture all sections.")] string section = "",
            [CliArg("initialize", "Initialize an OnDemand ConsoleHost when no session exists yet (default true).")] bool initialize = true)
        {
            if (!TryResolveHost(initialize, out var host, out var code, out var message))
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code,
                    message,
                    partial = false,
                    capturedCount = 0,
                    errorCount = 0,
                    truncated = false,
                    sections = Array.Empty<string>(),
                    data = (object)null,
                    errors = new Dictionary<string, string>()
                });
                return ExitCode.Failed;
            }

            var caller = host.CreateCaller();
            string trimmed = (section ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                var single = host.Session.Snapshots.CaptureSection(trimmed, caller);
                if (!single.IsFound)
                {
                    string errCode = single.Status == ConsoleSnapshotSectionStatus.AccessDenied
                        ? "snapshot-access-denied"
                        : single.Status == ConsoleSnapshotSectionStatus.Failed
                            ? "snapshot-provider-failed"
                            : "unknown-snapshot-section";
                    cmd.Result.Write(new
                    {
                        succeeded = false,
                        code = errCode,
                        message = single.Error,
                        partial = false,
                        capturedCount = 0,
                        errorCount = 1,
                        truncated = false,
                        sections = host.Session.Snapshots.GetSections(caller),
                        data = (object)null,
                        errors = new Dictionary<string, string> { [trimmed] = single.Error }
                    });
                    return ExitCode.Failed;
                }

                var projectedSingle = ConsoleDataProjection.ToSerializable(single.Data, out bool singleTruncated);
                cmd.Result.Write(new
                {
                    succeeded = true,
                    section = single.Section,
                    partial = false,
                    capturedCount = 1,
                    errorCount = 0,
                    truncated = singleTruncated,
                    sections = host.Session.Snapshots.GetSections(caller),
                    data = projectedSingle,
                    errors = new Dictionary<string, string>()
                });
                return ExitCode.Success;
            }

            var batch = host.Session.Snapshots.CaptureAllDetailed(caller);
            var projectedBatch = ConsoleDataProjection.ToSerializable(batch.Data, out bool batchTruncated);
            cmd.Result.Write(new
            {
                succeeded = batch.Succeeded,
                code = batch.Succeeded ? string.Empty : (batch.Partial ? "snapshot-partial-failure" : "snapshot-capture-failed"),
                partial = batch.Partial,
                capturedCount = batch.CapturedCount,
                errorCount = batch.ErrorCount,
                truncated = batchTruncated,
                sections = batch.Sections,
                data = projectedBatch,
                errors = batch.Errors
            });
            return batch.Succeeded ? ExitCode.Success : ExitCode.Failed;
        }

        [CliGroupCommand(Group, "Clear output history on the active ConsoleHost session.",
            Tags = new[] { "runtime", "zeroengine/console" }, Effect = CommandEffect.Idempotent)]
        internal static ExitCode Clear(CommandContext cmd)
        {
            if (!ConsoleHost.TryGetActive(out var host) || host.Session == null)
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code = "no-active-session",
                    message = "No initialized ConsoleHost session is available."
                });
                return ExitCode.Failed;
            }

            host.Session.ClearOutput();
            cmd.Result.Write(new { succeeded = true });
            return ExitCode.Success;
        }

        private static bool TryResolveHost(bool initialize, out ConsoleHost host, out string code, out string message)
        {
            if (!ConsoleHost.TryGetActive(out host))
            {
                code = "no-active-host";
                message = "No active ConsoleHost is present. Enter Play Mode or enable a ConsoleHost first.";
                return false;
            }

            if (initialize && host.Session == null)
            {
                host.Initialize();
            }

            if (host.Session == null)
            {
                code = "host-disabled";
                message = "The active ConsoleHost has no initialized session.";
                return false;
            }

            code = string.Empty;
            message = string.Empty;
            return true;
        }

        private static object BuildCommandSchema(ConsoleCommand command)
        {
            var parameters = new object[command.Parameters.Count];
            for (int i = 0; i < command.Parameters.Count; i++)
            {
                var param = command.Parameters[i];
                var effectiveType = Nullable.GetUnderlyingType(param.ValueType) ?? param.ValueType;
                string[] enumValues = effectiveType.IsEnum ? Enum.GetNames(effectiveType) : Array.Empty<string>();
                parameters[i] = new
                {
                    name = param.Name,
                    type = FormatTypeName(param.ValueType),
                    optional = param.IsOptional,
                    variadic = param.IsVariadic,
                    defaultValue = ConsoleDataProjection.ToSerializable(param.DefaultValue),
                    description = param.Description,
                    enumValues
                };
            }

            return new
            {
                id = command.Id,
                name = command.Name,
                module = command.Module,
                signature = command.Signature,
                description = command.Description,
                effect = command.Effect.ToString(),
                readOnly = command.IsReadOnly,
                environments = command.Environments.ToString(),
                capabilities = command.Capabilities.ToArray(),
                aliases = command.Aliases.ToArray(),
                examples = command.Examples.ToArray(),
                parameters
            };
        }

        private static object BuildExecFailure(string code, string message)
        {
            return new
            {
                succeeded = false,
                status = "Failed",
                code,
                message,
                data = (object)null,
                formattedData = string.Empty,
                position = (int?)null,
                outputs = Array.Empty<object>()
            };
        }

        private static object[] FormatOutputs(IReadOnlyList<ConsoleOutput> outputs)
        {
            if (outputs == null || outputs.Count == 0)
            {
                return Array.Empty<object>();
            }

            var formatted = new object[outputs.Count];
            for (int i = 0; i < outputs.Count; i++)
            {
                var entry = outputs[i];
                formatted[i] = new
                {
                    invocationId = entry.InvocationId,
                    level = entry.Level.ToString(),
                    message = entry.Message
                };
            }

            return formatted;
        }

        private static bool IsValidTimeout(double timeout)
            => !double.IsNaN(timeout) && !double.IsInfinity(timeout)
               && timeout >= MinTimeoutSeconds && timeout <= MaxTimeoutSeconds;

        private static string FormatTypeName(Type type)
        {
            if (type == null) return "object";
            var nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null) return FormatTypeName(nullable) + "?";
            if (type.IsArray) return FormatTypeName(type.GetElementType()) + "[]";
            if (type == typeof(string)) return "string";
            if (type == typeof(bool)) return "bool";
            if (type == typeof(int)) return "int";
            if (type == typeof(long)) return "long";
            if (type == typeof(float)) return "float";
            if (type == typeof(double)) return "double";
            return type.Name;
        }

        private static string FormatResultData(object data, IConsoleValueFormatter formatter)
        {
            if (data == null) return string.Empty;
            if (data is string text) return text;
            try
            {
                var effective = formatter ?? new UnityConsoleValueFormatter();
                return effective.Format(data) ?? string.Empty;
            }
            catch (Exception)
            {
                return data.GetType().Name;
            }
        }
    }
}
