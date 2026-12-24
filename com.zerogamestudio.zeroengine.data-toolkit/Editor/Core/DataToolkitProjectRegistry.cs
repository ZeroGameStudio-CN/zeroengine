using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZGS.DataToolkit.Editor
{
    public static class DataToolkitProjectRegistry
    {
        private static readonly Dictionary<string, Func<DataToolkitProjectProfile>> profileFactories =
            new Dictionary<string, Func<DataToolkitProjectProfile>>(StringComparer.Ordinal);

        private static Func<DataToolkitProjectProfile> defaultProfileFactory;

        internal static event Action DefaultProfileRegistered;
        internal static event Action ProfilesChanged;

        public static void Register(string projectId, Func<DataToolkitProjectProfile> profileFactory)
        {
            if (string.IsNullOrWhiteSpace(projectId))
            {
                throw new ArgumentException("Project id is required.", nameof(projectId));
            }

            profileFactories[projectId.Trim()] = profileFactory ?? throw new ArgumentNullException(nameof(profileFactory));
            ProfilesChanged?.Invoke();
        }

        public static void RegisterDefault(Func<DataToolkitProjectProfile> profileFactory)
        {
            defaultProfileFactory = profileFactory ?? throw new ArgumentNullException(nameof(profileFactory));
            var profile = TryCreateProfile(defaultProfileFactory);
            if (profile != null)
            {
                profileFactories[profile.Settings.ProjectId] = defaultProfileFactory;
            }

            DefaultProfileRegistered?.Invoke();
            ProfilesChanged?.Invoke();
        }

        public static DataToolkitProjectProfile CreateDefaultProfile()
        {
            if (defaultProfileFactory != null)
            {
                var profile = TryCreateProfile(defaultProfileFactory);
                if (profile != null)
                {
                    return profile;
                }
            }

            return CreateGenericProfile();
        }

        internal static bool TryCreateDefaultProfileForNavigation(out DataToolkitProjectProfile profile)
        {
            if (defaultProfileFactory != null)
            {
                profile = TryCreateProfile(defaultProfileFactory);
                // If an explicit project default factory failed, do not silently widen SearchRoots to all of Assets.
                return profile != null;
            }

            profile = CreateGenericProfile();
            return true;
        }

        internal static Func<DataToolkitProjectProfile> SnapshotDefaultProfileFactoryForTests()
        {
            return defaultProfileFactory;
        }

        internal static void RestoreDefaultProfileFactoryForTests(Func<DataToolkitProjectProfile> factory)
        {
            defaultProfileFactory = factory;
        }

        public static bool TryCreateProfile(string projectId, out DataToolkitProjectProfile profile)
        {
            profile = null;
            if (string.IsNullOrWhiteSpace(projectId))
            {
                return false;
            }

            return profileFactories.TryGetValue(projectId.Trim(), out var factory) &&
                   (profile = TryCreateProfile(factory)) != null;
        }

        internal static void UnregisterForTests(string projectId)
        {
            if (string.IsNullOrWhiteSpace(projectId))
                return;
            profileFactories.Remove(projectId.Trim());
        }

        private static DataToolkitProjectProfile TryCreateProfile(Func<DataToolkitProjectProfile> profileFactory)
        {
            try
            {
                return profileFactory?.Invoke();
            }
            catch (Exception exception)
            {
                DataToolkitGuiUtility.RethrowIfExitGui(exception);
                Debug.LogException(exception);
                return null;
            }
        }

        private static DataToolkitProjectProfile CreateGenericProfile()
        {
            return new DataToolkitProjectProfile(new DataToolkitProjectSettings(
                projectId: "ZGS",
                windowTitle: "Data Manager",
                menuPath: "Tools/Data Manager",
                editorPrefsPrefix: "ZGS_DataToolkit",
                searchRoots: new[] { "Assets" },
                excludedPaths: Array.Empty<string>()));
        }
    }
}
