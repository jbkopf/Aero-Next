using AeroNext.Core.Airlines;
using AeroNext.Core.Competition;
using AeroNext.Core.Finance;
using AeroNext.Core.Fleet;
using AeroNext.Core.Turns;
using AeroNext.Core.World;

namespace AeroNext.Core.Ai;

/// <summary>
/// M39: the close/raise/cut/retire/pay-down-debt/hire logic shared by
/// every IAiStrategy — extracted from BaselineAi.DecideOrders's own tail
/// section (M31/M35-M37), which itself stays byte-for-byte unchanged
/// (see BaselineAi's own class doc comment) rather than being rewritten
/// to call this. A deliberate, small duplication in exchange for keeping
/// the ~490 tests and both real loops that already call
/// BaselineAi.DecideOrders directly completely unaffected by this
/// milestone.
///
/// M45: bumped from internal to public — ComputeCityWideSlotsRemaining is
/// needed directly by the orchestration layer (AeroNext.QaHarness/
/// FullGameRunner.cs, AeroNext.Sim's own M13 loop), not just by
/// IAiStrategy implementations within this assembly, the same reason
/// LandingRightsBoard's own analogous methods are public.
/// </summary>
public static class AiToolkit
{
    /// <summary>
    /// M64: the route-*opening* counterpart to
    /// <see cref="Airlines.NetworkPlanner"/>'s M62 hub-*selection* loyalty
    /// bonus. M63's real-dataset-verified, individually-safe
    /// GravityDemandModel.ForPair hub-demand bonus caused a real 300-game
    /// win-rate collapse (39.0%→7.0%) when its 5 real call sites were
    /// enabled - a topology diagnostic found hub-and-spoke structure never
    /// actually emerged, because every real route-opening ranking function
    /// (BaselineAi.FindBestUnservedPair and its two live-strategy
    /// equivalents) ranks candidate pairs by raw PassengersPerQuarter with
    /// zero concept of "prefer a pair that reinforces a city I already
    /// operate from." This constant is that missing signal's strength -
    /// multiplicative, not additive like NetworkPlanner's own km-based
    /// terms, because PassengersPerQuarter varies over orders of magnitude
    /// across different candidate pairs (unlike detour, already a bounded,
    /// comparable unit for one specific pair's own candidates). Bounded to
    /// a modest fraction so it can tilt a genuinely close choice toward
    /// consolidation, never make a small pair look bigger than a
    /// dramatically larger, unrelated one - see EffectiveDemandScore's own
    /// doc comment. Set to 0.0 to reproduce pre-M64 pure-demand ranking -
    /// the sanctioned ablation lever, matching this project's own
    /// established ablation-instrument discipline
    /// (docs/ROUTE_CAPACITY_ROADMAP.md's M45, NetworkPlanner's own M62
    /// constants).
    /// </summary>
    public const double ConsolidationBonusFraction = 0.5;

    /// <summary>
    /// M64: a candidate pair's demand, boosted by up to
    /// <see cref="ConsolidationBonusFraction"/> (at shareByCityId = 1.0)
    /// when either side of the pair is a city this airline's own existing
    /// network already meaningfully touches - <see cref="Airlines.NetworkPlanner.ComputeRouteShareByCityId"/>'s
    /// own route-count-share proxy, the exact "already a hub for this
    /// airline" signal M62 already built and verified, reused rather than
    /// re-derived. Math.Max, not the sum, of the two sides' shares - a
    /// pair touching an already-used city on either end benefits once, not
    /// twice. Callers should compute shareByCityId once per DecideOrders
    /// call (via ComputeRouteShareByCityId(context.CurrentRoutes)), not
    /// once per candidate pair being scored.
    /// </summary>
    public static double EffectiveDemandScore(PairDemand pair, IReadOnlyDictionary<string, double> shareByCityId) =>
        pair.PassengersPerQuarter * ConsolidationMultiplier(pair.Origin, pair.Destination, shareByCityId);

    /// <summary>
    /// M64: the same bounded `1 + ConsolidationBonusFraction * share`
    /// multiplier <see cref="EffectiveDemandScore"/> applies to raw
    /// demand, factored out so a caller ranking by something other than
    /// PassengersPerQuarter (e.g. DomesticProfitOptimizerStrategy's own
    /// estimated-revenue figure) can apply the identical bonus to its own
    /// metric instead, without going through PassengersPerQuarter at all.
    /// </summary>
    public static double ConsolidationMultiplier(City origin, City destination, IReadOnlyDictionary<string, double> shareByCityId)
    {
        var share = Math.Max(
            shareByCityId.GetValueOrDefault(origin.Id, 0.0),
            shareByCityId.GetValueOrDefault(destination.Id, 0.0));

        return 1.0 + ConsolidationBonusFraction * share;
    }

