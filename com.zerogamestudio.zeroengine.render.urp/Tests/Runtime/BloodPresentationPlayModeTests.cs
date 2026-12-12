using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.Render.Urp;

namespace ZeroEngine.Render.Tests
{
    public sealed class BloodPresentationPlayModeTests
    {
        [UnityTest]
        public IEnumerator PooledRoomDeactivateReactivate_ClearsActiveDecalsWithoutExitEvent()
        {
            var room = new GameObject("ZE_PlayModePooledRoom");
            var floor = new GameObject("ZE_PlayModePooledFloor");
            floor.transform.SetParent(room.transform, false);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.AddComponent<BoxCollider2D>().size = new Vector2(20f, 1f);
            Physics2D.SyncTransforms();

            using var context = new BloodVisualContext(BloodVisualResourcesLoader.Load())
            {
                ResidueParent = room.transform,
                TerrainMask = ~0,
            };
            try
            {
                context.SetArtDirection(BloodArtDirection.KatanaCrisp);
                context.OnDeathBurst(new Vector3(0f, 0.5f, 0f), Vector2.right, new Vector2(0.0625f, 0.0625f), 99u);
                yield return null;
                Assert.That(context.ActiveFloorPuddles, Is.GreaterThanOrEqualTo(1));

                room.SetActive(false);
                yield return null;
                room.SetActive(true);
                yield return null;

                Assert.That(context.ActiveFloorPuddles, Is.Zero, "Deactivating and reactivating a pooled room must never resurrect old splatters.");
            }
            finally
            {
                Object.Destroy(room);
            }
        }
    }
}
