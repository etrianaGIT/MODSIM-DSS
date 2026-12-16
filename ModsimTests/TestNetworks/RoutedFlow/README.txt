RoutedFlow test networks
========================

Small daily networks (10 days, from 01/01/2000) that check routed flows,
mainly with back routing. Expected values below are worked out by hand; the
stored outputs ("<name> - origOUTPUT.sqlite") match them.

Layout of every network:

  In -> N0 -[routing link(s)]-> ... -> Dem

- In: inflow node (see each network for the inflow).
- Each routing link (R1, R2, ...) has a loss coefficient of 1 and returns its
  flow, with lag factors, at its own downstream node.
- Dem: demand of 1000 acre-ft/day (priority 10), so it takes all the water
  that arrives. Its inflow link is ToDem.
- Flows below are in acre-ft/day.

With back routing on, MODSIM writes the output to "<name>BROUTPUT.sqlite"
instead of "<name>OUTPUT.sqlite". The test runner finds that file from #8
(ModsimTests: find back-routing output) on; before that, it reports the
output of a back-routing network as missing.


RoutedLagsBack
--------------
In: 100 acre-ft/day. One routing link R1, lag factors 0.2, 0.5, 0.3.
Back routing on.

Dem gets 0.2 of the inflow on day 1, 0.2 + 0.5 = 0.7 on day 2, and all of
it from day 3 on:

  day   1   2    3    4 ... 10
  Dem  20  70  100  100 ... 100


RoutedLagsNoBack
----------------
The same network with back routing off, as a control. Same values as
RoutedLagsBack.


MeasuredLookAhead
-----------------
In: 100 acre-ft/day. One routing link R1, lag factors 0 and 1, so all of its
flow arrives the next day and back routing looks ahead a day. ToDem is a
measured link (measured flow 100 acre-ft/day). Back routing on.

  day   1    2    3 ... 10
  Dem   0  100  100 ... 100

Before the back routing fixes (#3), this network does not run: MODSIM stops
with a duplicate (LNumber, TSIndex) row in LinksMeasured.


SeriesBack
----------
In: 100 acre-ft/day on days 1 to 5, then 0. Three routing links in series
(R1, R2, R3), each with lag factors 0.5 and 0.5. Back routing on.

Expected: Dem gets 500 acre-ft in total, the whole inflow. All of it has
arrived by day 8 (each link delays it by at most a day).

Only the total is worked out by hand. With back routing, a little water is
forced past each routing link without being routed, through the
artificial ZeroFlowLink to the link's own downstream node (4 acre-ft/day
per link here). That is an existing limitation of back routing, which #3
does not change, so the daily values differ from those of full routing
(12.5, 50, 87.5, 100, 100, 87.5, 50, 12.5). The stored daily values are:

  day   1   2   3    4    5   6   7   8  9  10
  Dem  16  52  88  100  100  84  48  12  0   0   (total 500)

Before the back routing fixes (#3), the forced water was also routed, so it
arrived twice: Dem got 622 acre-ft from 500 acre-ft of inflow.

With 80 acre-ft/day instead of 100, every lag-factor share is a whole number,
no water is forced past the routing links, and the problem does not show;
that is why this network uses 100.
