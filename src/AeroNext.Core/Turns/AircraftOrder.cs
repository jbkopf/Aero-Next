using AeroNext.Core.Airlines;
using AeroNext.Core.Fleet;

namespace AeroNext.Core.Turns;

/// <summary>
/// A contested action — the scarce resource is delivery-line position, not
/// the airframe itself (CLAUDE.md). Always costs 1 action. Doesn't deliver
/// this quarter — see AeroNext.Core.Fleet.AircraftOrderResolver.
/// </summary>
/// <param name="Purpose">Why the aircraft are being bought (optional) - carried onto each delivered unit, see AircraftPurpose.</param>
public sealed record AircraftOrder(AircraftType Type, int Quantity, AircraftPurpose? Purpose = null) : QuarterOrder;
