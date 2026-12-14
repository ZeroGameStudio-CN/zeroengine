using System;
using Unity.Pipeline.Commands;

namespace ZeroEngine.Inspector
{
    internal static class InspectorReviewCommands
    {
        [CliGroupCommand("ze.inspector", "Show prerequisites without exposing assets, keys or values.", Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Status(CommandContext cmd)
        {
            cmd.Result.Write(new
            {
                availability = InspectorAvailability.Read(),
                inspectorEnabled = InspectorWorkbench.Enabled,
                editorIdle = !UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode &&
                    !UnityEditor.EditorApplication.isCompiling && !UnityEditor.EditorApplication.isUpdating,
                hasRegisteredFields = InspectorReview.HasRegisteredFields,
                pending = InspectorReview.HasPendingProposal,
                review = "local-human-only", allowsWrites = false, draftEffect = "one-in-memory-proposal"
            });
            return ExitCode.Success;
        }

        [CliGroupCommand("ze.inspector", "Find explicitly registered fields. Check ze.inspector status first. All matches are returned.",
            Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Resolve(CommandContext cmd,
            [CliArg("key", "Exact alias or caption", Required = true)] string key)
        {
            try
            {
                var targets = InspectorReview.Resolve(key);
                cmd.Result.Write(new { count = targets.Length, targets });
                return ExitCode.Success;
            }
            catch (ArgumentException ex) { cmd.Log.Error(ex.Message); return ExitCode.InvalidUsage; }
            catch (InvalidOperationException ex) { cmd.Log.Error(ex.Message); return ExitCode.Failed; }
        }

        [CliGroupCommand("ze.inspector", "Stage one scalar proposal in memory for local review. Does not save a file.",
            Effect = CommandEffect.Additive)]
        internal static ExitCode Draft(CommandContext cmd,
            [CliArg("fingerprint", "Target fingerprint from resolve", Required = true)] string fingerprint,
            [CliArg("expected", "Exact current scalar from resolve", Required = true)] string expected,
            [CliArg("value", "New value in invariant notation", Required = true)] string value)
        {
            try
            {
                cmd.Result.Write(InspectorReview.Draft(fingerprint, expected, value));
                return ExitCode.Success;
            }
            catch (ArgumentException ex) { cmd.Log.Error(ex.Message); return ExitCode.InvalidUsage; }
            catch (InvalidOperationException ex) { cmd.Log.Error(ex.Message); return ExitCode.Failed; }
        }
    }
}
