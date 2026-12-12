using System;

namespace Csu.Modsim.ModsimModel
{
    /// <summary>Routing methods of routing links (Mlink.routingMethod).</summary>
    public enum RoutingMethod
    {
        /// <summary>Lag factors (llagfact, or computed by MODSIM from the link's Muskingum K and X).</summary>
        LagFactors = 0,
        /// <summary>The Muskingum routing of PRMS (and pywatershed's PRMSChannel), with its routing interval.</summary>
        PrmsMuskingum = 1
    }

    /// <summary>Muskingum routing of a routing link as in PRMS (muskingum_mann) and pywatershed (PRMSChannel).</summary>
    /// <remarks>
    /// The routing keeps its state (previous inflow and outflow) instead of lagging flows with lag factors,
    /// and follows PRMS: the routing interval ts is chosen from the travel time K (1, 2, 3, 4, 6, 8, 12 or 24
    /// hours), inflow is averaged over the interval, and at the interval's end the outflow becomes
    ///     c0 * inflow + c1 * previous inflow + c2 * previous outflow
    /// (inflows being interval averages), which is held until the next interval ends. With K under one hour,
    /// flow passes through without delay. Optionally, as in PRMS, the previous inflow is reset to the day's
    /// average inflow at the end of each day.
    ///
    /// Each time step, the routing gives MODSIM the fraction of the link's flow in the time step that arrives
    /// downstream in the same time step (SameStepFactor) and the flow routed from earlier time steps
    /// (CarriedReturn, in place of linkPrevflow[0]). Time steps must be whole hours that divide the routing
    /// interval and the day, and the simulation must start at a time step boundary. A time step of several
    /// hours that ends a routing interval holds the previous outflow for all but its last hour, as PRMS's
    /// hourly loop does.
    ///
    /// MODSIM volumes are integers. The routing keeps its state as volumes per time step in doubles and
    /// carries the rounding of the volumes it returns forward (residual), so no volume is lost or gained.
    ///
    /// Use: setnet creates the routing and puts the first time step's CarriedReturn in linkPrevflow[0].
    /// Before each solve, rout (or, before a time step's first solve, RouteTimeSeries) calls SetBounds.
    /// After each time step converges, RouteTimeSeries calls Advance with the link's flow, which prepares
    /// the next time step, and adds the new CarriedReturn to linkPrevflow[1], which MODSIM shifts to
    /// linkPrevflow[0] for the next time step.
    ///
    /// In the network, the routing link ends at an intermediate node (MODSIM's EndRouting node), from which
    /// the link PassLink passes water on downstream in the same time step and the artificial routing link
    /// takes the delayed part out of the network (see GlobalMembersGwater.rout). In time steps where part of
    /// the flow arrives in the same time step (SameStepFactor above 0), the bounds work as lag factors' do:
    /// the artificial routing link takes the delayed part of the previous iteration's flow at the highest
    /// priority and PassLink passes the rest, so a demand downstream can draw a release through the link. In
    /// the other time steps, none of the flow arrives in the time step: PassLink passes nothing, and the
    /// artificial routing link takes the flow at the cost of water reaching a sink (-10), which is what water
    /// sent down the river is worth without routing. Taking it at the highest priority there would draw water
    /// past demands upstream of the routing link, as nothing passes on to let them win it back.
    /// </remarks>
    public class PrmsMuskingumRouting
    {
        private static readonly double[] intervalHours = { 1.0, 2.0, 3.0, 4.0, 6.0, 8.0, 12.0, 24.0 };
        // PRMS limits the travel time K to 24 hours
        private const double maxK = 24.0;

