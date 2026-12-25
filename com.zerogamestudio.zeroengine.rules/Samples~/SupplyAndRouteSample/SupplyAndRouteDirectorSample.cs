using System;
using System.Collections.Generic;
using ZeroEngine.Director;

namespace ZeroEngine.Director.Samples
{
    /// <summary>
    /// Fictional non-POB Supply Shop & Optional Route arbitration sample proving ZeroEngine.Director.Core
    /// operates cleanly with zero game-specific or Unity dependencies.
    /// </summary>
    public sealed class SupplyShopHintProposer : IDirectorProposer
    {
        public string ProposerId => "sample.supply.shop-hint";

        public void CollectProposals(
            DirectorRunSnapshot snapshot,
            DirectorOpportunity opportunity,
            DirectorStateReadOnlyView state,
            DirectorProfile profile,
            IList<DirectorProposal> output)
        {
            if (!string.Equals(opportunity.Channel, "supply", StringComparison.Ordinal))
                return;

            int emptyDrops = snapshot.Facts != null && snapshot.Facts.TryGetValue("consecutive_empty_supply", out int v) ? v : 0;
            if (emptyDrops < 2) return;

            output.Add(new DirectorProposal
            {
                ProposalId = $"{ProposerId}:{opportunity.BuildStableKey()}",
                ProposerId = ProposerId,
                Domain = opportunity.Domain,
                Channel = "supply",
                ReasonGroup = "low_resources",
                ActionKind = DirectorActionKind.OptionalSupplyHint,
                Priority = 80,
                NeedScore = 3,
                EvidenceScore = 2,
                DuplicateRiskScore = 0,
                CostScore = 1,
                RequestedWeightBasisPoints = 10000,
                TargetKey = "healing_supply",
                Summary = $"Supply drought ({emptyDrops} rooms): hint optional ungenerated shop supply category."
            });
        }
    }

    public sealed class OptionalRouteHintProposer : IDirectorProposer
    {
        public string ProposerId => "sample.route.optional-door";

        public void CollectProposals(
            DirectorRunSnapshot snapshot,
            DirectorOpportunity opportunity,
            DirectorStateReadOnlyView state,
            DirectorProfile profile,
            IList<DirectorProposal> output)
        {
            if (!string.Equals(opportunity.Channel, "route", StringComparison.Ordinal))
                return;

            int misses = snapshot.Facts != null && snapshot.Facts.TryGetValue("missed_optional_camp", out int v) ? v : 0;
            if (misses < 2) return;

            output.Add(new DirectorProposal
            {
                ProposalId = $"{ProposerId}:{opportunity.BuildStableKey()}",
                ProposerId = ProposerId,
                Domain = opportunity.Domain,
                Channel = "route",
                ReasonGroup = "low_resources",
                ActionKind = DirectorActionKind.OptionalRouteHint,
                Priority = 90,
                NeedScore = 3,
                EvidenceScore = 2,
                DuplicateRiskScore = 0,
                CostScore = 0,
                RequestedWeightBasisPoints = 10000,
                TargetKey = "camp_room",
                Summary = $"Optional camp missed {misses} times: express preference among reserved optional doors."
            });
        }
    }
}
