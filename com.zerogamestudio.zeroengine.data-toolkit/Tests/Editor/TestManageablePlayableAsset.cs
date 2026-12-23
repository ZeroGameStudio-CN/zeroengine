using UnityEngine;
using UnityEngine.Playables;

namespace ZGS.DataToolkit.Editor.Tests
{
    [ManageableData]
    public sealed class TestManageablePlayableAsset : PlayableAsset
    {
        public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
        {
            return Playable.Null;
        }
    }
}