        // Muskingum coefficients for the routing interval, after PRMS's clipping (they sum to 1)
        private double c0;
        private double c1;
        private double c2;
        // K under one hour: the flow passes through in the same time step, without state
        private bool passThrough;
        private bool dailyReset;
        // time steps per routing interval, hours per time step and time steps per day
        private int stepsPerInterval;
        private double hoursPerStep;
        private int stepsPerDay;
        // the current time step's place in the day (0 for the one starting at midnight); routing
        // intervals are counted from midnight, as PRMS's hours of the day are
        private int stepOfDay;
        // state, as volumes per time step:
        // the link's flow so far in the current routing interval
        private double inflowSum;
        // the average inflow of the previous routing interval (after a daily reset, the previous day's)
        private double inflowPrev;
        // the outflow from the last routing interval's end, held until the next interval ends
        private double outflow;
        // the link's flow so far in the current day, and its number of time steps (fewer than stepsPerDay
        // on the first day when the simulation starts after midnight), for the daily reset
        private double dayInflowSum;
        private int dayInflowSteps;
        // routed volume not yet returned because MODSIM volumes are integers
        private double residual;
        // volume that entered the link and is not yet passed on or handed to linkPrevflow
        private long storage;

        /// <summary>Fraction of the link's flow in the current time step that arrives downstream in the time step
        /// (1 with K under one hour; 0 in time steps that do not end a routing interval, as the outflow is then held,
        /// and when c0 is 0)</summary>
        public double SameStepFactor;
        /// <summary>Flow from earlier time steps arriving downstream in the current time step (MODSIM volume units)</summary>
        public long CarriedReturn;
        /// <summary>The routing interval (hours)</summary>
        public double IntervalHours;
        /// <summary>The link passing the same-time-step part of the flow on downstream (from MODSIM's EndRouting node)</summary>
        public Link PassLink;
        /// <summary>The artificial routing link's upper bound set by SetBounds in the current iteration (MODSIM volume
        /// units), or 0 in time steps where none of the flow arrives in the time step and PassLink is closed instead.
        /// rout compares it with the previous iteration's to check convergence.</summary>
        public long IterationBound;

        /// <summary>Volume in the routing that has entered the link but is not yet passed on in the same
        /// time step or carried into linkPrevflow (MODSIM volume units). With the link's linkPrevflow, it is
        /// the water in transit on the link. A count of what entered minus what left, not a Muskingum
        /// storage: rounding and the daily reset change it as they change the flow returned.</summary>
        public long Storage
        {
            get { return storage; }
        }

