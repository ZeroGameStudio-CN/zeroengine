using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;
using ZeroEngine.Inventory;

namespace POB.Extraction
{
    [Flags]
    public enum ExtractionItemInstanceFlags
    {
        None = 0,
        CanDrop = 1 << 0,
        CanSell = 1 << 1,
        DropOnDeath = 1 << 2,
        PolicyInitialized = 1 << 3,
        RaidBound = 1 << 4,
        DestroyOnSettlement = 1 << 5
    }

    [Serializable]
    [MovedFrom(true, sourceAssembly: "POB.Runtime")]
    public class ExtractionItemInstance
    {
        public string InstanceId;
        public string DefinitionId;
        public int Quantity;
        public string SourceKind;
        public string SourceId;
        public int CurrentDurability;
        public int EnhancementLevel;
        public int ForgeTier;
        // Empty with ForgeTier > 0 denotes a legacy item whose effects still need resolving.
        public List<string> ForgeIds = new();
        public List<string> AffixIds = new();
        public ExtractionItemInstanceFlags Flags = DefaultLegacyFlags;

        // The item's registry ID is also the envelope ID. An empty tuple is the legacy/no-payload case.
        [SerializeField] private string inventoryPayloadType;
        [SerializeField] private int inventoryPayloadVersion;
        [SerializeField] private string inventoryPayloadJson;

        public bool HasInventoryState => inventoryPayloadVersion != 0 ||
            !string.IsNullOrEmpty(inventoryPayloadType) || !string.IsNullOrEmpty(inventoryPayloadJson);

        internal bool IsInventoryStateValid => !HasInventoryState ||
            Quantity == 1 && !string.IsNullOrWhiteSpace(InstanceId) && inventoryPayloadVersion > 0 &&
            !string.IsNullOrWhiteSpace(inventoryPayloadType) && !string.IsNullOrWhiteSpace(inventoryPayloadJson);

        public InventoryInstanceData CaptureInventoryState()
        {
            if (!HasInventoryState) return null;
            if (!IsInventoryStateValid) throw new InvalidDataException("Invalid inventory state on item " + InstanceId);
            return new InventoryInstanceData(InstanceId, inventoryPayloadType, inventoryPayloadVersion, inventoryPayloadJson);
        }

        public bool TrySetInventoryState(InventoryInstanceData state)
        {
            if (Quantity != 1 || state == null || !state.IsValid || state.InstanceId != InstanceId) return false;
            inventoryPayloadType = state.PayloadType;
            inventoryPayloadVersion = state.PayloadVersion;
            inventoryPayloadJson = state.PayloadJson;
            return true;
        }

        public const ExtractionItemInstanceFlags DefaultLegacyFlags =
            ExtractionItemInstanceFlags.CanDrop
            | ExtractionItemInstanceFlags.CanSell
            | ExtractionItemInstanceFlags.DropOnDeath
            | ExtractionItemInstanceFlags.PolicyInitialized;

        public ExtractionItemInstance(string instanceId, string definitionId, int quantity)
            : this(instanceId, definitionId, quantity, null, null)
        {
        }

        public ExtractionItemInstance(
            string instanceId,
            string definitionId,
            int quantity,
            string sourceKind,
            string sourceId)
        {
            InstanceId = instanceId;
            DefinitionId = definitionId;
            Quantity = quantity;
            SourceKind = sourceKind;
            SourceId = sourceId;
        }

        internal ExtractionItemInstance(ExtractionItemInstance source)
            : this(
                source.InstanceId,
                source.DefinitionId,
                source.Quantity,
                source.SourceKind,
                source.SourceId)
        {
            CurrentDurability = source.CurrentDurability;
            inventoryPayloadType = source.inventoryPayloadType;
            inventoryPayloadVersion = source.inventoryPayloadVersion;
            inventoryPayloadJson = source.inventoryPayloadJson;
            EnhancementLevel = source.EnhancementLevel;
            ForgeTier = source.ForgeTier;
            ForgeIds = source.ForgeIds != null ? new List<string>(source.ForgeIds) : new List<string>();
            Flags = source.Flags;
            AffixIds = source.AffixIds != null
                ? new List<string>(source.AffixIds)
                : new List<string>();
            EnsureInitialized();
        }

        public bool HasFlag(ExtractionItemInstanceFlags flag)
        {
            return (Flags & flag) == flag;
        }

        internal void EnsureInitialized()
        {
            AffixIds ??= new List<string>();
            ForgeIds ??= new List<string>();
            if (!HasFlag(ExtractionItemInstanceFlags.PolicyInitialized))
                Flags |= DefaultLegacyFlags;
        }
    }
}
