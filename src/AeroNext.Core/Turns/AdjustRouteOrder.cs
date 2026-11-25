using AeroNext.Core.Airlines;
using AeroNext.Core.World;

namespace AeroNext.Core.Turns;

/// <summary>
/// Changes an already-served pair's aircraft type — the atomic,
/// same-quarter swap RouteOrder's own doc comment names as unsupported
/// ("swapping a route's type isn't supported yet"). Leaves the pair
/// flying AircraftCount aircraft of AircraftType - the player's choice,
/// from 1 up to the lower of the aircraft being replaced and the idle
/// units of AircraftType on hand (swap-keeps-count follow-up, decided by
/// the user 2026-11-24; the original design always reset to 1, which
/// parked every other aircraft the route had). Growing past the old count
/// is still ordinary RouteOrder growth at its own existing price. See
/// docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md for the full design and the
/// reasoning behind every rule below.
///
/// Rejected outright (see QuarterEngine) when: the pair isn't currently
/// served (use RouteOrder to open a genuinely new pair instead);
/// AircraftType matches the pair's current type (not a real change —
/// CloseRouteOrder already shrinks a route for nothing); the aircraft
/// can't reach this pair or isn't era-available yet; AircraftCount is
/// below 1 or above the route's current aircraft count; or fewer than
/// AircraftCount idle units of AircraftType exist. Always costs exactly 1
/// action whatever the count, and always resets FareOverride to the
/// computed default — a real, deliberate consequence of aircraft type
/// having its own cost structure, not a bug to work around.
///
/// Stops (docs/MULTI_STOP_ROUTES_DESIGN.md): the route's stop list after
/// the swap, which may be empty. A stop the route no longer makes frees
/// its slot; a stop it didn't make before needs a free slot. This is how a
/// route drops a refuelling stop once a longer-range type can fly it
/// nonstop. Every aircraft through a new gate-scarce stop needs its own
/// slot there, so a new stop needs AircraftCount free slots.
/// </summary>
public sealed record AdjustRouteOrder(City Origin, City Destination, AircraftType AircraftType, StopList Stops = default, int AircraftCount = 1) : QuarterOrder
{
    /// <summary>Whether AircraftType can physically fly every leg — mirrors RouteOrder.IsWithinRange.</summary>
    public bool IsWithinRange => RoutePath.IsWithinRange(Origin, Stops, Destination, AircraftType);
}
