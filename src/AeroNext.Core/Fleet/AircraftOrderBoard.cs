namespace AeroNext.Core.Fleet;

/// <summary>
/// The production backlog: orders not yet delivered, oldest first once
/// sorted for resolution. Immutable — AircraftOrderResolver produces a new
/// board rather than mutating this one.
/// </summary>
public sealed record AircraftOrderBoard(IReadOnlyList<PendingAircraftOrder> Queue)
{
    public static AircraftOrderBoard Empty { get; } = new(Array.Empty<PendingAircraftOrder>());

    /// <summary>
    /// One airline's own orders not yet delivered, in queue order - what
    /// that airline knows of its own orders, including why it placed each
    /// one (PendingAircraftOrder.Purpose).
    /// </summary>
    public IReadOnlyList<PendingAircraftOrder> OrdersOf(string airlineName) =>
        Queue.Where(p => p.Airline.Name == airlineName).ToList();
}
