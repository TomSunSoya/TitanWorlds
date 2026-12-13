using System;
using TitanWorlds.Models;

namespace TitanWorlds.GameIntegration
{
    /// <summary>
    /// Tick-exact member poses shared by the scene, the starmap and mecha physics.
    /// A tick's positions and velocities are calculated once and every consumer
    /// of that tick reads the same values.
    /// </summary>
    internal sealed class CentralStarKinematics
    {
        internal const double UnitsPerAu = 40000.0;
        internal const double TicksPerSecond = 60.0;
        // PlayerController.ApplyGravity: 6.4e13 × mass × G × 4 / max(d, physicsRadius)².
        private const double NativeGravityScale = 64000000000000.0;
        private const double NativeGravityConstant = 1.3538551990520382E-06;

        private readonly CentralMultiStarSystem _system;
        private MasterVector[] _now;
        private MasterVector[] _next;
        private readonly double[] _arrivalRadii;
        private long _tick = long.MinValue;

        internal CentralStarKinematics(CentralMultiStarSystem system)
        {
            _system = system;
            CentralStarMember[] members = system.Contract.Members;
            Count = members.Length;
            _now = new MasterVector[Count];
            _next = new MasterVector[Count];
            Positions = new VectorLF3[Count];
            Velocities = new VectorLF3[Count];
            NextPositions = new VectorLF3[Count];
            Masses = new float[Count];
            ViewRadii = new float[Count];
            PhysicsRadii = new float[Count];
            OccupiedRadii = new double[Count];
            RealizationRadii = new double[Count];
            _arrivalRadii = new double[Count];
            for (int i = 0; i < Count; i++)
            {
                // Same float expressions as StarData.viewRadius and physicsRadius.
                Masses[i] = members[i].Mass;
                ViewRadii[i] = members[i].Radius * 800f;
                PhysicsRadii[i] = members[i].Radius * 1200f;
                double occupied = members[i].OccupiedRadiusAu * UnitsPerAu;
                OccupiedRadii[i] = occupied;
                RealizationRadii[i] = Math.Max(PhysicsRadii[i] * 2.0, occupied);
                _arrivalRadii[i] = Math.Max(PhysicsRadii[i], occupied);
            }
        }

        internal int Count { get; }
        internal VectorLF3[] Positions { get; }
        internal VectorLF3[] Velocities { get; }
        internal VectorLF3[] NextPositions { get; }
        internal float[] Masses { get; }
        internal float[] ViewRadii { get; }
        internal float[] PhysicsRadii { get; }
        internal double[] OccupiedRadii { get; }
        internal double[] RealizationRadii { get; }
        internal VectorLF3 Center { get; private set; }
        /// <summary>Largest member centre distance from the fixed host centre.</summary>
        internal double Extent { get; private set; }
        /// <summary>Radius of the sphere about the host centre that contains every member's physics radius.</summary>
        internal double Reach { get; private set; }
        internal double ArrivalReach { get; private set; }
        internal long Tick => _tick;

        internal void Update(long tick)
        {
            if (tick < 0) tick = 0;
            if (tick == _tick) return;
            if (tick == _tick + 1 && _tick >= 0)
            {
                MasterVector[] reuse = _now;
                _now = _next;
                _next = reuse;
                _system.Contract.WritePositions(tick + 1, _next);
            }
            else
            {
                _system.Contract.WritePositions(tick, _now);
                _system.Contract.WritePositions(tick + 1, _next);
            }
            VectorLF3 center = _system.Host.uPosition;
            double extent = 0, reach = 0, arrivalReach = 0;
            for (int i = 0; i < Count; i++)
            {
                MasterVector now = _now[i];
                MasterVector step = _next[i] - now;
                VectorLF3 offset = new VectorLF3(now.X, now.Y, now.Z) * UnitsPerAu;
                VectorLF3 position = center + offset;
                VectorLF3 velocity = new VectorLF3(step.X, step.Y, step.Z) * (UnitsPerAu * TicksPerSecond);
                Positions[i] = position;
                // A forward tick difference makes the relative motion of a
                // co-moving mecha exact across the native position step.
                Velocities[i] = velocity;
                NextPositions[i] = position + velocity * (1.0 / TicksPerSecond);
                double distance = offset.magnitude;
                extent = Math.Max(extent, distance);
                reach = Math.Max(reach, distance + PhysicsRadii[i]);
                arrivalReach = Math.Max(arrivalReach, distance + _arrivalRadii[i]);
                StarData visual = _system.VisualMembers[i];
                if (!ReferenceEquals(visual, _system.Host)) visual.uPosition = position;
            }
            Center = center;
            Extent = extent;
            Reach = reach;
            ArrivalReach = arrivalReach;
            _tick = tick;
        }

        /// <summary>Member whose sphere of the given radii is closest to the point.</summary>
        internal int Nearest(VectorLF3 point, float[] radii, out double clearance)
        {
            int nearest = 0;
            clearance = double.MaxValue;
            for (int i = 0; i < Count; i++)
            {
                double value = (point - Positions[i]).magnitude - radii[i];
                if (value < clearance)
                {
                    clearance = value;
                    nearest = i;
                }
            }
            return nearest;
        }

        /// <summary>Native single-star gravity summed over the members.</summary>
        internal VectorLF3 Gravity(VectorLF3 point, bool environmentDamage = false) =>
            Gravity(point, Positions, Masses, environmentDamage ? ViewRadii : PhysicsRadii);

        internal static VectorLF3 Gravity(VectorLF3 point, VectorLF3[] positions, float[] masses, float[] physicsRadii)
        {
            VectorLF3 sum = VectorLF3.zero;
            for (int i = 0; i < positions.Length; i++)
            {
                VectorLF3 offset = positions[i] - point;
                double distance = offset.magnitude;
                if (distance <= 1.0) continue;
                sum += offset / distance * (NativeGravity(masses[i]) / Square(Math.Max(distance, physicsRadii[i])));
            }
            return sum;
        }

        internal static double NativeGravity(float mass) =>
            NativeGravityScale * (double)mass * NativeGravityConstant * 4.0;

        /// <summary>True when the point is outside every member's physics radius plus the clearance.</summary>
        internal bool IsClear(VectorLF3 point, double clearance)
        {
            for (int i = 0; i < Count; i++)
            {
                double limit = PhysicsRadii[i] + clearance;
                if (limit > 0 && (point - Positions[i]).sqrMagnitude < limit * limit) return false;
            }
            return true;
        }

        internal bool IsArrivalClear(VectorLF3 point, double clearance)
        {
            for (int i = 0; i < Count; i++)
            {
                double limit = _arrivalRadii[i] + clearance;
                if (limit > 0 && (point - Positions[i]).sqrMagnitude < limit * limit) return false;
            }
            return true;
        }

        private static double Square(double value) => value * value;
    }
}
