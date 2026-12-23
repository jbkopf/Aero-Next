using AeroNext.Core.Ai;
using AeroNext.Core.Airlines;
using AeroNext.Core.Finance;
using AeroNext.Core.Fleet;
using AeroNext.Core.Turns;
using AeroNext.Core.World;
using Xunit;

namespace AeroNext.Core.Tests;

/// <summary>M45: direct tests for the new AiToolkit statics the two real strategies wire alongside their existing gateway-slot checks.</summary>
public class AiToolkitTests
{
    private static City MakeCity(string id, Region region, double lat, double lon, int weight, bool isGateway = false, int? autoCapacity = null) =>
        new(id, id.ToUpperInvariant(), region, lat, lon, weight, isGateway, isGateway ? 3 : null, isGateway ? null : autoCapacity);

    private static readonly GravityDemandModel DemandModel = new();
    private static readonly AircraftType Aircraft = new("t", "Test", Seats: 100, RangeKm: 10_000, CruiseSpeedKmh: 900, CostPerAvailableSeatKm: 0.1);

    private static StrategyContext MakeContext(
        IReadOnlyList<City> cities, City homeCity,
        System.Collections.Generic.IReadOnlyDictionary<string, int>? idleContestableSlotsByCity = null,
        int actionCap = 3, Money? availableCash = null, IReadOnlyList<Route>? routes = null,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), int>? rivalCountByServedRoute = null,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), long>? lastQuarterSeatsCarriedByRoute = null,
        int quarterNumber = 1,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), AiRouteHistory>? routeHistoryByPair = null,
        AirlineFleet? fleet = null, Money? currentDebtBalance = null, IReadOnlyList<AircraftType>? eraTypes = null,
        IReadOnlyList<AircraftType>? purchasableTypes = null, IReadOnlyList<AircraftType>? leasableTypes = null) =>
        new(routes ?? Array.Empty<Route>(), actionCap, cities, DemandModel, eraTypes ?? new[] { Aircraft }, fleet ?? AirlineFleet.Empty, homeCity.Region, homeCity,
            IdleContestableSlotsByCity: idleContestableSlotsByCity, AvailableCash: availableCash, CurrentDebtBalance: currentDebtBalance,
            RivalCountByServedRoute: rivalCountByServedRoute, LastQuarterSeatsCarriedByRoute: lastQuarterSeatsCarriedByRoute,
            QuarterNumber: quarterNumber, RouteHistoryByPair: routeHistoryByPair,
            PurchasableTypes: purchasableTypes, LeasableTypes: leasableTypes);

    // --- ComputeCityWideSlotsRemaining ---

    [Fact]
    public void ComputeCityWideSlotsRemaining_NoRoutesAnywhere_ReturnsFullCapacity()
    {
        var busy = MakeCity("bz", Region.NorthAmerica, 0, 0, 50, autoCapacity: 3);
        var routesByAirline = new System.Collections.Generic.Dictionary<string, IReadOnlyList<Route>>
        {
            ["A"] = Array.Empty<Route>(),
        };

        var result = AiToolkit.ComputeCityWideSlotsRemaining(routesByAirline, new[] { busy });

        Assert.Equal(3, result["bz"]);
    }

    [Fact]
    public void ComputeCityWideSlotsRemaining_SumsAircraftCountAcrossEveryAirline_NotJustOne()
    {
        var busy = MakeCity("bz", Region.NorthAmerica, 0, 0, 50, autoCapacity: 5);
        var elsewhere = MakeCity("el", Region.NorthAmerica, 1, 1, 50);
        var routesByAirline = new System.Collections.Generic.Dictionary<string, IReadOnlyList<Route>>
        {
            ["A"] = new[] { new Route(busy, elsewhere, Aircraft, AircraftCount: 2) },
            ["B"] = new[] { new Route(elsewhere, busy, Aircraft, AircraftCount: 1) }, // busy is the destination here
        };

        var result = AiToolkit.ComputeCityWideSlotsRemaining(routesByAirline, new[] { busy, elsewhere });

        Assert.Equal(2, result["bz"]); // 5 - (2 + 1)
    }

    [Fact]
    public void ComputeCityWideSlotsRemaining_UsageExceedsCapacity_FloorsAtZero_NeverNegative()
    {
        var busy = MakeCity("bz", Region.NorthAmerica, 0, 0, 50, autoCapacity: 1);
        var elsewhere = MakeCity("el", Region.NorthAmerica, 1, 1, 50);
        var routesByAirline = new System.Collections.Generic.Dictionary<string, IReadOnlyList<Route>>
        {
            ["A"] = new[] { new Route(busy, elsewhere, Aircraft, AircraftCount: 5) },
        };

        var result = AiToolkit.ComputeCityWideSlotsRemaining(routesByAirline, new[] { busy });

        Assert.Equal(0, result["bz"]);
    }

    [Fact]
    public void ComputeCityWideSlotsRemaining_CityWithNoAutoCapacity_NeverAppearsInResult()
    {
        var plain = MakeCity("pl", Region.NorthAmerica, 0, 0, 50); // AutoCapacity: null
        var routesByAirline = new System.Collections.Generic.Dictionary<string, IReadOnlyList<Route>> { ["A"] = Array.Empty<Route>() };

        var result = AiToolkit.ComputeCityWideSlotsRemaining(routesByAirline, new[] { plain });

        Assert.False(result.ContainsKey("pl"));
    }

    [Fact]
    public void ComputeCityWideSlotsRemaining_NullCapacityBonus_PreservesPreExistingBehavior()
    {
        var busy = MakeCity("bz", Region.NorthAmerica, 0, 0, 50, autoCapacity: 3);
        var routesByAirline = new System.Collections.Generic.Dictionary<string, IReadOnlyList<Route>> { ["A"] = Array.Empty<Route>() };

        var result = AiToolkit.ComputeCityWideSlotsRemaining(routesByAirline, new[] { busy }, capacityBonusByCity: null);

        Assert.Equal(3, result["bz"]);
    }

    [Fact]
    public void ComputeCityWideSlotsRemaining_CapacityBonus_AddsOnTopOfAutoCapacity()
    {
        var busy = MakeCity("bz", Region.NorthAmerica, 0, 0, 50, autoCapacity: 3);
        var routesByAirline = new System.Collections.Generic.Dictionary<string, IReadOnlyList<Route>> { ["A"] = Array.Empty<Route>() };
        var bonus = new System.Collections.Generic.Dictionary<string, int> { ["bz"] = 2 };

        var result = AiToolkit.ComputeCityWideSlotsRemaining(routesByAirline, new[] { busy }, capacityBonusByCity: bonus);

        Assert.Equal(5, result["bz"]);
    }

    // --- HasRoomAtEveryCity ---

    [Fact]
    public void HasRoomAtEveryCity_NullBalance_AlwaysTrue()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50, autoCapacity: 1);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50, autoCapacity: 1);

        Assert.True(AiToolkit.HasRoomAtEveryCity(a, b, null, new System.Collections.Generic.Dictionary<string, int>()));
    }

    [Fact]
    public void HasRoomAtEveryCity_PositiveRemainingBalance_True()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50, autoCapacity: 1);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var remaining = new System.Collections.Generic.Dictionary<string, int> { ["a"] = 1 };

        Assert.True(AiToolkit.HasRoomAtEveryCity(a, b, remaining, new System.Collections.Generic.Dictionary<string, int>()));
    }

    [Fact]
    public void HasRoomAtEveryCity_ZeroRemainingBalance_False()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50, autoCapacity: 1);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var remaining = new System.Collections.Generic.Dictionary<string, int> { ["a"] = 0 };

        Assert.False(AiToolkit.HasRoomAtEveryCity(a, b, remaining, new System.Collections.Generic.Dictionary<string, int>()));
    }

    [Fact]
    public void HasRoomAtEveryCity_AlreadyReservedThisPass_ConsumesTheBalance()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50, autoCapacity: 1);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var remaining = new System.Collections.Generic.Dictionary<string, int> { ["a"] = 1 };
        var reserved = new System.Collections.Generic.Dictionary<string, int> { ["a"] = 1 };

        Assert.False(AiToolkit.HasRoomAtEveryCity(a, b, remaining, reserved));
    }

    [Fact]
    public void HasRoomAtEveryCity_CityWithNoAutoCapacity_NeverGated()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50); // AutoCapacity: null
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var remaining = new System.Collections.Generic.Dictionary<string, int>(); // "a" absent - would read as 0 if checked

        Assert.True(AiToolkit.HasRoomAtEveryCity(a, b, remaining, new System.Collections.Generic.Dictionary<string, int>()));
    }

    // --- ReserveCityWideSlots ---

    [Fact]
    public void ReserveCityWideSlots_IncrementsBothEndpoints_WhenBothAreAutoCapacityCities()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50, autoCapacity: 3);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50, autoCapacity: 3);
        var reserved = new System.Collections.Generic.Dictionary<string, int>();

        AiToolkit.ReserveCityWideSlots(a, b, reserved);

        Assert.Equal(1, reserved["a"]);
        Assert.Equal(1, reserved["b"]);
    }

    [Fact]
    public void ReserveCityWideSlots_SkipsEndpointWithNoAutoCapacity()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50, autoCapacity: 3);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50); // AutoCapacity: null
        var reserved = new System.Collections.Generic.Dictionary<string, int>();

        AiToolkit.ReserveCityWideSlots(a, b, reserved);

        Assert.Equal(1, reserved["a"]);
        Assert.False(reserved.ContainsKey("b"));
    }

    // --- FindBestIdleContestableGateway ---

    [Fact]
    public void FindBestIdleContestableGateway_NullField_ReturnsNull()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, idleContestableSlotsByCity: null);

        Assert.Null(AiToolkit.FindBestIdleContestableGateway(context));
    }

    [Fact]
    public void FindBestIdleContestableGateway_PicksHighestDemandWeight()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var small = MakeCity("small", Region.NorthAmerica, 1, 1, 40, isGateway: true);
        var big = MakeCity("big", Region.NorthAmerica, 2, 2, 90, isGateway: true);
        var idle = new System.Collections.Generic.Dictionary<string, int> { ["small"] = 1, ["big"] = 1 };
        var context = MakeContext(new[] { home, small, big }, home, idleContestableSlotsByCity: idle);

        var result = AiToolkit.FindBestIdleContestableGateway(context);

        Assert.Equal("big", result!.Id);
    }

    [Fact]
    public void FindBestIdleContestableGateway_ZeroCountCity_NeverPicked()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var zero = MakeCity("zero", Region.NorthAmerica, 1, 1, 90, isGateway: true);
        var idle = new System.Collections.Generic.Dictionary<string, int> { ["zero"] = 0 };
        var context = MakeContext(new[] { home, zero }, home, idleContestableSlotsByCity: idle);

        Assert.Null(AiToolkit.FindBestIdleContestableGateway(context));
    }

    [Fact]
    public void FindBestIdleContestableGateway_AlreadyPursued_Excluded()
    {
        // "target" has idle-expired inventory but this airline already
        // holds an available (won-but-unused) slot there - same exclusion
        // every other negotiation-target search already applies via
        // AiToolkit.CitiesAlreadyPursuedForNegotiation.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var target = MakeCity("target", Region.NorthAmerica, 1, 1, 90, isGateway: true);
        var idle = new System.Collections.Generic.Dictionary<string, int> { ["target"] = 1 };
        var context = MakeContext(new[] { home, target }, home, idleContestableSlotsByCity: idle) with
        {
            AvailableSlotsByCity = new System.Collections.Generic.Dictionary<string, int> { ["target"] = 1 },
        };

        Assert.Null(AiToolkit.FindBestIdleContestableGateway(context));
    }

    // --- ApplyManagementToolkit: MaintainCashRunway (bankruptcy-conditions investigation) ---

    [Fact]
    public void ApplyManagementToolkit_ComfortablyAboveWarningLine_DoesNotBorrow()
    {
        // 4 units x $250,000/quarter = $1,000,000/quarter burn.
        // MinimumCashRunwayQuarters (2) x that = $2,000,000 warning line -
        // $5,000,000 clears it comfortably.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 4, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { home }, home, availableCash: Money.FromDollars(5_000_000), currentDebtBalance: Money.Zero, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<RefinanceOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_BelowWarningLine_BorrowsExactlyEnoughToReachTarget()
    {
        // Same $1,000,000/quarter burn. $1,000,000 cash is below the
        // $2,000,000 warning line. TargetCashRunwayQuarters (4) x burn =
        // $4,000,000 target - shortfall is exactly $3,000,000, well under
        // the $80M ceiling headroom (zero debt), so the full shortfall is
        // borrowed.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 4, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { home }, home, availableCash: Money.FromDollars(1_000_000), currentDebtBalance: Money.Zero, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        var order = Assert.Single(orders.OfType<RefinanceOrder>());
        Assert.Equal(Money.FromDollars(3_000_000), order.AdditionalBorrowing);
    }

    [Fact]
    public void ApplyManagementToolkit_NearDebtCeiling_CapsTheBorrowToRealHeadroom()
    {
        // Same $3,000,000 shortfall as above, but only $1,000,000 of real
        // headroom remains under the $80M ceiling ($79M already owed) -
        // the borrow is capped to that headroom, not the full shortfall.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 4, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { home }, home, availableCash: Money.FromDollars(1_000_000), currentDebtBalance: Money.FromDollars(79_000_000), fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        var order = Assert.Single(orders.OfType<RefinanceOrder>());
        Assert.Equal(Money.FromDollars(1_000_000), order.AdditionalBorrowing);
    }

    [Fact]
    public void ApplyManagementToolkit_EmptyFleet_ZeroBurnRate_DoesNotBorrow()
    {
        // No fleet at all - nothing to maintain runway against, even
        // with cash far below any plausible warning line.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, availableCash: Money.Zero, currentDebtBalance: Money.Zero);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<RefinanceOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_NullAvailableCash_DoesNotBorrow_PermissiveDefault()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 4, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { home }, home, currentDebtBalance: Money.Zero, fleet: fleet); // no cash passed

        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<RefinanceOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_NullCurrentDebtBalance_DoesNotBorrow_PermissiveDefault()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 4, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { home }, home, availableCash: Money.FromDollars(1_000_000), fleet: fleet); // no debt balance passed

        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<RefinanceOrder>());
    }

    // --- ApplyManagementToolkit: hiring (M50) ---

    [Fact]
    public void ApplyManagementToolkit_ActionCapWasBinding_AffordableAndUnderHeadcountCap_Hires()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, actionCap: 3, availableCash: Money.FromDollars(10_000_000));
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 3);

        Assert.Single(orders.OfType<HireExecutiveOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_ActionCapWasNotBinding_DoesNotHire()
    {
        // 1 of 3 actions spent - the cap was never the bottleneck this
        // quarter, so an extra one wouldn't have helped.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, actionCap: 3, availableCash: Money.FromDollars(10_000_000));
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 1);

        Assert.Empty(orders.OfType<HireExecutiveOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_MarketingTookTheLastAction_DoesNotCountAsBinding()
    {
        // 3 of 3 spent, but one of them was a marketing campaign - it only
        // used an action that was otherwise spare, so the cap wasn't really
        // the bottleneck and an executive ($300k/quarter forever) isn't
        // warranted. Control: the same spend with no campaign does hire.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, actionCap: 3, availableCash: Money.FromDollars(10_000_000));
        var withCampaign = new System.Collections.Generic.List<QuarterOrder> { new NetworkMarketingOrder() };
        var withoutCampaign = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, withCampaign, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 3);
        AiToolkit.ApplyManagementToolkit(context, withoutCampaign, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 3);

        Assert.Empty(withCampaign.OfType<HireExecutiveOrder>());
        Assert.Single(withoutCampaign.OfType<HireExecutiveOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_Unaffordable_DoesNotHireEvenWhenBinding()
    {
        // Binding (3 of 3 spent), but cash falls short of ExecutiveHiringCost
        // ($600,000) x the 3x comfort multiplier ($1,800,000).
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, actionCap: 3, availableCash: Money.FromDollars(1_000_000));
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 3);

        Assert.Empty(orders.OfType<HireExecutiveOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_AtHeadcountCap_DoesNotHireEvenWhenBindingAndAffordable()
    {
        // ActionCap already at QuarterEngine.MaxActionCap - 4 executives
        // already on staff (the derivation this method itself uses),
        // MaxExecutives reached.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, actionCap: QuarterEngine.MaxActionCap, availableCash: Money.FromDollars(10_000_000));
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: QuarterEngine.MaxActionCap);

        Assert.Empty(orders.OfType<HireExecutiveOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_NullAvailableCash_TreatedAsAffordable_PermissiveDefault()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, actionCap: 3, availableCash: null);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 3);

        Assert.Single(orders.OfType<HireExecutiveOrder>());
    }

    // --- LongIdleUnitsToShed (idle-fleet cleanup) ---

    // 1955 + (41 - 1) / 4 = 1965 - past ObsoleteType's 1960 end of production.
    private const int Quarter1965 = 41;
    private static readonly AircraftType ObsoleteType = Aircraft with { Id = "old", EndOfManufactureYear = 1960 };

    private static StrategyContext MakeIdleContext(AirlineFleet fleet, System.Collections.Generic.IReadOnlyDictionary<int, int>? idleQuarters, int quarterNumber = Quarter1965)
    {
        // Two cities, so an unserved pair with real demand exists - keeps the
        // older stranded-unit rule from retiring these units on its own.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var dest = MakeCity("dest", Region.NorthAmerica, 1, 1, 50);
        return MakeContext(new[] { home, dest }, home, fleet: fleet, quarterNumber: quarterNumber) with { IdleQuartersByUnitId = idleQuarters };
    }

    private static System.Collections.Generic.Dictionary<int, int> Streak(int unitId, int quarters) => new() { [unitId] = quarters };

    private static System.Collections.Generic.List<int> Shed(StrategyContext context, System.Collections.Generic.HashSet<int>? reserved = null) =>
        AiToolkit.LongIdleUnitsToShed(context, reserved ?? new System.Collections.Generic.HashSet<int>(), Array.Empty<QuarterOrder>()).Select(u => u.Id).ToList();

    [Fact]
    public void LongIdleUnitsToShed_LeasedUnitAtThreshold_IsReturned()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);

        Assert.Equal(new[] { 1 }, Shed(MakeIdleContext(fleet, Streak(1, AiToolkit.LeasedIdleReturnQuarters))));
    }

    [Fact]
    public void LongIdleUnitsToShed_LeasedUnitJustBelowThreshold_IsKept()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);

        Assert.Empty(Shed(MakeIdleContext(fleet, Streak(1, AiToolkit.LeasedIdleReturnQuarters - 1))));
    }

    [Fact]
    public void LongIdleUnitsToShed_OwnedObsoleteUnitAtThreshold_IsRetired()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, ObsoleteType, quantity: 1, FleetOwnershipMode.Owned);

        Assert.Equal(new[] { 1 }, Shed(MakeIdleContext(fleet, Streak(1, AiToolkit.OwnedObsoleteIdleRetireQuarters))));
    }

    [Fact]
    public void LongIdleUnitsToShed_OwnedObsoleteUnitJustBelowThreshold_IsKept()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, ObsoleteType, quantity: 1, FleetOwnershipMode.Owned);

        Assert.Empty(Shed(MakeIdleContext(fleet, Streak(1, AiToolkit.OwnedObsoleteIdleRetireQuarters - 1))));
    }

    [Fact]
    public void LongIdleUnitsToShed_OwnedTypeStillInProduction_IsKeptHoweverLongIdle()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);

        Assert.Empty(Shed(MakeIdleContext(fleet, Streak(1, 200))));
    }

    [Fact]
    public void LongIdleUnitsToShed_OwnedTypeInItsFinalProductionYear_IsKept()
    {
        // 1955 + (25 - 1) / 4 = 1961; a type whose run ends in 1961 is still purchasable that year.
        var lastYearType = Aircraft with { Id = "last", EndOfManufactureYear = 1961 };
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, lastYearType, quantity: 1, FleetOwnershipMode.Owned);

        Assert.Empty(Shed(MakeIdleContext(fleet, Streak(1, 50), quarterNumber: 25)));
    }

    [Fact]
    public void LongIdleUnitsToShed_ReservedUnit_IsKept()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);

        Assert.Empty(Shed(MakeIdleContext(fleet, Streak(1, 10)), reserved: new System.Collections.Generic.HashSet<int> { 1 }));
    }

    [Fact]
    public void LongIdleUnitsToShed_AssignedUnit_IsKept()
    {
        // A stale streak entry can't retire a unit that's flying now.
        var fleet = FleetLedger.Assign(FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased), 1, "home-dest");

        Assert.Empty(Shed(MakeIdleContext(fleet, Streak(1, 10))));
    }

    [Fact]
    public void LongIdleUnitsToShed_NoIdleTracking_ShedsNothing()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);

        Assert.Empty(Shed(MakeIdleContext(fleet, idleQuarters: null)));
    }

    [Fact]
    public void LongIdleUnitsToShed_UnitMissingFromTracking_ReadsAsZeroQuarters()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);

        Assert.Empty(Shed(MakeIdleContext(fleet, IdleStreaks.Empty)));
    }

    [Fact]
    public void LongIdleUnitsToShed_MixedFleet_ReturnsOnlyQualifyingUnitsInIdOrder()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, ObsoleteType, quantity: 1, FleetOwnershipMode.Owned); // 1: obsolete, long idle
        fleet = FleetLedger.ApplyDelivery(fleet, Aircraft, quantity: 1, FleetOwnershipMode.Owned);                     // 2: current type, long idle
        fleet = FleetLedger.ApplyDelivery(fleet, Aircraft, quantity: 1, FleetOwnershipMode.Leased);                    // 3: leased, long idle
        fleet = FleetLedger.ApplyDelivery(fleet, Aircraft, quantity: 1, FleetOwnershipMode.Leased);                    // 4: leased, short idle
        var idle = new System.Collections.Generic.Dictionary<int, int> { [3] = 9, [1] = 9, [2] = 9, [4] = 1 };

        Assert.Equal(new[] { 1, 3 }, Shed(MakeIdleContext(fleet, idle)));
    }

    [Fact]
    public void LongIdleUnitsToShed_AlreadyRetiredThisQuarter_IsNotRetiredTwice()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);
        var context = MakeIdleContext(fleet, Streak(1, 10));

        Assert.Empty(AiToolkit.LongIdleUnitsToShed(context, new System.Collections.Generic.HashSet<int>(), new QuarterOrder[] { new RetireAircraftOrder(1) }));
    }

    [Fact]
    public void ApplyManagementToolkit_LongIdleLeasedUnitAlsoStranded_GetsExactlyOneRetireOrder()
    {
        // Single city: the older stranded-unit rule also wants this unit gone
        // (no route uses its type, no unserved pair exists) - still one order.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Leased);
        var context = MakeContext(new[] { home }, home, fleet: fleet, quarterNumber: Quarter1965) with { IdleQuartersByUnitId = Streak(1, 10) };
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Equal(1, Assert.Single(orders.OfType<RetireAircraftOrder>()).UnitId);
    }

    [Fact]
    public void ApplyManagementToolkit_LongIdleObsoleteOwnedUnit_RetiredWhereStrandedRuleAloneKeepsIt()
    {
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, ObsoleteType, quantity: 1, FleetOwnershipMode.Owned);
        var before = new System.Collections.Generic.List<QuarterOrder>();
        var after = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(MakeIdleContext(fleet, idleQuarters: null), before, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);
        AiToolkit.ApplyManagementToolkit(MakeIdleContext(fleet, Streak(1, AiToolkit.OwnedObsoleteIdleRetireQuarters)), after, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(before.OfType<RetireAircraftOrder>());
        Assert.Equal(1, Assert.Single(after.OfType<RetireAircraftOrder>()).UnitId);
    }

    // --- SwapTargetCount / TryProposeTypeSwap sized to expected demand (swap-keeps-count, swap sizing) ---

    private static readonly AircraftType SwapTarget = Aircraft with { Id = "swp", Seats = 200, Cost = Money.FromDollars(1_000_000) };

    /// <summary>
    /// A route of routeCount old aircraft that carried carriedInNewAircraft
    /// new aircraft' worth last quarter, with idleNew idle units of
    /// SwapTarget. turnedAway is last quarter's turned-away record for the
    /// pair (none by default - an empty record, not a missing one).
    /// </summary>
    private static (StrategyContext Context, RouteLoad Load, long SeatsPerNewAircraft) SwapSetup(
        int routeCount, int idleNew, double carriedInNewAircraft, long turnedAway = 0, int rivals = 0, Money? cash = null)
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: routeCount);
        var seatsPerNew = new Route(a, b, SwapTarget, AircraftCount: 1).SeatsPerQuarter;
        var carried = (long)(seatsPerNew * carriedInNewAircraft);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, SwapTarget, quantity: idleNew, FleetOwnershipMode.Owned);
        var pairKey = QuarterEngine.NormalizedPairKey(a, b);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, fleet: fleet, availableCash: cash, eraTypes: new[] { Aircraft, SwapTarget }) with
        {
            LastQuarterTurnedAwayByRoute = new System.Collections.Generic.Dictionary<(string, string), long> { [pairKey] = turnedAway },
            RivalPresenceByPairKey = new System.Collections.Generic.Dictionary<(string, string), int> { [pairKey] = rivals },
        };
        return (context, new RouteLoad(route, DemandPassengers: carried, SeatsPerQuarter: route.SeatsPerQuarter, PassengersCarried: carried), seatsPerNew);
    }

    [Theory]
    [InlineData(4, 2.5, 3)] // enough new aircraft for the traffic, rounded up
    [InlineData(4, 2.0, 2)] // exactly two aircraft' worth
    [InlineData(4, 9.0, 4)] // never more than the route flies now
    [InlineData(4, 0.1, 1)] // a thin route still keeps 1
    [InlineData(1, 9.0, 1)] // a single-aircraft route stays at 1
    public void SwapTargetCount_SizesToCarriedTraffic_WithinTheEngineLimit(int routeCount, double carriedInNewAircraft, int expected)
    {
        var (context, load, _) = SwapSetup(routeCount, idleNew: 0, carriedInNewAircraft);

        Assert.Equal(expected, AiToolkit.SwapTargetCount(context, load, SwapTarget, StopList.Empty));
    }

    [Fact]
    public void SwapTargetCount_FullRoute_CountsTurnedAwayPassengers_SplitWithRivals()
    {
        // A full route that turned away two new aircraft' worth, shared
        // with one rival, expects one more new aircraft' worth.
        var (full, load, seatsPerNew) = SwapSetup(routeCount: 20, idleNew: 0, carriedInNewAircraft: 0);
        var fullLoad = load with { PassengersCarried = load.Route.SeatsPerQuarter };
        var (turningAway, _, _) = SwapSetup(routeCount: 20, idleNew: 0, carriedInNewAircraft: 0, turnedAway: 2 * seatsPerNew, rivals: 1);

        Assert.Equal(
            AiToolkit.SwapTargetCount(full, fullLoad, SwapTarget, StopList.Empty) + 1,
            AiToolkit.SwapTargetCount(turningAway, fullLoad, SwapTarget, StopList.Empty));
        Assert.Equal(load.Route.SeatsPerQuarter + seatsPerNew, AiToolkit.ExpectedRouteDemand(turningAway, load.Route, load.Route.SeatsPerQuarter));
    }

    [Fact]
    public void ExpectedRouteDemand_RouteWithEmptySeats_IgnoresTurnedAway()
    {
        var (context, load, _) = SwapSetup(routeCount: 20, idleNew: 0, carriedInNewAircraft: 1.0, turnedAway: 5 * 200);

        Assert.True(load.PassengersCarried < load.Route.SeatsPerQuarter);
        Assert.Equal(load.PassengersCarried, AiToolkit.ExpectedRouteDemand(context, load.Route, load.PassengersCarried));
    }

    [Fact]
    public void SwapTargetCount_UsesRealCarriedWhenAvailable()
    {
        // The solo estimate says 3 aircraft' worth; last quarter's real
        // (contested) figure says 1 - the real figure wins.
        var (context, load, seatsPerNew) = SwapSetup(routeCount: 4, idleNew: 5, carriedInNewAircraft: 3.0);
        var real = new System.Collections.Generic.Dictionary<(string, string), long> { [QuarterEngine.NormalizedPairKey(load.Route.Origin, load.Route.Destination)] = seatsPerNew / 2 };

        Assert.Equal(1, AiToolkit.SwapTargetCount(context with { LastQuarterSeatsCarriedByRoute = real }, load, SwapTarget, StopList.Empty));
    }

    private static AircraftPurpose SwapPurpose(RouteLoad load) => new(AircraftPurposeKind.TypeSwap, load.Route.Origin, load.Route.Destination);

    /// <summary>One purchase of this airline's own not yet delivered, placed for <paramref name="purpose"/>.</summary>
    private static IReadOnlyList<PendingAircraftOrder> OnOrder(AircraftType type, int quantity, AircraftPurpose? purpose) =>
        new[] { new PendingAircraftOrder(new Airline("self", Array.Empty<Route>()), type, quantity, OrderedQuarter: 1, purpose) };

    private static (System.Collections.Generic.List<QuarterOrder> Orders, System.Collections.Generic.HashSet<int> Reserved, int Spent) ProposeSwap(
        StrategyContext context, RouteLoad load, bool canBuyOutright = false, bool allowLeaseOrBuy = true)
    {
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reserved = new System.Collections.Generic.HashSet<int>();
        var spent = 0;
        AiToolkit.TryProposeTypeSwap(context, load, (SwapTarget, Money.FromDollars(50_000), UsesIdleUnit: context.OwnFleet.Idle.Any(), CanBuyOutright: canBuyOutright), orders, reserved, ref spent, allowLeaseOrBuy);
        return (orders, reserved, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_EnoughIdleUnits_SwapsTheSizedCountAndReservesThatManyUnits()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 5, carriedInNewAircraft: 2.5);

        var (orders, reserved, spent) = ProposeSwap(context, load);

        var swap = Assert.IsType<AdjustRouteOrder>(Assert.Single(orders));
        Assert.Equal(3, swap.AircraftCount);
        Assert.Equal(new[] { 1, 2, 3 }, reserved.OrderBy(id => id));
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_TooFewIdleUnits_LeasesTheShortfall_SwapWaits()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 1, carriedInNewAircraft: 2.5);

        var (orders, reserved, spent) = ProposeSwap(context, load);

        var lease = Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders));
        Assert.Equal(SwapTarget, lease.Type);
        Assert.Equal(2, lease.Quantity);
        Assert.Empty(reserved);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_NoIdleUnits_BuysTheWholeTargetWhenCashCoversAll()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 0, carriedInNewAircraft: 2.5, cash: SwapTarget.Cost * 3 * 3);

        var (orders, _, spent) = ProposeSwap(context, load, canBuyOutright: true);

        var buy = Assert.IsType<AircraftOrder>(Assert.Single(orders));
        Assert.Equal(3, buy.Quantity);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_CashCoversOneButNotTheShortfall_Leases()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 0, carriedInNewAircraft: 2.5, cash: SwapTarget.Cost * 3);

        var (orders, _, _) = ProposeSwap(context, load, canBuyOutright: true);

        Assert.Equal(3, Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders)).Quantity);
    }

    [Fact]
    public void TryProposeTypeSwap_CanBuyOutrightWithoutKnownCash_BuysOnlyASingleShortfall()
    {
        // CanBuyOutright already vouches for one aircraft; a bigger
        // shortfall needs real cash to check, so without it - lease.
        var (one, oneLoad, _) = SwapSetup(routeCount: 4, idleNew: 1, carriedInNewAircraft: 2.0);
        var (three, threeLoad, _) = SwapSetup(routeCount: 4, idleNew: 0, carriedInNewAircraft: 2.5);

        Assert.Equal(1, Assert.IsType<AircraftOrder>(Assert.Single(ProposeSwap(one, oneLoad, canBuyOutright: true).Orders)).Quantity);
        Assert.IsType<LeaseAircraftOrder>(Assert.Single(ProposeSwap(three, threeLoad, canBuyOutright: true).Orders));
    }

    [Fact]
    public void TryProposeTypeSwap_NoAcquiring_SwapsWithTheIdleUnitsOnHand()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 2, carriedInNewAircraft: 2.5);

        var (orders, reserved, spent) = ProposeSwap(context, load, allowLeaseOrBuy: false);

        Assert.Equal(2, Assert.IsType<AdjustRouteOrder>(Assert.Single(orders)).AircraftCount);
        Assert.Equal(new[] { 1, 2 }, reserved.OrderBy(id => id));
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_SwapUnderWay_OrdersNothingMore()
    {
        // Target 3 with 1 spare idle: 1 aircraft for this swap still on
        // order, or 1 that arrived for it and is being held - either way
        // the swap is under way, and nothing more is ordered for it.
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 1, carriedInNewAircraft: 2.5);
        var onOrder = context with { AircraftOnOrder = OnOrder(SwapTarget, 1, SwapPurpose(load)) };
        var arrived = context with { OwnFleet = FleetLedger.ApplyDelivery(context.OwnFleet, SwapTarget, 1, FleetOwnershipMode.Owned, SwapPurpose(load)) };

        foreach (var underWay in new[] { onOrder, arrived })
        {
            var (orders, reserved, spent) = ProposeSwap(underWay, load);
            Assert.Empty(orders);
            Assert.Empty(reserved);
            Assert.Equal(0, spent);
        }
    }

    [Fact]
    public void TryProposeTypeSwap_ShortOfIdleUnits_OrdersTheShortfallWithTheSwapAsItsReason()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 1, carriedInNewAircraft: 2.5);

        var (orders, _, _) = ProposeSwap(context, load);

        var lease = Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders));
        Assert.Equal(2, lease.Quantity);
        Assert.True(lease.Purpose!.IsSameAs(SwapPurpose(load)));
    }

    [Fact]
    public void InHandOrOnOrderFor_CountsArrivedAircraftStillCarryingTheReason_PlusOrders()
    {
        var (context, load, _) = SwapSetup(routeCount: 1, idleNew: 2, carriedInNewAircraft: 1);
        var withReasons = context with
        {
            OwnFleet = FleetLedger.ApplyDelivery(context.OwnFleet, SwapTarget, 3, FleetOwnershipMode.Owned, SwapPurpose(load)),
            AircraftOnOrder = OnOrder(SwapTarget, 4, SwapPurpose(load)),
        };

        Assert.Equal(0, context.InHandOrOnOrderFor(SwapPurpose(load)));
        Assert.Equal(7, withReasons.InHandOrOnOrderFor(SwapPurpose(load)));
    }

    [Fact]
    public void TryProposeTypeSwap_SameTypeOnOrderForAnotherRoute_DoesNotCount()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 1, carriedInNewAircraft: 2.5);
        var elsewhere = new AircraftPurpose(AircraftPurposeKind.TypeSwap, load.Route.Origin, MakeCity("z", Region.NorthAmerica, 5, 5, 50));
        var growingThisRoute = new AircraftPurpose(AircraftPurposeKind.GrowRoute, load.Route.Origin, load.Route.Destination);
        var onOrder = context with { AircraftOnOrder = OnOrder(SwapTarget, 2, elsewhere).Concat(OnOrder(SwapTarget, 2, growingThisRoute)).Concat(OnOrder(SwapTarget, 2, null)).ToList() };

        var (orders, _, _) = ProposeSwap(onOrder, load);

        Assert.Equal(2, Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders)).Quantity);
    }

    [Fact]
    public void TryProposeTypeSwap_AircraftOnOrderCoverTheShortfall_WaitsWithoutSpendingAnAction()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 1, carriedInNewAircraft: 2.5);
        var onOrder = context with { AircraftOnOrder = OnOrder(SwapTarget, 2, SwapPurpose(load)).Concat(OnOrder(Aircraft, 9, SwapPurpose(load))).ToList() };

        var (orders, reserved, spent) = ProposeSwap(onOrder, load, canBuyOutright: true);

        Assert.Empty(orders);
        Assert.Empty(reserved);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_TypeOutOfProductionButLeasable_LeasesEvenWithCashToBuy()
    {
        // An AircraftOrder for a type that can't be bought is rejected by
        // the engine - and re-proposed every quarter, burning an action.
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 0, carriedInNewAircraft: 2.5, cash: SwapTarget.Cost * 100);
        var leaseOnly = context with { PurchasableTypes = new[] { Aircraft }, LeasableTypes = new[] { SwapTarget } };

        var (orders, _, spent) = ProposeSwap(leaseOnly, load, canBuyOutright: true);

        Assert.Equal(3, Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders)).Quantity);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_TypeNeitherBuyableNorLeasable_NoOp()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 0, carriedInNewAircraft: 2.5, cash: SwapTarget.Cost * 100);
        var neither = context with { PurchasableTypes = new[] { Aircraft }, LeasableTypes = new[] { Aircraft } };

        var (orders, _, spent) = ProposeSwap(neither, load, canBuyOutright: true);

        Assert.Empty(orders);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void CanPurchase_CanLease_ReadTheRestrictedListsOrFallBackToEraTypes()
    {
        var (context, _, _) = SwapSetup(routeCount: 1, idleNew: 0, carriedInNewAircraft: 1);
        var restricted = context with { PurchasableTypes = new[] { SwapTarget }, LeasableTypes = Array.Empty<AircraftType>() };

        Assert.True(AiToolkit.CanPurchase(context, SwapTarget)); // era types: Aircraft and SwapTarget
        Assert.False(AiToolkit.CanPurchase(context, BigAircraft));
        Assert.True(AiToolkit.CanPurchase(restricted, SwapTarget));
        Assert.False(AiToolkit.CanLease(restricted, SwapTarget));
    }

    [Fact]
    public void OnOrderFor_CountsTheSameReasonForTheSameRoute_EitherWayRound()
    {
        var (context, load, _) = SwapSetup(routeCount: 1, idleNew: 0, carriedInNewAircraft: 1);
        var swap = SwapPurpose(load);
        var reversed = new AircraftPurpose(AircraftPurposeKind.TypeSwap, load.Route.Destination, load.Route.Origin);
        var grow = new AircraftPurpose(AircraftPurposeKind.GrowRoute, load.Route.Origin, load.Route.Destination);
        var onOrder = context with { AircraftOnOrder = OnOrder(SwapTarget, 2, swap).Concat(OnOrder(Aircraft, 1, reversed)).Concat(OnOrder(SwapTarget, 4, null)).ToList() };

        Assert.Equal(0, context.OnOrderFor(swap));
        Assert.Equal(3, onOrder.OnOrderFor(swap));
        Assert.Equal(3, onOrder.OnOrderFor(reversed));
        Assert.Equal(2, onOrder.OnOrderFor(swap, SwapTarget));
        Assert.Equal(0, onOrder.OnOrderFor(grow));
    }

    [Fact]
    public void TryProposeTypeSwap_NoAcquiring_NoIdleUnits_NoOp()
    {
        var (context, load, _) = SwapSetup(routeCount: 4, idleNew: 0, carriedInNewAircraft: 2.5);

        var (orders, _, spent) = ProposeSwap(context, load, canBuyOutright: true, allowLeaseOrBuy: false);

        Assert.Empty(orders);
        Assert.Equal(0, spent);
    }

    // --- RecentlyShrunkPairKeys / RecentlyClosedPairKeys (M55) ---

    [Fact]
    public void RecentlyShrunkPairKeys_NullHistory_ReturnsEmpty()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, quarterNumber: 10);

        Assert.Empty(AiToolkit.RecentlyShrunkPairKeys(context, cooldownQuarters: 2));
    }

    [Fact]
    public void RecentlyShrunkPairKeys_WithinCooldown_Included()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var key = QuarterEngine.NormalizedPairKey(a, b);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [key] = new(LastShrunkQuarter: 9, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 0) };
        var context = MakeContext(new[] { a, b }, a, quarterNumber: 10, routeHistoryByPair: history);

        Assert.Contains(key, AiToolkit.RecentlyShrunkPairKeys(context, cooldownQuarters: 2));
    }

    [Fact]
    public void RecentlyShrunkPairKeys_OutsideCooldown_Excluded()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var key = QuarterEngine.NormalizedPairKey(a, b);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [key] = new(LastShrunkQuarter: 5, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 0) };
        var context = MakeContext(new[] { a, b }, a, quarterNumber: 10, routeHistoryByPair: history);

        Assert.DoesNotContain(key, AiToolkit.RecentlyShrunkPairKeys(context, cooldownQuarters: 2));
    }

    [Fact]
    public void RecentlyShrunkPairKeys_NeverShrunk_Excluded()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var key = QuarterEngine.NormalizedPairKey(a, b);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [key] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 3) };
        var context = MakeContext(new[] { a, b }, a, quarterNumber: 10, routeHistoryByPair: history);

        Assert.Empty(AiToolkit.RecentlyShrunkPairKeys(context, cooldownQuarters: 2));
    }

    [Fact]
    public void RecentlyClosedPairKeys_NullHistory_ReturnsEmpty()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var context = MakeContext(new[] { home }, home, quarterNumber: 10);

        Assert.Empty(AiToolkit.RecentlyClosedPairKeys(context, cooldownQuarters: 2));
    }

    [Fact]
    public void RecentlyClosedPairKeys_WithinCooldown_Included()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var key = QuarterEngine.NormalizedPairKey(a, b);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [key] = new(LastShrunkQuarter: null, LastClosedQuarter: 9, ConsecutiveUnprofitableQuarters: 0) };
        var context = MakeContext(new[] { a, b }, a, quarterNumber: 10, routeHistoryByPair: history);

        Assert.Contains(key, AiToolkit.RecentlyClosedPairKeys(context, cooldownQuarters: 2));
    }

    [Fact]
    public void RecentlyClosedPairKeys_OutsideCooldown_Excluded()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var key = QuarterEngine.NormalizedPairKey(a, b);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [key] = new(LastShrunkQuarter: null, LastClosedQuarter: 5, ConsecutiveUnprofitableQuarters: 0) };
        var context = MakeContext(new[] { a, b }, a, quarterNumber: 10, routeHistoryByPair: history);

        Assert.DoesNotContain(key, AiToolkit.RecentlyClosedPairKeys(context, cooldownQuarters: 2));
    }

    // --- ApplyManagementToolkit: unprofitable-route response (M37 fare cut, M35 shrink, M54 real profit + closure) ---

    [Fact]
    public void ApplyManagementToolkit_UnprofitableRoute_CutsFare()
    {
        // BigAircraft's huge capacity against real demand for these
        // close, weight-50 cities means operating cost (charged on
        // capacity OFFERED) dwarfs revenue (capped by tiny real demand)
        // - genuinely unprofitable under FareCalculator.EstimatedProfit,
        // not just low load factor.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route });
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        var order = Assert.Single(orders.OfType<SetFareOrder>());
        Assert.Equal(new HashSet<string> { "a", "b" }, new HashSet<string> { order.Origin.Id, order.Destination.Id });
        Assert.True(order.FarePerPassenger < route.FarePerPassenger); // sanity: this is a cut, not a raise
    }

    [Fact]
    public void ApplyManagementToolkit_ProfitableRoute_DoesNotCutFare()
    {
        // Aircraft's small capacity against the same demand gives a high
        // (likely oversold/saturated) load factor - genuinely profitable
        // at the default fare (revenue from a fully-sold route comfortably
        // clears cost, per FareCalculator's own 30% margin). Asserts
        // specifically that no cut happened (rather than "no SetFareOrder
        // at all") since a saturated route legitimately still gets a
        // raise from the separate RaisedFare branch above.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route });
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        // No SetFareOrder below the route's own current (suggested) fare
        // - a raise (if the route also happens to be saturated) is fine,
        // a cut is not.
        Assert.DoesNotContain(orders.OfType<SetFareOrder>(), o => o.FarePerPassenger < route.FarePerPassenger);
    }

    [Fact]
    public void ApplyManagementToolkit_UnprofitableMultiAircraftRoute_ShrinksByOne()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 3);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route });
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        var order = Assert.Single(orders.OfType<CloseRouteOrder>());
        Assert.Equal(new HashSet<string> { "a", "b" }, new HashSet<string> { order.Origin.Id, order.Destination.Id });
    }

    [Fact]
    public void ApplyManagementToolkit_RouteAlreadyChangedThisQuarter_NotShrunkOrCut()
    {
        // The same losing 3-aircraft route as above, but an earlier step
        // this quarter already swapped it, or added an aircraft to it:
        // shrinking it would park one of the aircraft just put there.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 3);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route });
        var earlier = new QuarterOrder[] { new AdjustRouteOrder(b, a, Aircraft, AircraftCount: 2), new RouteOrder(a, b, BigAircraft) };

        foreach (var change in earlier)
        {
            var orders = new System.Collections.Generic.List<QuarterOrder> { change };

            AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

            Assert.Empty(orders.OfType<CloseRouteOrder>());
            Assert.DoesNotContain(orders.OfType<SetFareOrder>(), o => o.FarePerPassenger < route.FarePerPassenger);
        }
    }

    [Fact]
    public void ApplyManagementToolkit_SustainedlyUnprofitableSingleAircraftRoute_StillNeverClosesEntirely()
    {
        // M54 tried full closure gated on a same-quarter profit read
        // alone and pulled it (19,679 closures against 25,722 opens). M55
        // tried again with real cross-quarter memory - requiring
        // ConsecutiveUnprofitableQuarters sustained for multiple quarters
        // in a row, not just this one - on the reasonable hypothesis that
        // this was a timing/thrash problem memory could fix. It measured
        // worse than doing nothing at both a 2-quarter window (12.0% win
        // rate vs. 41.3% with closure disabled) and a much more patient
        // 6-quarter one (24.7%, still well below 41.3%): the real
        // driver is this AI's own route-opening heuristics sending a
        // large, persistent fraction of new routes into genuine,
        // sustained unprofitability - not a timing artifact, a
        // route-selection quality problem punishing with closure only
        // makes worse. See docs/BASELINE_AI_ROADMAP.md's M55 for the
        // full numbers. This test locks in the shipped behavior: even a
        // route this airline has now read as unprofitable for many
        // consecutive quarters in a row still only gets a fare cut.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
        };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: history);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<CloseRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>()); // the cut still applies
    }

    // --- NetworkOptimizerStrategy follow-up: enableSustainedSingleAircraftClosure (default false, opt-in) ---

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_NoRouteHistoryAtAll_TreatedAsZeroQuarters_StillOnlyCuts()
    {
        // RouteHistoryByPair null (permissive-default convention, same as
        // every other nullable StrategyContext field) - sustainedQuarters
        // defaults to 0, well below the threshold, so this is really just
        // exercising the null-RouteHistoryByPair branch specifically, not
        // a new behavior.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: null);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Empty(orders.OfType<CloseRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_RouteHistoryPresentButNoEntryForThisPair_TreatedAsZeroQuarters_StillOnlyCuts()
    {
        // Distinct from the null-dictionary case above: RouteHistoryByPair
        // itself is real and non-null, just has no entry for this specific
        // pair (a route this airline only just started flying, say) -
        // GetValueOrDefault's own null result, not the dictionary's.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>();
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: history);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Empty(orders.OfType<CloseRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_NullRivalCountByServedRoute_TreatedAsUncontested_Closes()
    {
        // RivalCountByServedRoute null (permissive-default convention) -
        // treated the same as zero rivals (uncontested), so a sustained
        // single-aircraft route still closes even when this specific
        // field is entirely absent, not just present-and-zero.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
        };
        // quarterNumber: 100 - well past GameEras.MidGameStartQuarter (41)
        // + the 8-quarter threshold, so the real quarters-since-MidGame
        // cap (see AiToolkit's own doc comment) doesn't defeat this case.
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: null, routeHistoryByPair: history, quarterNumber: 100);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Single(orders.OfType<CloseRouteOrder>());
        Assert.Empty(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_SustainedUncontestedSingleAircraft_Closes()
    {
        // Same exact fixture as the test above (20 consecutive unprofitable
        // quarters, well past the 8-quarter threshold, uncontested) - only
        // difference is enableSustainedSingleAircraftClosure: true. This is
        // the real, new protective behavior. quarterNumber: 100 for the
        // same reason as the test above - past the quarters-since-MidGame cap.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
        };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: history, quarterNumber: 100);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Single(orders.OfType<CloseRouteOrder>());
        Assert.Empty(orders.OfType<SetFareOrder>()); // close instead of a wasted cut, not alongside one
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_StreakStartedBeforeMidGame_StillCloses()
    {
        // The streak (20) began before the mid-game (quarter 43, 3 quarters
        // in). It used to get zero credit, and since the streak and the
        // mid-game clock grow together, a route already losing at quarter
        // 41 could never close. Full credit now; pacing (one closure per
        // airline per quarter) keeps a backlog from closing all at once.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
        };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: history, quarterNumber: 43);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Single(orders.OfType<CloseRouteOrder>());
        Assert.Empty(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_SeveralEligible_ClosesOnlyTheWorstLoserThisQuarter()
    {
        // Two eligible dead routes: only the bigger loser closes now; the
        // other just gets its fare cut and waits for a later quarter.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var c = MakeCity("c", Region.NorthAmerica, 2, 2, 50);
        var smallerLoss = new Route(a, b, BigAircraft, AircraftCount: 1);
        var biggerLoss = new Route(a, c, BigAircraft, AircraftCount: 1);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
            [QuarterEngine.NormalizedPairKey(a, c)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
        };
        var context = MakeContext(new[] { a, b, c }, a, routes: new[] { smallerLoss, biggerLoss }, routeHistoryByPair: history, quarterNumber: 100);
        var loss = (Route r) => FareCalculator.EstimatedProfit(r, RouteEvaluator.Evaluate(r, context.DemandModel).PassengersCarried);
        var worse = loss(smallerLoss) < loss(biggerLoss) ? smallerLoss : biggerLoss;
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        var closed = Assert.Single(orders.OfType<CloseRouteOrder>());
        Assert.Equal(worse.Destination.Id, closed.Destination.Id);
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_BelowThreshold_StillOnlyCuts()
    {
        // 7 consecutive quarters - one short of SustainedSingleAircraftClosureThreshold
        // (8) - locks in the exact boundary. quarterNumber: 100, well past
        // the quarters-since-MidGame cap, so this genuinely tests the
        // threshold itself, not an incidental cap-to-zero.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 7),
        };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: history, quarterNumber: 100);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Empty(orders.OfType<CloseRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledClosure_Contested_StillOnlyCutsRegardlessOfHowLongSustained()
    {
        // Same 20-quarter streak as the "closes" test above, but contested
        // (a real rival present) - uncontested-only is a deliberate scope
        // limit (M54's own original reasoning, kept: a contested route's
        // unprofitability reading carries real volatility a rival exiting
        // could resolve on its own). quarterNumber: 100, well past the
        // quarters-since-MidGame cap, so contestedness is genuinely what's
        // under test here.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 1 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 20),
        };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, rivalCountByServedRoute: rivalCount, routeHistoryByPair: history, quarterNumber: 100);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableSustainedSingleAircraftClosure: true);

        Assert.Empty(orders.OfType<CloseRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_RealCarriedData_OverridesSoloEstimate()
    {
        // Aircraft's small capacity against real demand is profitable
        // under the solo estimate alone (see ProfitableRoute_DoesNotCutFare)
        // - but LastQuarterSeatsCarriedByRoute says this airline is
        // really only carrying a tiny fraction of that (losing a
        // competitive fight the solo estimate can't see), which should
        // now drive a cut the solo-only view never would have.
        //
        // Existing-route-evaluation audit follow-up: the raise loop used
        // to read the naive solo estimate directly, so this same route
        // (solo-saturated) would ALSO get a same-quarter raise alongside
        // the real-data-driven cut - a real, self-contradictory
        // fare-raise-and-cut-together outcome. The raise loop now uses
        // the same real carried figure, so with real carried this tiny,
        // no raise fires at all - just the one, correct cut.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var realCarried = new System.Collections.Generic.Dictionary<(string, string), long> { [QuarterEngine.NormalizedPairKey(a, b)] = 1 };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, lastQuarterSeatsCarriedByRoute: realCarried);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        var order = Assert.Single(orders.OfType<SetFareOrder>());
        Assert.True(order.FarePerPassenger < route.FarePerPassenger);
    }

    [Fact]
    public void ApplyManagementToolkit_ContestedRouteSoloSaturatedButRealShareLow_DoesNotRaise()
    {
        // Existing-route-evaluation audit finding: a route that reads as
        // sold out under the fare-agnostic solo estimate (RouteEvaluator's
        // own min(demand, capacity)/capacity) but where this airline's own
        // real, competitively-resolved carried volume is far below that
        // (a rival winning most of the real share) must not get a fare
        // raise - raising would only suppress demand further via
        // FareCalculator.DemandDeltaFraction, on a route already losing
        // the fight for it. Real carried set low enough that the real
        // load factor is comfortably under SaturatedLoadFactorCeiling even
        // though the solo estimate (Aircraft's own small capacity against
        // this pair's real demand, per ProfitableRoute_DoesNotCutFare) is
        // fully saturated, and high enough that the route stays real-profitable
        // (no unwanted cut either) - isolates the raise-loop fix alone.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        // 85% of capacity - comfortably above FareCalculator's own ~77%
        // breakeven load factor at the default 30% margin (so no cut
        // fires either), comfortably below SaturatedLoadFactorCeiling
        // (0.95) (so this test isolates the raise-loop fix specifically).
        var realCarried = new System.Collections.Generic.Dictionary<(string, string), long> { [QuarterEngine.NormalizedPairKey(a, b)] = (long)(route.SeatsPerQuarter * 0.85) };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, lastQuarterSeatsCarriedByRoute: realCarried);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_LastQuarterDataMissingThisPair_FallsBackToSoloEstimate()
    {
        // The dict itself is non-null (real data exists for other
        // routes) but has no entry for THIS pair - falls back to the
        // solo estimate exactly like a fully-null dict would, rather
        // than misreading a missing key as "carried zero passengers."
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var elsewhere = MakeCity("el", Region.NorthAmerica, 5, 5, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var realCarried = new System.Collections.Generic.Dictionary<(string, string), long> { [QuarterEngine.NormalizedPairKey(a, elsewhere)] = 1 };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, lastQuarterSeatsCarriedByRoute: realCarried);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.DoesNotContain(orders.OfType<SetFareOrder>(), o => o.FarePerPassenger < route.FarePerPassenger);
    }

    // --- Geopolitical-aircraft-restrictions follow-up (docs/GEOPOLITICAL_AIRCRAFT_RESTRICTIONS_ROADMAP.md): FindMostProfitablePair's own idle-vs-acquire split ---

    [Fact]
    public void FindMostProfitablePair_NonIdleCandidate_ExcludedWhenNotInLeasableTypes_ReturnsNull()
    {
        // Nothing idle, and the only era-available type isn't in
        // LeasableTypes (an embargoed bloc) - the whole candidate pool is
        // empty, so the search finds nothing rather than proposing an
        // order QuarterEngine would reject.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var context = MakeContext(new[] { a, b }, a, eraTypes: new[] { Aircraft }, leasableTypes: Array.Empty<AircraftType>());

        var best = AiToolkit.FindMostProfitablePair(context, new System.Collections.Generic.HashSet<int>(), new System.Collections.Generic.HashSet<string> { "a" }, _ => true);

        Assert.Null(best);
    }

    [Fact]
    public void FindMostProfitablePair_IdleOwnedCandidate_StillConsideredEvenWhenNotInLeasableTypes()
    {
        // An idle unit of that exact type means no fresh lease is needed
        // at all - the embargo (LeasableTypes empty) never applies to
        // reusing an aircraft this airline already owns.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, eraTypes: new[] { Aircraft }, fleet: fleet, leasableTypes: Array.Empty<AircraftType>());

        var best = AiToolkit.FindMostProfitablePair(context, new System.Collections.Generic.HashSet<int>(), new System.Collections.Generic.HashSet<string> { "a" }, _ => true);

        Assert.NotNull(best);
        Assert.Equal(Aircraft, best!.Value.Aircraft);
        Assert.True(best.Value.UsesIdleUnit);
    }

    // --- AI-type-swap follow-up (docs/AI_AIRCRAFT_TYPE_SWAP_DESIGN.md): EvaluateTypeSwapCandidate / TryProposeTypeSwap / RecentlySwappedPairKeys ---

    // These two, against the weight-50/weight-50 pair every fixture here
    // shares (~758,269 pax/qtr demand at 157km): BigAircraft's 100,000
    // seats is grossly oversized (profit ~-$1.17B, verified numerically
    // via a real AeroNext.Core scratch run, not guessed), and
    // MediumAircraft's 200 seats is genuinely, substantially more
    // profitable than Aircraft's own 100 seats ($785,668 vs. $430,534 -
    // an 82.5% improvement, comfortably clearing
    // ProactiveSwapMinimumProfitImprovementFraction's 50% bar).
    // BelowBarAircraft's 150 seats ($608,478, a 41.4% improvement) is
    // deliberately just under that same bar.
    private static readonly AircraftType MediumAircraft = new("med", "Medium", Seats: 200, RangeKm: 10_000, CruiseSpeedKmh: 900, CostPerAvailableSeatKm: 0.1);
    private static readonly AircraftType BelowBarAircraft = new("below", "BelowBar", Seats: 150, RangeKm: 10_000, CruiseSpeedKmh: 900, CostPerAvailableSeatKm: 0.1);

    [Fact]
    public void RecentlySwappedPairKeys_NullRouteHistory_ReturnsEmpty()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var context = MakeContext(new[] { a, b }, a, quarterNumber: 10, routeHistoryByPair: null);

        Assert.Empty(AiToolkit.RecentlySwappedPairKeys(context, AiToolkit.TypeSwapCooldownQuarters));
    }

    [Fact]
    public void RecentlySwappedPairKeys_WithinCooldown_Excluded_JustOutside_Included()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var c = MakeCity("c", Region.NorthAmerica, 2, 2, 50);
        var d = MakeCity("d", Region.NorthAmerica, 3, 3, 50);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(null, null, 0, LastTypeSwapQuarter: 7), // quarter 10 - 7 = 3 < 4
            [QuarterEngine.NormalizedPairKey(c, d)] = new(null, null, 0, LastTypeSwapQuarter: 6), // quarter 10 - 6 = 4, not < 4
        };
        var context = MakeContext(new[] { a, b, c, d }, a, quarterNumber: 10, routeHistoryByPair: history);

        var result = AiToolkit.RecentlySwappedPairKeys(context, AiToolkit.TypeSwapCooldownQuarters);

        Assert.Contains(QuarterEngine.NormalizedPairKey(a, b), result);
        Assert.DoesNotContain(QuarterEngine.NormalizedPairKey(c, d), result);
    }

    [Fact]
    public void ApplyManagementToolkit_ReactiveSwapCandidate_ButNoActionLeft_FallsBackToTheFareCut()
    {
        // A losing route with a better idle type ready - but the strategy
        // already spent the whole action budget. The swap can't go out, so
        // the route still gets the free fare cut rather than nothing.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet, actionCap: 3);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 3, enableReactiveTypeSwap: true);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_Reactive_GrosslyOversizedIncumbent_PicksTheBetterIdleType()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet);
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: true);

        Assert.NotNull(candidate);
        Assert.Equal(Aircraft, candidate!.Value.Type);
        Assert.True(candidate.Value.UsesIdleUnit);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_Reactive_NoAlternateTypeAtAll_ReturnsNull()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft }); // only its own current type is era-available
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: true);

        Assert.Null(candidate);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_Proactive_ClearsFiftyPercentBar_ReturnsCandidate()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, MediumAircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { Aircraft, MediumAircraft }, fleet: fleet);
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: false);

        Assert.NotNull(candidate);
        Assert.Equal(MediumAircraft, candidate!.Value.Type);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_Proactive_BelowFiftyPercentBar_ReturnsNull()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, BelowBarAircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { Aircraft, BelowBarAircraft }, fleet: fleet);
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: false);

        Assert.Null(candidate);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_ExcludesTheRoutesOwnCurrentType()
    {
        // Even when the current type is technically "best" among what
        // AllPairs would otherwise consider, it must never be offered
        // back as its own swap candidate - AdjustRouteOrder would reject
        // a same-type request anyway.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, MediumAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { MediumAircraft, Aircraft }, fleet: fleet);
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: false);

        // Aircraft (100 seats) is a worse fit than MediumAircraft (200
        // seats) here, so nothing clears the proactive bar - but the key
        // assertion is what it does NOT return, not just null overall.
        Assert.True(candidate is null || candidate.Value.Type != MediumAircraft);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_AllowLeaseOrBuyFalse_ExcludesNonIdleTypes_EvenIfBetter()
    {
        // DistressStrategy follow-up: a strictly better type with no idle
        // unit must be excluded entirely when allowLeaseOrBuy is false -
        // not returned with UsesIdleUnit: false expecting the caller to
        // filter it out itself.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        // Aircraft is era-available (a genuinely better fit than BigAircraft) but NOT idle - no fleet passed.
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft });
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: true, allowLeaseOrBuy: false);

        Assert.Null(candidate);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_AllowLeaseOrBuyFalse_StillReturnsAGenuinelyIdleCandidate()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet);
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: true, allowLeaseOrBuy: false);

        Assert.NotNull(candidate);
        Assert.Equal(Aircraft, candidate!.Value.Type);
        Assert.True(candidate.Value.UsesIdleUnit);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_NonIdleType_ExcludedWhenNotInPurchasableOrLeasableTypes()
    {
        // Geopolitical-aircraft-restrictions follow-up: a non-idle
        // candidate must be legal to at least buy or lease - here it's
        // legal for neither (both narrowed lists are empty, e.g. an
        // embargoed bloc), so it's excluded even though it's a genuinely
        // better fit and era-available.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft },
            purchasableTypes: Array.Empty<AircraftType>(), leasableTypes: Array.Empty<AircraftType>());
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: true);

        Assert.Null(candidate);
    }

    [Fact]
    public void EvaluateTypeSwapCandidate_IdleType_StillConsideredEvenWhenNotInPurchasableOrLeasableTypes()
    {
        // An already-owned aircraft can always keep flying regardless of
        // embargo - only *acquiring a new one* is ever restricted.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet,
            purchasableTypes: Array.Empty<AircraftType>(), leasableTypes: Array.Empty<AircraftType>());
        var load = RouteEvaluator.EvaluateNetwork(context.CurrentRoutes, context.DemandModel).Single();

        var candidate = AiToolkit.EvaluateTypeSwapCandidate(context, load, new System.Collections.Generic.HashSet<int>(), isReactive: true);

        Assert.NotNull(candidate);
        Assert.Equal(Aircraft, candidate!.Value.Type);
        Assert.True(candidate.Value.UsesIdleUnit);
    }

    [Fact]
    public void TryProposeTypeSwap_IdleUnit_EmitsAdjustRouteOrderOnly_CostsOneAction()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var candidate = (Type: Aircraft, ProfitDelta: Money.FromDollars(1), UsesIdleUnit: true, CanBuyOutright: false);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 0;
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3, fleet: fleet);

        AiToolkit.TryProposeTypeSwap(context, load, candidate, orders, reservedUnitIds, ref spent);

        var order = Assert.Single(orders);
        var adjust = Assert.IsType<AdjustRouteOrder>(order);
        Assert.Equal(Aircraft, adjust.AircraftType);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_RequiresLease_EmitsLeaseAlone_CostsOneAction()
    {
        // Leasing resolves next quarter now (two-phase,
        // docs/AIRCRAFT_ACQUISITION_ROADMAP.md) - no AdjustRouteOrder yet,
        // mirroring the CanBuyOutright path below.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var candidate = (Type: Aircraft, ProfitDelta: Money.FromDollars(1), UsesIdleUnit: false, CanBuyOutright: false);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 0;
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3);

        AiToolkit.TryProposeTypeSwap(context, load, candidate, orders, reservedUnitIds, ref spent);

        var order = Assert.Single(orders);
        Assert.IsType<LeaseAircraftOrder>(order);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_CanBuyOutright_EmitsAircraftOrderOnly_NoAdjustYet_CostsOneAction()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var candidate = (Type: Aircraft, ProfitDelta: Money.FromDollars(1), UsesIdleUnit: false, CanBuyOutright: true);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 0;
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3);

        AiToolkit.TryProposeTypeSwap(context, load, candidate, orders, reservedUnitIds, ref spent);

        var order = Assert.Single(orders);
        Assert.IsType<AircraftOrder>(order);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_NullCandidate_NoOp()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 0;
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3);

        AiToolkit.TryProposeTypeSwap(context, load, null, orders, reservedUnitIds, ref spent);

        Assert.Empty(orders);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_OverBudget_IdlePath_NoOp()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var candidate = (Type: Aircraft, ProfitDelta: Money.FromDollars(1), UsesIdleUnit: true, CanBuyOutright: false);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 3;
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3);

        AiToolkit.TryProposeTypeSwap(context, load, candidate, orders, reservedUnitIds, ref spent);

        Assert.Empty(orders);
        Assert.Equal(3, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_OverBudget_BuyOutrightPath_NoOp()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var candidate = (Type: Aircraft, ProfitDelta: Money.FromDollars(1), UsesIdleUnit: false, CanBuyOutright: true);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 3;
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3);

        AiToolkit.TryProposeTypeSwap(context, load, candidate, orders, reservedUnitIds, ref spent);

        Assert.Empty(orders);
        Assert.Equal(3, spent);
    }

    [Fact]
    public void TryProposeTypeSwap_OverBudget_LeasePath_NoOp()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var candidate = (Type: Aircraft, ProfitDelta: Money.FromDollars(1), UsesIdleUnit: false, CanBuyOutright: false);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reservedUnitIds = new System.Collections.Generic.HashSet<int>();
        var spent = 3; // 3 + 1 (lease path's own cost, now 1 not 2) > actionCap 3
        var load = new RouteLoad(route, DemandPassengers: 1, SeatsPerQuarter: 1, PassengersCarried: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, actionCap: 3);

        AiToolkit.TryProposeTypeSwap(context, load, candidate, orders, reservedUnitIds, ref spent);

        Assert.Empty(orders);
        Assert.Equal(3, spent);
    }

    // --- ApplyManagementToolkit: enableReactiveTypeSwap / enableProactiveTypeSwap / allowTypeSwapLeaseOrBuy integration ---

    [Fact]
    public void ApplyManagementToolkit_DisabledTypeSwap_ByteIdenticalToBeforeThisExisted()
    {
        // The ablation guarantee: with enableReactiveTypeSwap/
        // enableProactiveTypeSwap both left at their default false, even
        // a grossly oversized, unprofitable route with a real idle
        // better-fit type sitting right there still only gets the
        // pre-existing fare-cut response, exactly as before this
        // feature existed.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledTypeSwap_ReactiveFires_InsteadOfCutOrShrink()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 3);
        // Enough idle units for any demand-sized swap (at most the route's 3).
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 3, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableReactiveTypeSwap: true);

        var adjust = Assert.Single(orders.OfType<AdjustRouteOrder>());
        Assert.Equal(Aircraft, adjust.AircraftType);
        Assert.Empty(orders.OfType<CloseRouteOrder>()); // the swap already resizes the route - shrink is redundant, skipped
        Assert.Empty(orders.OfType<SetFareOrder>()); // let the new type play out with real data next quarter
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledTypeSwap_ClosureEligibleRoute_ClosesInstead_SwapNeverAttempted()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var rivalCount = new System.Collections.Generic.Dictionary<(string, string), int> { [QuarterEngine.NormalizedPairKey(a, b)] = 0 };
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(null, null, ConsecutiveUnprofitableQuarters: 20),
        };
        // quarterNumber: 100, well past MidGameStartQuarter, so the raw
        // 20-quarter streak isn't zeroed out by the "zero credit if the
        // raw streak predates MidGame itself" rule - same convention the
        // existing SustainedSingleAircraftClosureThreshold boundary test
        // already uses.
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet,
            rivalCountByServedRoute: rivalCount, routeHistoryByPair: history, quarterNumber: 100);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0,
            enableSustainedSingleAircraftClosure: true, enableReactiveTypeSwap: true);

        Assert.Single(orders.OfType<CloseRouteOrder>());
        Assert.Empty(orders.OfType<AdjustRouteOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledTypeSwap_RecentlySwapped_CooldownBlocksIt_FallsBackToCutFare()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(a, b)] = new(null, null, 0, LastTypeSwapQuarter: 8), // quarter 10 - 8 = 2 < TypeSwapCooldownQuarters (4)
        };
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet,
            quarterNumber: 10, routeHistoryByPair: history);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableReactiveTypeSwap: true);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledTypeSwap_ProactiveFires_OnAHealthyRoute()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, MediumAircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { Aircraft, MediumAircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableProactiveTypeSwap: true);

        var adjust = Assert.Single(orders.OfType<AdjustRouteOrder>());
        Assert.Equal(MediumAircraft, adjust.AircraftType);
    }

    [Fact]
    public void ApplyManagementToolkit_EnabledTypeSwap_HealthyRouteNoBigImprovement_DoesNothing()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, BelowBarAircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { Aircraft, BelowBarAircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableProactiveTypeSwap: true);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_ReactiveOnly_DoesNotProactivelySwapAHealthyRoute()
    {
        // The split from a single flag (M66) to independent
        // reactive/proactive toggles must actually be independent - a
        // caller passing only enableReactiveTypeSwap must never also get
        // proactive behavior for free.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, Aircraft, AircraftCount: 1); // profitable
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, MediumAircraft, quantity: 1, FleetOwnershipMode.Owned); // a clearly better idle type
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { Aircraft, MediumAircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableReactiveTypeSwap: true);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_ProactiveOnly_DoesNotReactivelySwapAnUnprofitableRoute()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1); // grossly unprofitable
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0, enableProactiveTypeSwap: true);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
        Assert.Single(orders.OfType<SetFareOrder>()); // falls back to the ordinary cut, unaffected
    }

    [Fact]
    public void ApplyManagementToolkit_LeaseOrBuyDisallowed_SkipsALeaseRequiringCandidate_FallsBackToCutFare()
    {
        // DistressStrategy follow-up: allowTypeSwapLeaseOrBuy: false must
        // reject a candidate that would need a fresh lease/purchase, even
        // though it would otherwise clear the reactive bar easily -
        // falls back to the ordinary fare cut instead of swapping.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }); // Aircraft is era-available but NOT idle (no fleet passed)
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0,
            enableReactiveTypeSwap: true, allowTypeSwapLeaseOrBuy: false);

        Assert.Empty(orders.OfType<AdjustRouteOrder>());
        Assert.Empty(orders.OfType<LeaseAircraftOrder>());
        Assert.Single(orders.OfType<SetFareOrder>());
    }

    [Fact]
    public void ApplyManagementToolkit_LeaseOrBuyDisallowed_StillSwapsWhenAnIdleCandidateExists()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = new Route(a, b, BigAircraft, AircraftCount: 1);
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var context = MakeContext(new[] { a, b }, a, routes: new[] { route }, eraTypes: new[] { BigAircraft, Aircraft }, fleet: fleet);
        var orders = new System.Collections.Generic.List<QuarterOrder>();

        AiToolkit.ApplyManagementToolkit(context, orders, new System.Collections.Generic.HashSet<int>(), spentBeforeToolkit: 0,
            enableReactiveTypeSwap: true, allowTypeSwapLeaseOrBuy: false);

        var adjust = Assert.Single(orders.OfType<AdjustRouteOrder>());
        Assert.Equal(Aircraft, adjust.AircraftType);
    }

    // --- ApplyMarketingCampaign (value-based redesign: the campaign with the largest estimated net gain, if positive) ---

    // The weight-50/weight-50 pair every fixture here shares has ~758,269
    // pax/qtr of demand at 157km (see the type-swap fixtures above). At
    // that demand a route campaign costs ~$37.9M ($50 per passenger of
    // demand) and a network campaign $100k per route. Aircraft (100 seats,
    // ~75,400 seats/qtr there) always runs full - no spare seats, so no
    // campaign can add passengers. BigAircraft (100,000 seats) always has
    // tens of millions of spare seats, so a campaign's reach is limited
    // only by demand, and FareOverride alone decides whether it pays.
    private static readonly AircraftType BigAircraft = new("big", "Big", Seats: 100_000, RangeKm: 10_000, CruiseSpeedKmh: 900, CostPerAvailableSeatKm: 0.1);

    private static StrategyContext MakeMarketingContext(
        IReadOnlyList<Route> routes,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), int>? rivalCountByServedRoute,
        Money? availableCash = null, int actionCap = 3,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), AiRouteHistory>? routeHistoryByPair = null,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), long>? lastQuarterSeatsCarriedByRoute = null)
    {
        var home = routes.Count > 0 ? routes[0].Origin : MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var cities = routes.SelectMany(r => new[] { r.Origin, r.Destination }).Distinct().DefaultIfEmpty(home).ToList();

        return new(routes, actionCap, cities, DemandModel, new[] { Aircraft }, AirlineFleet.Empty, home.Region, home,
            AvailableCash: availableCash, RivalCountByServedRoute: rivalCountByServedRoute, RouteHistoryByPair: routeHistoryByPair,
            LastQuarterSeatsCarriedByRoute: lastQuarterSeatsCarriedByRoute);
    }

    private static System.Collections.Generic.Dictionary<(string, string), int> Rivals(params (Route Route, int Count)[] entries) =>
        entries.ToDictionary(e => QuarterEngine.NormalizedPairKey(e.Route.Origin, e.Route.Destination), e => e.Count);

    private static Route SpareSeatRoute(City from, City to, long fareDollars) =>
        new(from, to, BigAircraft, AircraftCount: 1, FareOverride: Money.FromDollars(fareDollars));

    private static (List<QuarterOrder> Orders, int Spent) Market(StrategyContext context, int spentBefore = 0)
    {
        var orders = new List<QuarterOrder>();
        var spent = spentBefore;
        AiToolkit.ApplyMarketingCampaign(context, orders, ref spent);
        return (orders, spent);
    }

    [Fact]
    public void ApplyMarketingCampaign_NullRivalCount_NoOp()
    {
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);

        var (orders, spent) = Market(MakeMarketingContext(new[] { route }, rivalCountByServedRoute: null, availableCash: Money.FromDollars(1_000_000_000)));

        Assert.Empty(orders);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void ApplyMarketingCampaign_BudgetExhausted_NoOp()
    {
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);

        var (orders, spent) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(1_000_000_000), actionCap: 1), spentBefore: 1);

        Assert.Empty(orders);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void ApplyMarketingCampaign_UncontestedRouteAlreadyFull_NoOp()
    {
        // No spare seats means no campaign can add a single passenger.
        var route = new Route(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), Aircraft, AircraftCount: 1);

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(1_000_000_000)));

        Assert.Empty(orders);
    }

    [Fact]
    public void ApplyMarketingCampaign_UncontestedRouteWithSpareSeats_ProposesRouteMarketingOrder()
    {
        // The case the old trigger never covered: no rival, empty seats. At
        // $1,000 a route campaign nets ~$341M (half of demand into spare
        // seats, less its ~$37.9M cost) - more than a network campaign's
        // ~$114M on a one-route network.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = SpareSeatRoute(a, b, 1_000);

        var (orders, spent) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(1_000_000_000)));

        var order = Assert.Single(orders.OfType<RouteMarketingOrder>());
        Assert.Equal((a.Id, b.Id), (order.Origin.Id, order.Destination.Id));
        Assert.Empty(orders.OfType<NetworkMarketingOrder>());
        Assert.Equal(1, spent);
    }

    [Fact]
    public void ApplyMarketingCampaign_FareTooLowForAnyCampaignToPay_NoOp()
    {
        // Plenty of spare seats, but at 1 cent a passenger neither campaign
        // earns back its cost.
        var route = new Route(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), BigAircraft, AircraftCount: 1, FareOverride: new Money(1));

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(1_000_000_000)));

        Assert.Empty(orders);
    }

    [Fact]
    public void ApplyMarketingCampaign_PicksTheRouteWithTheLargestNetGain()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var cheaper = SpareSeatRoute(a, MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);
        var pricier = SpareSeatRoute(a, MakeCity("c", Region.NorthAmerica, -1, -1, 50), 2_000); // same distance, same demand, twice the fare

        var (orders, _) = Market(MakeMarketingContext(new[] { cheaper, pricier }, Rivals((cheaper, 0), (pricier, 0)), availableCash: Money.FromDollars(1_000_000_000)));

        var order = Assert.Single(orders.OfType<RouteMarketingOrder>());
        Assert.Equal("c", order.Destination.Id);
    }

    [Fact]
    public void ApplyMarketingCampaign_ManyRoutesWithSpareSeats_NetworkCampaignBeatsAnySingleRoute()
    {
        // Four identical spare-seat routes: a network campaign's +15% on
        // all four (~$455M net) outweighs a route campaign's +50% on one
        // (~$341M net).
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var routes = new[]
        {
            SpareSeatRoute(a, MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000),
            SpareSeatRoute(a, MakeCity("c", Region.NorthAmerica, 1, -1, 50), 1_000),
            SpareSeatRoute(a, MakeCity("d", Region.NorthAmerica, -1, 1, 50), 1_000),
            SpareSeatRoute(a, MakeCity("e", Region.NorthAmerica, -1, -1, 50), 1_000),
        };

        var (orders, spent) = Market(MakeMarketingContext(routes, Rivals(routes.Select(r => (r, 0)).ToArray()), availableCash: Money.FromDollars(1_000_000_000)));

        Assert.Single(orders.OfType<NetworkMarketingOrder>());
        Assert.Empty(orders.OfType<RouteMarketingOrder>());
        Assert.Equal(1, spent);
    }

    [Fact]
    public void ApplyMarketingCampaign_ContestedRoute_ShareGainThatPays_ProposesRouteMarketingOrder()
    {
        // One equal rival: a route campaign lifts this airline's share from
        // 1/2 to 1.5/2.5, a tenth of demand - ~$75.8M at $1,000, ~$37.9M net
        // of cost, ahead of the network campaign's smaller share gain.
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 50);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 50);
        var route = SpareSeatRoute(a, b, 1_000);

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 1)), availableCash: Money.FromDollars(1_000_000_000)));

        Assert.Single(orders.OfType<RouteMarketingOrder>());
    }

    [Fact]
    public void ApplyMarketingCampaign_RealCarriedFillsTheSeats_NoOp()
    {
        // Last quarter's real carried figure (not the solo estimate) decides
        // spare seats: a full route has nothing to fill, however big the
        // aircraft.
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);
        var carried = new System.Collections.Generic.Dictionary<(string, string), long>
        {
            [QuarterEngine.NormalizedPairKey(route.Origin, route.Destination)] = route.SeatsPerQuarter,
        };

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(1_000_000_000), lastQuarterSeatsCarriedByRoute: carried));

        Assert.Empty(orders);
    }

    [Fact]
    public void ApplyMarketingCampaign_LongUnprofitableStreak_StillMarketedWhenTheCampaignPays()
    {
        // M58's give-up rule is gone: a campaign that pays back is worth
        // running whatever the route's history, and one that doesn't never
        // clears the net-gain check in the first place.
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);
        var history = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory>
        {
            [QuarterEngine.NormalizedPairKey(route.Origin, route.Destination)] = new(LastShrunkQuarter: null, LastClosedQuarter: null, ConsecutiveUnprofitableQuarters: 10),
        };

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(1_000_000_000), routeHistoryByPair: history));

        Assert.Single(orders.OfType<RouteMarketingOrder>());
    }

    [Fact]
    public void ApplyMarketingCampaign_RouteCampaignUnaffordable_FallsBackToAffordableNetworkCampaign()
    {
        // $200k covers the $100k network campaign but not the ~$37.9M route one.
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(200_000)));

        Assert.Single(orders.OfType<NetworkMarketingOrder>());
        Assert.Empty(orders.OfType<RouteMarketingOrder>());
    }

    [Fact]
    public void ApplyMarketingCampaign_NeitherCampaignAffordable_NoOp()
    {
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);

        var (orders, spent) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: Money.FromDollars(50_000)));

        Assert.Empty(orders);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void ApplyMarketingCampaign_NullAvailableCash_TreatedAsAffordable_PermissiveDefault()
    {
        var route = SpareSeatRoute(MakeCity("a", Region.NorthAmerica, 0, 0, 50), MakeCity("b", Region.NorthAmerica, 1, 1, 50), 1_000);

        var (orders, _) = Market(MakeMarketingContext(new[] { route }, Rivals((route, 0)), availableCash: null));

        Assert.Single(orders.OfType<RouteMarketingOrder>());
    }

    // --- M64: route-opening consolidation bonus ---
    //
    // Direct unit tests for the shared multiplier both real strategies'
    // route-opening rankings wire in (RapidExpansionStrategy's own
    // DecideOrders_ConsolidationBonus_* tests prove the real end-to-end
    // wiring works in at least one strategy; these test the shared,
    // pure-function mechanism itself, deliberately independent of any one
    // strategy's own fare/capacity-cap complexity).

    [Fact]
    public void ConsolidationMultiplier_ZeroShareOnBothSides_IsExactlyOne()
    {
        var a = MakeCity("a", Region.EastAsia, 0, 0, 50);
        var b = MakeCity("b", Region.EastAsia, 0, 10, 50);

        var multiplier = AiToolkit.ConsolidationMultiplier(a, b, new System.Collections.Generic.Dictionary<string, double>());

        Assert.Equal(1.0, multiplier);
    }

    [Fact]
    public void ConsolidationMultiplier_UsesTheHigherOfTheTwoSidesShares_NotTheSum()
    {
        var a = MakeCity("a", Region.EastAsia, 0, 0, 50);
        var b = MakeCity("b", Region.EastAsia, 0, 10, 50);
        var shareByCityId = new System.Collections.Generic.Dictionary<string, double> { ["a"] = 0.2, ["b"] = 0.8 };

        var multiplier = AiToolkit.ConsolidationMultiplier(a, b, shareByCityId);

        // Math.Max(0.2, 0.8) = 0.8, not 0.2+0.8=1.0 - touching an
        // already-used city on either end benefits once, not twice.
        Assert.Equal(1.0 + AiToolkit.ConsolidationBonusFraction * 0.8, multiplier, precision: 9);
    }

    [Fact]
    public void ConsolidationMultiplier_AtFullShare_EqualsOnePlusTheBoundedFraction()
    {
        var a = MakeCity("a", Region.EastAsia, 0, 0, 50);
        var b = MakeCity("b", Region.EastAsia, 0, 10, 50);
        var shareByCityId = new System.Collections.Generic.Dictionary<string, double> { ["a"] = 1.0 };

        var multiplier = AiToolkit.ConsolidationMultiplier(a, b, shareByCityId);

        Assert.Equal(1.0 + AiToolkit.ConsolidationBonusFraction, multiplier, precision: 9);
    }

    [Fact]
    public void EffectiveDemandScore_MultipliesRawPassengersPerQuarterByTheConsolidationMultiplier()
    {
        var a = MakeCity("a", Region.EastAsia, 0, 0, 50);
        var b = MakeCity("b", Region.EastAsia, 0, 10, 50);
        var pair = new PairDemand(a, b, DistanceKm: 1000, PassengersPerQuarter: 10_000);
        var shareByCityId = new System.Collections.Generic.Dictionary<string, double> { ["a"] = 1.0 };

        var score = AiToolkit.EffectiveDemandScore(pair, shareByCityId);

        Assert.Equal(10_000 * (1.0 + AiToolkit.ConsolidationBonusFraction), score, precision: 6);
    }

    // --- DistanceFromNetworkKm / MaxEraAircraftRangeKm (gateway-relevance follow-up) ---

    [Fact]
    public void DistanceFromNetworkKm_WithNoRoutesYet_MeasuresFromHomeCityOnly()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var candidate = MakeCity("far", Region.Europe, 10, 10, 50, isGateway: true);
        var context = MakeContext(new[] { home, candidate }, home);

        var expected = GreatCircle.DistanceKm(home, candidate);
        Assert.Equal(expected, AiToolkit.DistanceFromNetworkKm(context, candidate), precision: 3);
    }

    [Fact]
    public void DistanceFromNetworkKm_UsesTheNearestTouchedCity_NotJustHome()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var servedFarOut = MakeCity("mid", Region.NorthAmerica, 5, 5, 60);
        var candidate = MakeCity("far", Region.Europe, 6, 6, 50, isGateway: true);
        var routes = new[] { new Route(home, servedFarOut, Aircraft, AircraftCount: 1) };
        var context = MakeContext(new[] { home, servedFarOut, candidate }, home, routes: routes);

        // The airline's own route already reaches "mid", much closer to the
        // candidate than home is - the network's own footprint, not just
        // the starting city, is what should count.
        var fromHome = GreatCircle.DistanceKm(home, candidate);
        var fromMid = GreatCircle.DistanceKm(servedFarOut, candidate);
        Assert.True(fromMid < fromHome, "test fixture sanity: mid must really be closer to the candidate than home is");
        Assert.Equal(fromMid, AiToolkit.DistanceFromNetworkKm(context, candidate), precision: 3);
    }

    [Fact]
    public void MaxEraAircraftRangeKm_IsTheLongestAvailableType_NotTheOwnedFleet()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var shortRange = new AircraftType("short", "Short", Seats: 50, RangeKm: 1_000);
        var longRange = new AircraftType("long", "Long", Seats: 50, RangeKm: 9_000);
        var context = new StrategyContext(
            Array.Empty<Route>(), 3, new[] { home }, DemandModel, new[] { shortRange, longRange }, AirlineFleet.Empty, home.Region, home);

        Assert.Equal(9_000, AiToolkit.MaxEraAircraftRangeKm(context));
    }

    [Fact]
    public void MaxEraAircraftRangeKm_NoEraTypesAvailable_IsZero()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var context = new StrategyContext(
            Array.Empty<Route>(), 3, new[] { home }, DemandModel, Array.Empty<AircraftType>(), AirlineFleet.Empty, home.Region, home);

        Assert.Equal(0, AiToolkit.MaxEraAircraftRangeKm(context));
    }

    // --- TryProposeCandidate / TryOrientFromValidOrigin ---

    [Fact]
    public void TryProposeCandidate_BudgetAlreadySpent_ProposesNothing()
    {
        // Every current caller checks the budget itself before calling, so
        // this is the method's own guard for any caller that doesn't.
        var home = MakeCity("h", Region.NorthAmerica, 0, 0, 100);
        var other = MakeCity("o", Region.NorthAmerica, 1, 1, 100);
        var context = MakeContext(new[] { home, other }, home, actionCap: 3);
        (PairDemand, AircraftType, Money, bool)? best = (new PairDemand(home, other, 150, 1_000), Aircraft, Money.FromDollars(1), false);
        var validOrigins = new HashSet<string> { home.Id };

        var blockedOrders = new List<QuarterOrder>();
        var blockedSpent = 3;
        AiToolkit.TryProposeCandidate(context, best, validOrigins, blockedOrders, new HashSet<int>(), new Dictionary<string, int>(), new Dictionary<string, int>(), ref blockedSpent);

        // Control: the identical call with one action left does propose,
        // so the empty result above really is the budget guard.
        var allowedOrders = new List<QuarterOrder>();
        var allowedSpent = 2;
        AiToolkit.TryProposeCandidate(context, best, validOrigins, allowedOrders, new HashSet<int>(), new Dictionary<string, int>(), new Dictionary<string, int>(), ref allowedSpent);

        Assert.Empty(blockedOrders);
        Assert.Equal(3, blockedSpent);
        Assert.IsType<LeaseAircraftOrder>(Assert.Single(allowedOrders));
        Assert.Equal(3, allowedSpent);
    }

    [Fact]
    public void TryProposeCandidate_RouteAlreadyOnOrder_LeasesNothing()
    {
        // The aircraft on order for this pair arrives idle and opens it then.
        var home = MakeCity("h", Region.NorthAmerica, 0, 0, 100);
        var other = MakeCity("o", Region.NorthAmerica, 1, 1, 100);
        var forThisPair = new AircraftPurpose(AircraftPurposeKind.NewRoute, other, home);
        var context = MakeContext(new[] { home, other }, home, actionCap: 3) with { AircraftOnOrder = OnOrder(BigAircraft, 1, forThisPair) };
        (PairDemand, AircraftType, Money, bool)? best = (new PairDemand(home, other, 150, 1_000), Aircraft, Money.FromDollars(1), false);
        var orders = new List<QuarterOrder>();
        var spent = 0;

        AiToolkit.TryProposeCandidate(context, best, new HashSet<string> { home.Id }, orders, new HashSet<int>(), new Dictionary<string, int>(), new Dictionary<string, int>(), ref spent);

        Assert.Empty(orders);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void TryProposeCandidate_TypeOnOrderForAnotherRoute_LeasesForThisOne()
    {
        var home = MakeCity("h", Region.NorthAmerica, 0, 0, 100);
        var other = MakeCity("o", Region.NorthAmerica, 1, 1, 100);
        var elsewhere = new AircraftPurpose(AircraftPurposeKind.NewRoute, home, MakeCity("z", Region.NorthAmerica, 5, 5, 100));
        var context = MakeContext(new[] { home, other }, home, actionCap: 3) with { AircraftOnOrder = OnOrder(Aircraft, 1, elsewhere) };
        (PairDemand, AircraftType, Money, bool)? best = (new PairDemand(home, other, 150, 1_000), Aircraft, Money.FromDollars(1), false);
        var orders = new List<QuarterOrder>();
        var spent = 0;

        AiToolkit.TryProposeCandidate(context, best, new HashSet<string> { home.Id }, orders, new HashSet<int>(), new Dictionary<string, int>(), new Dictionary<string, int>(), ref spent);

        var lease = Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders));
        Assert.Equal(new AircraftPurpose(AircraftPurposeKind.NewRoute, home, other), lease.Purpose);
    }

    [Fact]
    public void TryOrientFromValidOrigin_NeitherEndpointValid_ReturnsFalse()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 100);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 100);

        var oriented = AiToolkit.TryOrientFromValidOrigin(new PairDemand(a, b, 150, 1_000), new HashSet<string> { "elsewhere" }, out _, out _);

        Assert.False(oriented);
    }

    [Fact]
    public void TryOrientFromValidOrigin_OnlyDestinationValid_FlipsOrientation()
    {
        var a = MakeCity("a", Region.NorthAmerica, 0, 0, 100);
        var b = MakeCity("b", Region.NorthAmerica, 1, 1, 100);

        var oriented = AiToolkit.TryOrientFromValidOrigin(new PairDemand(a, b, 150, 1_000), new HashSet<string> { b.Id }, out var origin, out var destination);

        Assert.True(oriented);
        Assert.Equal(b.Id, origin.Id);
        Assert.Equal(a.Id, destination.Id);
    }

    // --- CanOpenNow / new-route searches only consider routes that can be opened now ---

    private static StrategyContext MakeOpenabilityContext(
        IReadOnlyList<City> cities, City home, IReadOnlyDictionary<string, int>? availableSlots = null,
        IReadOnlyDictionary<string, int>? cityWideSlotsRemaining = null, AirlineFleet? fleet = null) =>
        new(Array.Empty<Route>(), 3, cities, DemandModel, new[] { Aircraft }, fleet ?? AirlineFleet.Empty, home.Region, home,
            AvailableSlotsByCity: availableSlots, CityWideSlotsRemaining: cityWideSlotsRemaining);

    private static bool CanOpen(StrategyContext context, City a, City b, Dictionary<string, int>? slotsReserved = null) =>
        AiToolkit.CanOpenNow(context, new PairDemand(a, b, 150, 1_000), new HashSet<string> { context.HomeCity.Id },
            slotsReserved ?? new Dictionary<string, int>(), new Dictionary<string, int>());

    [Fact]
    public void CanOpenNow_GatewayEndpointWithoutASlot_False()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var gateway = MakeCity("gw", Region.NorthAmerica, 1, 1, 50, isGateway: true);

        Assert.False(CanOpen(MakeOpenabilityContext(new[] { home, gateway }, home, availableSlots: new Dictionary<string, int>()), home, gateway));
    }

    [Fact]
    public void CanOpenNow_GatewayEndpointWithASlot_True()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var gateway = MakeCity("gw", Region.NorthAmerica, 1, 1, 50, isGateway: true);

        Assert.True(CanOpen(MakeOpenabilityContext(new[] { home, gateway }, home, availableSlots: new Dictionary<string, int> { ["gw"] = 1 }), home, gateway));
    }

    [Fact]
    public void CanOpenNow_OnlySlotAlreadyReservedEarlierThisQuarter_False()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var gateway = MakeCity("gw", Region.NorthAmerica, 1, 1, 50, isGateway: true);
        var context = MakeOpenabilityContext(new[] { home, gateway }, home, availableSlots: new Dictionary<string, int> { ["gw"] = 1 });

        Assert.False(CanOpen(context, home, gateway, slotsReserved: new Dictionary<string, int> { ["gw"] = 1 }));
    }

    [Fact]
    public void CanOpenNow_CityWithNoCapacityLeft_False()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var full = MakeCity("full", Region.NorthAmerica, 1, 1, 50, autoCapacity: 5);

        Assert.False(CanOpen(MakeOpenabilityContext(new[] { home, full }, home, cityWideSlotsRemaining: new Dictionary<string, int> { ["full"] = 0 }), home, full));
    }

    [Fact]
    public void CanOpenNow_NeitherEndpointAValidOrigin_False()
    {
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 50);
        var a = MakeCity("a", Region.NorthAmerica, 1, 1, 50);
        var b = MakeCity("b", Region.NorthAmerica, 2, 2, 50);

        Assert.False(CanOpen(MakeOpenabilityContext(new[] { home, a, b }, home), a, b));
    }

    [Fact]
    public void FindMostProfitablePair_TopPairHasNoGatewaySlot_ReturnsTheBestOpenableOneInstead()
    {
        // The heavier gateway pair is the most profitable, but the airline
        // holds no slot there, so the search returns the best pair it can
        // actually open. Control: holding a slot at the gateway, it wins.
        var home = MakeCity("home", Region.NorthAmerica, 0, 0, 100);
        var gateway = MakeCity("gw", Region.NorthAmerica, 1, 1, 100, isGateway: true);
        var plain = MakeCity("plain", Region.NorthAmerica, -1, -1, 50);
        var cities = new[] { home, gateway, plain };
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, quantity: 1, FleetOwnershipMode.Owned);
        var validOrigins = new HashSet<string> { home.Id };

        var blocked = AiToolkit.FindMostProfitablePair(
            MakeOpenabilityContext(cities, home, availableSlots: new Dictionary<string, int>(), fleet: fleet),
            new HashSet<int>(), validOrigins, _ => true);
        var control = AiToolkit.FindMostProfitablePair(
            MakeOpenabilityContext(cities, home, availableSlots: new Dictionary<string, int> { ["gw"] = 1 }, fleet: fleet),
            new HashSet<int>(), validOrigins, _ => true);

        Assert.NotNull(blocked);
        Assert.NotNull(control);
        Assert.Contains("plain", new[] { blocked.Value.Pair.Origin.Id, blocked.Value.Pair.Destination.Id });
        Assert.Contains("gw", new[] { control.Value.Pair.Origin.Id, control.Value.Pair.Destination.Id });
    }

    // --- ActOnOrderReasons: aircraft that arrived for a reason go to it first ---

    // A busy pair (ra-rb, flown by 2 of Aircraft), an open one (ra-rc) and
    // a thin, losing one (ra-rd). On ra-rb a 200-seat swap earns more than
    // the 100 seats flying it; a 50-seat one earns less.
    private static readonly City RA = MakeCity("ra", Region.NorthAmerica, 0, 0, 100);
    private static readonly City RB = MakeCity("rb", Region.NorthAmerica, 3, 3, 100);
    private static readonly City RC = MakeCity("rc", Region.NorthAmerica, 3, -3, 100);
    private static readonly City RD = MakeCity("rd", Region.NorthAmerica, 0, 10, 1);
    private static readonly City Abroad = MakeCity("ab", Region.Europe, 5, 5, 100);
    private static readonly AircraftType Bigger = Aircraft with { Id = "bigger", Seats = 200 };
    private static readonly AircraftType Smaller = Aircraft with { Id = "smaller", Seats = 50 };

    private static StrategyContext ReasonContext(AirlineFleet fleet, int actionCap = 3, IReadOnlyList<Route>? routes = null, int quarterNumber = 1,
        System.Collections.Generic.IReadOnlyDictionary<(string OriginId, string DestinationId), AiRouteHistory>? history = null) =>
        MakeContext(new[] { RA, RB, RC, RD, Abroad }, RA, actionCap: actionCap, routes: routes ?? new[] { new Route(RA, RB, Aircraft, AircraftCount: 2) },
            fleet: fleet, eraTypes: new[] { Aircraft, Bigger, Smaller }, quarterNumber: quarterNumber, routeHistoryByPair: history);

    private static AirlineFleet Arrived(AircraftType type, int quantity, AircraftPurposeKind kind, City origin, City destination, AirlineFleet? fleet = null) =>
        FleetLedger.ApplyDelivery(fleet ?? AirlineFleet.Empty, type, quantity, FleetOwnershipMode.Owned, new AircraftPurpose(kind, origin, destination));

    private static (System.Collections.Generic.List<QuarterOrder> Orders, System.Collections.Generic.HashSet<int> Reserved, int Spent) ActOnReasons(
        StrategyContext context, int spent = 0, Func<AircraftPurpose, bool>? accepts = null, System.Collections.Generic.IEnumerable<int>? alreadyReserved = null)
    {
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var reserved = new System.Collections.Generic.HashSet<int>(alreadyReserved ?? Array.Empty<int>());
        AiToolkit.ActOnOrderReasons(context, orders, reserved, new System.Collections.Generic.Dictionary<string, int>(), new System.Collections.Generic.Dictionary<string, int>(), ref spent, accepts);
        return (orders, reserved, spent);
    }

    [Fact]
    public void ActOnOrderReasons_NoReasonedAircraft_DoesNothing()
    {
        var (orders, reserved, spent) = ActOnReasons(ReasonContext(FleetLedger.ApplyDelivery(AirlineFleet.Empty, Bigger, 2, FleetOwnershipMode.Owned)));

        Assert.Empty(orders);
        Assert.Empty(reserved);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void ActOnOrderReasons_SwapArrived_SwapsAtTheSizedCount()
    {
        // The route was given the other way round: still the same route.
        var (orders, reserved, spent) = ActOnReasons(ReasonContext(Arrived(Bigger, 2, AircraftPurposeKind.TypeSwap, RB, RA)));

        var swap = Assert.IsType<AdjustRouteOrder>(Assert.Single(orders));
        Assert.Equal((RA, RB, Bigger.Id, 2), (swap.Origin, swap.Destination, swap.AircraftType.Id, swap.AircraftCount));
        Assert.Equal(new[] { 1, 2 }, reserved.OrderBy(id => id));
        Assert.Equal(1, spent);
    }

    [Fact]
    public void ActOnOrderReasons_SwapPartlyArrived_RestOnOrder_HoldsWithoutAnAction()
    {
        var context = ReasonContext(Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RB))
            with { AircraftOnOrder = OnOrder(Bigger, 1, new AircraftPurpose(AircraftPurposeKind.TypeSwap, RA, RB)) };

        var (orders, reserved, spent) = ActOnReasons(context);

        Assert.Empty(orders);
        Assert.Equal(new[] { 1 }, reserved);
        Assert.Equal(0, spent);
    }

    [Fact]
    public void ActOnOrderReasons_SwapPartlyArrived_NothingMoreComing_SwapsWithWhatArrived()
    {
        var (orders, _, _) = ActOnReasons(ReasonContext(Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RB)));

        Assert.Equal(1, Assert.IsType<AdjustRouteOrder>(Assert.Single(orders)).AircraftCount);
    }

    [Fact]
    public void ActOnOrderReasons_SwapTopsUpWithASpareAircraft_NeverOneHeldForAnotherRoute()
    {
        // The swap wants 3: 1 spare (unit 1), 1 arrived for it (unit 2), and
        // 1 arrived for a new route elsewhere (unit 3) - that one isn't taken.
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Bigger, 1, FleetOwnershipMode.Owned);
        fleet = Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RB, fleet);
        fleet = Arrived(Bigger, 1, AircraftPurposeKind.NewRoute, RA, RC, fleet);

        var (orders, reserved, _) = ActOnReasons(ReasonContext(fleet, routes: new[] { new Route(RA, RB, Aircraft, AircraftCount: 3) }), spent: 2);

        Assert.Equal(2, Assert.IsType<AdjustRouteOrder>(Assert.Single(orders)).AircraftCount);
        Assert.Equal(new[] { 1, 2, 3 }, reserved.OrderBy(id => id)); // 3 held for its own route, no action left for it
    }

    [Fact]
    public void ActOnOrderReasons_SwapNeverTopsUpWithAnAircraftAlreadyReserved()
    {
        // Unit 1 is a spare the caller already reserved; the swap goes ahead
        // with the one that arrived for it.
        var fleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Bigger, 1, FleetOwnershipMode.Owned);
        fleet = Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RB, fleet);

        var (orders, reserved, _) = ActOnReasons(ReasonContext(fleet), alreadyReserved: new[] { 1 });

        Assert.Equal(1, Assert.IsType<AdjustRouteOrder>(Assert.Single(orders)).AircraftCount);
        Assert.Equal(new[] { 1, 2 }, reserved.OrderBy(id => id));
    }

    [Fact]
    public void ActOnOrderReasons_ValidReason_NoActionLeft_HeldForLater()
    {
        var (orders, reserved, spent) = ActOnReasons(ReasonContext(Arrived(Bigger, 2, AircraftPurposeKind.TypeSwap, RA, RB)), spent: 3);

        Assert.Empty(orders);
        Assert.Equal(new[] { 1, 2 }, reserved.OrderBy(id => id));
        Assert.Equal(3, spent);
    }

    [Fact]
    public void ActOnOrderReasons_SwapNoLongerValid_Released()
    {
        var pairKey = QuarterEngine.NormalizedPairKey(RA, RB);
        var justSwapped = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [pairKey] = new(null, null, 0, LastTypeSwapQuarter: 9) };
        var cases = new[]
        {
            ReasonContext(Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RC)), // the route is gone
            ReasonContext(Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RB), routes: new[] { new Route(RA, RB, Bigger, 2) }), // already flies it
            ReasonContext(Arrived(Bigger, 1, AircraftPurposeKind.TypeSwap, RA, RB), quarterNumber: 10, history: justSwapped), // just re-fleeted another way
            ReasonContext(Arrived(Smaller, 1, AircraftPurposeKind.TypeSwap, RA, RB)), // no longer an improvement
            ReasonContext(Arrived(Bigger with { Id = "short", RangeKm = 10 }, 1, AircraftPurposeKind.TypeSwap, RA, RB)), // can't fly it
        };

        foreach (var context in cases)
        {
            var (orders, reserved, spent) = ActOnReasons(context);
            Assert.Empty(orders);
            Assert.Empty(reserved);
            Assert.Equal(0, spent);
        }
    }

    [Fact]
    public void ActOnOrderReasons_GrowArrived_PlacesOneAQuarter_HoldsTheRest()
    {
        var (orders, reserved, spent) = ActOnReasons(ReasonContext(Arrived(Aircraft, 2, AircraftPurposeKind.GrowRoute, RB, RA)));

        var grow = Assert.IsType<RouteOrder>(Assert.Single(orders));
        Assert.Equal((RA, RB, Aircraft.Id), (grow.Origin, grow.Destination, grow.Aircraft.Id));
        Assert.Equal(new[] { 1, 2 }, reserved.OrderBy(id => id));
        Assert.Equal(1, spent);
    }

    [Fact]
    public void ActOnOrderReasons_GrowNoActionLeft_Held()
    {
        var (orders, reserved, _) = ActOnReasons(ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, RB)), spent: 3);

        Assert.Empty(orders);
        Assert.Equal(new[] { 1 }, reserved);
    }

    [Fact]
    public void ActOnOrderReasons_GrowNoLongerValid_Released()
    {
        var pairKey = QuarterEngine.NormalizedPairKey(RA, RB);
        var emptySeats = new System.Collections.Generic.Dictionary<(string, string), long> { [pairKey] = 10 };
        var justShrunk = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [pairKey] = new(LastShrunkQuarter: 9, null, 0) };
        var gateway = RB with { IsGateway = true, GateCapacity = 3 };
        var cases = new[]
        {
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, RC)), // the route is gone
            ReasonContext(Arrived(Bigger, 1, AircraftPurposeKind.GrowRoute, RA, RB)), // the route flies another type now
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, RB), quarterNumber: 10, history: justShrunk), // just shrunk
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, RB)) with { LastQuarterSeatsCarriedByRoute = emptySeats }, // empty seats
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, gateway), routes: new[] { new Route(RA, gateway, Aircraft, 2) })
                with { AvailableSlotsByCity = new System.Collections.Generic.Dictionary<string, int> { [gateway.Id] = 0 } }, // no slot
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, RB with { AutoCapacity = 4 }), routes: new[] { new Route(RA, RB with { AutoCapacity = 4 }, Aircraft, 2) })
                with { CityWideSlotsRemaining = new System.Collections.Generic.Dictionary<string, int> { [RB.Id] = 0 } }, // no room at the city
        };

        foreach (var (context, i) in cases.Select((c, i) => (c, i)))
        {
            var (orders, reserved, _) = ActOnReasons(context);
            Assert.True(orders.Count == 0 && reserved.Count == 0, $"case {i}");
        }
    }

    [Fact]
    public void ActOnOrderReasons_NewRouteArrived_OpensItFromTheNetwork()
    {
        // Given from the far end; opened from home, where the airline can originate.
        var (orders, reserved, spent) = ActOnReasons(ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RC, RA)));

        var open = Assert.IsType<RouteOrder>(Assert.Single(orders));
        Assert.Equal((RA, RC), (open.Origin, open.Destination));
        Assert.Equal(new[] { 1 }, reserved);
        Assert.Equal(1, spent);
    }

    [Fact]
    public void ActOnOrderReasons_NewRouteNoActionLeft_Held()
    {
        var (orders, reserved, _) = ActOnReasons(ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RC)), spent: 3);

        Assert.Empty(orders);
        Assert.Equal(new[] { 1 }, reserved);
    }

    [Fact]
    public void ActOnOrderReasons_NewRouteNoLongerValid_Released()
    {
        var justClosed = new System.Collections.Generic.Dictionary<(string, string), AiRouteHistory> { [QuarterEngine.NormalizedPairKey(RA, RC)] = new(null, LastClosedQuarter: 9, 0) };
        var cases = new[]
        {
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RB)), // already served
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RC), quarterNumber: 10, history: justClosed), // just closed
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RC, RD)), // neither end in the network
            ReasonContext(Arrived(Aircraft with { Id = "short", RangeKm = 10 }, 1, AircraftPurposeKind.NewRoute, RA, RC)), // out of range
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RC with { AutoCapacity = 4 }))
                with { CityWideSlotsRemaining = new System.Collections.Generic.Dictionary<string, int> { [RC.Id] = 0 } }, // no room to open it
            ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RD)), // no longer profitable
        };

        foreach (var (context, i) in cases.Select((c, i) => (c, i)))
        {
            var (orders, reserved, _) = ActOnReasons(context);
            Assert.True(orders.Count == 0 && reserved.Count == 0, $"case {i}");
        }
    }

    [Fact]
    public void ActOnOrderReasons_OldestAircraftFirst_WhenActionsRunOut()
    {
        // One action left: the growth aircraft (unit 1) arrived first.
        var fleet = Arrived(Aircraft, 1, AircraftPurposeKind.GrowRoute, RA, RB);
        fleet = Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RC, fleet);

        var (orders, reserved, _) = ActOnReasons(ReasonContext(fleet), spent: 2);

        Assert.Equal(RB, Assert.IsType<RouteOrder>(Assert.Single(orders)).Destination);
        Assert.Equal(new[] { 1, 2 }, reserved.OrderBy(id => id));
    }

    [Fact]
    public void ActOnOrderReasons_ReasonTheStrategyDoesNotTake_Released()
    {
        var (orders, reserved, _) = ActOnReasons(ReasonContext(Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RC)), accepts: _ => false);

        Assert.Empty(orders);
        Assert.Empty(reserved);
    }

    // --- Slot claims: a new route on order keeps its slot when it's the slot's best use ---

    // RC with city-wide capacity: one slot left there this quarter.
    private static readonly City RCcap = RC with { AutoCapacity = 4 };
    private static readonly City Big = MakeCity("big", Region.NorthAmerica, 3, -12, 100_000);

    private static StrategyContext ClaimContext(IReadOnlyList<Route> routes, AircraftPurpose? onOrder = null, City? limited = null) =>
        MakeContext(new[] { RA, RB, RCcap, RD, Big }, RA, routes: routes, eraTypes: new[] { Aircraft })
            with
            {
                AircraftOnOrder = OnOrder(Aircraft, 1, onOrder ?? new AircraftPurpose(AircraftPurposeKind.NewRoute, RA, RCcap)),
                CityWideSlotsRemaining = new System.Collections.Generic.Dictionary<string, int> { [(limited ?? RCcap).Id] = 1 },
            };

    private static System.Collections.Generic.Dictionary<string, int> ClaimedCityRoom(StrategyContext context, Func<AircraftPurpose, bool>? accepts = null)
    {
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var citySpend = new System.Collections.Generic.Dictionary<string, int>();
        var spent = 0;
        AiToolkit.ActOnOrderReasons(context, orders, new System.Collections.Generic.HashSet<int>(), new System.Collections.Generic.Dictionary<string, int>(), citySpend, ref spent, accepts);
        Assert.Empty(orders); // a claim costs no action
        return citySpend;
    }

    [Fact]
    public void SlotClaim_RouteOnOrder_NoBetterUseOfTheSlot_Reserved()
    {
        // The only other uses of RC's slot run through thin RD - unprofitable.
        var citySpend = ClaimedCityRoom(ClaimContext(new[] { new Route(RA, RD, Aircraft, 1) }));

        Assert.Equal(1, citySpend.GetValueOrDefault(RCcap.Id));
    }

    [Fact]
    public void SlotClaim_AnotherAircraftOnARouteThroughTheCityEarnsMore_LeftForIt()
    {
        var busy = new Route(Big, RCcap, Aircraft, 1);
        var context = ClaimContext(new[] { busy }) with { OwnFleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, 1, FleetOwnershipMode.Owned) };
        var claimProfit = AiToolkit.EstimatedRealProfit(context, context.DemandModel.ForPair(RA, RCcap), Aircraft, requiresLease: false);
        Assert.True(AiToolkit.MarginalProfitOfAnotherAircraft(context, busy, requiresLease: false) > claimProfit); // the premise

        Assert.Empty(ClaimedCityRoom(context));

        // With no idle aircraft to add, that better use can't take the
        // slot this quarter - the claim keeps it.
        Assert.Equal(1, ClaimedCityRoom(context with { OwnFleet = AirlineFleet.Empty }).GetValueOrDefault(RCcap.Id));
    }

    [Fact]
    public void SlotClaim_AnotherNewRouteToTheCityEarnsMore_LeftForIt()
    {
        // Big is in the network (served from RA) and Big-RC isn't flown yet.
        var context = ClaimContext(new[] { new Route(RA, Big, Aircraft, 1) }) with { OwnFleet = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, 1, FleetOwnershipMode.Owned) };
        var claimProfit = AiToolkit.EstimatedRealProfit(context, context.DemandModel.ForPair(RA, RCcap), Aircraft, requiresLease: false);
        Assert.True(AiToolkit.EstimatedRealProfit(context, context.DemandModel.ForPair(Big, RCcap), Aircraft, requiresLease: false) > claimProfit); // the premise

        Assert.Empty(ClaimedCityRoom(context));

        // Flying it would need a leased aircraft, which can't arrive
        // before next quarter - the claim keeps the slot.
        Assert.Equal(1, ClaimedCityRoom(context with { OwnFleet = AirlineFleet.Empty }).GetValueOrDefault(RCcap.Id));
    }

    [Fact]
    public void SlotClaim_NothingToClaim_NothingReserved()
    {
        var routes = new[] { new Route(RA, RD, Aircraft, 1) };
        var cases = new[]
        {
            ClaimContext(routes) with { CityWideSlotsRemaining = null }, // no slot data (permissive)
            ClaimContext(routes) with { AircraftOnOrder = null },
            ClaimContext(routes) with { AircraftOnOrder = OnOrder(Aircraft, 1, null) }, // ordered for no reason
            ClaimContext(routes, new AircraftPurpose(AircraftPurposeKind.GrowRoute, RA, RD)), // not a new route
            ClaimContext(new[] { new Route(RA, RCcap, Aircraft, 1) }), // already served
            ClaimContext(routes, new AircraftPurpose(AircraftPurposeKind.NewRoute, RB, RCcap)), // can't be flown from the network
            ClaimContext(routes, new AircraftPurpose(AircraftPurposeKind.NewRoute, RA, RB), limited: RCcap), // no slot-limited city on it
            ClaimContext(routes, new AircraftPurpose(AircraftPurposeKind.NewRoute, RCcap, RD)), // unprofitable
            ClaimContext(routes) with { CityWideSlotsRemaining = new System.Collections.Generic.Dictionary<string, int> { [RCcap.Id] = 0 } }, // no slot left to keep
        };

        foreach (var (context, i) in cases.Select((c, i) => (c, i)))
        {
            Assert.True(ClaimedCityRoom(context).Count == 0, $"case {i}");
        }

        Assert.Empty(ClaimedCityRoom(ClaimContext(routes), accepts: _ => false)); // a reason the strategy doesn't take
    }

    [Fact]
    public void SlotClaim_OutOfRangeForTheTypeOnOrder_NothingReserved()
    {
        var shortType = Aircraft with { Id = "short", RangeKm = 10 };
        var context = ClaimContext(new[] { new Route(RA, RD, Aircraft, 1) })
            with { AircraftOnOrder = OnOrder(shortType, 1, new AircraftPurpose(AircraftPurposeKind.NewRoute, RA, RCcap)) };

        Assert.Empty(ClaimedCityRoom(context));
    }

    [Fact]
    public void ClaimSlotsForNewRouteOrder_ReservesWhenBestUse_NothingWithoutSlotData()
    {
        var context = ClaimContext(new[] { new Route(RA, RD, Aircraft, 1) }) with { AircraftOnOrder = null };
        var citySpend = new System.Collections.Generic.Dictionary<string, int>();
        var validOrigins = AiToolkit.ValidOriginCityIds(context);

        AiToolkit.ClaimSlotsForNewRouteOrder(context, new System.Collections.Generic.HashSet<int>(), validOrigins, new System.Collections.Generic.Dictionary<string, int>(), citySpend, RCcap, RA, Aircraft, StopList.Empty);
        Assert.Equal(1, citySpend.GetValueOrDefault(RCcap.Id));

        var permissive = new System.Collections.Generic.Dictionary<string, int>();
        AiToolkit.ClaimSlotsForNewRouteOrder(context with { CityWideSlotsRemaining = null }, new System.Collections.Generic.HashSet<int>(), validOrigins, new System.Collections.Generic.Dictionary<string, int>(), permissive, RA, RCcap, Aircraft, StopList.Empty);
        Assert.Empty(permissive);
    }

    [Fact]
    public void SlotClaim_GatewaySlots_ReservedWhenOneIsFree()
    {
        var gate = MakeCity("gate", Region.NorthAmerica, 3, -3, 100, isGateway: true);
        StrategyContext Context(int free) =>
            MakeContext(new[] { RA, RB, gate, RD }, RA, routes: new[] { new Route(RA, RD, Aircraft, 1) }, eraTypes: new[] { Aircraft })
                with
                {
                    AircraftOnOrder = OnOrder(Aircraft, 1, new AircraftPurpose(AircraftPurposeKind.NewRoute, RA, gate)),
                    AvailableSlotsByCity = new System.Collections.Generic.Dictionary<string, int> { [gate.Id] = free },
                };

        Reserved(Context(1), out var slots);
        Assert.Equal(1, slots.GetValueOrDefault(gate.Id));

        Reserved(Context(0), out var none);
        Assert.Empty(none);

        static void Reserved(StrategyContext context, out System.Collections.Generic.Dictionary<string, int> slots)
        {
            slots = new System.Collections.Generic.Dictionary<string, int>();
            var spent = 0;
            AiToolkit.ActOnOrderReasons(context, new System.Collections.Generic.List<QuarterOrder>(), new System.Collections.Generic.HashSet<int>(), slots, new System.Collections.Generic.Dictionary<string, int>(), ref spent, accepts: null);
        }
    }

    [Fact]
    public void ClaimSlotsForNewRouteOrder_NoSlotLimitedCityOnTheRoute_NothingReserved()
    {
        var context = ClaimContext(new[] { new Route(RA, RD, Aircraft, 1) }) with { AircraftOnOrder = null };
        var citySpend = new System.Collections.Generic.Dictionary<string, int>();

        AiToolkit.ClaimSlotsForNewRouteOrder(context, new System.Collections.Generic.HashSet<int>(), AiToolkit.ValidOriginCityIds(context), new System.Collections.Generic.Dictionary<string, int>(), citySpend, RA, RB, Aircraft, StopList.Empty);

        Assert.Empty(citySpend);
    }

    [Fact]
    public void SlotClaim_RouteJustOpenedByAnArrivedAircraft_NotClaimedAgain()
    {
        // One aircraft for RA-RC arrived and opens it (taking the slot);
        // a second still on order for the same route claims nothing more.
        var context = ClaimContext(new[] { new Route(RA, RD, Aircraft, 1) }) with
        {
            OwnFleet = Arrived(Aircraft, 1, AircraftPurposeKind.NewRoute, RA, RCcap),
            CityWideSlotsRemaining = new System.Collections.Generic.Dictionary<string, int> { [RCcap.Id] = 2 },
        };
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var citySpend = new System.Collections.Generic.Dictionary<string, int>();
        var spent = 0;

        AiToolkit.ActOnOrderReasons(context, orders, new System.Collections.Generic.HashSet<int>(), new System.Collections.Generic.Dictionary<string, int>(), citySpend, ref spent);

        Assert.IsType<RouteOrder>(Assert.Single(orders));
        Assert.Equal(1, citySpend.GetValueOrDefault(RCcap.Id));
    }

    // --- Pairs opened this quarter count as served for the rest of it ---

    [Fact]
    public void WithPairsOpenedBy_NewPairsJoin_ServedAndGrownPairsDoNot()
    {
        var context = ReasonContext(AirlineFleet.Empty); // flies RA-RB
        var orders = new QuarterOrder[] { new RouteOrder(RA, RB, Aircraft), new RouteOrder(RC, RA, Aircraft), new SetFareOrder(RA, RD, Money.FromDollars(1)) };

        var after = AiToolkit.WithPairsOpenedBy(context, orders);

        Assert.Equal(new[] { QuarterEngine.NormalizedPairKey(RA, RC) }, after.PairsOpenedThisQuarter!);
        Assert.Same(after, AiToolkit.WithPairsOpenedBy(after, orders)); // nothing new
        Assert.Same(context, AiToolkit.WithPairsOpenedBy(context, new QuarterOrder[] { new RouteOrder(RA, RB, Aircraft) }));

        var served = AiToolkit.ServedPairKeys(after);
        Assert.Contains(("ra", "rc"), served);
        Assert.Contains(("rc", "ra"), served);
        Assert.Contains(("rb", "ra"), served);
        Assert.DoesNotContain(("ra", "rd"), served);
    }

    [Fact]
    public void FindMostProfitablePair_SkipsAPairOpenedEarlierThisQuarter()
    {
        var idle = FleetLedger.ApplyDelivery(AirlineFleet.Empty, Aircraft, 1, FleetOwnershipMode.Owned);
        var context = ReasonContext(idle);
        var validOrigins = AiToolkit.ValidOriginCityIds(context);
        var noneReserved = new System.Collections.Generic.HashSet<int>();
        var best = AiToolkit.FindMostProfitablePair(context, noneReserved, validOrigins, _ => true, new System.Collections.Generic.Dictionary<string, int>(), new System.Collections.Generic.Dictionary<string, int>());
        Assert.NotNull(best);

        var opened = AiToolkit.WithPairsOpenedBy(context, new QuarterOrder[] { new RouteOrder(best.Value.Pair.Destination, best.Value.Pair.Origin, Aircraft) });
        var next = AiToolkit.FindMostProfitablePair(opened, noneReserved, validOrigins, _ => true, new System.Collections.Generic.Dictionary<string, int>(), new System.Collections.Generic.Dictionary<string, int>());

        Assert.NotEqual(QuarterEngine.NormalizedPairKey(best.Value.Pair.Origin, best.Value.Pair.Destination), next is null ? default : QuarterEngine.NormalizedPairKey(next.Value.Pair.Origin, next.Value.Pair.Destination));
    }

    [Fact]
    public void TryProposeCandidate_LeaseForANewRoute_ClaimsItsSlot()
    {
        var context = ClaimContext(new[] { new Route(RA, RD, Aircraft, 1) }) with { AircraftOnOrder = null };
        var candidate = (context.DemandModel.ForPair(RA, RCcap), Aircraft, Money.FromDollars(1), UsesIdleUnit: false);
        var orders = new System.Collections.Generic.List<QuarterOrder>();
        var citySpend = new System.Collections.Generic.Dictionary<string, int>();
        var spent = 0;

        AiToolkit.TryProposeCandidate(context, candidate, AiToolkit.ValidOriginCityIds(context), orders, new System.Collections.Generic.HashSet<int>(), new System.Collections.Generic.Dictionary<string, int>(), citySpend, ref spent);

        Assert.IsType<LeaseAircraftOrder>(Assert.Single(orders));
        Assert.Equal(1, citySpend.GetValueOrDefault(RCcap.Id));
    }

    [Fact]
    public void HomeRegionOnly_TakesSwapsAndGrowthAnywhere_NewRoutesOnlyAtHome()
    {
        var accepts = AiToolkit.HomeRegionOnly(ReasonContext(AirlineFleet.Empty));

        Assert.True(accepts(new AircraftPurpose(AircraftPurposeKind.NewRoute, RA, RC)));
        Assert.False(accepts(new AircraftPurpose(AircraftPurposeKind.NewRoute, RA, Abroad)));
        Assert.False(accepts(new AircraftPurpose(AircraftPurposeKind.NewRoute, Abroad, RA)));
        Assert.True(accepts(new AircraftPurpose(AircraftPurposeKind.GrowRoute, RA, Abroad)));
        Assert.True(accepts(new AircraftPurpose(AircraftPurposeKind.TypeSwap, RA, Abroad)));
    }
}
