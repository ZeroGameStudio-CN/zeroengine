using System;

// Minimal compile-only stubs so pure-C# PortableTests can exercise Unity DLC
// ContentPackDefinition / ContentPackCatalog / ContentAvailabilityService
// without touching any file inside com.zerogamestudio.zeroengine.game-modes.
namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class SerializeFieldAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class CreateAssetMenuAttribute : Attribute
    {
        public string menuName { get; set; }
        public string fileName { get; set; }
    }

    public abstract class ScriptableObject
    {
        public static T CreateInstance<T>() where T : ScriptableObject, new() => new T();
    }
}