        /// <summary>Creates the routing of a link.</summary>
        /// <param name="k">Travel time K (hours); above 24 hours, 24 hours is used, as in PRMS</param>
        /// <param name="x">Muskingum weighting factor X (0 to 0.5, as in PRMS)</param>
        /// <param name="dailyReset">Reset the previous inflow to the day's average inflow at the end of each day, as PRMS does</param>
        /// <param name="hoursPerStep">The model time step length (hours)</param>
        /// <param name="startHour">The hour of the day the simulation starts at</param>
        public PrmsMuskingumRouting(double k, double x, bool dailyReset, double hoursPerStep, double startHour)
        {
            if (k <= 0)
            {
                throw new ArgumentException("PRMS Muskingum routing needs a travel time K above zero.");
            }
            // PRMS allows X from 0 to 0.5. Outside that range, c1 can be negative, and PRMS's clipping
            // (of c0 and c2 only) does not prevent outflows that grow without bound.
            if (x < 0.0 || x > 0.5)
            {
                throw new ArgumentException("PRMS Muskingum routing needs a weighting factor X from 0 to 0.5.");
            }
            // PRMS computes the outflow once per hour, and at the end of a routing interval that hour's
            // outflow includes the hour's own inflow. Time steps shorter than an hour cannot reproduce it:
            // the hour's first steps would need the inflow of its later steps, not yet solved. Time steps
            // are whole hours (1 to 24) that divide the day.
            if (hoursPerStep < 1.0 - 1e-9 || Math.Abs(hoursPerStep - Math.Round(hoursPerStep)) > 1e-9
                || Math.Abs(24.0 / hoursPerStep - Math.Round(24.0 / hoursPerStep)) > 1e-9)
            {
                throw new ArgumentException("PRMS Muskingum routing needs time steps of whole hours that divide the day: PRMS computes the outflow per hour, which time steps shorter than an hour cannot reproduce.");
            }
            double startStep = startHour / hoursPerStep;
            if (Math.Abs(startStep - Math.Round(startStep)) > 1e-9)
            {
                throw new ArgumentException("PRMS Muskingum routing needs the simulation to start at a time step boundary of the day.");
            }
            k = Math.Min(k, maxK);
            this.dailyReset = dailyReset;
            this.hoursPerStep = hoursPerStep;
            stepsPerDay = (int)Math.Round(24.0 / hoursPerStep);
            stepOfDay = (int)Math.Round(startStep) % stepsPerDay;
            // PRMS: with K under one hour, the inflow passes through each hour without delay
            passThrough = k < 1.0;
            IntervalHours = 1.0;
            if (!passThrough)
            {
                // PRMS: the shortest interval above K, at most 24 hours
                IntervalHours = 24.0;
                for (int i = 1; i < intervalHours.Length; i++)
                {
                    if (k < intervalHours[i])
                    {
                        IntervalHours = intervalHours[i - 1];
                        break;
                    }
                }
            }
            // A routing interval must be a whole number of time steps. With daily time steps, only K under
            // one hour or of 24 hours or more qualifies.
            double steps = IntervalHours / hoursPerStep;
            if (!passThrough && Math.Abs(steps - Math.Round(steps)) > 1e-9)
            {
                throw new ArgumentException(string.Format("PRMS Muskingum routing interval of {0} hours is not a whole number of time steps.", IntervalHours));
            }
            stepsPerInterval = passThrough ? 1 : (int)Math.Round(steps);

            // Muskingum coefficients as in PRMS (muskingum_mann): with d = K - K X + ts / 2,
            // c0 = (ts / 2 - K X) / d, c1 = (ts / 2 + K X) / d and c2 = (K - K X - ts / 2) / d, summing to 1.
            double ts = IntervalHours;
            double d = k - k * x + 0.5 * ts;
            if (Math.Abs(d) < 1e-6)
            {
                // PRMS's guard against division by zero
                d = 0.0001;
            }
            c0 = (-(k * x) + 0.5 * ts) / d;
            c1 = (k * x + 0.5 * ts) / d;
            c2 = (k - k * x - 0.5 * ts) / d;
            // As in PRMS, a negative coefficient is moved into c1, keeping the sum 1 (no volume is lost).
            // Short travel time (K - K X under ts / 2): c2 would be negative.
            if (c2 < 0.0)
            {
                c1 += c2;
                c2 = 0.0;
            }
            // Long travel time (K X over ts / 2): c0 would be negative, so none of an interval's own inflow
            // leaves at its end.
            if (c0 < 0.0)
            {
                c1 += c0;
                c0 = 0.0;
            }
            // the first time step, with empty state
            Prepare();
        }

        /// <summary>Whether the current time step ends a routing interval (intervals are counted from midnight).</summary>
        private bool IsRoutingStep
        {
            get { return (stepOfDay + 1) % stepsPerInterval == 0; }
        }

