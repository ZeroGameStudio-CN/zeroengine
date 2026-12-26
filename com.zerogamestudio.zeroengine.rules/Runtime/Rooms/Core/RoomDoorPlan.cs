using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ZeroEngine.Rooms
{
    public enum ConditionalDoorChange { None = 0, Replace = 1, Append = 2 }

    public sealed class RoomDoorPlan
    {
        public RoomPlacement Placement { get; }
        public string RewardKey { get; }
        public string PresentationKey { get; }
        public string ConditionPolicyKey { get; }
        public string EntryFeeKey { get; }
        public ConditionalDoorChange ConditionalChange { get; }
        public bool IsRandomChoice { get; }

        public RoomDoorPlan(RoomPlacement placement, string rewardKey = "", string presentationKey = "",
            string conditionPolicyKey = "", string entryFeeKey = "", ConditionalDoorChange conditionalChange = ConditionalDoorChange.None,
            bool isRandomChoice = false)
        {
            Placement = placement ?? throw new ArgumentNullException(nameof(placement));
            if (!Enum.IsDefined(typeof(ConditionalDoorChange), conditionalChange) ||
                placement.Optional != (conditionalChange != ConditionalDoorChange.None) ||
                placement.Optional != !string.IsNullOrWhiteSpace(conditionPolicyKey))
                throw new ArgumentException("Only a conditional reserved opportunity may replace/append a door.");
            if (conditionalChange != ConditionalDoorChange.Append && !string.IsNullOrEmpty(entryFeeKey))
                throw new ArgumentException("Only appended entrances have an entry fee.");
            RewardKey = rewardKey ?? throw new ArgumentNullException(nameof(rewardKey));
            PresentationKey = presentationKey ?? throw new ArgumentNullException(nameof(presentationKey));
            ConditionPolicyKey = conditionPolicyKey ?? throw new ArgumentNullException(nameof(conditionPolicyKey));
            EntryFeeKey = entryFeeKey ?? throw new ArgumentNullException(nameof(entryFeeKey));
            ConditionalChange = conditionalChange; IsRandomChoice = isRandomChoice;
        }
    }

    public sealed class RoomPlanCycle
    {
        private readonly IReadOnlyList<RoomDoorPlan>[] doorsByStep;
        public int Index { get; }
        public int Length { get; }
        public int FirstStep { get; }
        public int LastStep { get; }
        public IReadOnlyList<RoomDoorPlan> Doors { get; }
        public IReadOnlyDictionary<string, string> VariantDecisions { get; }
        public string Fingerprint { get; }

        public RoomPlanCycle(int index, int length, IEnumerable<RoomDoorPlan> doors,
            IReadOnlyDictionary<string, string> variantDecisions = null)
        {
            if (index < 0 || length < 1) throw new ArgumentOutOfRangeException(nameof(index));
            Index = index; Length = length; FirstStep = checked(index * length + 1); LastStep = checked(FirstStep + length - 1);
            var rows = (doors ?? throw new ArgumentNullException(nameof(doors))).ToArray();
            if (rows.Any(row => row == null || row.Placement.GlobalStep < FirstStep || row.Placement.GlobalStep > LastStep) ||
                rows.Select(row => row.Placement.OpportunityId).Distinct(StringComparer.Ordinal).Count() != rows.Length)
                throw new ArgumentException("A cycle has duplicate opportunities or out-of-cycle coordinates.");
            Doors = Array.AsReadOnly(rows.OrderBy(row => row.Placement.GlobalStep).ThenBy(row => row.Placement.Optional)
                .ThenBy(row => row.Placement.DoorIndex).ThenBy(row => row.Placement.OpportunityId, StringComparer.Ordinal).ToArray());
            var orderedSteps = Doors.ToLookup(row => row.Placement.GlobalStep);
            doorsByStep = new IReadOnlyList<RoomDoorPlan>[length];
            foreach (int step in Enumerable.Range(FirstStep, length))
            {
                var options = orderedSteps[step].ToArray();
                var baseline = options.Where(row => !row.Placement.Optional).ToArray();
                if (baseline.Length == 0 || options.Select(row => row.Placement.StageId).Distinct().Count() != 1 ||
                    baseline.Where((row, position) => row.Placement.DoorIndex != position).Any() ||
                    baseline.Any(row => row.Placement.SingleDoor) && baseline.Length != 1)
                    throw new ArgumentException("Every step requires one stage and a complete contiguous base-door layout.");
                foreach (var conditional in options.Where(row => row.Placement.Optional))
                {
                    int target = conditional.Placement.DoorIndex;
                    if (baseline.Length < 2 || baseline.Any(row => row.Placement.SingleDoor) || target >= baseline.Length ||
                        conditional.ConditionalChange == ConditionalDoorChange.Replace && (!baseline[target].IsRandomChoice || baseline[target].Placement.IsSpecial) ||
                        conditional.ConditionalChange == ConditionalDoorChange.Append && !baseline.Any(row => row.IsRandomChoice))
                        throw new ArgumentException("Conditional exits cannot alter a key single exit or an authored fixed target.");
                }
                if (options.Where(row => row.Placement.Optional && row.ConditionalChange == ConditionalDoorChange.Replace)
                    .GroupBy(row => row.Placement.DoorIndex).Any(group => group.Count() != 1))
                    throw new ArgumentException("Two conditional replacements target the same base door.");
                doorsByStep[step - FirstStep] = Array.AsReadOnly(options);
            }
            var choices = (variantDecisions ?? new Dictionary<string, string>()).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            if (choices.Any(pair => !ValidIdentity(pair.Key) || pair.Value == null || pair.Value.Length > 0 && !ValidIdentity(pair.Value)))
                throw new ArgumentException("Invalid recorded variant identity.");
            VariantDecisions = new ReadOnlyDictionary<string, string>(choices);
            Fingerprint = Hash();
        }

        public IReadOnlyList<RoomDoorPlan> GetDoors(int globalStep)
        {
            if (globalStep < FirstStep || globalStep > LastStep) throw new ArgumentOutOfRangeException(nameof(globalStep));
            return doorsByStep[globalStep - FirstStep];
        }

        private string Hash()
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                writer.Write("pob.room-plan-cycle/v1"); writer.Write(Index); writer.Write(Length); writer.Write(Doors.Count);
                foreach (var door in Doors)
                {
                    var p = door.Placement;
                    writer.Write(p.OpportunityId); writer.Write(p.RuleId.Value); writer.Write(p.GroupId?.Value ?? "");
                    writer.Write(p.Optional); writer.Write(p.GlobalStep); writer.Write(p.DoorIndex); writer.Write(p.StageId.Value);
                    writer.Write(p.RoomId.Value); writer.Write(p.SingleDoor); writer.Write(door.RewardKey); writer.Write(door.PresentationKey);
                    writer.Write(door.ConditionPolicyKey); writer.Write(door.EntryFeeKey); writer.Write((int)door.ConditionalChange); writer.Write(door.IsRandomChoice);
                }
                writer.Write(VariantDecisions.Count);
                foreach (var pair in VariantDecisions.OrderBy(pair => pair.Key, StringComparer.Ordinal)) { writer.Write(pair.Key); writer.Write(pair.Value); }
            }
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(stream.ToArray()).Select(value => value.ToString("x2")));
        }

        private static bool ValidIdentity(string value) => Guid.TryParseExact(value, "N", out Guid id) && id != Guid.Empty;
    }
}
