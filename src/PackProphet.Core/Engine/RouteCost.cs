namespace PackProphet.Engine;

using PackProphet.Data;
using PackProphet.Domain;
using PackProphet.State;

public enum AcquisitionRoute { Pull, PackPoints, Trade, Share, WonderPick }

/// <summary>Why a route is unavailable for a card, so the UI can explain rather than omit.</summary>
public enum RouteBlock { None, NotSoldInPacks, NoPullRates, NotTradeable, NotShareable, NotInWonderPick, NoDustPrice, EventPacksOnly }

/// <param name="PacksEquivalent">
/// Cost in packs. Only Pull and PackPoints are expressed this way, since both are packs. Trade
/// and Wonder Pick are priced in their own currencies and are not converted, because the three
/// resource systems do not exchange.
/// </param>
public sealed record RouteOption(
    AcquisitionRoute Route,
    bool Available,
    RouteBlock Block = RouteBlock.None,
    double? PacksEquivalent = null,
    int? Dust = null,
    int? Stamina = null,
    int? Points = null,
    string? Note = null);

/// <param name="Cheapest">
/// The best route measured in packs-equivalent, or null when no packs-priced route exists.
/// Trade and Wonder Pick are excluded from this comparison.
/// </param>
public sealed record CardRoutes(
    PocketCard Card,
    IReadOnlyList<RouteOption> Options,
    RouteOption? Cheapest);

/// <summary>
/// Prices every way to obtain a card, and names the ones that do not exist.
///
/// Which routes are possible varies by rarity: 3-star and Crown are neither tradeable nor
/// available from Wonder Pick, so for them packs and pack points are the only options. The
/// routing rules are enforced here rather than by each caller.
/// </summary>
public sealed class RouteCost
{
    private readonly CardIndex _index;
    private readonly PackOdds _odds;
    private readonly IReadOnlyDictionary<string, Rarity> _rarities;

    /// <summary>
    /// Sets with a point economy, materialised once. OpenableSets walks every pack key and
    /// splits each one, and For() runs per card per row of several tables, so recomputing it
    /// there would put a full scan of the pack list inside the render loop.
    /// </summary>
    private readonly HashSet<string> _setsWithPoints;

    // Spare is the trade queue's definition, so the two never disagree about what can be offered.
    private readonly TradeQueue _trades;
    private readonly Func<TargetSettings>? _targets;
    private readonly Func<FoilPolicy?>? _foils;
    private readonly RarityPlan _onePerRung;

