using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace ZeroEngine.PlayerRouting.Editor
{
    /// <summary>
    /// Build-time hard gate blocking misconfigured, conflicting, secret-leaking,
    /// or unsupported-platform Player Services configurations before player compilation.
    /// </summary>
    public sealed class PlayerServicesBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => -100;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report == null)
                return;

            var snapshot = PlayerServicesValidator.CaptureProjectSnapshot(
                buildTarget: report.summary.platform,
                expectedDescriptor: null,
                allowUnsupportedPlatformOverride: false);

            // Projects that do not use ZeroEngine Player Services stay unaffected.
            if (!snapshot.HasAnyPlayerServicesConfig)
                return;

            var validation = PlayerServicesValidator.ValidateSnapshot(snapshot);
            if (validation.HasErrors)
                throw new BuildFailedException(validation.FormatSummary());
        }
    }
}