    /// <summary>
    /// M36's negotiate-or-borrow logic, extracted so every strategy can
    /// reuse it with its own gateway-selection rule (DomesticProfitOptimizerStrategy
    /// restricts to intra-region gateways; RapidExpansionStrategy weights
    /// cross-region ones). Mirrors BaselineAi.DecideOrders's own inline
    /// version exactly - never attempts the negotiation the same quarter
    /// as a same-quarter RefinanceOrder, since QuarterEngine's cash gate
    /// doesn't see it (M29's own established point).
    /// </summary>
    /// <summary>
    /// M41: every gateway city this airline has already spent real
    /// money pursuing and shouldn't bid on again — a NegotiationOrder's
    /// full bid is deducted the instant it's submitted (M28,
    /// FinancialResolver.ComputeRevenue's own negotiationBidCost), win or
    /// lose, so re-bidding a city with a still-pending negotiation is a
    /// straight, avoidable loss, not a second chance. Unions
    /// PendingNegotiationCityIds (bids already in flight, not yet
    /// resolved) with AvailableSlotsByCity's own keys (a slot already won
    /// there but not yet turned into a route - also no reason to bid
    /// again). Both source fields are nullable/permissive - a caller that
    /// doesn't populate either gets an empty set here, reproducing the
    /// pre-M41 unfixed behavior exactly.
    /// </summary>
    public static IReadOnlySet<string> CitiesAlreadyPursuedForNegotiation(StrategyContext context)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);

        if (context.PendingNegotiationCityIds is not null)
        {
            ids.UnionWith(context.PendingNegotiationCityIds);
        }

        if (context.AvailableSlotsByCity is not null)
        {
            ids.UnionWith(context.AvailableSlotsByCity.Keys);
        }

        return ids;
    }

    /// <summary>
    /// M44: the network-contiguity valid-origin set - a new route may
    /// only originate from the home city or a city the airline already
    /// serves (touched by CurrentRoutes), the same rule
    /// QuarterEngine.RunQuarter's own homeCity parameter enforces
    /// authoritatively. Every new-pair search below uses this to avoid
    /// proposing an order that would predictably be rejected, mirroring
    /// range/era/cash/slot's own existing "never attempt what will fail"
    /// checks. HomeCity is always included, unconditionally - a real,
    /// persistent right to re-enter from home, not just an exemption for
    /// the very first route.
    /// </summary>
    public static IReadOnlySet<string> ValidOriginCityIds(StrategyContext context)
    {
        var ids = context.CurrentRoutes
            .SelectMany(r => new[] { r.Origin.Id, r.Destination.Id })
            .ToHashSet(StringComparer.Ordinal);
        ids.Add(context.HomeCity.Id);
        return ids;
    }

    /// <summary>
    /// BalancedGrowthStrategy: which regions this airline has a real
    /// presence in — every region touched by CurrentRoutes, plus
    /// HomeRegion unconditionally (the same "always a valid, persistent
    /// foothold" treatment ValidOriginCityIds already gives HomeCity,
    /// applied one level up). Deliberately a presence signal only ("this
    /// airline flies somewhere here"), not WinConditionChecker's own
    /// dominance bar (leading a region on passenger share, a much higher,
    /// separate threshold) - this only gates which growth phase
    /// BalancedGrowthStrategy runs, never anything win-condition-related.
    /// </summary>
    public static IReadOnlySet<Region> TouchedRegions(StrategyContext context)
    {
        var regions = context.CurrentRoutes
            .SelectMany(r => new[] { r.Origin.Region, r.Destination.Region })
            .ToHashSet();
        regions.Add(context.HomeRegion);
        return regions;
    }

    /// <summary>
    /// M58/BalancedGrowthStrategy follow-up: "is this airline's network
    /// in real trouble" - the share of routes read unprofitable for
    /// MinimumSustainedUnprofitableQuarters in a row (reusing
    /// AiRouteHistory.ConsecutiveUnprofitableQuarters), gated by
    /// MinimumTroubledRouteCountForSignal so a tiny, young network with
    /// one struggling route doesn't register as "the network is in
    /// trouble" the way a mature one genuinely does. Originally
    /// NetworkOptimizerStrategy's own Suitability body verbatim (see its
    /// own doc comment for the full tuning history: why the floor is 1
    /// not 3, why "sustained 2+ quarters" not a same-quarter snapshot) -
    /// extracted here, byte-identical, once BalancedGrowthStrategy needed
    /// the same signal to define its own Suitability as this value's
    /// direct complement (see that class's own doc comment for why a
    /// guaranteed partition, not two independently-tuned scores, is the
    /// safe way for two MidGame/LateGame strategies to coexist).
    ///
    /// Contested routes no longer count (2026-10-03). The signal was
    /// Math.Max of this and the share of routes a rival also flies, but
    /// traced on 100 Hard games, 95% of the year-boundary picks it gave
    /// NetworkOptimizerStrategy were triggered only by contested routes
    /// that were all profitable - usually one route out of ~23. A rival on
    /// the same pair rarely leaves, so the trigger never cleared (99% of
    /// NetworkOptimizerStrategy years were followed by another), and the
    /// airlines it parked in "stabilize, don't expand" were the successful
    /// ones (median cash $5.9B vs $0.79B for BalancedGrowthStrategy picks).
    /// Head-to-head competition is the game's core, not trouble; marketing
    /// still acts on contested routes (ApplyMarketingCampaign).
    /// </summary>
    private const int MinimumTroubledRouteCountForSignal = 1;

    /// <summary>See NetworkTroubleRatio's own doc comment - originally NetworkOptimizerStrategy's own constant of the same name and meaning, moved alongside it.</summary>
    private const int MinimumSustainedUnprofitableQuarters = 2;

    /// <summary>
    /// (Proposed, tunable) - the NetworkTroubleRatio at which a network
    /// counts as in trouble for the mid/late-game strategy pick
    /// (IsNetworkInTrouble). Tuned 2026-10-06 on 300 Hard games per value:
    /// with any losing route counting, NetworkOptimizerStrategy ran 15.6%
    /// of mid/late airline-quarters, usually for one losing route out of
    /// ~30 in a rich network; 5% -> 5.2%, 10% -> 1.1%, 15% -> 0.2%.
    /// Bankruptcies, win timing, win share and cash stayed within noise
    /// at every value (confirmed for 5% and 10% on a second seed range).
    /// 5% drops the one-route-in-a-big-network trigger while still handing
    /// a genuinely struggling network over; higher values all but retire
    /// the strategy for no measurable gain.
    /// </summary>
    public const double TroubleRatioThreshold = 0.05;

    /// <summary>
    /// Whether the network is in enough trouble for the mid/late-game pick
    /// to hand it to NetworkOptimizerStrategy: at least
    /// TroubleRatioThreshold of its routes losing money in a sustained way.
    /// </summary>
    public static bool IsNetworkInTrouble(StrategyContext context)
    {
        var ratio = NetworkTroubleRatio(context);

        return ratio > 0.0 && ratio >= TroubleRatioThreshold;
    }

    public static double NetworkTroubleRatio(StrategyContext context)
    {
        var routes = context.CurrentRoutes;

        if (routes.Count == 0)
        {
            return 0.0;
        }

        var sustainedUnprofitableCount = routes.Count(r =>
            (context.RouteHistoryByPair?.GetValueOrDefault(QuarterEngine.NormalizedPairKey(r.Origin, r.Destination))?.ConsecutiveUnprofitableQuarters ?? 0)
                >= MinimumSustainedUnprofitableQuarters);

        return sustainedUnprofitableCount < MinimumTroubledRouteCountForSignal ? 0.0 : sustainedUnprofitableCount / (double)routes.Count;
    }

    /// <summary>
    /// Win-condition-awareness follow-up: the complement of
    /// StrategyContext.RegionsLedLastQuarter - every
    /// DominanceTrackedRegions.All entry (the 6 home regions plus Africa;
    /// see that class's own doc comment) this airline does *not*
    /// currently hold sole leadership of. Null propagates (no visibility
    /// means no bias, not "leads nothing everywhere" - the same
    /// permissive-default convention RegionsLedLastQuarter's own doc
    /// comment already establishes), matching
    /// BaselineAi.FindBestPerformingRoute's own regionsNotYetLed
    /// parameter this feeds directly. Shared here rather than duplicated
    /// once both NetworkOptimizerStrategy and BalancedGrowthStrategy
    /// needed the identical computation.
    /// </summary>
    public static IReadOnlySet<Region>? RegionsNotYetLed(StrategyContext context) =>
        context.RegionsLedLastQuarter is null ? null : DominanceTrackedRegions.All.Except(context.RegionsLedLastQuarter).ToHashSet();

    /// <summary>
    /// NetworkOptimizerStrategy follow-up: the real profitability bar
    /// FindMostProfitablePair gates on. Originally BalancedGrowthStrategy's
    /// own private constant (see its own class doc comment's REDESIGN
    /// paragraph for the real evidence this exists for), moved here once
    /// NetworkOptimizerStrategy needed the exact same search. Not M56's
    /// own reverted Money.Zero floor in the same sense - that one applied
    /// to an *arbitrary* candidate aircraft on every domestic pair every
    /// quarter; this applies only after EstimatedRealProfit has already
    /// picked each candidate's own best-fitting aircraft, so a candidate
    /// only fails here when *no* available aircraft type can profitably
    /// serve it at all.
    /// </summary>
    public static readonly Money ProfitabilityFloor = Money.Zero;

    /// <summary>
    /// (Proposed, tunable) - how much the AI prefers a market a rival
    /// already flies, among new-route candidates that are all profitable
    /// (2026-10-08). A candidate with a rival on its pair ranks as if its
    /// estimated profit were (1 + ContestAppetite) times higher. It never
    /// changes whether a route counts as profitable - only which profitable
    /// route the AI picks - so it can't push the AI into losing routes.
    ///
    /// CLAUDE.md's area-control pillar made deliberate: an old region-rival
    /// term in EstimatedRealProfit produced this behavior by accident.
    /// Tuned on 300 Hard games per value (seed 1): contested route-quarters
    /// 4.4% at 0, 8.0% at 0.5 (the old accidental level), 11.2% at 1, 14.9%
    /// at 2; bankruptcies unchanged at every value; more appetite brings
    /// slightly faster wins, thinner margins and more NetworkOptimizerStrategy
    /// time (contested routes turn unprofitable more often). 1.0 chosen by
    /// the user, to be revisited as other changes land.
    /// </summary>
    public const double ContestAppetite = 1.0;

    /// <summary>How a profitable new-route candidate ranks: its estimated profit, raised by ContestAppetite when a rival already flies the pair.</summary>
    public static double RankingScore(StrategyContext context, PairDemand pair, Money estimatedProfit)
    {
        var contested = (context.RivalPresenceByPairKey?.GetValueOrDefault(QuarterEngine.NormalizedPairKey(pair.Origin, pair.Destination)) ?? 0) > 0;

        return estimatedProfit.Cents * (contested ? 1 + ContestAppetite : 1.0);
    }

    /// <summary>
    /// The real cost accounting behind FindMostProfitablePair, for one
    /// specific (pair, aircraft) combination: FareCalculator.EstimatedProfit
    /// (real operating cost, M12, plus this aircraft's own prorated
    /// salary share, M30, already folded in there) with
    /// includeLeaseFee: requiresLease so a candidate needing a fresh unit
    /// carries FinancialResolver.LeaseFeeRatePerQuarter's own real
    /// recurring cost, and none is added when an idle unit already
    /// covers it.
    ///
    /// Existing competition ("on the route, or in the region," the
    /// user's own wording for BalancedGrowthStrategy's own original
    /// request): StrategyContext.RivalPresenceByPairKey/RivalPresenceByRegion
    /// are the real, previously-nonexistent visibility this needed (see
    /// StrategyContext's own doc comment) - both derate this airline's
    /// own assumed captured demand before the capacity cap is even
    /// applied. Honestly a heuristic, not CompetitiveMarket.Resolve's own
    /// real weighted-share formula (which depends on a rival's own
    /// Quality/capacity this game has no visibility into for a pair this
    /// airline doesn't fly) - an even split among (rival presence + 1)
    /// is the plainest defensible assumption, documented as exactly that,
    /// not offered as a precise model.
    ///
    /// Single-peaked in aircraft capacity for this one fixed pair (see
    /// DomesticProfitOptimizerStrategy.EstimatedProfitForAircraft's own
    /// doc comment for the proof) - callers use this to find each
    /// candidate pair's own best-fitting aircraft *before* ever comparing
    /// different pairs against each other, the real reason this stays
    /// safe where docs/BASELINE_AI_ROADMAP.md's own M56 section's four
    /// reverted attempts were not.
    /// </summary>
    /// <param name="stops">Refuelling stops the route would make (docs/MULTI_STOP_ROUTES_DESIGN.md) - its seats and costs cover every leg; demand stays the pair's.</param>
    /// <param name="connectingPassengers">Connecting passengers the route would also carry (ConnectingPassengersOpenedBy), sharing its seats with the pair's own; 0 for an existing route's estimate.</param>
    public static Money EstimatedRealProfit(StrategyContext context, PairDemand pair, AircraftType aircraft, bool requiresLease, StopList stops = default, long connectingPassengers = 0)
    {
        var hypotheticalRoute = new Route(pair.Origin, pair.Destination, aircraft, AircraftCount: 1, Stops: stops);
        var pairKey = QuarterEngine.NormalizedPairKey(pair.Origin, pair.Destination);
        // Only rivals on this pair share its passengers (2026-10-08). It used
        // to divide by rival airlines anywhere in the destination region
        // too - wrong as a prediction (traced on 100 Hard games, new routes
        // with no rival on the pair carried 2x+ the estimate in 22% of
        // cases), but it diluted the penalty for a real rival on the pair,
        // so the AI happily entered contested markets. That's now an
        // explicit preference, ContestAppetite, applied to ranking only.
        var nonstop = new Itinerary(pair.Origin, pair.Destination, ItineraryKind.Nonstop, new[] { hypotheticalRoute });
        var assumedCaptured = CapturedPassengers(context, pair, pairKey, nonstop);
        var carried = Math.Min(assumedCaptured + connectingPassengers, hypotheticalRoute.SeatsPerQuarter);

        return FareCalculator.EstimatedProfit(hypotheticalRoute, carried, includeLeaseFee: requiresLease);
    }

    /// <summary>
    /// How many of a pair's passengers an offer over this itinerary would
    /// capture (docs/CONNECTING_PASSENGERS_DESIGN.md). With last quarter's
    /// rival offers on the pair (LastQuarterRivalOffersByPair), the market's
    /// own contest share (CompetitiveMarket.ExpectedShare): the offer's
    /// tightest-leg seats and journey cost - fare and time, connections
    /// included - against theirs, so a slow, dear or roundabout offer
    /// expects little against a direct rival. Without that record, an even
    /// split with every rival flying the pair nonstop, as before.
    /// </summary>
    internal static long CapturedPassengers(StrategyContext context, PairDemand pair, (string, string) pairKey, Itinerary offer)
    {
        if (context.LastQuarterRivalOffersByPair is null)
        {
            var rivalPresence = context.RivalPresenceByPairKey?.GetValueOrDefault(pairKey) ?? 0;
            return pair.PassengersPerQuarter / (rivalPresence + 1);
        }

        var rivals = context.LastQuarterRivalOffersByPair.GetValueOrDefault(pairKey) ?? Array.Empty<Competition.PairOffer>();
        var share = Competition.CompetitiveMarket.ExpectedShare(offer.Legs.Min(l => l.SeatsPerQuarter), 1.0, Competition.JourneyCost.PerPassenger(offer), rivals);

        return (long)Math.Floor(pair.PassengersPerQuarter * share);
    }

    /// <summary>Same real profit/floor treatment as FindMostProfitablePair, for a single already-identified (pair, aircraft) candidate - AiToolkit.FindBestUnservedPairTouchingWonSlot's own priority result specifically, which already picked its own aircraft type from this airline's own idle fleet.</summary>
    public static (PairDemand Pair, AircraftType Aircraft, Money Profit, bool UsesIdleUnit)? EvaluateCandidate(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, PairDemand pair, AircraftType aircraft)
    {
        var usesIdleUnit = context.OwnFleet.Idle.Any(u => u.Type.Id == aircraft.Id && !reservedUnitIds.Contains(u.Id));
        var connecting = ConnectingPassengersOpenedBy(context, new Route(pair.Origin, pair.Destination, aircraft, 1), ConnectionNetwork.Of(context));
        var profit = EstimatedRealProfit(context, pair, aircraft, requiresLease: !usesIdleUnit, connectingPassengers: connecting);

        return profit >= ProfitabilityFloor ? (pair, aircraft, profit, usesIdleUnit) : null;
    }

    /// <summary>
    /// The real search behind BalancedGrowthStrategy's own two cases and
    /// NetworkOptimizerStrategy's own step 3: every unserved, reachable,
    /// caller-filtered candidate pair, evaluated at *every* era-available
    /// aircraft type (using an idle unit when one exists - no lease fee -
    /// otherwise assuming a fresh lease, per EstimatedRealProfit), then
    /// the single best (pair, aircraft) combination by real profit,
    /// gated by ProfitabilityFloor. Returns null when nothing clears it -
    /// "does nothing" is a completely valid, expected outcome here, not a
    /// search failure. regionFilter is how callers vary this: BalancedGrowthStrategy's
    /// own two region-phase predicates, or NetworkOptimizerStrategy's own
    /// domestic-only one (both endpoints equal to context.HomeRegion,
    /// preserving that class's own unbroken never-cross-region invariant).
    /// </summary>
    public static (PairDemand Pair, AircraftType Aircraft, Money Profit, bool UsesIdleUnit)? FindMostProfitablePair(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds, Func<PairDemand, bool> regionFilter,
        Dictionary<string, int>? slotsReservedByCity = null, Dictionary<string, int>? citySpendReservedByCity = null)
    {
        var candidates = ProfitCandidates(context, reservedUnitIds, validOriginCityIds, regionFilter,
            slotsReservedByCity ?? new Dictionary<string, int>(), citySpendReservedByCity ?? new Dictionary<string, int>(), requireStopSlots: true)
            .Select(c => (c.Pair, c.Aircraft, c.Profit, c.UsesIdleUnit))
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var profitable = candidates.Where(c => c.Profit >= ProfitabilityFloor).ToList();

        if (profitable.Count == 0)
        {
            return null;
        }

        return profitable
            .OrderByDescending(c => RankingScore(context, c.Pair, c.Profit))
            .ThenByDescending(c => c.Profit.Cents)
            .ThenBy(c => c.Pair.Origin.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Pair.Destination.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Aircraft.Id, StringComparer.Ordinal)
            .First();
    }

    /// <summary>
    /// Every (pair, aircraft) FindMostProfitablePair weighs: unserved,
    /// not recently closed, touching a valid origin, passing the caller's
    /// region filter, with both endpoints openable now - priced at every
    /// idle or leasable type over that type's own path
    /// (docs/MULTI_STOP_ROUTES_DESIGN.md): nonstop when it can, otherwise
    /// through the refuelling stops <see cref="StopPathFinder"/> finds.
    /// <paramref name="requireStopSlots"/> keeps only paths whose stops
    /// the airline holds a free slot at (what can open now); without it,
    /// stops are left unchecked - what FindStopNeededByBestMultiStopPlan
    /// looks through for a stop worth bidding on.
    /// </summary>
    private static List<(PairDemand Pair, AircraftType Aircraft, Money Profit, bool UsesIdleUnit, StopList Stops)> ProfitCandidates(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds, Func<PairDemand, bool> regionFilter,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, bool requireStopSlots)
    {
        var served = ServedPairKeys(context);
        var recentlyClosed = RecentlyClosedPairKeys(context, ReopenCooldownQuarters);
        var idleTypeIds = context.OwnFleet.Idle
            .Where(u => !reservedUnitIds.Contains(u.Id))
            .Select(u => u.Type.Id)
            .ToHashSet(StringComparer.Ordinal);

        // Geopolitical-aircraft-restrictions follow-up: idle-owned types
        // are drawn from the full EraAvailableTypes (an already-owned
        // aircraft can always keep flying, regardless of embargo) - only
        // the "would need a fresh lease" candidates are narrowed to
        // LeasableOrEraTypes, so a restricted bloc never gets proposed as
        // a *new* lease while still allowing an airline to keep using one
        // it already owns.
        var idleTypeCandidates = context.EraAvailableTypes.Where(type => idleTypeIds.Contains(type.Id));
        var leaseTypeCandidates = context.LeasableOrEraTypes.Where(type => !idleTypeIds.Contains(type.Id));
        var typeCandidates = idleTypeCandidates.Concat(leaseTypeCandidates).ToList();
        var stopPaths = new StopPathFinder(context.AllCities);
        var network = ConnectionNetwork.Of(context);

        return context.DemandModel.AllPairs(context.AllCities)
            .Where(p => !served.Contains((p.Origin.Id, p.Destination.Id)))
            .Where(p => !recentlyClosed.Contains(QuarterEngine.NormalizedPairKey(p.Origin, p.Destination)))
            .Where(p => validOriginCityIds.Contains(p.Origin.Id) || validOriginCityIds.Contains(p.Destination.Id))
            .Where(regionFilter)
            .Where(p => CanOpenNow(context, p, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity))
            .SelectMany(p => typeCandidates.Select(type => (Pair: p, Type: type)))
            .Select(x => (x.Pair, x.Type, Stops: stopPaths.ShortestStops(x.Pair.Origin, x.Pair.Destination, x.Type.RangeKm)))
            .Where(x => x.Stops is not null)
            .Where(x => !requireStopSlots || x.Stops!.Value.IsEmpty || CanOpenNow(context, x.Pair, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, x.Stops!.Value))
            .Select(x =>
            {
                var usesIdleUnit = idleTypeIds.Contains(x.Type.Id);
                var connecting = ConnectingPassengersOpenedBy(context, new Route(x.Pair.Origin, x.Pair.Destination, x.Type, 1, Stops: x.Stops!.Value), network);
                var profit = EstimatedRealProfit(context, x.Pair, x.Type, requiresLease: !usesIdleUnit, x.Stops!.Value, connecting);
                return (Pair: x.Pair, Aircraft: x.Type, Profit: profit, UsesIdleUnit: usesIdleUnit, Stops: x.Stops!.Value);
            })
            .ToList();
    }

    /// <summary>
    /// Connecting passengers (docs/CONNECTING_PASSENGERS_DESIGN.md): the
    /// one-stop passengers a new route would carry on top of its own pair -
    /// trips it would newly connect through one of its endpoints. A city S
    /// this airline already flies to from one endpoint gets an S-to-other-
    /// endpoint itinerary through it; only pairs the airline can't serve
    /// today (no nonstop, no existing one-stop) count, since a pair it
    /// already connects would mostly just change hubs. Each pair's demand is
    /// competed for as CapturedPassengers prices it - a one-stop journey over
    /// the existing leg and newRoute against rivals' offers on that pair, so
    /// a long detour wins little against a direct rival - then cut to the
    /// share NetworkPlanner.Allocate would give it on the
    /// existing leg - that leg's seats over everyone who wanted it last
    /// quarter (carried plus turned away) plus this newcomer. The total
    /// counts at ConnectingEstimateFactor.
    /// </summary>
    /// <param name="newRoute">The candidate route, with the aircraft and stops it would fly - its seats, fare and speed shape how well each connection competes.</param>
    public static long ConnectingPassengersOpenedBy(StrategyContext context, Route newRoute, ConnectionNetwork network)
    {
        var total = 0L;

        foreach (var (endpoint, other) in new[] { (newRoute.Origin, newRoute.Destination), (newRoute.Destination, newRoute.Origin) })
        {
            foreach (var (neighbor, leg) in network.NeighborsOf(endpoint.Id))
            {
                if (neighbor.Id == other.Id || network.Serves(neighbor.Id, other.Id))
                {
                    continue;
                }

                var key = QuarterEngine.NormalizedPairKey(neighbor, other);
                var connection = new Itinerary(neighbor, other, ItineraryKind.OneStop, new[] { leg, newRoute });
                var demand = CapturedPassengers(context, context.DemandModel.ForPair(neighbor, other), key, connection);
                var legKey = QuarterEngine.NormalizedPairKey(leg.Origin, leg.Destination);
                var wanted = (context.LastQuarterSeatsCarriedByRoute?.GetValueOrDefault(legKey) ?? leg.SeatsPerQuarter)
                    + (context.LastQuarterTurnedAwayByRoute?.GetValueOrDefault(legKey) ?? 0);
                var share = Math.Min(1.0, (double)leg.SeatsPerQuarter / Math.Max(1, wanted + demand));

                total += (long)Math.Floor(demand * share);
            }
        }

        return (long)Math.Floor(total * ConnectingEstimateFactor);
    }

    /// <summary>
    /// (Proposed, tunable) - how much of ConnectingPassengersOpenedBy's raw
    /// figure a new-route estimate counts. Each estimate assumes it's the
    /// only newcomer on its feeder legs, but connections through one hub
    /// share them, so the more a route leans on connections the more it
    /// falls short (traced on 10 Hard games: actual load 0.81x the estimate
    /// where connections were 75%+ of it). Picking the best of many such
    /// estimates turns that into losers: new routes losing money two
    /// quarters in were 13.7% with no connection value, 29.7% counting it
    /// in full, 20.1% at 0.5, 19.5% at 0.25 - 0.5 keeps most of the
    /// connecting traffic for little of the extra risk.
    /// </summary>
    public const double ConnectingEstimateFactor = 0.5;

    /// <summary>An airline's network as ConnectingPassengersOpenedBy reads it: each city's own routes, and every pair it already serves nonstop or with one connection.</summary>
    public sealed class ConnectionNetwork
    {
        private readonly IReadOnlyDictionary<string, List<(City Neighbor, Route Leg)>> _neighbors;
        private readonly HashSet<(string, string)> _served;

        private ConnectionNetwork(IReadOnlyDictionary<string, List<(City Neighbor, Route Leg)>> neighbors, HashSet<(string, string)> served)
        {
            _neighbors = neighbors;
            _served = served;
        }

        public static ConnectionNetwork Of(StrategyContext context)
        {
            var neighbors = new Dictionary<string, List<(City Neighbor, Route Leg)>>(StringComparer.Ordinal);

            foreach (var route in context.CurrentRoutes.OrderBy(r => r.Origin.Id, StringComparer.Ordinal).ThenBy(r => r.Destination.Id, StringComparer.Ordinal))
            {
                Add(route.Origin.Id, route.Destination, route);
                Add(route.Destination.Id, route.Origin, route);
            }

            var served = new HashSet<(string, string)>();
            foreach (var list in neighbors.Values)
            {
                foreach (var (a, _) in list)
                {
                    foreach (var (b, _) in list)
                    {
                        served.Add((a.Id, b.Id));
                    }
                }
            }

            foreach (var (cityId, list) in neighbors)
            {
                foreach (var (n, _) in list)
                {
                    served.Add((cityId, n.Id));
                }
            }

            return new ConnectionNetwork(neighbors, served);

            void Add(string cityId, City neighbor, Route leg)
            {
                if (!neighbors.TryGetValue(cityId, out var list))
                {
                    neighbors[cityId] = list = new List<(City, Route)>();
                }

                list.Add((neighbor, leg));
            }
        }

        public IReadOnlyList<(City Neighbor, Route Leg)> NeighborsOf(string cityId) =>
            _neighbors.TryGetValue(cityId, out var list) ? list : Array.Empty<(City, Route)>();

        public bool Serves(string a, string b) => _served.Contains((a, b));
    }

    /// <summary>
    /// The refuelling stop this airline's best profitable multi-stop route
    /// still needs a slot at (docs/MULTI_STOP_ROUTES_DESIGN.md) - the stop a
    /// strategy should bid on before falling back to any other gateway, so
    /// chokepoint bids follow a real plan. Plans are the same candidates
    /// FindMostProfitablePair weighs, through the caller's own region
    /// filter, keeping those that need stops and clear ProfitabilityFloor
    /// over their whole path; they rank by estimated profit. A stop already
    /// being negotiated for is skipped. Null in permissive mode (no slot
    /// data) or when no plan needs a stop the airline lacks.
    /// <paramref name="stopFilter"/> limits which cities may be bid on as
    /// a stop - a home-region-only strategy never bids abroad; a plan that
    /// would need a stop it rules out isn't considered at all.
    /// </summary>
    public static City? FindStopNeededByBestMultiStopPlan(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds, Func<PairDemand, bool> regionFilter,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, Func<City, bool>? stopFilter = null)
    {
        if (context.AvailableSlotsByCity is null)
        {
            return null;
        }

        var alreadyPursued = CitiesAlreadyPursuedForNegotiation(context);

        City? NeededStop(StopList stops) => stops.FirstOrDefault(stop =>
            !alreadyPursued.Contains(stop.Id)
            && context.AvailableSlotsByCity.GetValueOrDefault(stop.Id) - slotsReservedByCity.GetValueOrDefault(stop.Id) <= 0);

        return ProfitCandidates(context, reservedUnitIds, validOriginCityIds, regionFilter, slotsReservedByCity, citySpendReservedByCity, requireStopSlots: false)
            .Where(c => !c.Stops.IsEmpty && c.Profit >= ProfitabilityFloor)
            .Where(c => stopFilter is null || c.Stops.All(stopFilter))
            .Select(c => (Candidate: c, Needed: NeededStop(c.Stops)))
            .Where(x => x.Needed is not null)
            .OrderByDescending(x => RankingScore(context, x.Candidate.Pair, x.Candidate.Profit))
            .ThenByDescending(x => x.Candidate.Profit.Cents)
            .ThenBy(x => x.Candidate.Pair.Origin.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Candidate.Pair.Destination.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Candidate.Aircraft.Id, StringComparer.Ordinal)
            .Select(x => x.Needed)
            .FirstOrDefault();
    }

    /// <summary>
    /// The untouched regions this airline's still-pending negotiations are
    /// already aiming at (2026-10-21) - what a strategy counts before
    /// starting yet another bid for a new region. A pending bid at a
    /// gateway in an untouched region with a profitable nonstop route counts
    /// as pursuing that region; a pending bid at a refuelling stop counts
    /// the untouched endpoint regions of the most profitable multi-stop
    /// route through it. Traced on 60 Hard games before this was counted,
    /// 22% of BalancedGrowthStrategy's new-region bids pushed the regions
    /// it was pursuing past its target - and the stop slots those bids won
    /// were the ones stranded once another path reached the target first.
    /// </summary>
    public static IReadOnlySet<Region> RegionsPursuedByPendingNegotiations(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity)
    {
        var pursued = new HashSet<Region>();
        var pending = context.PendingNegotiationCityIds;

        if (pending is null || pending.Count == 0)
        {
            return pursued;
        }

        var touched = TouchedRegions(context);
        var pendingCities = context.AllCities
            .Where(c => pending.Contains(c.Id))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .ToList();

        foreach (var city in pendingCities.Where(c => !touched.Contains(c.Region) && HasProfitableNonstopRouteTo(context, c)))
        {
            pursued.Add(city.Region);
        }

        var throughPendingStop = ProfitCandidates(context, reservedUnitIds, validOriginCityIds,
                p => !touched.Contains(p.Origin.Region) || !touched.Contains(p.Destination.Region),
                slotsReservedByCity, citySpendReservedByCity, requireStopSlots: false)
            .Where(c => !c.Stops.IsEmpty && c.Profit >= ProfitabilityFloor)
            .ToList();

        foreach (var stop in pendingCities)
        {
            var best = throughPendingStop
                .Where(c => c.Stops.Any(s => s.Id == stop.Id))
                .OrderByDescending(c => c.Profit.Cents)
                .ThenBy(c => c.Pair.Origin.Id, StringComparer.Ordinal)
                .ThenBy(c => c.Pair.Destination.Id, StringComparer.Ordinal)
                .Select(c => c.Pair)
                .FirstOrDefault();

            if (best is not null)
            {
                pursued.UnionWith(new[] { best.Origin.Region, best.Destination.Region }.Where(r => !touched.Contains(r)));
            }
        }

        return pursued;
    }

    /// <summary>
    /// Whether some idle or acquirable type could fly a profitable nonstop
    /// route (EvaluateCandidate) between this gateway and a city the
    /// airline can originate from. Gateway bids that aren't for a planned
    /// refuelling stop require it (docs/MULTI_STOP_ROUTES_DESIGN.md):
    /// measured without it, refuelling stops with almost no demand of their
    /// own were bid on simply because nothing bigger was left in reach -
    /// every chokepoint slot was held by quarter 40, and 1,026 of 1,102 sat
    /// unused.
    /// </summary>
    public static bool HasProfitableNonstopRouteTo(StrategyContext context, City gateway)
    {
        var validOriginCityIds = ValidOriginCityIds(context);
        var types = context.OwnFleet.Idle.Select(u => u.Type)
            .Concat(context.PurchasableOrEraTypes)
            .Concat(context.LeasableOrEraTypes)
            .Distinct()
            .ToList();
        var noneReserved = new HashSet<int>();

        return context.AllCities
            .Where(c => c.Id != gateway.Id && validOriginCityIds.Contains(c.Id))
            .Select(c => context.DemandModel.ForPair(c, gateway))
            .Any(pair => types.Any(type => pair.DistanceKm <= type.RangeKm && EvaluateCandidate(context, noneReserved, pair, type) is not null));
    }

    /// <summary>
    /// The stop list for a route opened from <paramref name="origin"/>:
    /// unchanged when the route flies the pair in its canonical direction,
    /// reversed when it was oriented the other way round to start from a
    /// valid origin - stops are an ordered path, and a two-stop list read
    /// backwards would fly the wrong legs.
    /// </summary>
    public static StopList OrientStops(PairDemand pair, City origin, StopList stops) =>
        origin.Id == pair.Origin.Id ? stops : new StopList(stops.Reverse());

    /// <summary>Builds the real order for a winning candidate from FindMostProfitablePair - a RouteOrder alone against an idle unit (no fee, already ours), or a LeaseAircraftOrder alone otherwise (1 action; leasing is two-phase now, docs/AIRCRAFT_ACQUISITION_ROADMAP.md, so the RouteOrder itself waits for a later quarter's delivery).</summary>
    public static void TryProposeCandidate(
        StrategyContext context, (PairDemand Pair, AircraftType Aircraft, Money Profit, bool UsesIdleUnit)? best, IReadOnlySet<string> validOriginCityIds,
        List<QuarterOrder> orders, HashSet<int> reservedUnitIds, Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, ref int spent)
    {
        if (best is null || !TryOrientFromValidOrigin(best.Value.Pair, validOriginCityIds, out var origin, out var destination))
        {
            return;
        }

        // The same deterministic path FindMostProfitablePair priced this
        // candidate over, read from the oriented origin
        // (docs/MULTI_STOP_ROUTES_DESIGN.md) - empty for a nonstop route.
        var stops = new StopPathFinder(context.AllCities).ShortestStops(origin, destination, best.Value.Aircraft.RangeKm);

        if (stops is null
            || !BaselineAi.HasSlotAtEveryGateway(origin, destination, context.AvailableSlotsByCity, slotsReservedByCity, stops.Value)
            || !HasRoomAtEveryCity(origin, destination, context.CityWideSlotsRemaining, citySpendReservedByCity))
        {
            return;
        }

        if (spent + 1 > context.ActionCap)
        {
            return;
        }

        var purpose = new AircraftPurpose(AircraftPurposeKind.NewRoute, origin, destination);

        if (best.Value.UsesIdleUnit)
        {
            var idleUnit = QuarterEngine.IdleUnitsForRoute(context.OwnFleet, best.Value.Aircraft, origin, destination).First(u => !reservedUnitIds.Contains(u.Id));
            orders.Add(new RouteOrder(origin, destination, best.Value.Aircraft, stops.Value));
            reservedUnitIds.Add(idleUnit.Id);
            BaselineAi.ReserveSlots(origin, destination, slotsReservedByCity, stops.Value);
            ReserveCityWideSlots(origin, destination, citySpendReservedByCity);
            spent += 1;
        }
        else if (context.InHandOrOnOrderFor(purpose) == 0) // one already acquired for this route opens it (ActOnOrderReasons)
        {
            // Leasing resolves next quarter now (two-phase,
            // docs/AIRCRAFT_ACQUISITION_ROADMAP.md) - submit it alone, 1
            // action, no paired RouteOrder yet. Its slots are claimed now
            // if it's their best use (ClaimSlotsForNewRouteOrder), and once
            // delivered ActOnOrderReasons opens the pair.
            orders.Add(new LeaseAircraftOrder(best.Value.Aircraft, Quantity: 1, purpose));
            ClaimSlotsForNewRouteOrder(context, reservedUnitIds, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, origin, destination, best.Value.Aircraft, stops.Value);
            spent += 1;
        }
    }

    /// <summary>
    /// Order reasons (docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md): every
    /// strategy's first step, before it opens, grows or re-fleets any
    /// route. Each idle aircraft that arrived with a reason
    /// (FleetUnit.Purpose) has that reason re-checked against this
    /// quarter's network:
    /// <list type="bullet">
    /// <item>Still valid, with an action to spare - acted on: the swap,
    /// growth or new route it was acquired for is ordered, 1 action each.</item>
    /// <item>Still valid, no action left (or a swap still waiting for the
    /// rest of its aircraft on order) - held: reserved so no other step
    /// takes it, and acted on in a later quarter.</item>
    /// <item>No longer valid - released: left unreserved, an ordinary idle
    /// aircraft every other step may use. A reason only ever gives
    /// priority; it never parks an aircraft.</item>
    /// </list>
    /// Reasons are taken oldest aircraft first. <paramref name="accepts"/>
    /// is the strategy's own limit on what it will act on (a home-region-only
    /// strategy never opens abroad; a distressed airline only re-fleets) -
    /// a reason it rejects is released.
    /// </summary>
    public static void ActOnOrderReasons(
        StrategyContext context, List<QuarterOrder> orders, HashSet<int> reservedUnitIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, ref int spent,
        Func<AircraftPurpose, bool>? accepts = null)
    {
        var groups = context.OwnFleet.Idle
            .Where(u => u.Purpose is not null && !reservedUnitIds.Contains(u.Id))
            .GroupBy(u => (u.Purpose!.Kind, u.Purpose.PairKey, TypeId: u.Type.Id))
            .Select(g => g.OrderBy(u => u.Id).ToList())
            .OrderBy(units => units[0].Id)
            .ToList();
        var validOriginCityIds = ValidOriginCityIds(context);
        IReadOnlyList<RouteLoad>? routeLoads = null;

        foreach (var units in groups)
        {
            var purpose = units[0].Purpose!;
            var type = units[0].Type;

            if (accepts is not null && !accepts(purpose))
            {
                continue;
            }

            var route = context.CurrentRoutes.FirstOrDefault(r => QuarterEngine.NormalizedPairKey(r.Origin, r.Destination) == purpose.PairKey);
            var spare = spent + 1 <= context.ActionCap;

            switch (purpose.Kind)
            {
                case AircraftPurposeKind.TypeSwap:
                {
                    if (route is null || route.Aircraft.Id == type.Id
                        || RecentlySwappedPairKeys(context, TypeSwapCooldownQuarters).Contains(purpose.PairKey)
                        || SwapStops(route, type) is not { } stops)
                    {
                        break; // released: the route is gone, already flies this type, or was just re-fleeted another way
                    }

                    var pair = context.DemandModel.ForPair(route.Origin, route.Destination);

                    if (EstimatedRealProfit(context, pair, type, requiresLease: false, stops) <= EstimatedRealProfit(context, pair, route.Aircraft, requiresLease: false, route.Stops))
                    {
                        break; // released: no longer an improvement on what the route flies
                    }

                    routeLoads ??= RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel);
                    var load = routeLoads.First(l => ReferenceEquals(l.Route, route));
                    var target = SwapTargetCount(context, load, type, stops);
                    var available = QuarterEngine.IdleUnitsForRoute(context.OwnFleet, type, route.Origin, route.Destination)
                        .Where(u => !reservedUnitIds.Contains(u.Id) && (u.Purpose is null || u.Purpose.PairKey == purpose.PairKey))
                        .ToList();

                    // The rest of this swap's aircraft are still on order:
                    // wait for them rather than swap short.
                    if (!spare || (available.Count < target && context.OnOrderFor(purpose, type) > 0))
                    {
                        reservedUnitIds.UnionWith(units.Select(u => u.Id));
                        break;
                    }

                    var count = Math.Min(target, available.Count);
                    orders.Add(new AdjustRouteOrder(route.Origin, route.Destination, type, stops, count));
                    reservedUnitIds.UnionWith(available.Take(count).Select(u => u.Id));
                    spent += 1;
                    break;
                }

                case AircraftPurposeKind.GrowRoute:
                {
                    if (route is null || route.Aircraft.Id != type.Id
                        || RecentlyShrunkPairKeys(context, GrowthCooldownQuarters).Contains(purpose.PairKey)
                        || MarginalProfitOfAnotherAircraft(context, route, requiresLease: false).Cents <= 0
                        || !BaselineAi.HasSlotAtEveryGateway(route.Origin, route.Destination, context.AvailableSlotsByCity, slotsReservedByCity, route.Stops)
                        || !HasRoomAtEveryCity(route.Origin, route.Destination, context.CityWideSlotsRemaining, citySpendReservedByCity))
                    {
                        break; // released: the route is gone, changed type, was just shrunk, needs no more seats, or has no room
                    }

                    // One aircraft a quarter: the next one's worth is
                    // re-checked once this one is flying.
                    reservedUnitIds.UnionWith(units.Select(u => u.Id));

                    if (spare)
                    {
                        orders.Add(new RouteOrder(route.Origin, route.Destination, type, route.Stops));
                        BaselineAi.ReserveSlots(route.Origin, route.Destination, slotsReservedByCity, route.Stops);
                        ReserveCityWideSlots(route.Origin, route.Destination, citySpendReservedByCity);
                        spent += 1;
                    }

                    break;
                }

                case AircraftPurposeKind.NewRoute:
                {
                    var pair = context.DemandModel.ForPair(purpose.Origin, purpose.Destination);
                    var canonicalStops = new StopPathFinder(context.AllCities).ShortestStops(pair.Origin, pair.Destination, type.RangeKm);

                    if (route is not null
                        || RecentlyClosedPairKeys(context, ReopenCooldownQuarters).Contains(purpose.PairKey)
                        || !TryOrientFromValidOrigin(pair, validOriginCityIds, out var origin, out var destination)
                        || canonicalStops is not { } stops
                        || !CanOpenNow(context, pair, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, stops))
                    {
                        break; // released: already served, just closed, no longer reachable from the network, out of range, or no slot to open it
                    }

                    var connecting = ConnectingPassengersOpenedBy(context, new Route(pair.Origin, pair.Destination, type, 1, Stops: stops), ConnectionNetwork.Of(context));

                    if (EstimatedRealProfit(context, pair, type, requiresLease: false, stops, connecting) < ProfitabilityFloor)
                    {
                        break; // released: no longer profitable
                    }

                    reservedUnitIds.UnionWith(units.Select(u => u.Id));

                    if (spare)
                    {
                        var orientedStops = OrientStops(pair, origin, stops);
                        orders.Add(new RouteOrder(origin, destination, type, orientedStops));
                        BaselineAi.ReserveSlots(origin, destination, slotsReservedByCity, orientedStops);
                        ReserveCityWideSlots(origin, destination, citySpendReservedByCity);
                        spent += 1;
                    }

                    break;
                }
            }
        }

        ReserveSlotsForRoutesOnOrder(WithPairsOpenedBy(context, orders), reservedUnitIds, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, accepts);
    }

    /// <summary>
    /// Slot claims (docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md, "Order
    /// reasons"): a new route this airline has an aircraft on order for
    /// needs its slots free when the aircraft arrives. Each quarter it's
    /// waiting, its projected profit is weighed against the best other use
    /// this airline has for the same slot - another aircraft on one of its
    /// routes through that city (MarginalProfitOfAnotherAircraft), or
    /// another new route there (the same priced candidates
    /// FindMostProfitablePair weighs). When the waiting route is projected
    /// at least as profitable, its slots are reserved for this quarter's
    /// remaining steps; otherwise they're left for the better use, and the
    /// aircraft is released on arrival if its route can't open. Waiting
    /// routes are weighed most profitable first. Only slot-limited cities
    /// count - gateway slots (City.GateCapacity) and city-wide capacity
    /// (City.AutoCapacity) - and only when the route could open now.
    /// </summary>
    private static void ReserveSlotsForRoutesOnOrder(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, Func<AircraftPurpose, bool>? accepts)
    {
        if (context.AircraftOnOrder is null || (context.AvailableSlotsByCity is null && context.CityWideSlotsRemaining is null))
        {
            return;
        }

        var served = ServedPairKeys(context); // including any this quarter's reasons just opened
        var stopPaths = new StopPathFinder(context.AllCities);
        var network = ConnectionNetwork.Of(context);
        var claims = new List<(City Origin, City Destination, StopList Stops, Money Profit, IReadOnlyList<City> Limited, (string, string) PairKey)>(); // stops read from Origin

        foreach (var order in context.AircraftOnOrder
            .Where(o => o.Purpose is { Kind: AircraftPurposeKind.NewRoute } && (accepts is null || accepts(o.Purpose)))
            .GroupBy(o => o.Purpose!.PairKey)
            .Select(g => g.First())
            .OrderBy(o => o.Purpose!.PairKey.Item1, StringComparer.Ordinal)
            .ThenBy(o => o.Purpose!.PairKey.Item2, StringComparer.Ordinal))
        {
            var purpose = order.Purpose!;
            var pair = context.DemandModel.ForPair(purpose.Origin, purpose.Destination);

            if (served.Contains(purpose.PairKey)
                || !TryOrientFromValidOrigin(pair, validOriginCityIds, out var origin, out var destination)
                || stopPaths.ShortestStops(pair.Origin, pair.Destination, order.Type.RangeKm) is not { } stops)
            {
                continue;
            }

            if (SlotClaimFor(context, pair, origin, destination, order.Type, stops, network) is { } claim)
            {
                claims.Add(claim);
            }
        }

        foreach (var claim in claims.OrderByDescending(c => c.Profit.Cents).ThenBy(c => c.PairKey.Item1, StringComparer.Ordinal).ThenBy(c => c.PairKey.Item2, StringComparer.Ordinal))
        {
            ReserveClaimIfBestUse(context, reservedUnitIds, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, claim);
        }
    }

    /// <summary>
    /// Slot claims at order time: the quarter a new-route aircraft is
    /// acquired (bought or leased), its route's slots are weighed and
    /// reserved exactly as ReserveSlotsForRoutesOnOrder does in later
    /// quarters, so the same quarter's remaining steps don't hand the slot
    /// to something less profitable before the aircraft arrives.
    /// <paramref name="stops"/> are read from <paramref name="origin"/>.
    /// </summary>
    public static void ClaimSlotsForNewRouteOrder(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity,
        City origin, City destination, AircraftType type, StopList stops)
    {
        if (context.AvailableSlotsByCity is null && context.CityWideSlotsRemaining is null)
        {
            return;
        }

        var pair = context.DemandModel.ForPair(origin, destination);
        var canonicalStops = OrientStops(pair, origin, stops); // reversing is its own inverse

        if (SlotClaimFor(context, pair, origin, destination, type, canonicalStops, ConnectionNetwork.Of(context)) is { } claim)
        {
            ReserveClaimIfBestUse(context, reservedUnitIds, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, claim);
        }
    }

    /// <summary>A waiting new route's slot claim: its slot-limited cities and projected profit, or null when it has none or isn't profitable. <paramref name="stops"/> are in the pair's canonical direction.</summary>
    private static (City Origin, City Destination, StopList Stops, Money Profit, IReadOnlyList<City> Limited, (string, string) PairKey)? SlotClaimFor(
        StrategyContext context, PairDemand pair, City origin, City destination, AircraftType type, StopList stops, ConnectionNetwork network)
    {
        var orientedStops = OrientStops(pair, origin, stops);
        var limited = RoutePath.Cities(origin, orientedStops, destination)
            .Where(c => (c.GateCapacity is not null && context.AvailableSlotsByCity is not null) || (c.AutoCapacity is not null && context.CityWideSlotsRemaining is not null))
            .ToList();

        if (limited.Count == 0)
        {
            return null;
        }

        var connecting = ConnectingPassengersOpenedBy(context, new Route(pair.Origin, pair.Destination, type, 1, Stops: stops), network);
        var profit = EstimatedRealProfit(context, pair, type, requiresLease: false, stops, connecting);

        return profit >= ProfitabilityFloor
            ? (origin, destination, orientedStops, profit, limited, QuarterEngine.NormalizedPairKey(origin, destination))
            : null;
    }

    /// <summary>Reserves a claim's slots when they're still free and the claim is projected at least as profitable as the best other use of every slot-limited city on it (BestOtherUseOfSlot).</summary>
    private static void ReserveClaimIfBestUse(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity,
        (City Origin, City Destination, StopList Stops, Money Profit, IReadOnlyList<City> Limited, (string, string) PairKey) claim)
    {
        if (!BaselineAi.HasSlotAtEveryGateway(claim.Origin, claim.Destination, context.AvailableSlotsByCity, slotsReservedByCity, claim.Stops)
            || !HasRoomAtEveryCity(claim.Origin, claim.Destination, context.CityWideSlotsRemaining, citySpendReservedByCity))
        {
            return; // no slot left to keep
        }

        var bestOtherUse = claim.Limited.Max(city => BestOtherUseOfSlot(context, reservedUnitIds, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity, city, claim.PairKey));

        if (claim.Profit.Cents >= bestOtherUse)
        {
            BaselineAi.ReserveSlots(claim.Origin, claim.Destination, slotsReservedByCity, claim.Stops);
            ReserveCityWideSlots(claim.Origin, claim.Destination, citySpendReservedByCity);
        }
    }

    /// <summary>The most profitable other use this airline has for a slot at <paramref name="city"/> this quarter (ReserveSlotsForRoutesOnOrder), in cents: an idle aircraft added to a route through it, or a new route to or from it flown by an idle aircraft. 0 when none is profitable.</summary>
    private static long BestOtherUseOfSlot(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlySet<string> validOriginCityIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, City city, (string, string) excludedPairKey)
    {
        // Only a use that could take the slot this quarter competes: one
        // flown by an idle aircraft. A use that first needs an aircraft
        // bought or leased can't take it before that aircraft arrives -
        // measured, letting those win left 89% of claims unreserved and
        // the slot to whatever step ran next, profitable or not.
        var idleTypeIds = context.OwnFleet.Idle.Where(u => !reservedUnitIds.Contains(u.Id)).Select(u => u.Type.Id).ToHashSet();
        var recentlyShrunk = RecentlyShrunkPairKeys(context, GrowthCooldownQuarters);
        var growth = context.CurrentRoutes
            .Where(r => idleTypeIds.Contains(r.Aircraft.Id)
                && RoutePath.Cities(r.Origin, r.Stops, r.Destination).Any(c => c.Id == city.Id)
                && !recentlyShrunk.Contains(QuarterEngine.NormalizedPairKey(r.Origin, r.Destination)))
            .Select(r => MarginalProfitOfAnotherAircraft(context, r, requiresLease: false).Cents);
        var newRoutes = ProfitCandidates(context, reservedUnitIds, validOriginCityIds,
                p => (p.Origin.Id == city.Id || p.Destination.Id == city.Id) && QuarterEngine.NormalizedPairKey(p.Origin, p.Destination) != excludedPairKey,
                slotsReservedByCity, citySpendReservedByCity, requireStopSlots: true)
            .Where(c => c.UsesIdleUnit)
            .Select(c => c.Profit.Cents);

        return growth.Concat(newRoutes).Append(0L).Max();
    }

    /// <summary>Both directions of every pair this airline flies, and of every pair an earlier step opened this quarter (StrategyContext.PairsOpenedThisQuarter): the pairs a new-route search skips.</summary>
    public static HashSet<(string, string)> ServedPairKeys(StrategyContext context) =>
        context.CurrentRoutes.Select(r => (r.Origin.Id, r.Destination.Id))
            .Concat(context.PairsOpenedThisQuarter ?? (IEnumerable<(string, string)>)Array.Empty<(string, string)>())
            .SelectMany(k => new[] { k, (k.Item2, k.Item1) })
            .ToHashSet();

    /// <summary>
    /// The context a quarter's later steps decide with once earlier ones
    /// have placed <paramref name="orders"/>: every pair a RouteOrder there
    /// opens (one this airline doesn't fly yet) joins
    /// StrategyContext.PairsOpenedThisQuarter, so no later step opens it
    /// again. The same context back when nothing new was opened.
    /// </summary>
    public static StrategyContext WithPairsOpenedBy(StrategyContext context, IEnumerable<QuarterOrder> orders)
    {
        var flown = context.CurrentRoutes.Select(r => QuarterEngine.NormalizedPairKey(r.Origin, r.Destination)).ToHashSet();
        var opened = orders.OfType<RouteOrder>()
            .Select(o => QuarterEngine.NormalizedPairKey(o.Origin, o.Destination))
            .Where(k => !flown.Contains(k))
            .Concat(context.PairsOpenedThisQuarter ?? (IEnumerable<(string, string)>)Array.Empty<(string, string)>())
            .ToHashSet();

        return opened.Count == (context.PairsOpenedThisQuarter?.Count ?? 0) ? context : context with { PairsOpenedThisQuarter = opened };
    }

    /// <summary>The accepts filter for a strategy that only ever opens routes inside its home region (ActOnOrderReasons): every swap and growth reason, and new-route reasons with both ends at home.</summary>
    public static Func<AircraftPurpose, bool> HomeRegionOnly(StrategyContext context) =>
        p => p.Kind != AircraftPurposeKind.NewRoute || (p.Origin.Region == context.HomeRegion && p.Destination.Region == context.HomeRegion);

    /// <summary>
    /// AI-type-swap follow-up (docs/AI_AIRCRAFT_TYPE_SWAP_DESIGN.md,
    /// proposed, tunable, not yet measured): a swap for an already-
    /// unprofitable route needs only a real, non-trivial improvement to
    /// be worth trying - the route already costs an action this quarter
    /// regardless (a fare cut is free, but the swap itself competes for
    /// the same budget check as everything else), so the bar stays low,
    /// just enough to rule out swapping over rounding noise.
    /// </summary>
    public static readonly Money ReactiveSwapMinimumProfitImprovement = Money.FromDollars(10_000);

    /// <summary>
    /// AI-type-swap follow-up (proposed, tunable, not yet measured): a
    /// swap for an already-*profitable* route needs a deliberately high
    /// bar - disrupting a healthy route (reset to 1 aircraft, fare reset
    /// to the computed default) has to be clearly worth it, not a
    /// coin-flip-sized edge. Applied as a fraction of the route's own
    /// current estimated profit, which is why this branch only ever runs
    /// when that figure is positive - see EvaluateTypeSwapCandidate.
    /// </summary>
    public const double ProactiveSwapMinimumProfitImprovementFraction = 0.5;

    /// <summary>
    /// The stops a route flies after a swap to <paramref name="type"/>
    /// (docs/MULTI_STOP_ROUTES_DESIGN.md): none when the type can fly the
    /// pair nonstop - dropping a stop frees its slot, which is how a
    /// chokepoint loses value as range improves - otherwise the route's
    /// current stops if the type can fly every leg, otherwise null (the
    /// type can't fly this route without stops the airline doesn't hold).
    /// </summary>
    public static StopList? SwapStops(Route route, AircraftType type) =>
        RoutePath.IsWithinRange(route.Origin, StopList.Empty, route.Destination, type)
            ? StopList.Empty
            : RoutePath.IsWithinRange(route.Origin, route.Stops, route.Destination, type)
                ? route.Stops
                : null;

    /// <summary>
    /// AI-type-swap follow-up: is there a meaningfully better-fitting
    /// aircraft type for a route this airline already operates? Reuses
    /// EstimatedRealProfit - the same real, lease-fee-aware,
    /// competition-derated profit figure FindMostProfitablePair already
    /// trusts for a structurally identical decision (best (pair,
    /// aircraft) by real profit) - so this inherits that function's own
    /// safety property (single-peaked in capacity *within one fixed
    /// pair*, never compared across pairs) rather than introducing new
    /// profit math. isReactive selects which threshold applies:
    /// ReactiveSwapMinimumProfitImprovement (a route already flagged as
    /// a problem needs only a real improvement) or
    /// ProactiveSwapMinimumProfitImprovementFraction of the route's own
    /// current profit (a healthy route needs a deliberately high bar to
    /// justify disrupting it). Excludes the route's own current type
    /// from candidates up front - AdjustRouteOrder would reject a
    /// same-type request anyway (docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md),
    /// so this never proposes a candidate the engine would refuse.
    ///
    /// allowLeaseOrBuy (DistressStrategy follow-up): true (default)
    /// considers every era-available type, requiring a lease/purchase
    /// when nothing's idle - the NetworkOptimizerStrategy/
    /// BalancedGrowthStrategy shape. false restricts candidates to types
    /// already sitting idle only - a distressed airline shouldn't be
    /// committing fresh capital (a lease's own recurring fee, or a
    /// purchase's upfront cost) specifically to enable a swap while
    /// already in financial trouble; reusing what's already on hand is a
    /// different, much safer risk profile than that decision.
    /// </summary>
    public static (AircraftType Type, Money ProfitDelta, bool UsesIdleUnit, bool CanBuyOutright)? EvaluateTypeSwapCandidate(
        StrategyContext context, RouteLoad load, IReadOnlySet<int> reservedUnitIds, bool isReactive, bool allowLeaseOrBuy = true)
    {
        var pair = context.DemandModel.ForPair(load.Route.Origin, load.Route.Destination);
        var currentProfit = EstimatedRealProfit(context, pair, load.Route.Aircraft, requiresLease: false, load.Route.Stops);

        // The proactive bar is a fraction of current profit, so it only
        // means something when that's positive. The caller checks the
        // route's *actual* profit, not this estimate - traced on 40 Hard
        // games, the estimate was negative in 36% of proactive swaps,
        // making the bar negative: 1,141 swaps went to a type estimated
        // worse than the current one, and 83% of swap-backs (a route
        // returning to the type it just left) involved one.
        if (!isReactive && currentProfit <= Money.Zero)
        {
            return null;
        }
        var idleTypeIds = context.OwnFleet.Idle
            .Where(u => !reservedUnitIds.Contains(u.Id))
            .Select(u => u.Type.Id)
            .ToHashSet(StringComparer.Ordinal);

        // Geopolitical-aircraft-restrictions follow-up: same idle-vs-acquire
        // split as FindMostProfitablePair - a non-idle candidate here could
        // end up bought outright or leased (TryProposeTypeSwap decides
        // which), so it needs to be legal for at least one of the two.
        var idleTypeCandidatePool = context.EraAvailableTypes.Where(type => idleTypeIds.Contains(type.Id));
        var acquireTypeCandidatePool = context.PurchasableOrEraTypes.Union(context.LeasableOrEraTypes).Where(type => !idleTypeIds.Contains(type.Id));
        var typeCandidatePool = idleTypeCandidatePool.Concat(acquireTypeCandidatePool);

        var candidates = typeCandidatePool
            .Where(type => type.Id != load.Route.Aircraft.Id && SwapStops(load.Route, type) is not null)
            .Where(type => allowLeaseOrBuy || idleTypeIds.Contains(type.Id))
            .Select(type =>
            {
                var usesIdleUnit = idleTypeIds.Contains(type.Id);
                var profit = EstimatedRealProfit(context, pair, type, requiresLease: !usesIdleUnit, SwapStops(load.Route, type)!.Value);
                return (Type: type, Profit: profit, UsesIdleUnit: usesIdleUnit);
            })
            .OrderByDescending(c => c.Profit.Cents)
            .ThenBy(c => c.Type.Id, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var best = candidates[0];
        var delta = best.Profit - currentProfit;

        // The proactive fraction only means something against a positive
        // current profit, which the guard above guarantees for that branch
        // - the reactive floor is a flat dollar amount specifically
        // because currentProfit can be zero or negative there, where a
        // fraction of it wouldn't be meaningful.
        var required = isReactive
            ? ReactiveSwapMinimumProfitImprovement
            : new Money((long)(currentProfit.Cents * ProactiveSwapMinimumProfitImprovementFraction));

        if (delta < required)
        {
            return null;
        }

        var canBuyOutright = context.AvailableCash is not null
            && CanPurchase(context, best.Type)
            && FinancialState.CanAfford(context.AvailableCash.Value, BaselineAi.ComfortableOrderCost(best.Type));

        return (best.Type, delta, best.UsesIdleUnit, canBuyOutright);
    }

    /// <summary>
    /// The passengers this airline could expect on one of its own routes
    /// with unlimited seats, from what a player sees of that route: the
    /// ones it really carried last quarter (BestAvailableCarried) plus its
    /// unmet demand (UnmetDemand - the ones it turned away, split with
    /// every rival on the pair).
    /// </summary>
    public static long ExpectedRouteDemand(StrategyContext context, Route route, long soloCarried)
    {
        var carried = BestAvailableCarried(route, soloCarried, context);
        return carried + UnmetDemand(context, route, carried);
    }

    /// <summary>
    /// Passengers a route would gain from more seats: none when it had
    /// empty seats last quarter (from rivals or thin demand); otherwise
    /// the ones it turned away (LastQuarterTurnedAwayByRoute - local
    /// passengers and connecting ones for whom this leg was the full one,
    /// docs/CONNECTING_PASSENGERS_DESIGN.md), split evenly with every
    /// rival on the pair, or without that record the pair's own local
    /// demand split the same way, less what it already carries.
    /// </summary>
    private static long UnmetDemand(StrategyContext context, Route route, long currentCarried)
    {
        if (currentCarried < route.SeatsPerQuarter)
        {
            return 0;
        }

        var pairKey = QuarterEngine.NormalizedPairKey(route.Origin, route.Destination);
        var rivalPresence = context.RivalPresenceByPairKey?.GetValueOrDefault(pairKey) ?? 0;

        return context.LastQuarterTurnedAwayByRoute is { } turnedAway
            ? turnedAway.GetValueOrDefault(pairKey) / (rivalPresence + 1)
            : Math.Max(0, context.DemandModel.ForPair(route.Origin, route.Destination).PassengersPerQuarter / (rivalPresence + 1) - currentCarried);
    }

    /// <summary>
    /// Swap-sizing follow-up (2026-11-25): how many aircraft of
    /// <paramref name="newType"/> a swap should put on the route - enough
    /// seats for the route's expected demand (ExpectedRouteDemand: what it
    /// carried plus what it turned away last quarter), at least 1, and
    /// never more than the route flies now (the engine's own limit on an
    /// AdjustRouteOrder). Sizing to demand rather than the old aircraft
    /// count is what stops a swap to a much bigger type from landing three
    /// widebodies on a route two narrowbodies used to fill - and counting
    /// turned-away passengers is what stops a full route from being
    /// re-fleeted smaller than its real market.
    /// </summary>
    public static int SwapTargetCount(StrategyContext context, RouteLoad load, AircraftType newType, StopList stops)
    {
        var seatsPerAircraft = new Route(load.Route.Origin, load.Route.Destination, newType, AircraftCount: 1, Stops: stops).SeatsPerQuarter;

        if (load.Route.AircraftCount <= 1 || seatsPerAircraft <= 0)
        {
            return 1;
        }

        var expected = ExpectedRouteDemand(context, load.Route, load.PassengersCarried);
        var needed = (int)Math.Min(int.MaxValue, (expected + seatsPerAircraft - 1) / seatsPerAircraft);

        return Math.Clamp(needed, 1, load.Route.AircraftCount);
    }

    /// <summary>
    /// AI-type-swap follow-up: builds the real order(s) for a winning
    /// EvaluateTypeSwapCandidate result. Unlike TryProposeCandidate, no
    /// gate-slot or city-wide-capacity reservation is needed at all - a
    /// swap targets a pair this airline already serves, claiming no new
    /// slot anywhere, and AdjustRouteOrder itself needs no slot check at
    /// the engine level either (docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md:
    /// the route can only ever hold flat or free capacity versus its old
    /// count, since a swap always resets to 1). Both the buy-outright and
    /// lease paths are deliberately fire-and-forget: neither AircraftOrder
    /// nor LeaseAircraftOrder delivers the same quarter it's submitted
    /// (leasing is two-phase now too, docs/AIRCRAFT_ACQUISITION_ROADMAP.md),
    /// so no AdjustRouteOrder is emitted yet in either case - once the
    /// unit is delivered and shows up idle, a later quarter's own
    /// re-evaluation naturally proposes the swap via the idle-unit path,
    /// with no separate cross-quarter "intent" tracking needed.
    ///
    /// Swap-sizing follow-up (2026-11-25): the swap is sized to the
    /// route's expected demand (SwapTargetCount), and so is the
    /// acquisition. With at least that many unreserved idle units of the
    /// new type on hand the swap happens now at that count; with fewer,
    /// the shortfall is bought or leased in one order (1 action) and the
    /// swap waits for delivery, when the idle-unit path sees enough units.
    /// While aircraft acquired for this route's swap are still on order or
    /// held on arrival (StrategyContext.InHandOrOnOrderFor), nothing more is
    /// proposed - the swap is under way, so a production line's wait never
    /// gets the same aircraft ordered twice. The order carries the swap as
    /// its reason (AircraftPurpose), so when the aircraft arrive
    /// ActOnOrderReasons makes the swap before anything else can take them.
    /// Buying several needs the comfortable cash for all of them, else they
    /// are leased. allowLeaseOrBuy false (DistressStrategy) never acquires:
    /// the swap uses whatever idle units are on hand, as many as needed.
    /// </summary>
    public static void TryProposeTypeSwap(
        StrategyContext context, RouteLoad load,
        (AircraftType Type, Money ProfitDelta, bool UsesIdleUnit, bool CanBuyOutright)? candidate,
        List<QuarterOrder> orders, HashSet<int> reservedUnitIds, ref int spent, bool allowLeaseOrBuy = true)
    {
        // Every path - swap now, buy, or lease - costs exactly 1 action:
        // the swap is the only one that touches the route this quarter,
        // since both AircraftOrder and LeaseAircraftOrder deliver later,
        // with the AdjustRouteOrder itself waiting for that delivery.
        if (candidate is null || spent + 1 > context.ActionCap)
        {
            return;
        }

        var type = candidate.Value.Type;
        var stops = SwapStops(load.Route, type)!.Value;
        var purpose = new AircraftPurpose(AircraftPurposeKind.TypeSwap, load.Route.Origin, load.Route.Destination);

        // A swap already under way on this route - aircraft arrived for it
        // (held, or swapping this quarter in ActOnOrderReasons) or still on
        // order - is left to finish. Ordering again here double-counted
        // aircraft the reasons step had already held, and the surplus sat
        // idle once the swap was done.
        if (context.InHandOrOnOrderFor(purpose) > 0)
        {
            return;
        }

        var target = SwapTargetCount(context, load, type, stops);
        var idleUnits = QuarterEngine.IdleUnitsForRoute(context.OwnFleet, type, load.Route.Origin, load.Route.Destination)
            .Where(u => !reservedUnitIds.Contains(u.Id))
            .ToList();

        if (idleUnits.Count >= target || (idleUnits.Count > 0 && !allowLeaseOrBuy))
        {
            var count = Math.Min(target, idleUnits.Count);

            foreach (var idleUnit in idleUnits.Take(count))
            {
                reservedUnitIds.Add(idleUnit.Id);
            }

            orders.Add(new AdjustRouteOrder(load.Route.Origin, load.Route.Destination, type, stops, count));
            spent += 1;
            return;
        }

        if (!allowLeaseOrBuy)
        {
            return;
        }

        var shortfall = target - idleUnits.Count;

        var canBuyAll = candidate.Value.CanBuyOutright
            && CanPurchase(context, type)
            && (shortfall == 1 || (context.AvailableCash is not null && FinancialState.CanAfford(context.AvailableCash.Value, BaselineAi.ComfortableOrderCost(type) * shortfall)));

        if (!canBuyAll && !CanLease(context, type))
        {
            return; // neither order would be accepted
        }

        // Leasing resolves next quarter (two-phase,
        // docs/AIRCRAFT_ACQUISITION_ROADMAP.md), possibly only in part when
        // the type's lease pool is contested; a later quarter's
        // re-evaluation then leases the rest of the shortfall.
        orders.Add(canBuyAll ? new AircraftOrder(type, Quantity: shortfall, purpose) : new LeaseAircraftOrder(type, Quantity: shortfall, purpose));
        spent += 1; // no AdjustRouteOrder yet - nothing to assign until delivery
    }

    /// <summary>
    /// Can this airline buy <paramref name="type"/> new right now
    /// (StrategyContext.PurchasableOrEraTypes)? A type out of production or
    /// under a trade restriction can't be bought, though it may still be
    /// leasable - an AircraftOrder for it is rejected by the engine.
    /// </summary>
    public static bool CanPurchase(StrategyContext context, AircraftType type) =>
        context.PurchasableOrEraTypes.Any(t => t.Id == type.Id);

    /// <summary>Can this airline lease <paramref name="type"/> right now (StrategyContext.LeasableOrEraTypes)?</summary>
    public static bool CanLease(StrategyContext context, AircraftType type) =>
        context.LeasableOrEraTypes.Any(t => t.Id == type.Id);

    /// <summary>M55 (proposed, tunable) — a route shrunk within this many quarters of context.QuarterNumber is excluded from being picked as "best performing" to grow. See RecentlyShrunkPairKeys.</summary>
    public const int GrowthCooldownQuarters = 2;

    /// <summary>M55 (proposed, tunable) — a pair closed within this many quarters of context.QuarterNumber is excluded from every new-pair search. See RecentlyClosedPairKeys.</summary>
    public const int ReopenCooldownQuarters = 2;

    /// <summary>
    /// M55: every pair this airline shrunk (CloseRouteOrder with
    /// AircraftCount left &gt; 0) within GrowthCooldownQuarters of the
    /// current quarter - the real fix for the oscillation M43 traced
    /// (shrinking a route mechanically raises its own load factor, so a
    /// route shrunk one quarter could rank as "best performing" again the
    /// very next and get grown right back). A no-op (empty set, same
    /// permissive-default convention as every other nullable
    /// StrategyContext field) when RouteHistoryByPair is null.
    /// </summary>
    public static IReadOnlySet<(string, string)> RecentlyShrunkPairKeys(StrategyContext context, int cooldownQuarters)
    {
        if (context.RouteHistoryByPair is null)
        {
            return new HashSet<(string, string)>();
        }

        return context.RouteHistoryByPair
            .Where(kv => kv.Value.LastShrunkQuarter is not null && context.QuarterNumber - kv.Value.LastShrunkQuarter.Value < cooldownQuarters)
            .Select(kv => kv.Key)
            .ToHashSet();
    }

    /// <summary>
    /// M55: every pair this airline closed entirely (CloseRouteOrder down
    /// to AircraftCount 0) within ReopenCooldownQuarters of the current
    /// quarter - stops a demand-only new-pair search (RapidExpansionStrategy's
    /// own, the "known, accepted risk" M54 named but didn't fix) from
    /// immediately re-proposing a pair the shared toolkit just closed for
    /// real, structural reasons. A no-op (empty set) when
    /// RouteHistoryByPair is null.
    /// </summary>
    public static IReadOnlySet<(string, string)> RecentlyClosedPairKeys(StrategyContext context, int cooldownQuarters)
    {
        if (context.RouteHistoryByPair is null)
        {
            return new HashSet<(string, string)>();
        }

        return context.RouteHistoryByPair
            .Where(kv => kv.Value.LastClosedQuarter is not null && context.QuarterNumber - kv.Value.LastClosedQuarter.Value < cooldownQuarters)
            .Select(kv => kv.Key)
            .ToHashSet();
    }

    /// <summary>
    /// AI-type-swap follow-up (docs/AI_AIRCRAFT_TYPE_SWAP_DESIGN.md,
    /// confirmed starting point) — double GrowthCooldownQuarters/
    /// ReopenCooldownQuarters's own 2, since a type swap is a bigger
    /// disruption than a same-type grow/shrink (resets AircraftCount to
    /// 1 and resets FareOverride to the computed default), so it
    /// warrants a longer stabilize-and-prove-itself window before being
    /// reconsidered. See RecentlySwappedPairKeys.
    /// </summary>
    public const int TypeSwapCooldownQuarters = 4;

    /// <summary>
    /// AI-type-swap follow-up: every pair this airline swapped the type
    /// of (AdjustRouteOrder) within cooldownQuarters of the current
    /// quarter - excluded from further swap consideration, reactive or
    /// proactive, until it's had real time to prove the new type out
    /// with fresh data. Same permissive-default convention as
    /// RecentlyShrunkPairKeys/RecentlyClosedPairKeys - a no-op (empty
    /// set) when RouteHistoryByPair is null.
    /// </summary>
    public static IReadOnlySet<(string, string)> RecentlySwappedPairKeys(StrategyContext context, int cooldownQuarters)
    {
        if (context.RouteHistoryByPair is null)
        {
            return new HashSet<(string, string)>();
        }

        return context.RouteHistoryByPair
            .Where(kv => kv.Value.LastTypeSwapQuarter is not null && context.QuarterNumber - kv.Value.LastTypeSwapQuarter.Value < cooldownQuarters)
            .Select(kv => kv.Key)
            .ToHashSet();
    }

    /// <summary>
    /// M44: true, and correctly oriented, only if at least one side of
    /// candidate is a valid origin. GravityDemandModel.AllPairs's own
    /// canonical Origin/Destination assignment is alphabetical by city
    /// id, entirely unrelated to which side the airline can legally
    /// originate a new route from - every new-pair search needs to
    /// re-orient the winning candidate before building a RouteOrder from
    /// it, not just filter candidates out. When both sides already
    /// qualify (e.g. a direct pair between the home city and an
    /// already-served city with no route between them yet), keeps
    /// AllPairs's own canonical Origin as Origin - an arbitrary but
    /// deterministic tie-break.
    ///
    /// The false path (neither side qualifies) is a real safety net, not
    /// dead code - every real search site today already filters its own
    /// candidates by this exact same "either side" check before ever
    /// calling this method, so it's not exercised by any current test
    /// (confirmed via the coverage report, not assumed), but a public
    /// helper validating its own invariant rather than trusting every
    /// future caller to have pre-filtered is the correct, legible
    /// failure mode - silently returning a wrongly-oriented pair would
    /// be worse.
    /// </summary>
    public static bool TryOrientFromValidOrigin(PairDemand pair, IReadOnlySet<string> validOriginCityIds, out City origin, out City destination)
    {
        if (validOriginCityIds.Contains(pair.Origin.Id))
        {
            origin = pair.Origin;
            destination = pair.Destination;
            return true;
        }

        if (validOriginCityIds.Contains(pair.Destination.Id))
        {
            origin = pair.Destination;
            destination = pair.Origin;
            return true;
        }

        origin = pair.Origin;
        destination = pair.Destination;
        return false;
    }

    /// <summary>
    /// The best unserved pair touching a gateway city this airline already
    /// holds an unused slot at - checked ahead of a general new-pair
    /// search so a contested negotiation win actually gets exploited
    /// instead of stranding cash spent to win it while more bids keep
    /// going out for other gateways (the regional-balance investigation's
    /// own diagnosed root cause: one traced game had an airline win 6
    /// gateway negotiations across 11 quarters and open a route at none
    /// of them). "Unused" means AvailableSlotsByCity shows a positive
    /// balance there (M33: this airline's own remaining slot count) *and*
    /// no current route already touches that city - a gateway this
    /// airline is already flying through doesn't need this priority
    /// boost, the existing "grow best-performing route" step already
    /// covers that. Searches only reachable-by-idle-fleet pairs, matching
    /// every other new-pair search's own idle-first convention; callers
    /// fall back to their own general search when this returns null,
    /// exactly as before this method existed. Returns null (not "no
    /// priority") when AvailableSlotsByCity itself is null - a caller
    /// that doesn't populate real slot data has nothing to prioritize,
    /// same permissive-default convention as every other nullable
    /// StrategyContext field.
    ///
    /// M44: a won slot doesn't grant "start a route from nowhere" rights
    /// either - the returned pair still needs its *other* endpoint (or
    /// the won city itself) to be a valid origin. Callers use
    /// TryOrientFromValidOrigin on the returned Pair before building a
    /// RouteOrder from it - this method doesn't orient itself, since some
    /// callers (the M43 priority-boost's own two proof tests) inspect
    /// Pair.Origin/Destination directly against AllPairs's own canonical
    /// ordering.
    ///
    /// Also filtered on CanOpenNow: the won city has a slot by definition,
    /// but the pair's other endpoint may be a gateway with no slot or a
    /// city with no capacity left.
    /// </summary>
    public static (PairDemand Pair, AircraftType Aircraft)? FindBestUnservedPairTouchingWonSlot(
        StrategyContext context, IReadOnlySet<int> reservedUnitIds,
        Dictionary<string, int>? slotsReservedByCity = null, Dictionary<string, int>? citySpendReservedByCity = null)
    {
        slotsReservedByCity ??= new Dictionary<string, int>();
        citySpendReservedByCity ??= new Dictionary<string, int>();
        if (context.AvailableSlotsByCity is null)
        {
            return null;
        }

        var touchedCityIds = context.CurrentRoutes
            .SelectMany(r => new[] { r.Origin.Id, r.Destination.Id })
            .ToHashSet(StringComparer.Ordinal);

        var wonUnusedCityIds = context.AvailableSlotsByCity
            .Where(kv => kv.Value > 0 && !touchedCityIds.Contains(kv.Key))
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.Ordinal);

        if (wonUnusedCityIds.Count == 0)
        {
            return null;
        }

        var validOriginCityIds = ValidOriginCityIds(context);

        var served = ServedPairKeys(context);

        var candidateTypes = context.OwnFleet.Idle
            .Where(u => !reservedUnitIds.Contains(u.Id))
            .Select(u => u.Type)
            .Distinct()
            .ToList();

        var best = candidateTypes
            .SelectMany(type => context.DemandModel.AllPairs(context.AllCities)
                .Where(p => wonUnusedCityIds.Contains(p.Origin.Id) || wonUnusedCityIds.Contains(p.Destination.Id))
                .Where(p => validOriginCityIds.Contains(p.Origin.Id) || validOriginCityIds.Contains(p.Destination.Id))
                .Where(p => !served.Contains((p.Origin.Id, p.Destination.Id)))
                .Where(p => p.DistanceKm <= type.RangeKm)
                .Where(p => CanOpenNow(context, p, validOriginCityIds, slotsReservedByCity, citySpendReservedByCity))
                .Select(p => (Pair: p, Aircraft: type)))
            .OrderByDescending(c => c.Pair.PassengersPerQuarter)
            .ThenBy(c => c.Pair.Origin.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Pair.Destination.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Aircraft.Id, StringComparer.Ordinal)
            .FirstOrDefault();

        return best.Pair is null ? null : (best.Pair, best.Aircraft);
    }

    /// <summary>
    /// M45: the shared, ownerless capacity balance for every non-gateway
    /// city with a modeled AutoCapacity - each such city's AutoCapacity
    /// minus the AircraftCount every airline's current routes commit
    /// there, combined. Unlike LandingRightsBoard.AvailableSlotsByCity,
    /// this has no per-airline owner; it's the same number for whichever
    /// airline asks. The caller must recompute this fresh immediately
    /// before each airline's own QuarterEngine.RunQuarter call within a
    /// quarter (from routesByAirline as it stands at that point), or
    /// multiple airlines could each independently see spare room and
    /// collectively overshoot a hard cap - see QuarterEngine's own
    /// cityWideSlotsRemaining doc comment.
    /// </summary>
    /// <param name="capacityBonusByCity">
    /// M46: extra slots each city has earned via periodic, demand-driven
    /// expansion (see CityCapacityBoard) — null (the default) preserves
    /// every pre-existing caller's exact behavior.
    /// </param>
    public static IReadOnlyDictionary<string, int> ComputeCityWideSlotsRemaining(
        IReadOnlyDictionary<string, IReadOnlyList<Route>> routesByAirline, IReadOnlyList<City> cities,
        IReadOnlyDictionary<string, int>? capacityBonusByCity = null)
    {
        var used = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var routes in routesByAirline.Values)
        {
            foreach (var route in routes)
            {
                used[route.Origin.Id] = used.GetValueOrDefault(route.Origin.Id) + route.AircraftCount;
                used[route.Destination.Id] = used.GetValueOrDefault(route.Destination.Id) + route.AircraftCount;
            }
        }

        return cities
            .Where(c => c.AutoCapacity is not null)
            .ToDictionary(
                c => c.Id,
                c => Math.Max(0, c.AutoCapacity!.Value + (capacityBonusByCity?.GetValueOrDefault(c.Id) ?? 0) - used.GetValueOrDefault(c.Id)),
                StringComparer.Ordinal);
    }

    /// <summary>
    /// M45: true when cityWideSlotsRemaining is null (permissive), or
    /// there's still room left at every AutoCapacity-modeled endpoint of
    /// origin/destination, net of what this same planning pass has
    /// already reserved. Mirrors BaselineAi.HasSlotAtEveryGateway's own
    /// shape exactly, for the ownerless non-gateway mechanic instead of
    /// the negotiated gateway one.
    /// </summary>
    public static bool HasRoomAtEveryCity(City origin, City destination, IReadOnlyDictionary<string, int>? cityWideSlotsRemaining, Dictionary<string, int> citySpendReservedThisPass)
    {
        if (cityWideSlotsRemaining is null)
        {
            return true;
        }

        return new[] { origin, destination }
            .Where(c => c.AutoCapacity is not null)
            .All(c => cityWideSlotsRemaining.GetValueOrDefault(c.Id) - citySpendReservedThisPass.GetValueOrDefault(c.Id) > 0);
    }

    /// <summary>
    /// Whether this airline could open <paramref name="pair"/> this quarter:
    /// one endpoint is a valid origin (network contiguity), the airline has
    /// a free slot at every gateway endpoint, and every capacity-limited
    /// endpoint city has room - the same three checks the strategies apply
    /// before submitting a RouteOrder, net of whatever this same planning
    /// pass has already reserved. Every new-route search filters on this
    /// *before* ranking, so the AI picks the best route it can actually
    /// open. Before it did, a 40-game measurement found 91% of searches'
    /// top picks couldn't be opened, and the AI simply did nothing for that
    /// step - even though a profitable openable route existed 81% of the
    /// time (docs/BASELINE_AI_ROADMAP.md, "Only search routes that can be
    /// opened now").
    /// </summary>
    /// <param name="stops">Refuelling stops the route would make (docs/MULTI_STOP_ROUTES_DESIGN.md) - each needs a free slot too.</param>
    public static bool CanOpenNow(
        StrategyContext context, PairDemand pair, IReadOnlySet<string> validOriginCityIds,
        Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity, StopList stops = default) =>
        TryOrientFromValidOrigin(pair, validOriginCityIds, out var origin, out var destination)
        && BaselineAi.HasSlotAtEveryGateway(origin, destination, context.AvailableSlotsByCity, slotsReservedByCity, stops)
        && HasRoomAtEveryCity(origin, destination, context.CityWideSlotsRemaining, citySpendReservedByCity);

    /// <summary>M45: the AutoCapacity-modeled sibling of BaselineAi.ReserveSlots.</summary>
    public static void ReserveCityWideSlots(City origin, City destination, Dictionary<string, int> citySpendReservedThisPass)
    {
        foreach (var city in new[] { origin, destination }.Where(c => c.AutoCapacity is not null))
        {
            citySpendReservedThisPass[city.Id] = citySpendReservedThisPass.GetValueOrDefault(city.Id) + 1;
        }
    }

    /// <summary>
    /// docs/OPEN_WORK.md's filler-seat investigation: the straight-line
    /// distance from the *nearest* city this airline's own network already
    /// touches (every city any of its current routes serves, plus its own
    /// home city) to <paramref name="candidate"/> — the "how far would we
    /// have to reach" a gateway-relevance filter needs. Traced a real
    /// bankrupt game directly: with no such filter, a cross-region-first
    /// gateway search bids on literally every gateway on Earth in
    /// demand-weight order, home region's own last, regardless of whether
    /// the airline has any plausible way to use a slot that far away yet.
    /// </summary>
    public static double DistanceFromNetworkKm(StrategyContext context, City candidate) =>
        context.CurrentRoutes
            .SelectMany(r => new[] { r.Origin, r.Destination })
            .Append(context.HomeCity)
            .Min(c => GreatCircle.DistanceKm(c, candidate));

    /// <summary>
    /// The longest range among every aircraft type this era makes
    /// available — not restricted to the airline's own currently-owned
    /// fleet, since a gateway negotiation is a long-lead-time bet
    /// (2-4 quarters to resolve, CLAUDE.md) the airline could plausibly
    /// back with something it leases/orders later, not necessarily what's
    /// idle today. Zero when nothing is available (degenerate; nothing
    /// will pass a "within this range" filter, which is the safe
    /// direction to fail in).
    /// </summary>
    public static double MaxEraAircraftRangeKm(StrategyContext context) =>
        context.EraAvailableTypes.Count == 0 ? 0 : context.EraAvailableTypes.Max(a => a.RangeKm);

    /// <summary>
    /// M45: the best gateway with idle-expired, contestable inventory this
    /// airline hasn't already spent real money pursuing (same
    /// CitiesAlreadyPursuedForNegotiation exclusion every other
    /// negotiation-target search already applies) - lets AI-vs-AI play
    /// actually reach the idle-then-recontestable mechanic instead of it
    /// only ever being reachable by a human player submitting a
    /// NegotiationOrder by hand (CLAUDE.md: the sim never runs with fewer
    /// than 4 competing networks, so a mechanic invisible to AI is a real
    /// gap). Deliberately the same "single best candidate, no fallback
    /// search" shape as FindBestUnservedGateway - deeper tuning (weighing
    /// an idle-contest bid against a fresh-expansion bid) is a follow-on.
    /// Returns null when IdleContestableSlotsByCity itself is null - a
    /// caller that doesn't populate it has nothing to target, same
    /// permissive-default convention as every other nullable
    /// StrategyContext field.
    ///
    /// Multi-stop routes follow-up (docs/MULTI_STOP_ROUTES_DESIGN.md): only
    /// a gateway the airline could fly a profitable nonstop route to
    /// (HasProfitableNonstopRouteTo) - a refuelling stop it needs is bid on
    /// through FindStopNeededByBestMultiStopPlan instead. Traced without
    /// this: every chokepoint bid with no plan behind it came from here
    /// (461 of 1,008 across 60 Hard games), passing idle refuelling-stop
    /// slots from one airline that couldn't use them to another.
    /// </summary>
    public static City? FindBestIdleContestableGateway(StrategyContext context)
    {
        if (context.IdleContestableSlotsByCity is null)
        {
            return null;
        }

        var alreadyPursued = CitiesAlreadyPursuedForNegotiation(context);
        var cityById = context.AllCities.ToDictionary(c => c.Id, StringComparer.Ordinal);

        return context.IdleContestableSlotsByCity
            .Where(kv => kv.Value > 0 && !alreadyPursued.Contains(kv.Key))
            .Select(kv => cityById[kv.Key])
            .Where(c => HasProfitableNonstopRouteTo(context, c))
            .OrderByDescending(c => c.DemandWeight)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public static void NegotiateOrBorrow(StrategyContext context, City? bestGateway, List<QuarterOrder> orders, ref int spent)
    {
        if (bestGateway is null || spent + 1 > context.ActionCap)
        {
            return;
        }

        var canAffordNow = context.AvailableCash is null || FinancialState.CanAfford(context.AvailableCash.Value, BaselineAi.NegotiationBidAmount);

        if (canAffordNow)
        {
            orders.Add(new NegotiationOrder(bestGateway, BaselineAi.NegotiationBidAmount));
            spent += 1;
        }
        else if (context.AvailableCash is not null && context.CurrentDebtBalance is not null)
        {
            var shortfall = BaselineAi.NegotiationBidAmount - context.AvailableCash.Value;
            var ceilingHeadroom = FinancialResolver.RemainingBorrowingCapacity(context.CurrentDebtBalance.Value);

            if (FinancialState.CanAfford(ceilingHeadroom, shortfall))
            {
                orders.Add(new RefinanceOrder(shortfall));
            }
        }
    }

    /// <summary>
    /// M54: the best-available real-world carried figure for a route —
    /// LastQuarterSeatsCarriedByRoute's own real, competitively-resolved
    /// number when one exists (a contested route, where the solo
    /// estimate below is wrong), otherwise soloCarried (RouteEvaluator's
    /// own solo-carrier estimate, already accurate for an uncontested
    /// route since there's no rival to split demand with). Shared by
    /// every profitability check in this file so they never disagree on
    /// which number is "real."
    ///
    /// M58: internal, not private - NetworkOptimizerStrategy's own
    /// Suitability needs the exact same "real profit" figure everything
    /// else in this file already agrees on.
    /// </summary>
    internal static long BestAvailableCarried(Route route, long soloCarried, StrategyContext context)
    {
        if (context.LastQuarterSeatsCarriedByRoute is null)
        {
            return soloCarried;
        }

        var key = QuarterEngine.NormalizedPairKey(route.Origin, route.Destination);
        return context.LastQuarterSeatsCarriedByRoute.TryGetValue(key, out var real) ? real : soloCarried;
    }

    /// <summary>
    /// The estimated quarterly profit one more aircraft would add to an
    /// existing route: the extra passengers it would carry, at the route's
    /// own fare, less that aircraft's own operating and salary cost (and a
    /// lease fee when requiresLease). Only a full route gains passengers:
    /// one with empty seats (from rivals or thin demand) gains nothing from
    /// more.
    ///
    /// The extra passengers are the ones this route turned away last
    /// quarter (LastQuarterTurnedAwayByRoute - local passengers and
    /// connecting ones for whom this leg was the full one, so a hub leg's
    /// overflow connections count; docs/CONNECTING_PASSENGERS_DESIGN.md),
    /// split evenly with every rival on the pair as EstimatedRealProfit
    /// assumes, up to the added seats. Without that record (a caller that
    /// never supplied it) it falls back to the pair's own local demand the
    /// same way. A route with no unmet demand gains no passengers, so the
    /// aircraft's cost makes this negative.
    /// </summary>
    public static Money MarginalProfitOfAnotherAircraft(StrategyContext context, Route route, bool requiresLease)
    {
        var pair = context.DemandModel.ForPair(route.Origin, route.Destination);
        var currentCarried = BestAvailableCarried(route, Math.Min(pair.PassengersPerQuarter, route.SeatsPerQuarter), context);
        var addedSeats = (route with { AircraftCount = route.AircraftCount + 1 }).SeatsPerQuarter - route.SeatsPerQuarter;
        var extraCarried = Math.Min(UnmetDemand(context, route, currentCarried), addedSeats);

        return FareCalculator.EstimatedProfit(route with { AircraftCount = 1 }, extraCarried, includeLeaseFee: requiresLease);
    }

    /// <summary>
    /// Shared "grow an existing route" step (Balanced Growth, Network
    /// Optimizer, Rapid Expansion), 2026-10-24. Idle aircraft come first:
    /// among routes that can take another aircraft right now (a free slot at
    /// every endpoint and stop, not shrunk within GrowthCooldownQuarters),
    /// those flying a type this airline has idle are ranked by
    /// MarginalProfitOfAnotherAircraft, and the best profitable one gets an
    /// idle unit. Only when no idle unit has a profitable home is a new
    /// aircraft bought - or, when buying isn't comfortably affordable,
    /// leased (its fee counted) - for the best profitable route.
    /// regionsNotYetLed keeps the win-condition tier FindBestPerformingRoute
    /// had: a route touching a region not yet led ranks first.
    ///
    /// Replaces each strategy's single-candidate pick, which ranked routes
    /// by load factor - nearly every route sits at 100%, so the alphabetical
    /// tie-break chose - and did nothing whenever that one route was
    /// slot-blocked. Traced on 10 Hard games: 83% of grow decisions did
    /// nothing while 26 of an airline's 46 routes could take another
    /// aircraft and ~10 aircraft sat idle.
    /// </summary>
    /// <param name="cashComfortMultiplier">How many times an aircraft's price the airline must hold before buying one outright - each strategy's own existing threshold.</param>
    public static void GrowExistingRoute(
        StrategyContext context, List<QuarterOrder> orders, ref int spent,
        HashSet<int> reservedUnitIds, Dictionary<string, int> slotsReservedByCity, Dictionary<string, int> citySpendReservedByCity,
        int cashComfortMultiplier, IReadOnlySet<Region>? regionsNotYetLed = null)
    {
        if (spent + 1 > context.ActionCap)
        {
            return;
        }

        var excluded = RecentlyShrunkPairKeys(context, GrowthCooldownQuarters);
        var growable = context.CurrentRoutes
            .Where(r => !excluded.Contains(QuarterEngine.NormalizedPairKey(r.Origin, r.Destination))
                && BaselineAi.HasSlotAtEveryGateway(r.Origin, r.Destination, context.AvailableSlotsByCity, slotsReservedByCity, r.Stops)
                && HasRoomAtEveryCity(r.Origin, r.Destination, context.CityWideSlotsRemaining, citySpendReservedByCity))
            .ToList();

        Route? Best(IEnumerable<Route> candidates, bool requiresLease) => candidates
            .Select(r => (Route: r, Gain: MarginalProfitOfAnotherAircraft(context, r, requiresLease)))
            .Where(x => x.Gain.Cents > 0)
            .OrderByDescending(x => regionsNotYetLed is not null && (regionsNotYetLed.Contains(x.Route.Origin.Region) || regionsNotYetLed.Contains(x.Route.Destination.Region)))
            .ThenByDescending(x => x.Gain.Cents)
            .ThenBy(x => x.Route.Origin.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Route.Destination.Id, StringComparer.Ordinal)
            .Select(x => x.Route)
            .FirstOrDefault();

        var idleUnits = context.OwnFleet.Idle.Where(u => !reservedUnitIds.Contains(u.Id)).OrderBy(u => u.Id).ToList();
        var forIdle = Best(growable.Where(r => idleUnits.Any(u => u.Type.Id == r.Aircraft.Id)), requiresLease: false);

        if (forIdle is not null)
        {
            orders.Add(new RouteOrder(forIdle.Origin, forIdle.Destination, forIdle.Aircraft, forIdle.Stops));
            reservedUnitIds.Add(QuarterEngine.IdleUnitsForRoute(context.OwnFleet, forIdle.Aircraft, forIdle.Origin, forIdle.Destination).First(u => !reservedUnitIds.Contains(u.Id)).Id);
            BaselineAi.ReserveSlots(forIdle.Origin, forIdle.Destination, slotsReservedByCity, forIdle.Stops);
            ReserveCityWideSlots(forIdle.Origin, forIdle.Destination, citySpendReservedByCity);
            spent += 1;
            return;
        }

        // An aircraft already acquired to grow a route - on order, or
        // arrived and held - is placed by ActOnOrderReasons: ordering
        // another for the same route would only double the order.
        var acquirable = growable.Where(r => context.InHandOrOnOrderFor(GrowPurpose(r)) == 0).ToList();

        var toBuy = context.AvailableCash is null ? null : Best(acquirable.Where(r =>
            (context.PurchasableTypes is null || context.PurchasableTypes.Contains(r.Aircraft))
            && FinancialState.CanAfford(context.AvailableCash.Value, r.Aircraft.Cost * cashComfortMultiplier)), requiresLease: false);

        if (toBuy is not null)
        {
            // Delivered idle; ActOnOrderReasons places it on this route.
            orders.Add(new AircraftOrder(toBuy.Aircraft, Quantity: 1, GrowPurpose(toBuy)));
            spent += 1;
            return;
        }

        var toLease = Best(acquirable.Where(r => context.LeasableTypes is null || context.LeasableTypes.Contains(r.Aircraft)), requiresLease: true);

        if (toLease is not null)
        {
            // Leasing resolves next quarter (two-phase,
            // docs/AIRCRAFT_ACQUISITION_ROADMAP.md) - 1 action, no paired
            // RouteOrder; the unit shows up idle and ActOnOrderReasons
            // places it on this route.
            orders.Add(new LeaseAircraftOrder(toLease.Aircraft, Quantity: 1, GrowPurpose(toLease)));
            spent += 1;
        }

        static AircraftPurpose GrowPurpose(Route route) => new(AircraftPurposeKind.GrowRoute, route.Origin, route.Destination);
    }

    /// <summary>
    /// Marketing redesign (docs/OPEN_WORK.md, 2026-09-24): proposes the
    /// single marketing campaign - one route-targeted RouteMarketingOrder,
    /// or one NetworkMarketingOrder - with the largest estimated net gain
    /// this quarter, and only when that gain is positive and the campaign
    /// is affordable. Otherwise a no-op, as it also is when
    /// RivalCountByServedRoute is null (no visibility into which routes
    /// are contested, the same permissive-default convention as every
    /// other nullable StrategyContext field) or the action budget is spent.
    ///
    /// Why value-based: the previous trigger (M52, retargeted by M53/M54)
    /// only ever marketed a route that was both unprofitable and contested,
    /// on the premise that CompetitiveMarket's boost never applies to an
    /// uncontested pair. That premise stopped being true at M47 round 2,
    /// which gave an uncontested pair a real demand boost into the route's
    /// spare seats - and the AI was never updated. Measured across 40 full
    /// sweep games: 2.0% of route-quarters were unprofitable, 0.46% were
    /// contested, and none were both, so the old trigger never fired once.
    /// Uncontested routes are 99.5% of the network, and when one has empty
    /// seats a campaign can pay for itself several times over.
    ///
    /// It also replaces M58's give-up rule (stop marketing a route after
    /// four consecutive unprofitable quarters). That rule existed because
    /// the old trigger kept re-spending on routes marketing couldn't help;
    /// a campaign that doesn't pay back now simply never clears this
    /// method's own net-gain check, whatever the route's history.
    /// </summary>
    public static void ApplyMarketingCampaign(StrategyContext context, List<QuarterOrder> orders, ref int spent)
    {
        if (context.RivalCountByServedRoute is null || spent + 1 > context.ActionCap)
        {
            return;
        }

        var routeLoads = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel)
            .OrderBy(load => load.Route.Origin.Id, StringComparer.Ordinal)
            .ThenBy(load => load.Route.Destination.Id, StringComparer.Ordinal);

        Route? bestRoute = null;
        var bestRouteNet = Money.Zero;
        var networkGain = Money.Zero;

        foreach (var load in routeLoads)
        {
            var demand = context.DemandModel.ForPair(load.Route.Origin, load.Route.Destination).PassengersPerQuarter;
            var rivals = context.RivalCountByServedRoute.GetValueOrDefault(QuarterEngine.NormalizedPairKey(load.Route.Origin, load.Route.Destination));
            var routeCost = MarketingCostCalculator.RouteCampaignCost(demand);
            var routeNet = EstimatedCampaignGain(context, load, demand, rivals, CompetitiveMarket.RouteCampaignBoost) - routeCost;

            // Strictly greater, over a stable id order, so an exact tie
            // always goes to the same route.
            if (routeNet > bestRouteNet && CanAffordCampaign(context, routeCost))
            {
                bestRoute = load.Route;
                bestRouteNet = routeNet;
            }

            networkGain += EstimatedCampaignGain(context, load, demand, rivals, CompetitiveMarket.NetworkCampaignBoost);
        }

        var networkCost = MarketingCostCalculator.NetworkCampaignCost(context.CurrentRoutes.Count);
        var networkNet = networkGain - networkCost;
        var networkWorthwhile = networkNet > Money.Zero && CanAffordCampaign(context, networkCost);

        if (bestRoute is not null && (!networkWorthwhile || bestRouteNet >= networkNet))
        {
            orders.Add(new RouteMarketingOrder(bestRoute.Origin, bestRoute.Destination));
            spent += 1;
        }
        else if (networkWorthwhile)
        {
            orders.Add(new NetworkMarketingOrder());
            spent += 1;
        }
    }

    /// <summary>
    /// The extra profit one quarter's campaign at <paramref name="boost"/>
    /// (CompetitiveMarket's own RouteCampaignBoost/NetworkCampaignBoost)
    /// is estimated to bring this route, mirroring CompetitiveMarket's two
    /// effects. Uncontested: demand grows by boost × pair demand, capped at
    /// the route's spare seats. Contested: this airline's share grows from
    /// 1/(rivals+1) to (1+boost)/(rivals+1+boost) - assuming rivals of
    /// equal weight, since the AI only knows how many there are - also
    /// capped at spare seats. Spare seats use last quarter's real carried
    /// passengers when available (BestAvailableCarried). Operating cost is
    /// charged on seats flown, not passengers (FareCalculator.EstimatedProfit),
    /// so the gain is purely the extra passengers' revenue.
    /// </summary>
    private static Money EstimatedCampaignGain(StrategyContext context, RouteLoad load, long demand, int rivals, double boost)
    {
        var carried = BestAvailableCarried(load.Route, load.PassengersCarried, context);
        var spareSeats = Math.Max(0L, load.SeatsPerQuarter - carried);
        var potentialExtra = rivals == 0
            ? demand * boost
            : demand * ((1 + boost) / (rivals + 1 + boost) - 1.0 / (rivals + 1));
        var extra = Math.Min(spareSeats, Math.Max(0L, (long)Math.Round(potentialExtra, MidpointRounding.AwayFromZero)));

        return FareCalculator.EstimatedProfit(load.Route, carried + extra) - FareCalculator.EstimatedProfit(load.Route, carried);
    }

    private static bool CanAffordCampaign(StrategyContext context, Money cost) =>
        context.AvailableCash is null || FinancialState.CanAfford(context.AvailableCash.Value, cost);

    /// <summary>
    /// M44: plain demand-ranked search for the best unserved pair this
    /// aircraft type can reach, respecting network contiguity - used by
    /// ApplyManagementToolkit's own stranded-unit check. A unit that could
    /// only reach a non-contiguous pair correctly counts as stranded:
    /// winning a gateway slot doesn't grant route rights from a city the
    /// airline has no presence near.
    /// </summary>
    private static PairDemand? FindBestUnservedPairFromValidOrigin(StrategyContext context, IReadOnlySet<string> validOriginCityIds, AircraftType aircraft)
    {
        var served = ServedPairKeys(context);

        return context.DemandModel.AllPairs(context.AllCities)
            .Where(p => !served.Contains((p.Origin.Id, p.Destination.Id)))
            .Where(p => p.DistanceKm <= aircraft.RangeKm)
            .Where(p => validOriginCityIds.Contains(p.Origin.Id) || validOriginCityIds.Contains(p.Destination.Id))
            .OrderByDescending(p => p.PassengersPerQuarter)
            .ThenBy(p => p.Origin.Id, StringComparer.Ordinal)
            .ThenBy(p => p.Destination.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>
    /// M50 (proposed, tunable) — hire only when cash comfortably clears
    /// this multiple of FinancialResolver.ExecutiveHiringCost, mirroring
    /// BaselineAi.AircraftOrderCashComfortMultiplier's own precedent
    /// exactly: never gets its own HireExecutiveOrder rejected, and keeps
    /// margin for the new recurring ExecutiveSalaryPerQuarter this hire
    /// commits to, not just the one-time cost.
    /// </summary>
    internal const int ExecutiveHireCashComfortMultiplier = 3;

    /// <summary>
    /// NetworkOptimizerStrategy follow-up (proposed, tunable) - a real
    /// per-quarter/per-line-item diagnostic found a plateaued, no-longer-
    /// growing network running a small but *structurally flat* net loss
    /// (-$3.0M to -$3.7M/quarter, barely moving) for 30+ consecutive
    /// quarters before finally exhausting cash - Revenue and OperatingCost
    /// nearly perfectly balanced, the entire deficit just SalaryCost with
    /// nothing ever removing the dead weight. A persistently-unprofitable
    /// multi-aircraft route already shrinks to exactly 1 aircraft via the
    /// existing logic below, then becomes permanently un-fixable under
    /// the pre-this-fix toolkit (only ever a fare cut, forever). 8
    /// quarters (2 years) is deliberately more patient than M55's own
    /// 6-quarter attempt, which "improved but didn't fix" a *different*
    /// failure mode (a fast-growing, still-thrashing network where
    /// closures chased opens) - this strategy's own plateaued state has
    /// no more opens happening to thrash against by the time this would
    /// ever fire, and DomesticProfitOptimizerStrategy.FindMostProfitableDomesticPairAcrossTypes's
    /// own RecentlyClosedPairKeys cooldown (already wired in, reused
    /// unmodified by this same strategy's own new-pair search) guards
    /// against an immediate re-open regardless.
    /// </summary>
    private const int SustainedSingleAircraftClosureThreshold = 8;

    /// <summary>
    /// Idle-fleet cleanup: a leased unit idle this many consecutive
    /// quarter-ends is handed back (RetireAircraftOrder on a leased unit
    /// returns it, ending its LeaseFeeRatePerQuarter charge). A 300-game
    /// Hard sweep found about two-thirds of all idle aircraft-time came
    /// from spells of 21+ quarters, with single-quarter waits (a lease
    /// delivered a quarter ahead of its route) only 3-4% - 4 quarters
    /// sits well clear of the short waits while catching the chronic
    /// ones, including leased 1950s piston types still paying fees in
    /// the 2000s.
    /// </summary>
    public const int LeasedIdleReturnQuarters = 4;

    /// <summary>
    /// Idle-fleet cleanup: an owned unit idle this many consecutive
    /// quarter-ends is sold (RetirementResaleFraction) - but only once its
    /// type is out of production. Deliberately narrower than "retire
    /// anything idle": a current type parked for a while is still a
    /// plausible next route's aircraft, while an obsolete one is only ever
    /// a museum piece the AI forgot about (the same sweep's most-idle
    /// late-game types were Comet, DC-7, Trident and IL-18).
    /// </summary>
    public const int OwnedObsoleteIdleRetireQuarters = 8;

    /// <summary>
    /// Idle-fleet cleanup: idle units this airline should hand back or sell
    /// this quarter (see LeasedIdleReturnQuarters/
    /// OwnedObsoleteIdleRetireQuarters). Skips units already reserved for
    /// this quarter's own orders and units an earlier rule already retired.
    /// Empty when IdleQuartersByUnitId isn't tracked. Ordered by unit id.
    /// </summary>
    public static IReadOnlyList<FleetUnit> LongIdleUnitsToShed(StrategyContext context, IReadOnlySet<int> reservedUnitIds, IReadOnlyList<QuarterOrder> ordersSoFar)
    {
        if (context.IdleQuartersByUnitId is null)
        {
            return Array.Empty<FleetUnit>();
        }

        var alreadyRetired = ordersSoFar.OfType<RetireAircraftOrder>().Select(o => o.UnitId).ToHashSet();
        var year = Timeline.YearForQuarter(context.QuarterNumber);

        return context.OwnFleet.Idle
            .Where(u => !reservedUnitIds.Contains(u.Id) && !alreadyRetired.Contains(u.Id))
            .Where(u =>
            {
                var idleQuarters = context.IdleQuartersByUnitId.GetValueOrDefault(u.Id);
                return u.Mode == FleetOwnershipMode.Leased
                    ? idleQuarters >= LeasedIdleReturnQuarters
                    : idleQuarters >= OwnedObsoleteIdleRetireQuarters && !Timeline.IsAvailableForPurchase(u.Type, year);
            })
            .OrderBy(u => u.Id)
            .ToList();
    }

    /// <summary>
    /// A single-aircraft, uncontested route unprofitable for at least
    /// SustainedSingleAircraftClosureThreshold quarters in a row - its
    /// full streak, including quarters before the mid-game.
    ///
    /// The streak used to get zero credit whenever it began before the
    /// mid-game (the Starting-era strategies never close these routes, so
    /// every airline reached quarter 41 with a backlog, and closing it all
    /// at once had cut the win rate 7.3% -> 4.0%). But the streak and the
    /// mid-game clock then grow together, so a route already losing at
    /// quarter 41 could never close. Traced 2026-10-03: 65% of the
    /// remaining NetworkOptimizerStrategy picks involved such a route,
    /// keeping the trouble signal from ever clearing. Full credit now,
    /// with the backlog paced instead - ApplyManagementToolkit closes at
    /// most one of these per airline per quarter, the worst loser first.
    /// </summary>
    private static bool IsSustainedClosureEligible(StrategyContext context, Route route)
    {
        var pairKey = QuarterEngine.NormalizedPairKey(route.Origin, route.Destination);
        var streak = context.RouteHistoryByPair?.GetValueOrDefault(pairKey)?.ConsecutiveUnprofitableQuarters ?? 0;
        var uncontested = (context.RivalCountByServedRoute?.GetValueOrDefault(pairKey) ?? 0) == 0;

        return route.AircraftCount == 1 && streak >= SustainedSingleAircraftClosureThreshold && uncontested;
    }

    /// <summary>
    /// (Proposed, tunable) — bankruptcy-conditions investigation: a real
    /// 300-game diagnostic found 100% of 545 bankruptcy events were
    /// triggered by cash going negative, never the $80M debt ceiling
    /// (FinancialResolver.DebtCeilingDollars) - 82% of bankruptcies carried
    /// zero debt at all. Almost always a slow, multi-quarter bleed
    /// crossing zero by a modest margin (avg -$5.12M, 84.8% within -$10M),
    /// not a cliff - plenty of quarters of visible warning before the
    /// actual crossing, and a large, essentially unused gap between where
    /// airlines actually die and the real borrowing capacity available to
    /// them. The only existing RefinanceOrder use anywhere (NegotiateOrBorrow,
    /// below) is narrowly scoped to a negotiation-bid shortfall - no
    /// strategy ever borrowed as a general "running low, buy runway" move
    /// before this. Below this many quarters of runway (see
    /// MaintainCashRunway's own quarterlyBurn - the fleet's own
    /// SalaryCostPerAircraftPerQuarter, the dominant fixed cost per the
    /// M58-follow-up investigation's own finding that revenue and
    /// operating cost nearly cancel out), a rescue borrow fires.
    /// </summary>
    private const int MinimumCashRunwayQuarters = 2;

    /// <summary>
    /// (Proposed, tunable) — the runway level a rescue borrow restores to,
    /// deliberately higher than MinimumCashRunwayQuarters (hysteresis) -
    /// stops the AI borrowing a token amount every single quarter once
    /// hovering right at the warning line.
    /// </summary>
    private const int TargetCashRunwayQuarters = 4;

    /// <summary>
    /// Borrows real cash (RefinanceOrder - free, Private, 0 action-cost
    /// per QuarterEngine's own RefinanceOrder =&gt; 0 mapping, per
    /// CLAUDE.md's "these cost no action" rule) whenever this airline's
    /// own current cash falls below MinimumCashRunwayQuarters worth of its
    /// current fleet's own quarterly burn - enough to restore
    /// TargetCashRunwayQuarters, capped by real headroom under
    /// FinancialResolver.DebtCeilingDollars (never exceeds it - the exact
    /// same never-exceed-the-ceiling idiom NegotiateOrBorrow already
    /// established, reused here rather than re-derived). A no-op (same
    /// permissive-default convention as every other nullable StrategyContext
    /// field) when AvailableCash or CurrentDebtBalance is null, or when the
    /// fleet is empty (zero burn rate - nothing to maintain runway
    /// against). Deliberately not a cure for bad route economics - a
    /// genuinely structurally-unprofitable airline (the chronic-thin-
    /// margin pattern the same diagnostic also found, e.g. in
    /// SouthAmerica) may still exhaust its full borrowing capacity and go
    /// bankrupt via the debt ceiling instead of cash&lt;0 - a real,
    /// honest possibility this safety net doesn't paper over, only the
    /// fare-cut/shrink/closure levers already shipped this session
    /// actually fix that.
    /// </summary>
    public static void MaintainCashRunway(StrategyContext context, List<QuarterOrder> orders)
    {
        if (context.AvailableCash is null || context.CurrentDebtBalance is null)
        {
            return;
        }

        var quarterlyBurn = FinancialResolver.SalaryCostPerAircraftPerQuarter * context.OwnFleet.Units.Count;
        if (quarterlyBurn <= Money.Zero)
        {
            return;
        }

        var warningLine = quarterlyBurn * MinimumCashRunwayQuarters;
        if (FinancialState.CanAfford(context.AvailableCash.Value, warningLine))
        {
            return;
        }

        var targetCash = quarterlyBurn * TargetCashRunwayQuarters;
        var shortfall = targetCash - context.AvailableCash.Value;
        var ceilingHeadroom = FinancialResolver.RemainingBorrowingCapacity(context.CurrentDebtBalance.Value);
        var borrowAmount = shortfall < ceilingHeadroom ? shortfall : ceilingHeadroom;

        if (borrowAmount > Money.Zero)
        {
            orders.Add(new RefinanceOrder(borrowAmount));
        }
    }

    /// <summary>
    /// Applies BaselineAi's M31/M35/M36/M37 passive toolkit against
    /// whatever this strategy already holds, unconditionally and
    /// unfiltered by region — a route/unit is a route/unit regardless of
    /// how it got there. Mutates `orders` in place, matching
    /// BaselineAi.DecideOrders's own style.
    /// </summary>
    /// <param name="spentBeforeToolkit">
    /// M50: how many of context.ActionCap this strategy's own
    /// growth/negotiation steps already committed this quarter, before
    /// this toolkit's own free (Private, per CLAUDE.md) actions run. Used
    /// only to gate hiring — see the hire check below.
    /// </param>
    /// <param name="enableSustainedSingleAircraftClosure">
    /// NetworkOptimizerStrategy follow-up (default false, same
    /// "ablation lever, off is exactly old behavior" guarantee
    /// GravityDemandModel's own enableHubDemandBonus already established)
    /// - see SustainedSingleAircraftClosureThreshold's own doc comment
    /// for the real evidence this exists for. NetworkOptimizerStrategy,
    /// DistressStrategy, and BalancedGrowthStrategy pass true;
    /// RapidExpansionStrategy and DomesticProfitOptimizerStrategy are
    /// unaffected, unchanged, byte-identical to before this parameter
    /// existed. Existing-route-evaluation audit: a first measurement for
    /// BalancedGrowthStrategy reported a real regression (Europe
    /// 9.6%→12.2%) and reverted it - that comparison's own baseline was
    /// stale, predating this same audit's own fare-raise-loop fix
    /// (above). Re-measured against the true concurrent baseline (also
    /// 12.2%, from the fare-raise fix alone): this flag produces the
    /// identical 12.2% for BalancedGrowthStrategy too, a real no-op, not
    /// a regression - shipped there once measured correctly. See
    /// docs/BASELINE_AI_ROADMAP.md's own "Existing-route evaluation
    /// audit" section for the full numbers and the correction.
    /// </param>
    /// <param name="enableReactiveTypeSwap">
    /// DistressStrategy follow-up: split from a single enableAircraftTypeSwap
    /// flag (M66's own original shape) into independent reactive/proactive
    /// toggles, since DistressStrategy needs the former without the
    /// latter - a genuinely mismatched route is worth fixing even under
    /// distress, but re-fleeting an already-healthy one to chase a
    /// marginal efficiency gain is not. NetworkOptimizerStrategy/
    /// BalancedGrowthStrategy pass both true, unchanged behavior from M66.
    /// </param>
    /// <param name="enableProactiveTypeSwap">See enableReactiveTypeSwap.</param>
    /// <param name="allowTypeSwapLeaseOrBuy">
    /// DistressStrategy follow-up: true (default) considers every
    /// era-available type for a swap, requiring a lease/purchase when
    /// nothing's idle - NetworkOptimizerStrategy/BalancedGrowthStrategy's
    /// own shape. false restricts every swap candidate (reactive or
    /// proactive) to types already sitting idle - see
    /// EvaluateTypeSwapCandidate's own doc comment for why a distressed
    /// airline shouldn't be committing fresh capital specifically to
    /// enable a swap.
    /// </param>
    public static void ApplyManagementToolkit(
        StrategyContext context, List<QuarterOrder> orders, HashSet<int> reservedUnitIds, int spentBeforeToolkit,
        bool enableSustainedSingleAircraftClosure = false,
        bool enableReactiveTypeSwap = false, bool enableProactiveTypeSwap = false, bool allowTypeSwapLeaseOrBuy = true)
    {
        // Solvency first, before any other spending decision - see
        // MaintainCashRunway's own doc comment for the real evidence.
        MaintainCashRunway(context, orders);

        var routeLoads = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel);

        // AI-type-swap follow-up: the first real-cost (non-private)
        // action this method has ever added - every other order here
        // (fare cut/raise, shrink, close, retire, pay down debt, hire)
        // is free, so this method never needed to track a budget before.
        // Seeded from spentBeforeToolkit, not re-derived, matching how a
        // strategy's own DecideOrders already tracks its running spend.
        var spent = spentBeforeToolkit;
        var recentlySwapped = enableReactiveTypeSwap || enableProactiveTypeSwap
            ? RecentlySwappedPairKeys(context, TypeSwapCooldownQuarters)
            : new HashSet<(string, string)>();

        // Existing-route-evaluation audit follow-up: this loop used to read
        // load.LoadFactor directly - RouteEvaluator's own solo estimate,
        // min(raw gravity demand, capacity)/capacity, with no idea a rival
        // exists or that this route's own fare has ever been touched. The
        // real-profit loop a few lines below already swaps to the real,
        // competitively-resolved carried figure (BestAvailableCarried) for
        // exactly that reason; this loop hadn't gotten the same fix, so a
        // route genuinely losing a share fight to a rival could still read
        // as "sold out" here and get its fare raised - which, via
        // FareCalculator.DemandDeltaFraction, actively suppresses demand on
        // a route already losing the fight for it. Now uses the same real
        // figure both loops should have shared from the start.
        foreach (var load in routeLoads)
        {
            var realCarried = BestAvailableCarried(load.Route, load.PassengersCarried, context);
            var realLoadFactor = load.SeatsPerQuarter == 0 ? 0.0 : (double)realCarried / load.SeatsPerQuarter;

            if (realLoadFactor < BaselineAi.SaturatedLoadFactorCeiling)
            {
                continue;
            }

            var target = BaselineAi.RaisedFare(load.Route);

            if (load.Route.FarePerPassenger < target)
            {
                orders.Add(new SetFareOrder(load.Route.Origin, load.Route.Destination, target));
            }
        }

        // Routes an earlier step already changes this quarter - a swap, or
        // another aircraft - are left as they are: cutting, shrinking,
        // closing or re-swapping one of them works against that change. A
        // swap made from an arrived aircraft's reason (ActOnOrderReasons)
        // and then shrunk in this loop parked one of the brand-new
        // aircraft, which the shrink detaches first once the swap is made.
        var changedThisQuarter = orders.OfType<AdjustRouteOrder>().Select(o => QuarterEngine.NormalizedPairKey(o.Origin, o.Destination))
            .Concat(orders.OfType<RouteOrder>().Select(o => QuarterEngine.NormalizedPairKey(o.Origin, o.Destination)))
            .ToHashSet();
        var unchangedLoads = routeLoads.Where(l => !changedThisQuarter.Contains(QuarterEngine.NormalizedPairKey(l.Route.Origin, l.Route.Destination))).ToList();

        // The one sustained-loss closure this airline makes this quarter
        // (see SustainedSingleAircraftClosureThreshold): its worst-losing
        // eligible route, ties broken by pair id. One per quarter is what
        // keeps a backlog from closing all at once.
        var closureTarget = enableSustainedSingleAircraftClosure
            ? unchangedLoads
                .Select(load => (Load: load, Profit: FareCalculator.EstimatedProfit(load.Route, BestAvailableCarried(load.Route, load.PassengersCarried, context))))
                .Where(x => x.Profit < Money.Zero && IsSustainedClosureEligible(context, x.Load.Route))
                .OrderBy(x => x.Profit.Cents)
                .ThenBy(x => x.Load.Route.Origin.Id, StringComparer.Ordinal)
                .ThenBy(x => x.Load.Route.Destination.Id, StringComparer.Ordinal)
                .Select(x => x.Load.Route)
                .FirstOrDefault()
            : null;

        // M54: real profitability drives this now, not load factor -
        // replaces M35's own shrink-only loop and M51/M53's own cut loop
        // with one consolidated per-route decision. See
        // docs/BASELINE_AI_ROADMAP.md's M54 for the full reasoning.
        // FareCalculator.EstimatedProfit uses the best available carried
        // figure (real, from LastQuarterSeatsCarriedByRoute, when a
        // contested route has one - see BestAvailableCarried - otherwise
        // RouteEvaluator's own solo estimate, already accurate for an
        // uncontested route). Free action (Private, per CLAUDE.md), so
        // every qualifying route gets a response each quarter.
        foreach (var load in unchangedLoads)
        {
            var carried = BestAvailableCarried(load.Route, load.PassengersCarried, context);
            var profit = FareCalculator.EstimatedProfit(load.Route, carried);

            if (profit >= Money.Zero)
            {
                // AI-type-swap follow-up: a healthy route isn't broken -
                // only re-fleet it if a candidate type clears the real,
                // deliberately high proactive bar (EvaluateTypeSwapCandidate),
                // and only if this pair hasn't been swapped too recently.
                if (enableProactiveTypeSwap && !recentlySwapped.Contains(QuarterEngine.NormalizedPairKey(load.Route.Origin, load.Route.Destination)))
                {
                    var proactiveCandidate = EvaluateTypeSwapCandidate(context, load, reservedUnitIds, isReactive: false, allowTypeSwapLeaseOrBuy);
                    TryProposeTypeSwap(context, load, proactiveCandidate, orders, reservedUnitIds, ref spent, allowTypeSwapLeaseOrBuy);
                }

                continue;
            }

            var unprofitablePairKey = QuarterEngine.NormalizedPairKey(load.Route.Origin, load.Route.Destination);

            // Hoisted out of the enableSustainedSingleAircraftClosure
            // block below so the reactive swap check further down can
            // reuse the identical "has this route been unprofitable for
            // real, sustained time, not just this one quarter" read,
            // independently of whether closure itself is enabled - the
            // same reasoning ("don't bother trying to save what's
            // probably a fundamentally weak pair, not a bad type")
            // applies either way.
            var closureEligible = IsSustainedClosureEligible(context, load.Route);

            if (enableSustainedSingleAircraftClosure && closureTarget is not null && ReferenceEquals(load.Route, closureTarget))
            {
                // Real, permanent closure - see SustainedSingleAircraftClosureThreshold's
                // own doc comment for why this route, specifically, is
                // never coming back regardless of how many more fare
                // cuts it gets. A close instead of (not alongside) a
                // cut - no point discounting a fare on a route about
                // to disappear this same quarter.
                orders.Add(new CloseRouteOrder(load.Route.Origin, load.Route.Destination));
                continue;
            }

            // AI-type-swap follow-up: tried before falling back to
            // cut-fare/shrink below, but only for a route not already
            // judged unsalvageable by the closure check above (whether or
            // not closure itself is enabled this round - closureEligible
            // is computed unconditionally). A route that's only just
            // turned unprofitable is a plausible type-fit problem worth
            // testing; one that's been bad for a long time is far more
            // likely a fundamentally weak pair, where a swap would burn
            // an action and lock the cooldown while the route dies
            // anyway regardless of type.
            if (enableReactiveTypeSwap && !closureEligible && !recentlySwapped.Contains(unprofitablePairKey))
            {
                var reactiveCandidate = EvaluateTypeSwapCandidate(context, load, reservedUnitIds, isReactive: true, allowTypeSwapLeaseOrBuy);

                if (reactiveCandidate is not null)
                {
                    var spentBeforeSwap = spent;
                    TryProposeTypeSwap(context, load, reactiveCandidate, orders, reservedUnitIds, ref spent, allowTypeSwapLeaseOrBuy);

                    if (spent > spentBeforeSwap)
                    {
                        // Swap actually fired - let the new type play out
                        // with real data next quarter rather than also
                        // cutting fare/shrinking the type that's about to
                        // change anyway.
                        continue;
                    }
                }
            }

            // Cut the fare - universal, works whether or not the route
            // is contested, same target BaselineAi.CutFare has always
            // used. Can coexist with a same-quarter shrink below, or with
            // ApplyMarketingCampaign's own RouteMarketingOrder on the same
            // route (complementary levers, not exclusive).
            var cutTarget = BaselineAi.CutFare(load.Route);

            if (load.Route.FarePerPassenger > cutTarget)
            {
                orders.Add(new SetFareOrder(load.Route.Origin, load.Route.Destination, cutTarget));
            }

            if (load.Route.AircraftCount > 1)
            {
                // Right-size capacity toward real demand - same shrink
                // mechanism as M35, now triggered by real unprofitability.
                orders.Add(new CloseRouteOrder(load.Route.Origin, load.Route.Destination));
            }

            // A single-aircraft route just gets the cut above, unless the
            // closure branch near the top of this loop already handled it
            // and continue'd past here. M54 tried full closure gated on a
            // same-quarter profit read alone and measured it firing on
            // nearly as many routes as were ever opened (19,679 closures
            // against 25,722 opens) - pulled entirely. M55 tried again
            // with the real fix that finding called for - requiring
            // ConsecutiveUnprofitableQuarters sustained for real, not just
            // a same-quarter snapshot - plus the same uncontested-only and
            // contiguity-bridge safety checks M54 already reasoned
            // through. It didn't help the way hypothesized: at a
            // 2-quarter confirmation window, closures still ran 12,997
            // against 19,044 opens (68%) and win rate fell to 12.0% (from
            // 41.3% with closure disabled); a much more patient 6-quarter
            // window improved but didn't fix it (58% closure ratio, 24.7%
            // win rate, still well below 41.3%). The real signal at the
            // time: this AI's own route-opening heuristics sent a large,
            // persistent fraction of new routes into genuine, sustained
            // unprofitability in a still-growing, still-thrashing network
            // - punishing that with closure cost more than it saved.
            // NetworkOptimizerStrategy's own follow-up round found real,
            // different territory once a network stops growing at all -
            // see enableSustainedSingleAircraftClosure/
            // SustainedSingleAircraftClosureThreshold above for the
            // evidence and the narrow, patient closure path this class
            // now offers for exactly that plateaued case. See
            // docs/BASELINE_AI_ROADMAP.md's M55 and NetworkOptimizerStrategy
            // follow-up sections for the full numbers both ways.
        }

        var validOriginCityIds = ValidOriginCityIds(context);

        foreach (var stranded in context.OwnFleet.Idle
            .Where(u => !reservedUnitIds.Contains(u.Id))
            .Where(u => context.CurrentRoutes.All(r => r.Aircraft.Id != u.Type.Id))
            .Where(u => (FindBestUnservedPairFromValidOrigin(context, validOriginCityIds, u.Type)?.PassengersPerQuarter ?? 0) <= 0)
            .OrderBy(u => u.Id))
        {
            orders.Add(new RetireAircraftOrder(stranded.Id));
        }

        foreach (var longIdle in LongIdleUnitsToShed(context, reservedUnitIds, orders))
        {
            orders.Add(new RetireAircraftOrder(longIdle.Id));
        }

        if (context.AvailableCash is not null && context.CurrentDebtBalance is not null
            && context.CurrentDebtBalance.Value > Money.Zero && context.AvailableCash.Value > BaselineAi.PayDownCashBuffer)
        {
            var affordablePaydown = context.AvailableCash.Value - BaselineAi.PayDownCashBuffer;
            var payDownAmount = affordablePaydown < context.CurrentDebtBalance.Value ? affordablePaydown : context.CurrentDebtBalance.Value;

            if (payDownAmount > Money.Zero)
            {
                orders.Add(new PayDownDebtOrder(payDownAmount));
            }
        }

        // M50: hiring used to be unconditional (M31), correct while it
        // was free and uncapped. M49 made it cost real money — $600,000
        // up front plus $300,000/quarter forever — so hiring regardless
        // of need is now a straight, compounding drain (see
        // docs/OPEN_WORK.md's M49 finding: win rate 40.7%→9.7%). Three
        // checks, all must hold, each independently legible:
        var executiveCount = Math.Max(0, (context.ActionCap - QuarterEngine.BaseActionCap) / QuarterEngine.ActionCapPerExecutive);
        var underHeadcountCap = executiveCount < QuarterEngine.MaxExecutives;

        // The cap was actually the bottleneck this quarter - a real,
        // reactive-to-current-state proxy for "an extra action would
        // have helped," not a forecast of future quarters (matching this
        // toolkit's own close/raise/cut style everywhere else).
        //
        // A marketing campaign's action doesn't count: ApplyMarketingCampaign
        // only fires when a campaign pays for itself, so it soaks up an
        // otherwise-spare action rather than showing the airline needs
        // more. Counting it made the cap look binding almost every quarter
        // once marketing started firing, and a small network would hire an
        // executive ($300k/quarter forever) to keep running a campaign
        // worth less than that - measured as a doubling of AustralAsia's
        // mid-game bankruptcies across two 300-game seed ranges, traced to
        // exactly this hire (docs/BASELINE_AI_ROADMAP.md, marketing redesign).
        var marketingActions = orders.Count(o => o is RouteMarketingOrder or NetworkMarketingOrder);
        var actionCapWasBinding = spentBeforeToolkit - marketingActions >= context.ActionCap;

        var canAffordComfortably = context.AvailableCash is null
            || FinancialState.CanAfford(context.AvailableCash.Value, FinancialResolver.ExecutiveHiringCost * ExecutiveHireCashComfortMultiplier);

        if (underHeadcountCap && actionCapWasBinding && canAffordComfortably)
        {
            orders.Add(new HireExecutiveOrder());
        }
    }
}
