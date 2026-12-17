using TMPro;
using UnityEngine;

namespace ZeroEngine.Localization.Tmp
{
    /// <summary>
    /// Deactivates live-scene TMP_SubMeshUI instances on application shutdown before
    /// native font teardown can invalidate parent materials read by TMP OnDisable.
    /// </summary>
    public static class TmpSubMeshShutdownGuard
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void RegisterShutdownCleanup()
        {
            Application.quitting -= OnApplicationQuitting;
            Application.quitting += OnApplicationQuitting;
        }

        private static void OnApplicationQuitting()
        {
            DisableLiveSubMeshes();
        }

        public static int DisableLiveSubMeshes()
        {
            int disabledCount = 0;
            foreach (var subMesh in Resources.FindObjectsOfTypeAll<TMP_SubMeshUI>())
            {
                if (subMesh != null && subMesh.gameObject.scene.IsValid() && subMesh.gameObject.activeSelf)
                {
                    subMesh.gameObject.SetActive(false);
                    disabledCount++;
                }
            }

            return disabledCount;
        }
    }
}
