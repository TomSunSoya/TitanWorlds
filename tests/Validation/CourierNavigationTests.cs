using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TitanWorlds.GameIntegration;
using UnityEngine;

namespace TitanWorlds.ValidationTests
{
    internal static class CourierNavigationTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("enlarged player couriers reach antipodal and moving positions with bounded physical steps",
                P5DysonUiTests.WithReferences(PlayerFlight));
            run("downhill antipodal courier steps stay within the physical speed after float storage",
                P5DysonUiTests.WithReferences(DescendingPlayerFlight));
            run("cold player courier reservations survive only a valid player availability rematch",
                P5DysonUiTests.WithReferences(ImportedOrders));
            run("courier movement and rematch patches match the two shipped simulation sites",
                P5DysonUiTests.WithReferences(RewriteNativeSites));
        }

        private static PlanetFactory Factory(float radius)
        {
            var factory = (PlanetFactory)RuntimeHelpers.GetUninitializedObject(typeof(PlanetFactory));
            var planet = new PlanetData { type = EPlanetType.Desert, radius = 200, scale = radius / 200 };
            typeof(PlanetFactory).GetProperty(nameof(PlanetFactory.planet)).SetValue(factory, planet);
            factory.transport = (PlanetTransport)RuntimeHelpers.GetUninitializedObject(typeof(PlanetTransport));
            factory.transport.playerDeliveryEnabled = true;
            return factory;
        }

        private static void PlayerFlight()
        {
            var factory = Factory(1000);
            foreach (Vector3 target in new[] { new Vector3(-1003, 0, 0), new Vector3(-1003, 0.01f, 0), new Vector3(-1003, 0, 1) })
            {
                Vector3 position = new Vector3(1001, 0, 0);
                Vector3 player = target;
                for (int tick = 0; tick < 50000; tick++)
                {
                    if (tick == 5000) player.y += target.z * 5;
                    Vector3 chord = player - position;
                    float distance = chord.magnitude;
                    if (distance < 1.4f) break;
                    float step = 6f / 60f;
                    float delta = Math.Min(1f, step / distance);
                    Vector3 native = (position + chord * delta).normalized *
                        (position.magnitude + (player.magnitude - position.magnitude) * delta);
                    Vector3 next = CourierNavigationPatches.PlayerStep(native, position, player, 6, factory);
                    Check((next - position).magnitude <= step + 0.0004f && next.magnitude >= 1000.99f,
                        "courier teleported or crossed the surface");
                    position = next;
                }
                Check((position - player).magnitude < 1.4f, "outbound courier missed the native handoff distance");
            }
            Vector3 start = new Vector3(1000, 0, 0), sentinel = new Vector3(998, 4, 1);
            Check(CourierNavigationPatches.PlayerStep(sentinel, start, start, 6, factory).Equals(sentinel), "ordinary near-side step changed");
            Check(CourierNavigationPatches.PlayerStep(sentinel, start, -start, 6, Factory(200)).Equals(sentinel), "vanilla step changed");
        }

        private static void DescendingPlayerFlight()
        {
            var factory = Factory(1000);
            const float speed = 6;
            const double step = speed / 60.0;
            foreach (Vector3 direction in new[] { new Vector3(1, 0, 0), new Vector3(2, -3, 5).normalized })
            {
                Vector3 position = direction * 1020;
                Vector3 target = -direction * 1002;
                for (int tick = 0; tick < 1000; tick++)
                {
                    Vector3 next = CourierNavigationPatches.PlayerStep(position, position, target, speed, factory);
                    VectorLF3 travel = (VectorLF3)next - (VectorLF3)position;
                    Check(travel.sqrMagnitude <= step * step, "rounded downhill step exceeded the speed limit");
                    Check(travel.sqrMagnitude > 0.99 * step * step, "downhill courier stalled or lost speed");
                    position = next;
                }
                Check(position.magnitude < 1020 && Vector3.Dot(position, direction) < 1019, "courier failed to descend and turn");
            }
        }

        private static void ImportedOrders()
        {
            var factory = Factory(1000);
            var written = new DispenserComponent
            {
                id = 4, energy = 82123456, workCourierCount = 2, holdupPackage = Array.Empty<DispenserStore>(),
                workCourierDatas = new[]
                {
                    new CourierData { gene = 91, itemId = 1001, itemCount = 3, inc = 5, direction = 1, endId = -2, t = 71 },
                    new CourierData { gene = 92, itemId = 1002, direction = 1, endId = -3, t = 92 }
                },
                orders = new[]
                {
                    new DeliveryLogisticOrder { itemId = 1001, otherId = -2, otherOrdered = 3 },
                    new DeliveryLogisticOrder { itemId = 1002, otherId = -3, thisOrdered = 8, otherOrdered = -8 }
                }, playerOrdered = 8
            };
            var dispenser = new DispenserComponent();
            using (var data = new MemoryStream())
            {
                written.Export(new BinaryWriter(data));
                data.Position = 0;
                dispenser.Import(new BinaryReader(data));
            }
            dispenser.deliveryPackage = new DeliveryPackage { grids = new DeliveryPackage.GRID[100] };
            dispenser.deliveryPackage.grids[1].itemId = 1001;
            dispenser.deliveryPackage.grids[1].ordered = 3;
            dispenser.deliveryPackage.grids[2].itemId = 1002;
            dispenser.deliveryPackage.grids[2].ordered = -8;
            dispenser.AddPair(4, 0, -2, 1);
            dispenser.AddPair(-3, 2, 4, 0);
            for (int i = 0; i < 2; i++)
            {
                Check(CourierNavigationPatches.RetainOrder(dispenser, factory, -10000, i), "valid saved order not retained");
                Check(!CourierNavigationPatches.RetainOrder(dispenser, factory, -(i + 2), i), "grid edits require native rematch");
            }
            Check(dispenser.energy == written.energy && dispenser.playerOrdered == 8 && dispenser.deliveryPackage.grids[1].ordered == 3 &&
                dispenser.deliveryPackage.grids[2].ordered == -8 && dispenser.workCourierDatas[0].gene == 91 &&
                dispenser.workCourierDatas[0].inc == 5 && dispenser.workCourierDatas[1].t == 92, "saved ledger changed");
            factory.transport.playerDeliveryEnabled = false;
            Check(!CourierNavigationPatches.RetainOrder(dispenser, factory, -10000, 0), "player departure requires turnback");
            factory.transport.playerDeliveryEnabled = true;
            dispenser.deliveryPackage.grids[1].itemId = 1003;
            Check(!CourierNavigationPatches.RetainOrder(dispenser, factory, -10000, 0), "different package item retained");
            dispenser.ClearPairs();
            Check(!CourierNavigationPatches.RetainOrder(dispenser, factory, -10000, 1), "disabled receiver retained");
        }

        private static void RewriteNativeSites()
        {
            foreach (var (target, transform, helper) in new[]
            {
                (nameof(DispenserComponent.InternalTick), "AdjustFlight", "PlayerStep"),
                (nameof(DispenserComponent.OnRematchPairs), "AdjustRematch", "RetainOrder")
            })
            {
                IList original = P5DysonUiTests.OriginalInstructions(typeof(DispenserComponent).GetMethod(target));
                FieldInfo operand = original[0].GetType().GetField("operand");
                MethodInfo rewrite = typeof(CourierNavigationPatches).GetMethod(transform, BindingFlags.NonPublic | BindingFlags.Static);
                var result = (IEnumerable)rewrite.Invoke(null, BindingFlags.DoNotWrapExceptions, null, new object[] { original }, null);
                Check(result.Cast<object>().Count(i => operand.GetValue(i) is MethodInfo m &&
                    m.DeclaringType == typeof(CourierNavigationPatches) && m.Name == helper) == 1, "missing unique native hook");
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
