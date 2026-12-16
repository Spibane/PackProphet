using PackProphet.Data;
using PackProphet.Engine;
using PackProphet.State;

namespace PackProphet.Tests;

public class PromoScopeTests
{
    [Fact]
    public void AnEverythingTarget_ExcludesPromoSets_SoItStaysFinishable()
    {
        // Promo cards come from events. Folding them into "everything" would make the whole
        // estimate permanently unfinishable and bury the sets you can actually work on.
        var ix = Snapshot.Index();
        var everything = new CompositeTarget(
            ix.OpenableSets.Select(s => (ICompletionTarget)RarityLadderTarget.UpTo(s, 3, Snapshot.Index(), 1))
              .ToArray());

        var ranker = new PackRanker(ix, Snapshot.Odds());

        Assert.DoesNotContain(ranker.Rank(everything, new Collection()), s => s.Set.StartsWith("PROMO"));

        // Anything still unreachable is a real set awaiting pull rates, never a promo.
        var unreachable = ranker.Unreachable(everything, new Collection());
        Assert.All(unreachable, d => Assert.DoesNotContain("PROMO", d.SuppliedBy[0].Set));
        Assert.All(unreachable, d => Assert.False(Snapshot.Rates().Covers(d.SuppliedBy[0].Set)));

        // And the estimate stays finite despite them: one unpriceable card must not turn the
        // whole projection into "never" and hide the cost of everything else.
        Assert.True(double.IsFinite(ranker.BestCasePacksToFinish(everything, new Collection())));
    }

    [Fact]
    public void PromoCardsRemainTrackable_JustNotRankable()
    {
        // Excluded from pack ranking, still present for collection tracking — you own them.
        var ix = Snapshot.Index();
        Assert.NotEmpty(ix.BySet["PROMO-A"]);
        Assert.NotEmpty(ix.BySet["PROMO-B"]);

        var promo = ix.BySet["PROMO-A"][0];
        var owned = new Collection().With(promo.OwnershipKey, 1);
        Assert.Equal(1, owned.Of(promo));
    }

    [Fact]
    public void APromoSetWantsOneOfEveryCard_WhateverTheDefaultSays()
    {
        var ix = Snapshot.Index();
        var targets = TargetSettings.Default with { DefaultPlan = new() { [0] = 2 } };
        var promoA = ix.BySet["PROMO-A"].Where(c => c.IsPackObtainable).DistinctBy(c => c.OwnershipKey).ToArray();

        var target = new RarityLadderTarget("PROMO-A", targets.PlanFor("PROMO-A"));
        Assert.All(promoA, c => Assert.Equal(1, target.Required(ix, c)));
        Assert.Equal(promoA.Length, target.Progress(ix, new Collection()).Wanted);

        // An ordinary set still follows the default, and a promo set's own plan still wins.
        Assert.Equal(2, targets.PlanFor("A1").Copies(0));
        var own = targets with { PlanBySet = new() { ["PROMO-A"] = new() { [0] = 1 } } };
        Assert.False(own.PlanFor("PROMO-A").Wants(1));
    }

    [Fact]
    public void IsPromoSet_RecognisesBothPromoSets_AndNothingElse()
    {
        Assert.True(CardIndex.IsPromoSet("PROMO-A"));
        Assert.True(CardIndex.IsPromoSet("PROMO-B"));
        foreach (var set in Snapshot.Index().OpenableSets)
            Assert.False(CardIndex.IsPromoSet(set));
    }
}
