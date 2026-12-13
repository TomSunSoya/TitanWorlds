using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using TitanWorlds.Diagnostics;
using TitanWorlds.GameIntegration;
using TitanWorlds.Models;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    /// <summary>0.7.2 central member physics, starmap rules and exact native patch points.</summary>
    internal static class CentralStarPhysicsTests
    {
        // No static game-typed fields: the class loads before the game assembly resolver.
        private static VectorLF3 HostPosition => new VectorLF3(1234567.25, -34567.5, 876543.125);

        internal static void Register(Action<string, Action> run)
        {
            run("environmental contacts track moving stellar surfaces, velocities and gravity",
                P5DysonUiTests.WithReferences(EnvironmentContacts));
            run("native environment routes keep damage, planet and death branches intact",
                P5DysonUiTests.WithReferences(EnvironmentSites));
            run("central member poses are tick exact, velocities match the position derivative and survive a contract round trip",
                P5DysonUiTests.WithReferences(Kinematics));
            run("central gravity sums native member terms: far field equals the total-mass host and planet surfaces are unchanged",
                P5DysonUiTests.WithReferences(Gravity));
            run("central orbit assist follows each moving member for a full period without entering any hard limit",
                P5DysonUiTests.WithReferences(FollowMembers));
            run("central hard limit stops a direct ram and a member sweeping over a resting mecha",
                P5DysonUiTests.WithReferences(RamAndSweep));
            run("central starmap merges by projected extent, frames the group and keeps sandbox arrivals outside members",
                P5DysonUiTests.WithReferences(StarmapRules));
            run("central physics and starmap transpilers change only the verified native instructions",
                P5DysonUiTests.WithReferences(ExactPatchPoints));
            run("central hooks return native values for ordinary stars",
                P5DysonUiTests.WithReferences(OrdinaryStarsUnchanged));
        }

        private static void EnvironmentContacts()
        {
            for (int n = 2; n <= 4; n++)
            {
                var system = System(n);
                var k = system.Kinematics;
                var host = system.Host.uPosition;
                foreach (long tick in new long[] { 0, 1, 600, 1000000, 30 })
                {
                    k.Update(tick);
                    for (int i = 0; i < n; i++)
                    {
                        foreach (double distance in new[] { -0.01, 0.0, 0.01 })
                        {
                            var point = k.Positions[i] + VectorLF3.unit_y * (k.ViewRadii[i] + distance);
                            var star = StellarEnvironment.Select(system, point, tick, out var velocity);
                            Check(star == system.VisualMembers[i] && star.uPosition == k.Positions[i] &&
                                velocity == k.Velocities[i] && system.Host.uPosition == host, "actual member at boundary");
                            Check(Math.Abs((point - star.uPosition).magnitude - star.viewRadius - distance) < 1e-6,
                                "signed clearance at boundary");
                        }
                        var inside = k.Positions[i] + VectorLF3.unit_y * (k.ViewRadii[i] * 0.5);
                        double g = CentralStarKinematics.NativeGravity(k.Masses[i]);
                        var delta = k.Gravity(inside, true) - k.Gravity(inside);
                        double expected = g * (1.0 / ((double)k.ViewRadii[i] * k.ViewRadii[i]) -
                            1.0 / ((double)k.PhysicsRadii[i] * k.PhysicsRadii[i]));
                        Check(Math.Abs(delta.y + expected) < 1e-6, "environment uses native view-radius gravity clamp");
                    }
                }
            }
        }

        private static void EnvironmentSites()
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var patch = typeof(StellarEnvironment);
            var damage = typeof(PlayerController).GetMethod("UpdateAstroEnvironmentDamage", all);
            if (AuditedDspBuild.Require(typeof(PlayerController).Module) == AuditedDspBuild.Baseline)
            {
                Check(damage == null, "29151 must not install 29659 damage hooks");
                return;
            }
            var d = Instructions(damage, patch, "Damage");
            Check(d.Count(c => IsCall(c, patch, "DamageBody")) == 1 &&
                d.Count(c => IsCall(c, patch, "DamageId")) == 1 &&
                d.Count(c => c.Operand is MethodInfo m && m.Name == "DamageObject") == 1 &&
                d.Count(c => c.Operand is MethodInfo m && m.Name == "get_astroId" && m.DeclaringType == typeof(PlanetData)) == 1,
                "keep the native skill target and gas giant path");
            var flight = Instructions(typeof(PlayerMove_Sail).GetMethod("GameTick", all), patch, "Sail");
            Check(flight.Count(c => IsCall(c, patch, "SailBody")) == 1 &&
                flight.Count(c => IsCall(c, patch, "OrbitDistance")) == 1 &&
                flight.Count(c => IsCall(c, patch, "Speed")) == 2 &&
                flight.Count(c => IsCall(c, patch, "Absolute")) == 7 &&
                flight.Count(c => c.Operand is MethodInfo m && m.Name == "Kill" && m.DeclaringType == typeof(Player)) == 2 &&
                flight.Count(c => IsCall(c, typeof(CentralStarPhysics), "StarSoftLimit")) == 2,
                "native hazard limits, speeds and both lethal paths");
            var wreck = Instructions(typeof(ArmorWreckage).GetMethod("UpdatePhysic", all), patch, "Wreckage");
            Check(wreck.Count(c => IsCall(c, patch, "Body")) == 1 &&
                wreck.Count(c => IsCall(c, patch, "Absolute")) == 3, "wreckage follows the same body");
            var gravity = Instructions(typeof(PlayerController).GetMethod("ApplyGravity", all), patch, "Gravity");
            Check(gravity.Count(c => IsCall(c, patch, "GravityOrigin")) == 1 &&
                gravity.Count(c => IsCall(c, typeof(CentralStarPhysics), "StarGravity")) == 1, "gravity host guard");
        }

        // ---- Fixtures ------------------------------------------------------------

        internal static CentralMultiStarSystem System(int count, int seed = 12345678)
        {
            MasterDesign design = MasterDesign.CreateCentralTemplate(count);
            var visual = new StarData[count];
            for (int i = 0; i < count; i++)
            {
                bool m = design.Stars[i].Spectrum == MasterSpectrum.M;
                visual[i] = new StarData
                {
                    seed = 73 + i, type = EStarType.MainSeqStar, spectr = m ? ESpectrType.M : i == 0 ? ESpectrType.G : ESpectrType.K,
                    radius = m ? 0.65f : i == 0 ? 1f : 0.9f, mass = m ? 0.45f : i == 0 ? 1f : 0.8f, luminosity = m ? 0.25f : 1f,
                    lightBalanceRadius = 1, habitableRadius = 1, orbitScaler = 1, dysonRadius = 0.28f
                };
            }
            var contract = new CentralMultiStarContract(design, seed, visual.Select(star => new CentralStarMember(star)).ToArray());
            // Innermost planet at 0.9 AU, which clears the template critical orbits.
            contract.SetPlanetLimits(0.9, 0.8);
            return Wrap(contract, visual);
        }

        private static CentralMultiStarSystem Wrap(CentralMultiStarContract contract, StarData[] visual)
        {
            var host = new StarData { radius = visual[0].radius, mass = contract.TotalMass, uPosition = HostPosition };
            return new CentralMultiStarSystem(host, visual.Select(star => new StarData
            {
                seed = star.seed, type = star.type, spectr = star.spectr, radius = star.radius, mass = star.mass,
                luminosity = star.luminosity
            }).ToArray(), contract);
        }

        private static double LongestPeriodTicks(CentralMultiStarSystem system) =>
            system.Contract.Orbits.Max(orbit => orbit.PeriodSeconds) * 60.0;

        private static PlayerMove_Sail Sail() => (PlayerMove_Sail)RuntimeHelpers.GetUninitializedObject(typeof(PlayerMove_Sail));

        // ---- Kinematics ----------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Kinematics()
        {
            for (int count = 2; count <= 4; count++)
            {
                CentralMultiStarSystem system = System(count);
                CentralStarKinematics members = system.Kinematics;
                // A cold reload rebuilds the frozen contract from its JSON.
                CentralMultiStarContract restored = CentralMultiStarContract.FromJson(
                    JsonValue.Parse(system.Contract.ToJson().ToJson()), MasterDesign.CreateCentralTemplate(count), 12345678);
                CentralMultiStarSystem copy = Wrap(restored, system.VisualMembers);
                foreach (long tick in new long[] { 0, 1, 59, 3600, 123457, 7777777 })
                {
                    members.Update(tick);
                    VectorLF3[] positions = (VectorLF3[])members.Positions.Clone();
                    VectorLF3[] velocities = (VectorLF3[])members.Velocities.Clone();
                    MasterVector[] au = system.Contract.PositionsAt(tick);
                    MasterVector[] next = system.Contract.PositionsAt(tick + 1);
                    VectorLF3 weighted = VectorLF3.zero;
                    for (int i = 0; i < count; i++)
                    {
                        VectorLF3 expected = HostPosition + new VectorLF3(au[i].X, au[i].Y, au[i].Z) * 40000.0;
                        Near(0, (positions[i] - expected).magnitude, 1e-9, "member pose is the contract pose");
                        VectorLF3 step = new VectorLF3(next[i].X - au[i].X, next[i].Y - au[i].Y, next[i].Z - au[i].Z) * 40000.0 * 60.0;
                        Near(0, (velocities[i] - step).magnitude, 1e-9, "velocity is the forward tick derivative");
                        if (i > 0) Check(system.VisualMembers[i].uPosition == positions[i], "the visual companion record carries the tick pose");
                        weighted += (positions[i] - HostPosition) * system.Contract.Members[i].Mass;
                    }
                    Near(0, weighted.magnitude, 1e-6, "member poses keep the fixed host centre as their barycenter");

                    // Central difference agrees with the forward derivative to second order.
                    if (tick > 0)
                    {
                        MasterVector[] previous = system.Contract.PositionsAt(tick - 1);
                        for (int i = 0; i < count; i++)
                        {
                            VectorLF3 central = new VectorLF3(next[i].X - previous[i].X, next[i].Y - previous[i].Y,
                                next[i].Z - previous[i].Z) * 40000.0 * 30.0;
                            Check((velocities[i] - central).magnitude <= 0.02 * Math.Max(1.0, central.magnitude),
                                "forward and central derivatives agree");
                        }
                    }

                    // A cold reload rebuilds the contract and reaches the same pose at the same tick.
                    copy.Kinematics.Update(tick);
                    for (int i = 0; i < count; i++)
                        Check(copy.Kinematics.Positions[i] == positions[i] && copy.Kinematics.Velocities[i] == velocities[i],
                            "the same tick reproduces exact poses and velocities");
                    Check(members.Reach >= members.Extent && members.Reach > 0, "group reach contains every member");
                }
                Check(restored.ToJson().ToJson() == system.Contract.ToJson().ToJson(), "frozen central contract round trip");
            }
        }

        // ---- Gravity -------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Gravity()
        {
            for (int count = 2; count <= 4; count++)
            {
                CentralMultiStarSystem system = System(count);
                CentralStarKinematics members = system.Kinematics;
                members.Update(54321);
                double hostStrength = CentralStarKinematics.NativeGravity(system.Contract.TotalMass);
                foreach (double distance in new[] { 200000.0, 2000000.0 })
                    foreach (VectorLF3 direction in Directions())
                    {
                        VectorLF3 point = HostPosition + direction * distance;
                        VectorLF3 native = (HostPosition - point) / distance * (hostStrength / (distance * distance));
                        VectorLF3 summed = members.Gravity(point);
                        double tolerance = distance < 1e6 ? 2e-3 : 2e-5;
                        Check((summed - native).magnitude <= tolerance * native.magnitude,
                            "far field equals the native total-mass host term");
                    }

                for (int i = 0; i < count; i++)
                {
                    VectorLF3 point = members.Positions[i] + Directions()[1] * (members.ViewRadii[i] + 300.0);
                    VectorLF3 summed = members.Gravity(point);
                    VectorLF3 toward = (members.Positions[i] - point).normalized;
                    Check(VectorLF3.Dot(summed.normalized, toward) > 0.9, "near a member the pull points at that member");
                    // Inside the physics radius the member term is clamped like the native star.
                    VectorLF3 inside = members.Positions[i] + Directions()[2] * (members.ViewRadii[i] + 10.0);
                    double clamped = CentralStarKinematics.NativeGravity(members.Masses[i]) /
                        ((double)members.PhysicsRadii[i] * members.PhysicsRadii[i]);
                    Check(members.Gravity(inside).magnitude <= clamped * 1.5, "member term clamps at its physics radius");
                }

                // Planet surface: native ApplyGravity averages the star term with a dominant planet weight.
                double worst = 0, worstRelative = 0;
                foreach (double orbit in new[] { system.Contract.InnermostOrbitAu * 40000.0, 48000.0, 120000.0 })
                {
                    float radius = 200f * 2.5f;
                    VectorLF3 planet = HostPosition + new VectorLF3(orbit, 0, 0);
                    VectorLF3 surface = planet + new VectorLF3(0, radius, 0);
                    PlanetTerm(planet, radius, surface, out VectorLF3 planetPull, out double weight);
                    VectorLF3 hostTerm = (HostPosition - surface).normalized * (hostStrength / (surface - HostPosition).sqrMagnitude);
                    VectorLF3 before = (planetPull + hostTerm) / (weight + 1);
                    VectorLF3 after = (planetPull + members.Gravity(surface)) / (weight + 1);
                    worst = Math.Max(worst, (after - before).magnitude);
                    worstRelative = Math.Max(worstRelative, (after - before).magnitude / before.magnitude);
                }
                Check(worstRelative < 1e-5, "planet surface gravity is unchanged within 1e-5 relative");
                Console.WriteLine("    " + count + " stars: surface gravity change <= " + worst.ToString("0.###E+0") +
                    " m/s² (" + worstRelative.ToString("0.###E+0") + " relative)");
            }
        }

        private static void PlanetTerm(VectorLF3 planet, float realRadius, VectorLF3 player, out VectorLF3 pull, out double weight)
        {
            // PlayerController.ApplyGravity planet branch.
            VectorLF3 offset = planet - player;
            double magnitude = offset.magnitude;
            double y = Math.Max((5000f + realRadius - (float)magnitude) / 2500f, 0f);
            weight = Math.Pow(11.0, y) - 1.0;
            double ratio = magnitude / realRadius;
            double scaled = ratio * 0.800000011920929;
            double falloff = Math.Min(1.0, ratio < 1.0 ? ratio : 1.0 / (scaled * scaled));
            pull = offset / magnitude * (Math.Sqrt(realRadius) * 3.5 * falloff * weight);
        }

        private static VectorLF3[] Directions() => new[]
        {
            new VectorLF3(1, 0, 0), new VectorLF3(0, 0.6, 0.8), new VectorLF3(-0.48, 0.6, -0.64),
            new VectorLF3(0.2, -0.9, 0.3858).normalized, new VectorLF3(-1, 0, 0)
        };

        // ---- Mecha simulation ----------------------------------------------------

        private struct Flight
        {
            internal VectorLF3 Position, Velocity;
            internal double MinimumClearance;
        }

        /// <summary>
        /// The native sail order for a star branch without player input: gravity,
        /// orbit assist and its gravity cancellation, velocity step, hard limits, move.
        /// </summary>
        private static void Step(CentralStarKinematics members, PlayerMove_Sail sail, long tick, ref Flight flight,
            out int assisted, out double weight, int thrustAt = -1, double thrust = 0, double aim = 0)
        {
            if (tick >= 0) members.Update(tick);
            for (int i = 0; i < members.Count; i++)
                flight.MinimumClearance = Math.Min(flight.MinimumClearance,
                    (flight.Position - members.Positions[i]).magnitude - members.ViewRadii[i]);
            VectorLF3 gravity = members.Gravity(flight.Position);
            double strength = gravity.magnitude;
            assisted = members.Nearest(flight.Position, members.ViewRadii, out _);
            VectorLF3 force = gravity;
            // Held input sets input_aff_1 to 1, which leaves the assist without steering.
            double input = thrustAt >= 0 ? 1.0 : 0.0;
            if (CentralStarPhysics.TryOrbitAssist(flight.Position, flight.Velocity, members.Positions[assisted],
                    members.Velocities[assisted], members.ViewRadii[assisted], strength, input, out weight, out VectorLF3 change))
            {
                flight.Velocity += change;
                double cancel = strength * weight;
                if (cancel > 0.0010000000474974513) force += -gravity * (cancel / strength);
            }
            else assisted = -1;
            flight.Velocity += force * (1.0 / 60.0);
            if (thrustAt >= 0)
            {
                VectorLF3 toward = (members.Positions[thrustAt] - flight.Position).normalized;
                VectorLF3 side = VectorLF3.Cross(toward, new VectorLF3(0, 1, 0)).normalized;
                flight.Velocity = members.Velocities[thrustAt] + (toward + side * aim).normalized * thrust;
            }
            CentralStarPhysics.LimitMembers(sail, members, 1f, ref flight.Position, ref flight.Velocity);
            flight.Position += flight.Velocity * (1.0 / 60.0);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FollowMembers()
        {
            PlayerMove_Sail sail = Sail();
            for (int count = 2; count <= 4; count += 2)
            {
                CentralMultiStarSystem system = System(count);
                CentralStarKinematics members = system.Kinematics;
                long duration = (long)Math.Ceiling(LongestPeriodTicks(system));
                for (int target = 0; target < count; target++)
                {
                    const long start = 36000;
                    members.Update(start);
                    VectorLF3 outward = (members.Positions[target] - members.Center).normalized;
                    if (outward.sqrMagnitude < 0.5) outward = new VectorLF3(1, 0, 0);
                    var flight = new Flight
                    {
                        // Start at rest in the galaxy frame inside the full assist band. Above
                        // viewRadius + 500 the native assist only partly cancels gravity while it
                        // raises the tangential target to sqrt(2gd); a static native star releases
                        // a mecha resting there as well, so that band is not a capture test.
                        Position = members.Positions[target] + outward * (members.ViewRadii[target] + 450.0),
                        Velocity = VectorLF3.zero,
                        MinimumClearance = double.MaxValue
                    };
                    double settledMin = double.MaxValue, settledMax = 0;
                    int lost = 0;
                    string firstLoss = "";
                    for (long tick = start; tick < start + duration; tick++)
                    {
                        Step(members, sail, tick, ref flight, out int assisted, out double weight);
                        if (tick - start < 1800) continue;
                        double altitude = (flight.Position - members.Positions[target]).magnitude - members.ViewRadii[target];
                        settledMin = Math.Min(settledMin, altitude);
                        settledMax = Math.Max(settledMax, altitude);
                        if (assisted != target || weight < 0.999)
                        {
                            if (lost++ == 0) firstLoss = " first at +" + ((tick - start) / 60.0).ToString("0.0") + " s assisted=" + assisted +
                                " weight=" + weight.ToString("0.###") + " altitude=" + altitude.ToString("0.#");
                        }
                    }
                    string where = count + "-star member " + (char)('A' + target);
                    Console.WriteLine("    " + where + ": period " + (duration / 60.0).ToString("0.#") + " s, altitude " +
                        settledMin.ToString("0.#") + ".." + settledMax.ToString("0.#") + ", min clearance " +
                        flight.MinimumClearance.ToString("0.##") + ", lost " + lost + firstLoss);
                    Check(flight.MinimumClearance >= CentralStarPhysics.HitMargin - 0.5,
                        where + " never enters the hard limit: " + flight.MinimumClearance.ToString("0.###"));
                    Check(lost == 0, where + " stays in its own full orbit assist for the whole period: lost=" + lost);
                    Check(settledMin > 200 && settledMax < 400,
                        where + " orbits near viewRadius + 300: " + settledMin.ToString("0.#") + ".." + settledMax.ToString("0.#"));
                }
            }
        }

        private static double HeldThrust(CentralStarKinematics members, PlayerMove_Sail sail, int target, long start,
            VectorLF3 outward, double aim, double thrust, bool nativeReference, out bool approachSide)
        {
            members.Update(start);
            VectorLF3 center = members.Positions[target];
            float view = members.ViewRadii[target];
            var push = new Flight
            {
                Position = center + outward * (view + 1500.0),
                Velocity = members.Velocities[target],
                MinimumClearance = double.MaxValue
            };
            approachSide = true;
            for (long tick = start; tick < start + 900; tick++)
            {
                if (!nativeReference)
                {
                    // A small aim offset exercises the native deflection as well.
                    Step(members, sail, tick, ref push, out _, out _, target, thrust, aim);
                    center = members.Positions[target];
                }
                else
                {
                    // One static native star: the vanilla star branch with held input.
                    push.MinimumClearance = Math.Min(push.MinimumClearance, (push.Position - center).magnitude - view);
                    VectorLF3 toward = (center - push.Position).normalized;
                    VectorLF3 side = VectorLF3.Cross(toward, new VectorLF3(0, 1, 0)).normalized;
                    push.Velocity = (toward + side * aim).normalized * thrust;
                    sail.SoftLimit(center, view + 10f, view + 80f, 1f, ref push.Position, ref push.Velocity);
                    push.Position += push.Velocity * (1.0 / 60.0);
                }
                approachSide &= VectorLF3.Dot(push.Position - center, outward) > 0;
            }
            return push.MinimumClearance;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RamAndSweep()
        {
            PlayerMove_Sail sail = Sail();
            for (int count = 2; count <= 4; count += 2)
            {
                CentralMultiStarSystem system = System(count);
                CentralStarKinematics members = system.Kinematics;
                for (int target = 0; target < count; target++)
                {
                    const long start = 90000;
                    members.Update(start);
                    VectorLF3 outward = (members.Positions[target] - members.Center).normalized;
                    // Ram at 2,000 m/s relative to the member from 4,000 units outside.
                    var ram = new Flight
                    {
                        Position = members.Positions[target] + outward * (members.ViewRadii[target] + 4000.0),
                        Velocity = members.Velocities[target] - outward * 2000.0,
                        MinimumClearance = double.MaxValue
                    };
                    for (long tick = start; tick < start + 600; tick++) Step(members, sail, tick, ref ram, out _, out _);
                    Console.WriteLine("    " + count + "-star ram into " + (char)('A' + target) + " at 2000 m/s: min altitude " +
                        ram.MinimumClearance.ToString("0.##"));
                    Check(ram.MinimumClearance >= CentralStarPhysics.HitMargin - 0.5,
                        count + "-star ram into " + (char)('A' + target) + " stops at the hard limit: " + ram.MinimumClearance.ToString("0.##"));

                    // Hold full thrust at the member every tick so only the hard limit remains.
                    // Compare the moving member with the same member frozen in place, which is
                    // the native static-star case.
                    const double thrust = 2000.0;
                    foreach (double aim in new[] { 0.0, 0.02 })
                    {
                        double moving = HeldThrust(members, sail, target, start, outward, aim, thrust, false, out bool movingSide);
                        double frozen = HeldThrust(members, sail, target, start, outward, aim, thrust, true, out bool frozenSide);
                        members.Update(start);
                        Console.WriteLine("    " + count + "-star held " + thrust + " m/s thrust into " + (char)('A' + target) +
                            " (aim offset " + aim + " rad): min altitude " + moving.ToString("0.##") + ", native static " + frozen.ToString("0.##"));
                        // Head-on thrust stays on the approach side; an off-axis push slides around the
                        // surface. Either way the depth bound below rules out passing through.
                        Check(aim > 0 || (movingSide && frozenSide), "held head-on thrust never carries the mecha through the member");
                        // The native limit clamps once per tick; the deepest sample is one tick of travel below it.
                        // An exactly radial push makes the native deflection direction depend on rounding, so
                        // only the off-axis push is compared sample for sample with the static native star.
                        Check(moving >= CentralStarPhysics.HitMargin - thrust / 60.0 - 1.0 && frozen >= CentralStarPhysics.HitMargin - thrust / 60.0 - 1.0,
                            "held thrust stops within one tick of travel of the hard limit");
                        Check(aim == 0 || Math.Abs(moving - frozen) < 2.0, "an off-axis push matches the native static star");
                    }

                    // Rest on the member's path just outside its assist band and let it arrive.
                    VectorLF3 ahead = members.Velocities[target].normalized;
                    if (ahead.sqrMagnitude < 0.5) continue;
                    var sweep = new Flight
                    {
                        Position = members.Positions[target] + ahead * (members.ViewRadii[target] + 1100.0),
                        Velocity = VectorLF3.zero,
                        MinimumClearance = double.MaxValue
                    };
                    for (long tick = start; tick < start + 1800; tick++) Step(members, sail, tick, ref sweep, out _, out _);
                    Console.WriteLine("    " + count + "-star member " + (char)('A' + target) + " sweeping a resting mecha: min altitude " +
                        sweep.MinimumClearance.ToString("0.##"));
                    Check(sweep.MinimumClearance >= CentralStarPhysics.HitMargin - 0.5,
                        count + "-star sweeping member " + (char)('A' + target) + " never passes through: " + sweep.MinimumClearance.ToString("0.##"));
                }
            }

            // Hard limits never overlap: separations always exceed both physics radii plus 400.
            for (int count = 2; count <= 4; count++)
            {
                CentralStarKinematics members = System(count).Kinematics;
                for (long tick = 0; tick < 60 * 600; tick += 97)
                {
                    members.Update(tick);
                    for (int i = 0; i < count; i++)
                        for (int j = i + 1; j < count; j++)
                            Check((members.Positions[i] - members.Positions[j]).magnitude >=
                                members.ViewRadii[i] + members.ViewRadii[j] + 2 * CentralStarPhysics.SoftMargin,
                                "member hard-limit shells stay disjoint");
                }
            }
        }

        // ---- Starmap -------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StarmapRules()
        {
            // Native UIStarmapStarObject scale at sample distances.
            foreach (float radius in new[] { 0.65f, 1f, 2.4f })
                foreach (float distance in new[] { 0.5f, 10f, 100f, 1000f })
                {
                    float view = (float)(radius * 800f * 0.00025);
                    float growth = (float)Math.Pow(Mathf.Max(1f, radius), 0.15000000596046448);
                    float native = Mathf.Max(1f, (float)Math.Pow(distance / Mathf.Max(0.0001f, view) / (160f / growth), 0.7)) * view;
                    Check(CentralStarmapMembers.DisplayedRadius(distance, radius, view) == native, "native starmap body size");
                }

            for (int count = 2; count <= 4; count++)
            {
                CentralMultiStarSystem system = System(count);
                CentralStarKinematics members = system.Kinematics;
                members.Update(4321);
                float view = (float)(system.Host.radius * 800f * 0.00025);
                double extent = members.Extent * 0.00025;
                double focus = members.Reach * 0.00025 * CentralStarmapMembers.FocusNear;
                Check(!CentralStarmapMembers.ShouldMerge(false, extent, CentralStarmapMembers.DisplayedRadius((float)focus, system.Host.radius, view)),
                    "focused group shows separate members");
                Check(CentralStarmapMembers.ShouldMerge(false, extent, CentralStarmapMembers.DisplayedRadius(2400f, system.Host.radius, view)),
                    "galaxy-scale distance shows one merged star");
                // Hysteresis: find the merge distance and confirm the split needs a larger extent ratio.
                float mergeAt = 0;
                for (float d = (float)focus; d < 5000f; d *= 1.01f)
                    if (CentralStarmapMembers.ShouldMerge(false, extent, CentralStarmapMembers.DisplayedRadius(d, system.Host.radius, view)))
                    {
                        mergeAt = d;
                        break;
                    }
                Check(mergeAt > focus && CentralStarmapMembers.ShouldMerge(true, extent,
                        CentralStarmapMembers.DisplayedRadius(mergeAt * 0.9f, system.Host.radius, view)),
                    "a merged group stays merged across a small zoom-in");
                Console.WriteLine("    " + count + " stars: extent " + members.Extent.ToString("0") + " u, reach " +
                    members.Reach.ToString("0") + " u, merge at camera " + (mergeAt / 0.00025 / 40000).ToString("0.0") + " AU");

                // The focus distance keeps the camera outside every member body.
                Check(members.Reach * CentralStarmapMembers.FocusNear > members.Extent + members.ViewRadii.Max() * 2,
                    "group focus places the camera outside the group");

                foreach (VectorLF3 direction in Directions())
                {
                    VectorLF3 nativeStar = members.Center + direction * (system.Host.radius * 1200f + 500.0);
                    foreach (double player in new[] { 0.0, 800.0, 5000.0, 50000.0 })
                    {
                        double preferred = Math.Min(members.Reach + 500.0, player + 5.0);
                        VectorLF3 arrival = CentralStarmapMembers.SafeArrival(members, nativeStar, preferred);
                        Check(members.IsClear(arrival, 499.999), "star arrival clears every member by its physics radius + 500");
                        Near(0, VectorLF3.Dot((arrival - members.Center).normalized, direction) - 1, 1e-9, "arrival keeps the native direction");
                    }
                    VectorLF3 plane = members.Center + direction * (members.Reach + 3000.0);
                    Check(CentralStarmapMembers.SafeArrival(members, plane, 0) == plane, "a clear plane arrival is unchanged");
                    VectorLF3 inside = members.Positions[count - 1] + direction * 100.0;
                    Check(members.IsClear(CentralStarmapMembers.SafeArrival(members, inside, 0), 499.999), "a plane click on a member is moved out");
                }
            }
        }

        // ---- Native patch points -------------------------------------------------

        private static (OpCode Op, object Operand)[] Instructions(MethodBase original, Type owner = null, string transpiler = null)
        {
            IList instructions = P5DysonUiTests.OriginalInstructions(original);
            Type instruction = instructions[0].GetType();
            FieldInfo opcode = instruction.GetField("opcode"), operand = instruction.GetField("operand");
            IEnumerable sequence = instructions;
            try
            {
                if (transpiler != null)
                {
                    var method = owner.GetMethod(transpiler, BindingFlags.Static | BindingFlags.NonPublic);
                    var generator = new DynamicMethod("stellar", typeof(void), Type.EmptyTypes).GetILGenerator();
                    sequence = (IEnumerable)method.Invoke(null, method.GetParameters().Length == 1
                        ? new object[] { instructions } : new object[] { instructions, generator });
                }
                return sequence.Cast<object>().Select(code => ((OpCode)opcode.GetValue(code), operand.GetValue(code))).ToArray();
            }
            catch (TargetInvocationException error)
            {
                throw new InvalidOperationException(transpiler + " failed: " + error.InnerException?.Message, error.InnerException);
            }
        }

        private static bool IsCall((OpCode Op, object Operand) code, Type owner, string name) =>
            code.Op == OpCodes.Call && code.Operand is MethodInfo method && method.DeclaringType == owner && method.Name == name;

        /// <summary>Returns the inserted and replaced positions after aligning both sequences.</summary>
        private static void Diff((OpCode Op, object Operand)[] before, (OpCode Op, object Operand)[] after,
            Func<int, int, bool> inserted, Func<int, int, bool> replaced, int expectedInserted, int expectedReplaced)
        {
            int i = 0, j = 0, insertions = 0, replacements = 0;
            while (i < before.Length && j < after.Length)
            {
                if (after[j].Equals(before[i]))
                {
                    i++;
                    j++;
                    continue;
                }
                if (replaced(i, j))
                {
                    replacements++;
                    i++;
                    j++;
                    continue;
                }
                Check(inserted(i, j), "unexpected native change at native index " + i);
                insertions++;
                j++;
            }
            Check(i == before.Length && j == after.Length && insertions == expectedInserted && replacements == expectedReplaced,
                "expected " + expectedInserted + " insertions and " + expectedReplaced + " replacements, got " +
                insertions + " and " + replacements);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ExactPatchPoints()
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            Type physics = typeof(CentralStarPhysics), map = typeof(CentralStarmapMembers);
            var build = AuditedDspBuild.Require(typeof(PlayerMove_Sail).Module);

            // ApplyGravity: three instructions after the star term multiply.
            MethodInfo gravity = typeof(PlayerController).GetMethod("ApplyGravity", all);
            var g0 = Instructions(gravity);
            var g1 = Instructions(gravity, physics, "UseMemberGravity");
            int starTerm = Array.FindLastIndex(g0, c => c.Operand is MethodInfo m && m.Name == "op_Multiply" && m.DeclaringType == typeof(VectorLF3));
            Check(g1.Length == g0.Length + 3 && g1.Take(starTerm + 1).SequenceEqual(g0.Take(starTerm + 1)) &&
                g1[starTerm + 1].Op == OpCodes.Ldloc_1 && g1[starTerm + 2].Op == OpCodes.Ldarg_0 &&
                IsCall(g1[starTerm + 3], physics, "StarGravity") && g1.Skip(starTerm + 4).SequenceEqual(g0.Skip(starTerm + 1)),
                "gravity feeds only the native star term through the member sum");

            // DSP 29659 has separate stellar limits for compact and ordinary stars.
            MethodInfo sailTick = typeof(PlayerMove_Sail).GetMethod(nameof(PlayerMove_Sail.GameTick), all);
            var s0 = Instructions(sailTick);
            var s1 = Instructions(sailTick, physics, "UseMemberSail");
            int starLimits = build == AuditedDspBuild.Baseline ? 1 : 2;
            bool StarLimit(int i) => i >= 20 && IsCall(s0[i], typeof(PlayerMove_Sail), nameof(PlayerMove_Sail.SoftLimit)) &&
                s0[i - 20].Op == OpCodes.Ldarg_0 && Equals(s0[i - 18].Operand, typeof(StarData).GetField(nameof(StarData.uPosition))) &&
                s0[i - 16].Operand is MethodInfo first && first.Name == "get_viewRadius" && Equals(s0[i - 15].Operand, 10f) &&
                Equals(s0[i - 11].Operand, first) && Equals(s0[i - 10].Operand, 80f);
            string[] expectedCalls = { "SailFrame", "SailAssist", "SailPose" };
            int callCursor = 0;
            Diff(s0, s1,
                (i, j) =>
                {
                    if (IsCall(s1[j], physics, expectedCalls[Math.Min(callCursor, 2)])) { callCursor++; return true; }
                    return s1[j].Op == OpCodes.Ldarg_0 || s1[j].Op == OpCodes.Dup || s1[j].Op == OpCodes.Stloc_S;
                },
                (i, j) => StarLimit(i) && IsCall(s1[j], physics, "StarSoftLimit"),
                8, starLimits);
            Check(callCursor == 3, "frame, orbit and pose hooks are inserted in native order");
            int softLimits = s0.Count(c => c.Operand is MethodInfo m && m.Name == nameof(PlayerMove_Sail.SoftLimit));
            Check(softLimits == starLimits + 2 && s1.Count(c => c.Operand is MethodInfo m && m.Name == nameof(PlayerMove_Sail.SoftLimit)) == 2,
                "planet hard limits keep the native call");
            int frame = Array.FindIndex(s1, c => IsCall(c, physics, "SailFrame"));
            Check(s1[frame - 2].Op == OpCodes.Ldloc_S && s1[frame + 2].Op == OpCodes.Stloc_S &&
                Equals(s1[frame - 2].Operand, s1[frame + 2].Operand) && s1[frame + 1].Op == OpCodes.Dup,
                "the sail frame local receives the member frame");
            foreach (string hook in new[] { "SailAssist", "SailPose" })
            {
                int index = Array.FindIndex(s1, c => IsCall(c, physics, hook));
                Check(s1[index - 2].Op == OpCodes.Ldloc_2 && s1[index - 1].Op == OpCodes.Ldarg_0 &&
                    (s1[index + 1].Op == OpCodes.Brfalse || s1[index + 1].Op == OpCodes.Brfalse_S),
                    hook + " gates only the native local-star branch");
            }

            // UIGame._OnUpdate: the one star detail distance check.
            MethodInfo update = typeof(UIGame).GetMethod("_OnUpdate", all);
            var u0 = Instructions(update);
            var u1 = Instructions(update, physics, "UseMemberStarDetail");
            Diff(u0, u1, (i, j) => false,
                (i, j) => IsCall(u1[j], physics, "DetailCenter") && u0[i].Operand is FieldInfo f && f.Name == nameof(StarData.uPosition) ||
                    IsCall(u1[j], physics, "DetailRadius") && u0[i].Operand is MethodInfo m && m.Name == "get_physicsRadius",
                0, 2);

            // Opening flight: the one flyby radius read.
            MethodInfo curve = typeof(GuideMissionStandardMode).GetMethod(nameof(GuideMissionStandardMode.CalculateCurve), all);
            var c0 = Instructions(curve);
            var c1 = Instructions(curve, physics, "UseGroupFlyby");
            Diff(c0, c1, (i, j) => false,
                (i, j) => IsCall(c1[j], physics, "FlybyRadius") && c0[i].Operand is MethodInfo m && m.Name == "get_physicsRadius", 0, 1);

            // Starmap: one host position read and one raycast hit in each of two methods.
            MethodInfo starObject = typeof(UIStarmapStarObject).GetMethod("_OnLateUpdate", all);
            var o0 = Instructions(starObject);
            var o1 = Instructions(starObject, map, "UseMemberPosition");
            Diff(o0, o1, (i, j) => IsCall(o1[j], map, "MapPosition"),
                (i, j) => o0[i].Operand is FieldInfo f && f.Name == nameof(StarData.uPosition) && o1[j].Op == OpCodes.Ldarg_0, 1, 1);
            foreach (var (method, transpiler) in new[]
            {
                (typeof(UIStarmap).GetMethod("MouseHoverCheck", all), "MapHoverHit"),
                (typeof(UIStarmapStar).GetMethod("_OnLateUpdate", all), "MapLabelOcclusion")
            })
            {
                var m0 = Instructions(method);
                var m1 = Instructions(method, map, transpiler);
                Diff(m0, m1, (i, j) => IsCall(m1[j], map, "MapHit") && m0[i - 1].Operand is MethodInfo get && get.Name == "get_gameObject", (i, j) => false, 1, 0);
            }

            // Exercise the other supported shape by adding or removing one complete stellar call.
            IList alternate = P5DysonUiTests.OriginalInstructions(sailTick);
            Type ciType = alternate[0].GetType();
            FieldInfo ciOp = ciType.GetField("opcode"), ciVal = ciType.GetField("operand");
            ConstructorInfo ciCtor = ciType.GetConstructor(new[] { typeof(OpCode), typeof(object) });
            int starLimitIndex = Enumerable.Range(0, s0.Length).First(StarLimit);
            for (int offset = 0; offset <= 20; offset++)
            {
                if (starLimits == 2) alternate.RemoveAt(starLimitIndex - 20);
                else
                {
                    object src = alternate[starLimitIndex - 20 + offset];
                    object clone = ciCtor.Invoke(new[] { ciOp.GetValue(src), ciVal.GetValue(src) });
                    alternate.Insert(starLimitIndex + 1 + offset, clone);
                }
            }
            var s2 = ((IEnumerable)physics.GetMethod("UseMemberSail", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { alternate }))
                .Cast<object>()
                .Select(c => ((OpCode)ciOp.GetValue(c), ciVal.GetValue(c)))
                .ToArray();
            Check(s2.Count(c => IsCall(c, physics, "StarSoftLimit")) == (starLimits == 1 ? 2 : 1),
                "alternate shape must replace every stellar hard limit");
            Check(s2.Count(c => c.Item2 is MethodInfo m && m.Name == nameof(PlayerMove_Sail.SoftLimit)) == 2,
                "alternate shape must retain both planet hard limits");

            // A changed native shape is refused rather than patched elsewhere.
            IList changed = P5DysonUiTests.OriginalInstructions(sailTick);
            FieldInfo operand = changed[0].GetType().GetField("operand");
            for (int i = 0; i < changed.Count; i++)
                if (operand.GetValue(changed[i]) is MethodInfo m && m.Name == nameof(PlayerMove_Sail.SoftLimit))
                {
                    changed.RemoveAt(i);
                    break;
                }
            try
            {
                ((IEnumerable)physics.GetMethod("UseMemberSail", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { changed })).Cast<object>().ToArray();
                throw new InvalidOperationException("A changed sail method was patched.");
            }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OrdinaryStarsUnchanged()
        {
            const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
            var star = new StarData { uPosition = HostPosition, radius = 1.3f };
            var native = new VectorLF3(1, 2, 3);
            Check((VectorLF3)typeof(CentralStarPhysics).GetMethod("StarGravity", hidden).Invoke(null, new object[] { native, star, null }) == native,
                "ordinary star gravity is native");
            Check((VectorLF3)typeof(CentralStarPhysics).GetMethod("DetailCenter", hidden).Invoke(null, new object[] { star }) == HostPosition &&
                (float)typeof(CentralStarPhysics).GetMethod("DetailRadius", hidden).Invoke(null, new object[] { star }) == star.physicsRadius,
                "ordinary star detail range is native");
            Check((VectorLF3)typeof(CentralStarmapMembers).GetMethod("MapPosition", hidden).Invoke(null, new object[] { star, null }) == HostPosition,
                "ordinary starmap position is native");
            object[] frame = { null, star, null, null, 1.5, 7.5 };
            typeof(CentralStarmapMembers).GetMethod("FrameGroup", hidden).Invoke(null, frame);
            Check((double)frame[4] == 1.5 && (double)frame[5] == 7.5, "ordinary focus distances are native");
            Check(!CentralMultiStarRuntime.TryGetMembers(star, out _) && !CentralMultiStarRuntime.TryGetMembers(null, out _),
                "ordinary stars have no central members");
            Check(CentralStarPhysics.FlybyRadius(star) == star.physicsRadius, "ordinary opening flyby is native");

            // A registered central host moves the opening flyby outside the all-phase stellar edge.
            for (int count = 2; count <= 4; count++)
            {
                CentralMultiStarSystem system = System(count);
                var galaxy = (GalaxyData)RuntimeHelpers.GetUninitializedObject(typeof(GalaxyData));
                galaxy.stars = new[] { system.Host };
                system.Host.id = 1;
                system.Host.galaxy = galaxy;
                var table = (ConditionalWeakTable<GalaxyData, Dictionary<int, CentralMultiStarSystem>>)typeof(CentralMultiStarRuntime)
                    .GetField("Systems", hidden).GetValue(null);
                table.Add(galaxy, new Dictionary<int, CentralMultiStarSystem> { [system.Host.id] = system });
                try
                {
                    double flyby = CentralStarPhysics.FlybyRadius(system.Host) * 0.8;
                    double edge = system.Contract.StellarEdgeAu * 40000.0;
                    Near(edge + CentralStarPhysics.FlybyClearance, flyby, 0.01, "opening flyby clears the group edge");
                    CentralStarKinematics members = system.Kinematics;
                    for (long tick = 0; tick < 60 * 900; tick += 211)
                    {
                        members.Update(tick);
                        Check(members.Reach <= edge + 1e-6, "the frozen stellar edge bounds every phase");
                    }
                }
                finally { CentralMultiStarRuntime.Unregister(galaxy); }
            }
        }

        private static void Near(double expected, double actual, double tolerance, string detail) =>
            Check(Math.Abs(expected - actual) <= tolerance, detail + " expected=" + expected + " actual=" + actual);

        private static void Check(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException(detail);
        }
    }
}