    /// <param name="targets">
    /// The user's plan, read on each call since it changes. Null counts one copy of every rung as
    /// wanted, so anything beyond the first is spare.
    /// </param>
    /// <param name="foils">The foil setting, read on each call for the same reason.</param>
    public RouteCost(
        CardIndex index, PackOdds odds, IReadOnlyDictionary<string, Rarity> rarities,
        Func<TargetSettings>? targets = null, Func<FoilPolicy?>? foils = null)
    {
        _index = index;
        _odds = odds;
        _rarities = rarities;
        _trades = new TradeQueue(index, odds, rarities);
        _targets = targets;
        _foils = foils;
        _onePerRung = RarityPlan.Uniform(index.Ladder.Everything);
        _setsWithPoints = index.OpenableSets.Where(CardIndex.EarnsPackPoints).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public CardRoutes For(PocketCard card, Collection owned)
    {
        var options = new List<RouteOption>
        {
            Pull(card),
            Points(card),
            Trade(card, owned),
            Share(card),
            Wonder(card)
        };

        // Only packs-priced routes are comparable. Trade and Wonder Pick are separate currencies
        // with no exchange rate.
        var cheapest = options
            .Where(o => o is { Available: true, PacksEquivalent: not null })
            .OrderBy(o => o.PacksEquivalent)
            .FirstOrDefault();

        return new CardRoutes(card, options, cheapest);
    }

    private RouteOption Pull(PocketCard card)
    {
        if (!card.IsPackObtainable)
            return new(AcquisitionRoute.Pull, false, RouteBlock.NotSoldInPacks,
                Note: "Not sold in packs — promos come from events.");

        // Sold in a pack, but not one hourglasses open. Said apart from "no pull rates", which
        // would read as a price still to come.
        if (CardIndex.IsSpecialSet(card.Set))
            return new(AcquisitionRoute.Pull, false, RouteBlock.EventPacksOnly,
                Note: "Only from Special Packs, which events hand out rather than hourglasses open.");

        var rate = _odds.BestRatesByCard().GetValueOrDefault(card.Key);
        if (rate <= 0)
            return new(AcquisitionRoute.Pull, false, RouteBlock.NoPullRates,
                Note: "No published pull rates for this set yet, so packs cannot be priced.");

        return new(AcquisitionRoute.Pull, true, PacksEquivalent: 1.0 / rate,
            Note: "Expected packs of the best pack for this card.");
    }

    private RouteOption Points(PocketCard card)
    {
        if (!_rarities.TryGetValue(card.Rarity, out var rarity) || rarity.Points <= 0)
            return new(AcquisitionRoute.PackPoints, false, RouteBlock.None,
                Note: "No pack-point price.");

        // Points are earned by opening this set's packs and can be spent nowhere else, so a set
        // with no openable packs has no point economy. The card carries a point price — every
        // rarity does — but for a promo there is no pack to earn the points in and no shop to
        // spend them at.
        if (CardIndex.IsSpecialSet(card.Set))
            return new(AcquisitionRoute.PackPoints, false, RouteBlock.EventPacksOnly,
                Note: "Special Packs earn no pack points, so there are none to spend on it.");

        if (!_setsWithPoints.Contains(card.Set))
            return new(AcquisitionRoute.PackPoints, false, RouteBlock.NotSoldInPacks,
                Note: $"Points are earned and spent within one set, and {card.Set} has no " +
                      "packs to earn them in.");

        // Points accrue per set and are spendable only within that set, so the packs you
        // must open are packs OF THIS CARD'S SET — they cannot be earned elsewhere.
        var packs = (double)rarity.Points / GameRules.PackPointsPerPack;
        return new(AcquisitionRoute.PackPoints, true,
            PacksEquivalent: packs,
            Points: rarity.Points,
            Note: $"{rarity.Points} points \u2014 {packs:N0} packs of {card.Set} at " +
                  $"{GameRules.PackPointsPerPack}/pack. Points accrue while you open, so this " +
                  "is what you give up from a shared per-set budget, not extra packs.");
    }

    private RouteOption Trade(PocketCard card, Collection owned)
    {
        if (!GameRules.CanBeTraded(card))
            return new(AcquisitionRoute.Trade, false, RouteBlock.NotTradeable,
                Note: card.IsPromo
                    ? "Promos cannot be traded."
                    : $"{card.Rarity} cannot be traded at all.");

        if (!_rarities.TryGetValue(card.Rarity, out var rarity) || rarity.TradePrice is null)
            return new(AcquisitionRoute.Trade, false, RouteBlock.NoDustPrice);

        // Trading needs a same-rarity card to offer as well as the dust, so report which gate is
        // blocking rather than collapsing both to one number.
        //
        // Counted per RARITY and then adjusted, rather than per card. This scanned the whole index
        // -- every printing in the game -- and allocated a DistinctBy set, once per card it was
        // asked about. Recommending a board prices every outstanding demand, so a fresh profile
        // ran that scan 2,373 times over 3,700 cards and the wishlist blocked the browser's one
        // thread for five seconds.
        //
        // The sum does not actually depend on the card. It is "spares I hold at this rarity",
        // whose only per-card part is that the card cannot be offered against itself -- so the
        // rarity's total is computed once and this card's own contribution taken back off it.
        var (planFor, foils) = Plan();
        // Taken back off through the printing the total counted, not the one asked about: their
        // set plans can differ, and subtracting the other's share would be off by the difference.
        var counted = _index.ByOwnershipKey.TryGetValue(card.OwnershipKey, out var printings)
            ? printings.FirstOrDefault(c => c.Rarity == card.Rarity) ?? card
            : card;
        var spares = SparesOfRarity(card.Rarity, owned) - _trades.SpareCopies(counted, owned, planFor, foils);

        var note = spares > 0
            ? $"{spares} spare {card.Rarity} to offer."
            : $"No spare {card.Rarity} to offer — trades must be same-rarity.";

        return new(AcquisitionRoute.Trade, spares > 0,
            Dust: rarity.TradePrice,
            Stamina: GameRules.TradeStaminaPerTrade,
            Note: note);
    }

    private (Func<string, RarityPlan> PlanFor, FoilPolicy? Foils) Plan()
    {
        var targets = _targets?.Invoke();
        return (targets is null ? _ => _onePerRung : set => targets.PlanFor(set), _foils?.Invoke());
    }

    /// <summary>
    /// Spare copies held at one rarity — every printing of it, by <see cref="TradeQueue.SpareCopies"/>,
    /// de-duplicated by ownership key so a card re-listed in several sets is not counted twice.
    ///
    /// Memoised against the collection, plan and foil setting it was counted from. All three are
    /// immutable — an edit produces a new instance — so a different one means a different answer
    /// and the table is dropped rather than invalidated entry by entry. There are about a dozen
    /// rarities, so what is kept is a dozen ints.
    /// </summary>
    private int SparesOfRarity(string rarity, Collection owned)
    {
        var targets = _targets?.Invoke();
        var foils = _foils?.Invoke();
        if (!ReferenceEquals(_sparesFrom, owned) || !ReferenceEquals(_targetsFrom, targets) || _foilsFrom != foils)
        {
            (_sparesFrom, _targetsFrom, _foilsFrom) = (owned, targets, foils);
            _sparesByRarity.Clear();
        }

        if (_sparesByRarity.TryGetValue(rarity, out var cached)) return cached;

        var (planFor, _) = Plan();
        var spares = _index.All
            .Where(c => c.Rarity == rarity)
            .DistinctBy(c => c.OwnershipKey)
            .Sum(c => _trades.SpareCopies(c, owned, planFor, foils));

        return _sparesByRarity[rarity] = spares;
    }

    private Collection? _sparesFrom;
    private TargetSettings? _targetsFrom;
    private FoilPolicy? _foilsFrom;
    private readonly Dictionary<string, int> _sparesByRarity = new(StringComparer.Ordinal);

    /// <summary>
    /// A friend sends the card and gets nothing back. Free, and gated only by a daily allowance
    /// on the receiving side, so where it applies it costs less than a trade.
    ///
    /// Not packs-priced: like a trade it needs another person, and unlike a pull there is no rate
    /// for how likely that is. Its cost is a day of the receiving allowance, which is not a
    /// currency the app totals up.
    /// </summary>
    private static RouteOption Share(PocketCard card)
    {
        if (!GameRules.CanBeShared(card))
            return new(AcquisitionRoute.Share, false, RouteBlock.NotShareable,
                Note: card.IsPromo
                    ? "Promos cannot be shared."
                    : $"{card.Rarity} cannot be shared \u2014 Shares carry 1 to 4 diamonds only.");

        return new(AcquisitionRoute.Share, true,
            Note: "A friend can simply send it \u2014 no card back, no dust, no stamina. You can " +
                  $"receive {GameRules.SharesReceivedPerDay} a day, so the cost is the day.");
    }

    private RouteOption Wonder(PocketCard card)
    {
        if (!GameRules.CanAppearInWonderPick(card.Rarity))
            return new(AcquisitionRoute.WonderPick, false, RouteBlock.NotInWonderPick,
                Note: $"{card.Rarity} never appears in Wonder Pick.");

        return new(AcquisitionRoute.WonderPick, true,
            Stamina: GameRules.WonderPickCost(card.Rarity),
            Note: "Only if it turns up in someone's offer, and then it is 1-in-5.");
    }

    /// <param name="Value">
    /// Packs saved per pack's worth of points spent. Above 1 the shop beats chasing; below 1
    /// you are better off opening. Use this to rank, never the raw point price.
    /// </param>
    public sealed record PointsValue(PocketCard Card, double PullPacks, double PointsPacks, double Value);

    /// <summary>
    /// Outstanding cards ranked by how well the point shop serves them.
    ///
    /// Pack points are a byproduct of opening rather than an alternative to it: you accrue five
    /// per pack whatever you do. The question is which cards deserve a limited per-set point
    /// budget, so the ranking uses the ratio of pull cost to point cost.
    ///
    /// Measured across A1 and A3, Crown rares return ~2.5 packs saved per pack of points, while
    /// Double Rares return ~0.6 and Immersives ~0.3 — an Immersive pulls in about 90 packs
    /// because a set holds only one or two, yet costs 300 packs' worth of points.
    /// </summary>
    public IReadOnlyList<PointsValue> PointsShopRanking(
        IEnumerable<Demand> outstanding, Collection owned, bool onlyWorthwhile = true)
    {
        var result = new List<PointsValue>();
        foreach (var demand in outstanding)
        {
            var card = demand.SuppliedBy[0];
            var routes = For(card, owned);

            var pull = routes.Options.First(o => o.Route == AcquisitionRoute.Pull);
            var points = routes.Options.First(o => o.Route == AcquisitionRoute.PackPoints);

            if (pull is not { Available: true, PacksEquivalent: { } p } ||
                points is not { Available: true, PacksEquivalent: { } q } || q <= 0) continue;

            var value = p / q;
            if (onlyWorthwhile && value <= 1.0) continue;
            result.Add(new PointsValue(card, p, q, value));
        }
        return result.OrderByDescending(r => r.Value).ToArray();
    }
}
