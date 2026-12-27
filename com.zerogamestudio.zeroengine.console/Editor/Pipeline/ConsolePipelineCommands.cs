using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Unity.Pipeline.Commands;
using UnityEditor;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.Editor
{
    /// <summary>
    /// Optional Unity Pipeline CLI bridge exposing the active ConsoleHost to external CLI tools and AI agents
    /// without script compilation or domain reloads.
    /// </summary>
    internal static class ConsolePipelineCommands
    {
        private const string Group = "ze.console";
        private const double MinTimeoutSeconds = 0.1d;
        private const double MaxTimeoutSeconds = 300d;

        [CliGroupCommand(Group, "Inspect PlayMode and active ConsoleHost readiness without mutating state.",
            Tags = new[] { "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Status(CommandContext cmd)
        {
            var hosts = ConsoleHost.GetActiveHosts();
            ConsoleHost.TryGetActive(out var host);
            var session = host != null ? host.Session : null;
            int commandCount = session != null ? session.GetCommands(host.CreateCaller()).Length : 0;
            int outputCount = session != null ? session.GetOutput().Length : 0;

            cmd.Result.Write(new
            {
                isPlaying = EditorApplication.isPlaying,
                hasActiveHost = host != null,
                hostCount = hosts.Length,
                hostName = host != null ? host.name : string.Empty,
                startupMode = host != null ? host.StartupMode.ToString() : string.Empty,
                initialized = session != null,
                isRunning = session != null && session.IsRunning,
                commandCount,
                outputCount
            });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "List commands registered on the active ConsoleHost.",
            Tags = new[] { "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
        internal static ExitCode List(CommandContext cmd,
            [CliArg("filter", "Case-insensitive substring filter over command name, alias, or description.")] string filter = "",
            [CliArg("module", "Exact module ID filter.")] string module = "",
            [CliArg("initialize", "Initialize an OnDemand ConsoleHost when no session exists yet (default true).")] bool initialize = true)
        {
            if (!ConsoleHost.TryGetActive(out var host))
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code = "no-active-host",
                    message = "No active ConsoleHost is present. Enter Play Mode or enable a ConsoleHost first.",
                    count = 0,
                    commands = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            if (initialize && host.Session == null)
            {
                host.Initialize();
            }

            if (host.Session == null)
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    code = "host-disabled",
                    message = "The active ConsoleHost has no initialized session.",
                    count = 0,
                    commands = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            string normalizedFilter = filter ?? string.Empty;
            string normalizedModule = module ?? string.Empty;
            var commands = host.Session.GetCommands(host.CreateCaller())
                .Where(c => string.IsNullOrEmpty(normalizedModule)
                    || string.Equals(c.Module, normalizedModule, StringComparison.OrdinalIgnoreCase))
                .Where(c => string.IsNullOrEmpty(normalizedFilter)
                    || c.Name.IndexOf(normalizedFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || c.Description.IndexOf(normalizedFilter, StringComparison.OrdinalIgnoreCase) >= 0
                    || c.Aliases.Any(a => a.IndexOf(normalizedFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    module = c.Module,
                    signature = c.Signature,
                    description = c.Description,
                    aliases = c.Aliases.ToArray(),
                    examples = c.Examples.ToArray()
                })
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

        [CliGroupCommand(Group, "Execute a ZE Console command line on the active ConsoleHost and return structured status, message, formatted data, and emitted output.",
            Tags = new[] { "zeroengine/console" }, Effect = CommandEffect.Unspecified)]
        internal static async Task<ExitCode> Exec(CommandContext cmd,
            [CliArg("line", "Command line to execute (same syntax as NativeConsole input).", Required = true)] string line,
            [CliArg("timeout", "Execution timeout in seconds (0.1 to 300, default 30).")] double timeout = 30d,
            [CliArg("require-play-mode", "Fail closed if Unity Editor is not currently in Play Mode (default false).")] bool requirePlayMode = false)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                cmd.Log.Error("A non-empty command line is required.");
                return ExitCode.InvalidUsage;
            }

            if (double.IsNaN(timeout) || double.IsInfinity(timeout) || timeout < MinTimeoutSeconds || timeout > MaxTimeoutSeconds)
            {
                cmd.Log.Error($"timeout must be between {MinTimeoutSeconds} and {MaxTimeoutSeconds} seconds.");
                return ExitCode.InvalidUsage;
            }

            if (requirePlayMode && !EditorApplication.isPlaying)
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    status = "Failed",
                    code = "play-mode-required",
                    message = "Unity Editor is not in Play Mode.",
                    formattedData = string.Empty,
                    outputs = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            if (!ConsoleHost.TryGetActive(out var host))
            {
                cmd.Result.Write(new
                {
                    succeeded = false,
                    status = "Failed",
                    code = "no-active-host",
                    message = "No active ConsoleHost is present. Enter Play Mode or enable a ConsoleHost first.",
                    formattedData = string.Empty,
                    outputs = Array.Empty<object>()
                });
                return ExitCode.Failed;
            }

            if (host.Session == null)
            {
                host.Initialize();
            }

            var session = host.Session;
            bool hasPriorSnapshot = session != null;
            long priorRevision = 0;
            long priorClearRevision = 0;
            if (hasPriorSnapshot)
            {
                var priorSnapshot = session.GetOutputSnapshot();
                priorRevision = priorSnapshot.Revision;
                priorClearRevision = priorSnapshot.ClearRevision;
            }

            var result = await host.ExecuteAsync(line, cmd.CancellationToken, TimeSpan.FromSeconds(timeout));

            var emittedOutputs = new List<object>();
            var postSession = host.Session;
            if (postSession != null)
            {
                var snapshot = postSession.GetOutputSnapshot();
                int startIndex;
                if (!hasPriorSnapshot || snapshot.ClearRevision != priorClearRevision)
                {
                    startIndex = 0;
                }
                else
                {
                    long delta = Math.Max(0L, snapshot.Revision - priorRevision);
                    int retainedNew = (int)Math.Min(delta, snapshot.Entries.Count);
                    startIndex = snapshot.Entries.Count - retainedNew;
                }
                for (int i = startIndex; i < snapshot.Entries.Count; i++)
                {
                    var entry = snapshot.Entries[i];
                    emittedOutputs.Add(new
                    {
                        invocationId = entry.InvocationId,
                        level = entry.Level.ToString(),
                        message = entry.Message
                    });
                }
            }

            string formattedData = FormatResultData(result.Data, postSession?.ResultFormatter);
            cmd.Result.Write(new
            {
                succeeded = result.IsSuccess,
                status = result.Status.ToString(),
                code = result.Code,
                message = result.Message,
                formattedData,
                position = result.Position,
                outputs = emittedOutputs
            });

            return result.IsSuccess ? ExitCode.Success : ExitCode.Failed;
        }

        [CliGroupCommand(Group, "Read recent output lines from the active ConsoleHost session.",
            Tags = new[] { "zeroengine/console" }, Effect = CommandEffect.ReadOnly)]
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

        [CliGroupCommand(Group, "Clear output history on the active ConsoleHost session.",
            Tags = new[] { "zeroengine/console" }, Effect = CommandEffect.Idempotent)]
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
