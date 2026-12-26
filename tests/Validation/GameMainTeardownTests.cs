using System;
using System.Reflection;
using TitanWorlds.Compatibility;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class GameMainTeardownTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("early load teardown guards match the exact assembly and tolerate missing state", ExactIlShape);
            run("29659 late sector render skips only the empty world transition", SectorPostRender);
        }

        private static void SectorPostRender()
        {
            var identity = new BuildIdentity { StaticVerified = true, ExactAssemblyMatched = true, AssemblyBuild = 29659 };
            if (!GameMainTeardownPatch.SupportsSectorGuard(identity) ||
                GameMainTeardownPatch.AllowSectorPostRender(true, null) ||
                !GameMainTeardownPatch.AllowSectorPostRender(true, new GameData()) ||
                !GameMainTeardownPatch.AllowSectorPostRender(false, null))
                throw new Exception("Sector guard must only intercept a verified transition without game data.");
            identity.AssemblyBuild = 29151;
            if (GameMainTeardownPatch.SupportsSectorGuard(identity)) throw new Exception("Unexpected legacy sector guard.");
            identity.AssemblyBuild = 29659;
            identity.ExactAssemblyMatched = false;
            if (GameMainTeardownPatch.SupportsSectorGuard(identity)) throw new Exception("Unexpected autodetected sector guard.");
            if (typeof(GameMain).Module.ModuleVersionId != new Guid(GameBuildIdentity.ExpectedAssemblyMvid)) return;
            var callback = typeof(SectorModel).GetMethod("OnCameraPostRender",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(UnityEngine.Camera) }, null);
            if (callback == null || callback.ReturnType != typeof(void)) throw new Exception("Missing sector callback.");
            AssertCall(callback, 0x0010, typeof(GameMain), "get_mainPlayer", 0x28);
            AssertCall(callback, 0x0015, typeof(Player), "get_controller");
            var teardown = typeof(GameMain).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic);
            AssertCall(teardown, 0x00d3, typeof(GameData), nameof(GameData.Destroy));
            var il = teardown.GetMethodBody().GetILAsByteArray();
            if (il[0xd8] != 0x14 || il[0xd9] != 0x80 ||
                teardown.Module.ResolveField(BitConverter.ToInt32(il, 0xda)) != typeof(GameMain).GetField("data"))
                throw new Exception("The audited teardown no longer clears GameMain.data after GameData.Destroy.");
        }

        private static void ExactIlShape()
        {
            MethodInfo gameMain = typeof(GameMain).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo gameData = typeof(GameData).GetMethod(nameof(GameData.Destroy), Type.EmptyTypes);
            AssertCall(gameMain, 0x000f, typeof(Player), "get_controller");
            AssertCall(gameMain, 0x002f, typeof(Player), "get_controller");
            AssertCall(gameData, 0x009a, typeof(GameHistoryData), nameof(GameHistoryData.UnregEvents));

            if (GameMainTeardownPatch.ControllerOrNull(null) != null)
                throw new Exception("the native controller check must receive null before player creation");
            GameMainTeardownPatch.UnregisterInitializedHistory(new GameHistoryData());
            GameMainTeardownPatch.UnregisterInitializedHistory(new GameHistoryData { gameData = new GameData() });
        }

        private static void AssertCall(MethodInfo source, int offset, Type receiver, string name, byte opcode = 0x6f)
        {
            byte[] code = source.GetMethodBody().GetILAsByteArray();
            if (code.Length < offset + 5 || code[offset] != opcode)
                throw new Exception(source.Name + " does not contain the expected call at " + offset.ToString("x4"));
            MethodBase target = source.Module.ResolveMethod(BitConverter.ToInt32(code, offset + 1));
            if (target.DeclaringType != receiver || target.Name != name)
                throw new Exception(source.Name + " calls an unexpected member at " + offset.ToString("x4"));
        }
    }
}
