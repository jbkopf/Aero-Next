# Changing an Existing Route's Aircraft Composition: Design

**Status: implemented.** `AdjustRouteOrder` (`src/AeroNext.Core/Turns/AdjustRouteOrder.cs`),
the `QuarterEngine` changes below, `BriefingGenerator`'s
`RouteAircraftTypeChanged` notification, and `RouteAdjustmentOptions`
(the future UI's query surface) are all shipped, matching this document
exactly — see `QuarterEngineTests.cs`, `BriefingGeneratorTests.cs`, and
`RouteAdjustmentOptionsTests.cs` for the full test coverage. Closes the
"Changing an existing route's aircraft *type*" item in
`BASELINE_AI_ROADMAP.md`'s "Kept in mind" section. Written per the user's
own direct request; kept as a permanent design record, not just a
planning artifact — every rule below is the real, current behavior.

## The problem

Today, a player who wants to fly a route with a different aircraft type
than whatever it currently uses has no seamless way to do it. Two
constraints compound:

1. **`RouteOrder` rejects a type mismatch outright.** `QuarterEngine.cs`
   (lines 437-456): if a pair already has a committed type — from
   `currentRoutes` (last quarter's state) or `committedTypeByPair` (an
   earlier `RouteOrder` for the same pair already applied this same
   quarter) — a `RouteOrder` asking for a *different* type is rejected,
   full stop. No partial/silent replacement.
2. **A close-then-reopen workaround exists, but always costs a gap
   quarter.** `CloseRouteOrder` can free the old units (free, one
   aircraft per application), and next quarter a fresh `RouteOrder` for
   the same pair with a new type succeeds — the pair disappears from
   `currentRoutes` once fully closed, so no stale commitment blocks it.
   But same-quarter close+reopen doesn't work: `QuarterEngine`'s
   validation loop reads `currentRoutes` as the quarter's *starting*
   state, never mutated mid-batch by an applied `CloseRouteOrder`. The
   route is genuinely unserved for one real quarter — lost revenue on
   that pair, and if a rival also serves it, the rival gets the *whole*
   pair uncontested that quarter (`CompetitiveMarket.Resolve`'s
   single-competitor branch).

The user's own direct requirement: this needs to be **seamless from the
player's perspective** — no gap quarter, one menu, submitted as one action.
The player should be able to set both the aircraft count *and* the aircraft
type for an existing route in one step, constrained to types they
currently hold at least one idle unit of, with sufficient range for the
pair.

Separately confirmed: aircraft type has a real cost implication, so
resetting the route's fare to the recomputed default on a type change is
**desired** behavior (not a bug to avoid) — the player just needs a
notification, so they aren't surprised by it.

## Decided scope

> **Superseded in part (2026-11-24, decided by the user):** a swap no
> longer always resets to 1. `AdjustRouteOrder.AircraftCount` (default 1)
> lets the player keep from 1 up to the lower of the aircraft being
> replaced and the idle units of the new type on hand
> (`RouteAdjustmentOptions.MaxSwapCount`). Still exactly 1 action whatever
> the count; it never adds capacity, so growth past the old count is still
> ordinary `RouteOrder` growth. A new gate-scarce stop needs one free slot
> per aircraft kept. Why: a 300-game Hard sweep found swaps were the main
> source of parked aircraft - each one reset its route to 1 and left on
> average 1.5 aircraft idle (about 25,000 across the sweep). The bullets
> below are the original reset-to-1 design, kept for the reasoning.
>
> **AI sizing (2026-11-25, decided by the user):** the AI sizes a swap to
> the route's expected demand from what a player sees of their own route
> (`AiToolkit.ExpectedRouteDemand`): passengers carried last quarter plus
> the ones it turned away, split with every rival on the pair. The target
> (`AiToolkit.SwapTargetCount`) is enough new aircraft for that, from 1 up
> to the route's current count. With that many idle units of the new type
> on hand it swaps now; with fewer it buys or leases the shortfall in one
> order (1 action) and swaps once they arrive. A distressed airline never
> acquires for a swap and uses the idle units it has. Measured on the
> same 300-game Hard sweep only sizing to idle units on hand left 84% of
> swaps on multi-aircraft routes keeping one aircraft: 62% of those had
> only 0-1 idle units of the new type, because the AI acquired swap
> aircraft one at a time.
>
> **AI knows its own orders (decided by the user):** the AI sees what it
> already has on the production line (`StrategyContext.AircraftOnOrder`,
> filled from `AircraftOrderBoard.OrdersOf`), the same order book a
> player sees, and why it placed each order (see "Order reasons" below).
> A swap's shortfall counts the aircraft already coming for that swap, so
> it orders only the rest, and nothing if they cover it. Growing a route
> or opening a new pair doesn't order again for a route that already has
> an aircraft coming (`StrategyContext.OnOrderFor`); the same type ordered
> for a different route doesn't count. Leases need no tracking: every
> lease request resolves at the start of the next quarter, before the AI
> decides anything, so none is ever pending.
>
> **Only acquire what can be acquired:** the AI buys a type only if it is
> on sale this quarter (`AiToolkit.CanPurchase`) and leases only if it is
> on the lease market (`AiToolkit.CanLease`). Why: out-of-production
> types that could still be leased (the Comet, the Tu-104) were being
> ordered outright every quarter. The engine rejected each order, so the
> AI spent an action, received nothing, and ordered again next quarter.
>
> Measured together on the same 300-game Hard sweep, against demand
> sizing alone:
>
> | | Demand sizing alone | + orders + purchasability |
> |---|---|---|
> | Swap orders | 67,327 | 48,403 |
> | Same type re-ordered within 4 quarters | 57.7% | 35.6% |
> | Multi-aircraft swaps keeping every aircraft | 78.9% | 80.0% |
> | Aircraft left parked by swaps | 3,388 | 3,992 |
>
> A third of those swap orders (33.5%) came after the delivered aircraft
> had been taken earlier in the same quarter by new-pair or growth steps,
> so the swap ordered again. Order reasons, below, fix this.
>
> **Order reasons (2026-12-14, decided by the user):** every buy or lease
> can carry the reason it was placed (`AircraftPurpose`): swap route X,
> grow route X, or open route X, where X is the unordered city pair.
> - *Carried, not remembered:* the reason travels on the order, through
>   the production line (kept across partial shipments) or the lease
>   pool, onto each delivered `FleetUnit`. One airline's lease requests
>   for a type still compete for the pool as one bidder; its allocation
>   fills them in the order submitted, one delivery per request, so each
>   unit keeps its own reason. Putting a unit on any route clears it.
> - *The engine respects it:* a `RouteOrder` or `AdjustRouteOrder` takes
>   idle units ordered for that route first, then ones with no reason,
>   and units ordered for another route only last
>   (`QuarterEngine.IdleUnitsForRoute`). A reason never stops a unit
>   being used.
> - *Reasons come first:* every strategy's first step
>   (`AiToolkit.ActOnOrderReasons`) re-checks the reasons on idle units,
>   oldest unit first, before any route is opened, grown or re-fleeted.
>   Still valid with an action to spare: acted on (1 action). Still valid
>   but no action left, or a swap whose remaining aircraft are still on
>   order: held, reserved from every other step. No longer valid (route
>   gone or already changed, just swapped/shrunk/closed, no longer
>   profitable or an improvement, out of reach, no slot): released, an
>   ordinary idle unit that quarter. A growth reason places one aircraft
>   a quarter. Home-region strategies only act on new routes at home; a
>   distressed airline only on swaps.
> - *Work under way isn't ordered twice:* while anything is on order or
>   held for a route's swap, growth or opening
>   (`StrategyContext.InHandOrOnOrderFor`), nothing more is ordered for
>   it. The first version only counted aircraft still on order, so the
>   swap check re-ordered for aircraft the reasons step was holding; the
>   surplus arrived after the swap and sat idle (idle share 8.7%, swaps
>   2.4x baseline).
>
> Measured on the same 300-game Hard sweep, against the state above:
>
> | | Before | Order reasons |
> |---|---|---|
> | Delivered aircraft in service the quarter they arrive | 79.5% | 91.6% |
> | Mean wait from delivery to service | 0.69 q | 0.30 q |
> | ...on the route they were ordered for | - | 90% |
> | Delivered aircraft retired without ever flying | 3,184 | 1,478 |
> | Idle share of the fleet | 5.4% | 6.5% |
> | Type swaps per 100 airline-quarters | 29.0 | 59.8 |
> | Swaps per swapped route | 1.82 | 2.26 |
> | Swaps reversed within 8 quarters | 1.8% | 3.5% |
> | Average winning quarter | 113.0 | 120.6 |
> | Games with a winner / with a bankruptcy | 300 / 2 | 298 / 2 |
>
> Swap counts and reversals before were measured on 100 of the games.
> One of the two games without a winner was a crash, found later (see
> "One route per pair" below).
>
> **Aircraft retired without ever flying (2026-12-18).** Traced over 50
> of those games: every one was shed by the long-idle rule (leases
> returned after 4 idle quarters, obsolete owned aircraft sold after 8),
> none in distress. Fixes, decided by the user:
> - *Swap, then shrink (19% of them, a bug):* the reasons step swapped a
>   route, then the management step's unprofitable-route loop shrank the
>   same route that quarter. The shrink detached one of the brand-new
>   aircraft. The management step now leaves alone any route an earlier
>   step changed that quarter (`AdjustRouteOrder` or `RouteOrder`): no
>   cut, shrink, closure or re-swap.
> - *No slot when the aircraft arrives (22%):* a new route with an
>   aircraft on order now claims its slots each quarter it waits
>   (`AiToolkit.ReserveSlotsForRoutesOnOrder`, and at order time,
>   `ClaimSlotsForNewRouteOrder`). The claim is weighed against the best
>   other use of each slot-limited city on the route, and the slot goes to
>   whichever is projected more profitable. Only uses that could take the
>   slot this quarter compete: an idle aircraft added to a route through
>   the city, or a new route there flown by an idle aircraft. The first
>   version also let uses that first need a bought or leased aircraft win.
>   Those can't take the slot before that aircraft arrives, so 89% of
>   claims stood aside and the slot went to whatever step ran next. Now
>   75% of claims reserve. City-wide capacity is shared, so a rival can
>   still take a claimed slot between quarters. A claim only binds this
>   airline.
>
> **One route per pair.** Routes are keyed by direction in the engine.
> After an arrived aircraft opened IST-DXB, a later step in the same
> quarter opened DXB-IST with a spare aircraft of another type: two
> routes on one pair, and a QA-harness crash. Now:
> - the engine rejects a `RouteOrder` flown the other way round from a
>   route already served or opened earlier that quarter;
> - every strategy counts pairs opened earlier in the quarter as served
>   (`StrategyContext.PairsOpenedThisQuarter`, `AiToolkit.WithPairsOpenedBy`,
>   `ServedPairKeys`);
> - Domestic's idle-aircraft branch now reserves the aircraft it uses,
>   like every other branch. Without that, the toolkit's
>   stranded-aircraft rule read it as spare once its pair counted as
>   served.
>
> Measured on the same 300-game Hard sweep, against order reasons:
>
> | | Order reasons | These fixes |
> |---|---|---|
> | Delivered aircraft in service the quarter they arrive | 91.6% | 94.6% |
> | Mean wait from delivery to service | 0.30 q | 0.21 q |
> | Never-flown per 1,000 airline-quarters, all | 10.2 | 9.4 |
> | ...ordered for a swap | 4.5 | 2.7 |
> | ...ordered for a new route | 4.3 | 5.4 |
> | ...ordered for growth | 1.4 | 1.3 |
> | Idle share of the fleet | 6.5% | 6.2% |
> | Type swaps per 100 airline-quarters | 59.8 | 67.9 |
> | Average winning quarter | 120.6 | 125.5 |
> | Games with a winner / with a bankruptcy / crashed | 298 / 2 / 1 | 300 / 3 / 0 |
>
> On the 50 traced games, rejected route orders fell from 252 to 98.
>
> **Open:** new-route aircraft retired unflown rose. On arrival they now
> mostly find no slot (rivals took the shared capacity) or the route no
> longer profitable, about a quarter each.
>
> **Open:** swaps doubled. Swaps the AI used to lose, when another step
> took the delivered aircraft, now finish, and an arrived swap only has
> to beat the route's current type, not clear the bar it was ordered
> under. Games also run about 8 quarters longer to a winner.

Answered directly by the user (recorded here so the reasoning survives
past this conversation):

- **A type change always resets the route to exactly 1 aircraft of the
  new type.** Not a target count chosen up front — the type-change
  action itself is a single, fixed-shape operation. If the player wants
  more than 1 of the new type, they get there by issuing ordinary
  `RouteOrder`s afterward (see below) — which can happen in the very
  same quarter, action budget permitting.
- **Growing beyond 1 uses the existing cost structure, unchanged.**
  Once the swap has happened, the route is just an ordinary
  single-aircraft route of the new type — a ordinary `RouteOrder` for
  that same pair, same type, grows it exactly as it would grow any other
  route today, at today's existing price (1 action per aircraft added).
  This replaces the whole standalone "count" parameter and its own cost
  formula from the first draft of this document — growth is no longer
  something the new order needs to know about at all, it's just
  `RouteOrder` doing what it already does.
- **Freed aircraft** (every unit that was flying the old type):
  become idle, same as `CloseRouteOrder` today. No retire-or-idle choice
  folded into this action — the player manages freed units separately.
- **Relationship to `RouteOrder`/`CloseRouteOrder`**: additive, not a
  replacement. Both keep working exactly as today for ordinary same-type
  growth/shrink. The new order exists only for the one thing neither of
  them can do: change a served pair's aircraft type without a gap
  quarter.
- **AI scope**: player-only this round. The order lives in
  `AeroNext.Core` like every `QuarterOrder`, so nothing structurally
  stops an AI strategy from submitting one later, but no strategy is
  wired to decide when a swap is worthwhile in this pass.

## The new order: `AdjustRouteOrder`

Proposed name — open to a better one. Lives at
`src/AeroNext.Core/Turns/AdjustRouteOrder.cs`, matching the
one-file-per-order-type convention already established
(`RouteOrder.cs`, `CloseRouteOrder.cs`, etc.). No count field — the
result is always 1 aircraft of the new type, so there's nothing else to
parameterize.

```csharp
public sealed record AdjustRouteOrder(City Origin, City Destination, AircraftType AircraftType) : QuarterOrder;
```

- **Applies only to an already-served pair.** A pair with no current
  entry in `currentRoutes` is rejected — the player uses ordinary
  `RouteOrder` to open a genuinely new pair.
- **Rejected if `AircraftType.Id` equals the pair's current type.**
  This order means "change the type" — submitting the same type would
  otherwise be a legal-but-pointless way to shrink an N-aircraft route
  down to 1 for a cost of 1 action, when plain `CloseRouteOrder` already
  does that for free. Rejecting it keeps the order's contract
  unambiguous (it always represents a real type change) and removes a
  confusing, strictly-worse-than-existing-tools edge case from both
  tests and the future UI.
- **Never touches aircraft count beyond fixing it at 1.** A player who
  wants a specific final count submits this order plus however many
  ordinary `RouteOrder`s are needed to reach it — see "Growing after a
  swap" below for exactly how that composes in one quarter.

## `QuarterEngine` changes

### Validation, in order

Let `existingRoute` be the pair's entry in `currentRoutes` at quarter
start (always non-null — an `AdjustRouteOrder` for an unserved pair is
rejected as the very first check), `oldType = existingRoute.Aircraft`.
`existingRoute.AircraftCount` is always ≥ 1 (a route with 0 aircraft
doesn't exist as an entry — `CloseRouteOrder` removes it the instant it
would hit 0), which matters below.

1. **Reject if unserved pair** (no `existingRoute`).
2. **Reject if `AircraftType.Id == oldType.Id`** — not a real type
   change; see the order's own doc note above.
3. **Range check**: reject unless
   `GreatCircle.DistanceKm(Origin, Destination) <= AircraftType.RangeKm`
   — mirrors `RouteOrder.IsWithinRange`.
4. **Era-availability check**: reject unless
   `Timeline.IsAvailable(AircraftType, year)` — mirrors the existing
   `IsAircraftAvailable` check every order type already goes through.
5. **Fleet/idle-unit check**: need exactly 1 idle unit of the *new*
   type. The old-type units being freed are irrelevant to this check —
   they're a different type by rule 2 above, so there's no risk of
   double-counting regardless of processing order.

**No gate-slot or AutoCapacity check is needed at all.** This is a real
simplification over the first draft, and worth stating precisely why:
the route always transitions from `(oldType, oldCount ≥ 1)` to
`(newType, 1)` — the new count (1) can never exceed the old count (≥ 1),
so this order can only ever hold flat or *free* slot/capacity usage at
each endpoint, exactly like `CloseRouteOrder` today (which also needs no
slot check, for the identical reason). `availableSlotsByCity`/
`cityWideSlotsRemaining` only ever gate a net *increase* in aircraft at
a location — this order never causes one by itself.

### Fare handling

`FareOverride` always resets to `null` on an applied `AdjustRouteOrder`
— confirmed desired, since aircraft type has a real cost implication.
`Route.FarePerPassenger` falls back to `FareCalculator`'s recomputed
cost-plus-margin default for the new type.

### Action cost

Flat **1 action**, always — there's no count component to this order
any more, so there's no formula to get wrong. `CloseRouteOrder`-style
private-action pricing (0) was considered and rejected: a type change is
a real, deliberate network decision the player is making, not a
housekeeping action like retiring or refinancing, so it stays priced
like the market-category actions (`RouteOrder`, `NegotiationOrder`) it
sits alongside.

### Growing after a swap, same quarter

Once `AdjustRouteOrder` applies, the pair is just an ordinary
single-aircraft route of the new type — reaching a bigger final count is
nothing but ordinary `RouteOrder`s for that same pair/type, submitted
after it in the same order list, at their existing, unchanged price (1
action each). This is what makes "the player can increase the number,
even in the same turn" true without any new growth logic:

- **Submission order matters.** `QuarterEngine.RunQuarter` processes
  `orders` strictly in list order (already true today — see the
  existing note on `LeaseAircraftOrder` "so a `RouteOrder` later in this
  same batch can actually use the newly-leased unit"). The
  `AdjustRouteOrder` must appear before any same-pair `RouteOrder` in
  the submitted list for a same-quarter swap-then-grow to work. A future
  UI that lets the player pick "type X, count N" in one screen
  translates that into exactly this order internally: one
  `AdjustRouteOrder`, then `N - 1` `RouteOrder`s for the same pair/type,
  in that sequence.
- **`committedTypeByPair` needs one new line.** Today this dictionary is
  only written when an applied `RouteOrder` is processed
  (`QuarterEngine.cs:494`). `AdjustRouteOrder`'s own processing needs the
  identical line — `committedTypeByPair[pairKey] = adjustOrder.AircraftType`
  — so that a later same-batch `RouteOrder` for this pair sees the *new*
  committed type instead of falling back to `currentRoutes`' stale old
  one and getting rejected as a mismatch.
- **The idle-fleet check for those follow-up `RouteOrder`s just works.**
  `workingFleet` is already mutated inline as the batch processes
  (`FleetLedger.Assign`/`Unassign` calls happen per-order, not in one
  batch at the end), so a `RouteOrder` later in the list correctly sees
  the just-freed old-type units as idle (available to reassign to
  *other* routes, same quarter) and one fewer idle new-type unit (the
  one `AdjustRouteOrder` itself just consumed) — no new bookkeeping
  needed here, it's a direct consequence of processing order already
  being sequential.

**The emergent cost of "swap to type B and end up with N of them" is
exactly N actions, regardless of how many aircraft were on the route
before the swap** (1 for the `AdjustRouteOrder` + `N - 1` follow-up
`RouteOrder`s). Worth stating plainly since it's a clean, easy-to-explain
rule for both the player and the future UI, and it's a real behavior
change from the first draft's formula (which charged relative to the
*old* count, not a flat 1-then-count-up-from-there):

| Old state | Requested final count of new type | Actions |
|---|---|---|
| 1 of TypeA | 1 of TypeB | 1 (`AdjustRouteOrder` only) |
| 5 of TypeA | 1 of TypeB | 1 (`AdjustRouteOrder` only — the other 4 TypeA units land idle) |
| 3 of TypeA | 3 of TypeB | 3 (`AdjustRouteOrder` + 2 `RouteOrder`s) |
| 3 of TypeA | 6 of TypeB | 6 (`AdjustRouteOrder` + 5 `RouteOrder`s) |
| 3 of TypeA | 5 of TypeA (no type change) | 2 — unaffected, ordinary `RouteOrder` growth, `AdjustRouteOrder` never involved |

### `ApplyRouteOrders` changes

Needs a new case alongside the existing `RouteOrder`/`CloseRouteOrder`/
`SetFareOrder` cases (`QuarterEngine.cs:635-682`):

```csharp
else if (order is AdjustRouteOrder adjustOrder)
{
    var key = (adjustOrder.Origin.Id, adjustOrder.Destination.Id);
    byKey[key] = new Route(adjustOrder.Origin, adjustOrder.Destination, adjustOrder.AircraftType, AircraftCount: 1, FareOverride: null);
}
```

This is the piece that actually delivers "seamless, no gap": the pair's
entry transitions directly from `(oldType, oldCount)` to `(newType, 1)`
in one fold step — `CompetitiveMarket`/`NetworkPlanner` only ever see
the *final* post-fold route list for the quarter, never an intermediate
"removed" state. Because `byKey` is mutated in place as the fold
proceeds, a later `RouteOrder` for the same pair in the same `applied`
list sees `existing.Aircraft.Id == routeOrder.Aircraft.Id` (the type
this same batch just set) and correctly grows `AircraftCount` from
there — the existing `ApplyRouteOrders` logic for `RouteOrder` needs no
changes at all to make this work, it's a direct consequence of the fold
already being sequential and already comparing against whatever is
currently in `byKey`.

**Fleet bookkeeping** (in the main validation/apply loop, alongside the
existing `unitToAssign`/`unitToDetach` handling): detach every unit
currently assigned to this route (`FleetLedger.Unassign`, lowest `Id`
first — matching the deterministic ordering `CloseRouteOrder` already
uses), then assign exactly 1 idle unit of the new type
(`FleetLedger.Assign`).

## `BriefingGenerator` notification

New `ExceptionKind.RouteAircraftTypeChanged` (naming open to revision),
derived the same way `BriefingGenerator` already re-derives every other
signal — by diffing `previous.Routes` against `current.Routes` for the
same pair key, the identical pattern `ExceptionKind.RouteEntered` already
uses (`BriefingGenerator.cs:40-48`):

```csharp
foreach (var route in current.Routes)
{
    var previousRoute = previous?.Routes.FirstOrDefault(r => QuarterEngine.RouteKey(r) == QuarterEngine.RouteKey(route));

    if (previousRoute is not null && previousRoute.Aircraft.Id != route.Aircraft.Id)
    {
        items.Add(new BriefingItem(
            ExceptionKind.RouteAircraftTypeChanged,
            $"{route.Origin.Id}-{route.Destination.Id}: aircraft changed to {route.Aircraft.Id}, capacity reset to 1 aircraft, fare reset to {route.FarePerPassenger}"));
    }
}
```

The message calls out the capacity reset explicitly, not just the fare
— a player who swapped a 5-aircraft route and expected to still see 5
of the new type needs that surfaced just as plainly as the fare change,
since both are real, deliberate consequences of the same action.

Pure diff-derived, no new state on `QuarterResult` — matching this
file's own established philosophy ("re-derive rather than widen
`QuarterResult`'s shape for a display-only detail," `BriefingGenerator.cs:24-25`).
Competes for space in the existing `MaxItems = 5` cap alongside every
other signal, same as `RouteEntered`/load-factor items today — no
special-casing needed.

## Player-facing query surface

The menu itself (rendering, input) is Godot/UI work, out of scope while
this project stays in its "headless sim first" phase (CLAUDE.md) — no
Godot references belong in `AeroNext.Core`. What the sim core *should*
provide, so a future UI has a clean contract to build against: a
read-only helper answering "what can this menu offer the player right
now for this route," e.g.

```csharp
namespace AeroNext.Core.Airlines;

public static class RouteAdjustmentOptions
{
    /// <summary>Every type eligible for AdjustRouteOrder on this route: reachable, and at least 1 idle unit on hand. Excludes the route's own current type (AdjustRouteOrder itself would reject it).</summary>
    public static IReadOnlyList<AircraftType> EligibleTypesForSwap(Route route, AirlineFleet fleet) =>
        fleet.Idle
            .Select(u => u.Type)
            .Distinct()
            .Where(t => t.Id != route.Aircraft.Id && route.DistanceKm <= t.RangeKm)
            .OrderBy(t => t.Id, StringComparer.Ordinal)
            .ToList();
}
```

Since a swap always lands on exactly 1 aircraft, the UI only needs to
know *which types are legal at all* — not "how many idle units," the
way the first draft's count-aware version did. If the player also wants
a bigger final count, the UI computes how many follow-up `RouteOrder`s
that needs and can check *those* against ordinary idle-unit counts using
whatever query `RouteOrder`'s own menu already uses today — nothing new
needed there either, since growth is just `RouteOrder` after the swap
(see "Growing after a swap" above).

## Known gaps, explicitly out of scope for this round

- **`AiRouteHistory` stamping** (`FullGameRunner.cs:379-389`) currently
  keys off `result.AppliedOrders.OfType<CloseRouteOrder>()` directly —
  not diff-derived like `BriefingGenerator`. An `AdjustRouteOrder`
  applying is, from this loop's perspective, silently invisible — it
  won't stamp `LastShrunkQuarter`/`LastClosedQuarter` the way an
  equivalent `CloseRouteOrder` sequence would have. Not fixed here:
  `FullGameRunner.cs`'s QA-sweep loop runs 100% AI-controlled seats today
  (no real human-driven seat exists in this headless phase), so this gap
  has no live consequence yet — it becomes real the moment a
  human-driven seat is wired into that loop, or if AI is ever taught to
  submit this order (both explicitly deferred above). Flagged so it
  isn't rediscovered as a surprise later.
- **AI usage** — no strategy submits this order this round (decided
  above). `AiToolkit.RecentlyClosedPairKeys`/`RecentlyShrunkPairKeys`
  (M55's reopen/regrow cooldowns) are irrelevant to a player-submitted
  order today, but would need a fresh look if an AI strategy is ever
  wired to use this — a deliberate type-swap wants to reopen *this*
  specific pair immediately, the opposite of what the cooldown is for.
- **No implicit ordering/leasing.** The menu only offers types the
  player already holds idle units of. A player who wants a type they
  don't have any idle units of still uses `AircraftOrder`/
  `LeaseAircraftOrder` first, same as today.

## Testing plan

Mirroring this codebase's existing `QuarterEngineTests.cs` conventions
(numeric fixtures, not guessed):

1. Rejects an `AdjustRouteOrder` for an unserved pair.
2. Rejects when `AircraftType.Id` matches the pair's current type.
3. Rejects on out-of-range / era-unavailable target type.
4. Rejects when zero idle units of the target type exist.
5. Applied: fare resets to `null`/default; cost is exactly 1; every
   previously-assigned unit ends up idle; exactly 1 new-type unit ends
   up assigned; `current.Routes` shows `(newType, 1)` for this pair with
   no gap — the pair is present, with the new type, in the same
   quarter's result. Covers a route that had more than 1 aircraft before
   the swap, to prove the reset-to-1 behavior directly (not just the
   already-1-aircraft case).
6. **No slot/capacity rejection** for a swap at a gateway/AutoCapacity
   city with zero spare balance, on a route that had more than 1
   aircraft before the swap — the key regression guard proving the "net
   change is never positive" reasoning holds, not just asserted.
7. **Same-quarter swap-then-grow, the highest-value scenario**: a batch
   containing one `AdjustRouteOrder` followed by N `RouteOrder`s for the
   same pair/new type all apply in one `RunQuarter` call — final
   `AircraftCount` is `1 + N`, total cost is `1 + N`, and
   `CompetitiveMarket`/`NetworkPlanner` fed this quarter's final route
   list see the full new capacity, not a partial one. Also test the
   *reverse* submission order (growth `RouteOrder` before the
   `AdjustRouteOrder`) to confirm it's correctly rejected/ignored as a
   type mismatch — pinning down that ordering actually matters, not
   assuming it.
8. `BriefingGenerator` emits `RouteAircraftTypeChanged` exactly when
   `Aircraft.Id` differs between quarters for the same pair, and stays
   silent for a same-type resize.
9. Full coverage check on every changed/new file, per CLAUDE.md's
   milestone gate.

## Open questions

None. Validation rule 2 (rejecting an `AdjustRouteOrder` whose type
matches the pair's current type) is confirmed — "changing the aircraft
type to the same as it is, is not valid." The design is settled and
ready to implement.