        /// <summary>Sets SameStepFactor and the routed volume carried into the current time step, and takes that volume from Storage.</summary>
        private void Prepare()
        {
            double carried;
            if (passThrough)
            {
                // all of the time step's flow passes on in it; nothing is carried
                SameStepFactor = 1.0;
                carried = 0.0;
            }
            else if (IsRoutingStep)
            {
                // The new outflow starts in the time step's last hour; before it, the previous outflow
                // is held (both as volumes per time step, so one hour of each is 1 / hoursPerStep of it).
                // Of the new outflow, c0 times the interval's average inflow comes from this time step's
                // flow (averaged in by Advance), the rest from earlier flows.
                SameStepFactor = c0 / stepsPerInterval / hoursPerStep;
                double newOutflow = c0 * inflowSum / stepsPerInterval + c1 * inflowPrev + c2 * outflow;
                carried = ((hoursPerStep - 1.0) * outflow + newOutflow) / hoursPerStep;
            }
            else
            {
                // within a routing interval: the outflow is held, and none of the time step's flow leaves in it
                SameStepFactor = 0.0;
                carried = outflow;
            }
            // whole volumes; the rounding is carried to later time steps in residual
            CarriedReturn = Math.Max(0, (long)Math.Round(carried + residual));
            residual += carried - CarriedReturn;
            storage -= CarriedReturn;
        }

        /// <summary>Sets the bounds of PassLink and the artificial routing link, and the artificial routing
        /// link's cost, for the next solve of the time step (see the class remarks).</summary>
        /// <param name="artificialLink">The artificial routing link from the routing link's EndRouting node</param>
        /// <param name="flow">The routing link's flow in the previous iteration of the time step, or 0 before its first solve</param>
        /// <param name="maxCap">An upper bound that does not limit flow</param>
        /// <returns>Whether the bound is the same as in the previous iteration</returns>
        public bool SetBounds(Link artificialLink, long flow, long maxCap)
        {
            long bound;
            if (SameStepFactor > 0.0)
            {
                // as lag factors: the delayed part of the previous iteration's flow at the highest priority
                // (-COST_LARGE + 1, the cost setnet gives lag factors' artificial routing link)
                bound = (long)(flow * (1.0 - SameStepFactor) + DefineConstants.ROFF);
                artificialLink.mlInfo.hi = bound;
                artificialLink.mlInfo.cost = -DefineConstants.COST_LARGE + 1;
                PassLink.mlInfo.hi = maxCap;
            }
            else
            {
                // none of the flow arrives in the time step: all of it leaves, worth what water reaching a sink is
                bound = 0;
                artificialLink.mlInfo.hi = maxCap;
                artificialLink.mlInfo.cost = -50000 + 10 * DefineConstants.COST_SINK;
                PassLink.mlInfo.hi = 0;
            }
            // for rout's convergence check: the link has converged when the bound stops changing
            bool same = bound == IterationBound;
            IterationBound = bound;
            return same;
        }

        /// <summary>Updates the routing with the link's flow in the time step, after the time step converged, and prepares the next time step.</summary>
        /// <param name="flow">The link's flow in the time step (MODSIM volume units)</param>
        /// <param name="sameStepReturn">The part of the flow that arrived downstream in the time step (MODSIM volume units)</param>
        public void Advance(long flow, long sameStepReturn)
        {
            // any difference between the same-time-step part MODSIM passed on and SameStepFactor * flow is returned later
            residual += SameStepFactor * flow - sameStepReturn;
            storage += flow - sameStepReturn;
            if (!passThrough)
            {
                inflowSum += flow;
                dayInflowSum += flow;
                dayInflowSteps++;
                if (IsRoutingStep)
                {
                    // the interval ends: the Muskingum equation with the interval's average inflow
                    double inflowAverage = inflowSum / stepsPerInterval;
                    outflow = c0 * inflowAverage + c1 * inflowPrev + c2 * outflow;
                    inflowPrev = inflowAverage;
                    inflowSum = 0.0;
                }
                if (stepOfDay == stepsPerDay - 1)
                {
                    // the day's last time step (after its last routing interval ended, as intervals divide the day)
                    if (dailyReset)
                    {
                        // the average over the time steps simulated that day
                        inflowPrev = dayInflowSum / dayInflowSteps;
                    }
                    dayInflowSum = 0.0;
                    dayInflowSteps = 0;
                }
            }
            stepOfDay = (stepOfDay + 1) % stepsPerDay;
            Prepare();
        }
    }
}
