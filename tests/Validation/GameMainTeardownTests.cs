using System;
using System.Reflection;
using TitanWorlds.GameIntegration;

namespace TitanWorlds.ValidationTests
{
    internal static class GameMainTeardownTests
    {
        internal static void Register(Action<string, Action> run)
        {
            run("early load teardown guards match the exact assembly and tolerate missing state", ExactIlShape);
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

        private static void AssertCall(MethodInfo source, int offset, Type receiver, string name)
        {
            byte[] code = source.GetMethodBody().GetILAsByteArray();
            const byte CallVirt = 0x6f;
            if (code.Length < offset + 5 || code[offset] != CallVirt)
                throw new Exception(source.Name + " does not contain the expected virtual call at " + offset.ToString("x4"));
            MethodBase target = source.Module.ResolveMethod(BitConverter.ToInt32(code, offset + 1));
            if (target.DeclaringType != receiver || target.Name != name)
                throw new Exception(source.Name + " calls an unexpected member at " + offset.ToString("x4"));
        }
    }
}
