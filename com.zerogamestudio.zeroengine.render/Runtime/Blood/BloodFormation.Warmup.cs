using UnityEngine;

namespace ZeroEngine.Render
{
    public sealed partial class BloodFormation
    {
        private int warmStage;
        private Sprite warmSprite;
        private Pose warmPose;
        private BodyVisualSample[] warmPoints;
        private SurfaceCache warmCache;
        private Arrival warmArrival;
        public bool IsWarm => warmStage == 6;

        /// <summary>
        /// Call once per loading tick until true. The placeholder has no asset, player or equipment
        /// dependency. No visible object survives a step. Do not call from a render callback.
        /// </summary>
        public bool AdvanceWarmup()
        {
            CheckAlive();
            if (IsWarm) return true;
            try
            {
                switch (warmStage)
                {
                    case 0:
                        // Real sprite bounds exercise the same projection and surface path as gameplay.
                        var texture = Texture2D.whiteTexture;
                        warmSprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height),
                            Vector2.one * .5f, 8, 0, SpriteMeshType.FullRect);
                        warmSprite.hideFlags = HideFlags.HideAndDontSave;
                        warmPose = new Pose
                        {
                            sprite = warmSprite, color = Color.white, scale = Vector3.one,
                            rotation = Quaternion.identity, size = warmSprite.bounds.size, renderMask = 1
                        };
                        warmPoints = new BodyVisualSample[16];
                        var extent = warmSprite.bounds.size;
                        for (int i = 0; i < warmPoints.Length; i++)
                        {
                            warmPoints[i] = new BodyVisualSample
                            {
                                point = new Vector3(((i % 4 + .5f) / 4 - .5f) * extent.x, ((i / 4 + .5f) / 4 - .5f) * extent.y),
                                size = new Vector3(extent.x / 4, extent.y / 4, 1), color = Color.white,
                                height = (i / 4) / 4f, phase = i * .17f
                            };
                        }

                        break;
                    case 1:
                        if (idleLimit > idle.Count) idle.Push(NewBatch());
                        break;
                    case 2:
                        warmCache = CreateCache();
                        var profile = new Profile { directionalFlow = 1, contactReveal = .91f, incomingEmphasis = .63f, streamCohesion = .64f };
                        warmArrival = Gather(warmPose, warmPoints, 0, 0, Vector3.zero, profile,
                            warmCache, Outline.Measure(warmPoints), profile.gatherSeconds);
                        warmArrival.Suspend();
                        break;
                    case 3:
                        warmArrival.Draw(warmPose, warmPoints, .05f, .01f);
                        warmArrival.Draw(warmPose, warmPoints, .4f, .12f);
                        warmArrival.Suspend();
                        break;
                    case 4:
                        warmArrival.Draw(warmPose, warmPoints, .7f, .22f);
                        warmArrival.Suspend();
                        // Prepare a second batch because one release can overlap the next arrival.
                        using (var tail = Disperse(warmPose, warmPoints, 42, 0, Vector3.zero))
                            tail.Draw(.05f);
                        break;
                    case 5:
                        ClearWarmup();
                        break;
                }
                warmStage++;
                return IsWarm;
            }
            catch
            {
                ClearWarmup();
                warmStage = 0;
                throw;
            }
        }

        private void ClearWarmup()
        {
            warmArrival?.Dispose();
            warmCache?.Dispose();
            warmArrival = null;
            warmCache = null;
            warmPose = null;
            warmPoints = null;
            ForgetNearestLookup(warmSprite);
            DestroyOwned(warmSprite);
            warmSprite = null;
        }
    }
}
