using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    public enum RoomClearAction { None=0, TransitionDoor=1, PlannedDoors=2, FinishChallenge=3 }
    public sealed class RoomMetadata
    {
        public RoomId Id { get; }
        public RoomTagSet Tags { get; }
        public string AssetGuid { get; }
        public string DisplayName { get; }
        public string NameKey {get;}
        public string PreviewKey { get; }
        public string PresentationKey { get; }
        public bool KeepInPool { get; }
        public RoomClearAction ClearAction { get; }

        public RoomMetadata(RoomId id, IEnumerable<RoomTagId> tags, string assetGuid, string displayName,
            string previewKey = "", string presentationKey = "", bool keepInPool = false,RoomClearAction clearAction=RoomClearAction.None,string nameKey="")
        {
            if (!id.IsValid) throw new ArgumentException("Room identity is required.", nameof(id));
            Id = id;
            Tags = new RoomTagSet(tags);
            AssetGuid = StableIdentity.Normalize(assetGuid);
            DisplayName = displayName ?? string.Empty;
            PreviewKey = previewKey ?? string.Empty;
            PresentationKey = presentationKey ?? string.Empty;
            KeepInPool = keepInPool;
            NameKey=nameKey??string.Empty;
            if(!Enum.IsDefined(typeof(RoomClearAction),clearAction))throw new ArgumentException("Unknown room completion action.");
            ClearAction=clearAction;
        }
    }

    public sealed class RoomCatalogSnapshot
    {
        private readonly Dictionary<RoomId, RoomMetadata> roomsById;
        private readonly HashSet<RoomTagId> declaredTags;
        public IReadOnlyList<RoomMetadata> Rooms { get; }
        public IReadOnlyList<RoomTagId> DeclaredTags { get; }
        public string GameplayContentHash { get; }
        public string ResourceBindingHash { get; }

        public RoomCatalogSnapshot(IEnumerable<RoomMetadata> rooms, IEnumerable<RoomTagId> tagDefinitions)
        {
            RoomMetadata[] entries = (rooms ?? throw new ArgumentNullException(nameof(rooms))).ToArray();
            RoomTagId[] tags = (tagDefinitions ?? throw new ArgumentNullException(nameof(tagDefinitions))).ToArray();
            if (entries.Any(value => value == null) || entries.GroupBy(value => value.Id).Any(group => group.Count() != 1))
                throw new ArgumentException("Room identities must be unique and non-null.", nameof(rooms));
            if (entries.GroupBy(value => value.AssetGuid, StringComparer.Ordinal).Any(group => group.Count() != 1))
                throw new ArgumentException("One physical room asset cannot be registered under multiple identities.", nameof(rooms));
            if (tags.Any(value => !value.IsValid) || tags.Distinct().Count() != tags.Length)
                throw new ArgumentException("Tag definitions must have unique resolved identities.", nameof(tagDefinitions));
            declaredTags = new HashSet<RoomTagId>(tags);
            if (entries.Any(value => value.Tags.Ids.Any(tag => !declaredTags.Contains(tag))))
                throw new ArgumentException("A room refers to an undeclared tag.", nameof(rooms));
            roomsById = entries.ToDictionary(value => value.Id);
            Rooms = Array.AsReadOnly(entries.OrderBy(value => value.Id).ToArray());
            DeclaredTags = Array.AsReadOnly(tags.OrderBy(value => value).ToArray());
            GameplayContentHash = Fingerprint("pob.rooms.classification/v1", false);
            ResourceBindingHash = Fingerprint("pob.rooms.bindings/v1", true);
        }

        public RoomMetadata GetRequired(RoomId id) => roomsById.TryGetValue(id, out RoomMetadata value)
            ? value : throw new KeyNotFoundException("Unregistered room identity: " + id);

        public bool Contains(RoomId id) => roomsById.ContainsKey(id);

        public IReadOnlyList<RoomMetadata> Select(RoomTagQuery query, IEnumerable<RoomId> include = null,
            IEnumerable<RoomId> exclude = null)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            foreach (RoomTagId tag in query.All.Concat(query.Any).Concat(query.None))
                if (!declaredTags.Contains(tag)) throw new ArgumentException("Unregistered tag in room selector: " + tag);
            var included = new HashSet<RoomId>(include ?? Array.Empty<RoomId>());
            var excluded = new HashSet<RoomId>(exclude ?? Array.Empty<RoomId>());
            foreach (RoomId id in included.Concat(excluded)) GetRequired(id);
            return Array.AsReadOnly(Rooms.Where(value => (included.Count == 0 || included.Contains(value.Id)) &&
                !excluded.Contains(value.Id) && query.Matches(value.Tags)).ToArray());
        }

        private string Fingerprint(string domain, bool resourceBindings)
        {
            using var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
            {
                writer.Write(domain);
                writer.Write(Rooms.Count);
                foreach (RoomMetadata room in Rooms)
                {
                    writer.Write(room.Id.Value);
                    if (resourceBindings) writer.Write(room.AssetGuid);
                    else
                    {
                        writer.Write((int)room.ClearAction);
                        writer.Write(room.Tags.Ids.Count);
                        foreach (RoomTagId tag in room.Tags.Ids) writer.Write(tag.Value);
                    }
                }
            }
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(bytes.ToArray()).Select(value => value.ToString("x2")));
        }
    }
}
