using System;
using System.IO;
using System.Threading;
using TitanWorlds.Configuration;
using TitanWorlds.Models;
using TitanWorlds.Persistence;
using Sync = TitanWorlds.Persistence.HostWorldSync;

namespace TitanWorlds.ValidationTests
{
    internal static class LobbyStartTests
    {
        internal static void Register(Action<string, Action> runTest)
        {
            void run(string name, Action test) => runTest(name, () => HostWorldSyncTests.Verified(test));
            run("lobby start sends one check and ignores presses while it waits", DoublePress);
            run("lobby start frees the button when the reply never comes", MissingReply);
            run("lobby start waits while the host is not final", NotFinal);
            run("lobby start redraws when the host's galaxy changed", Changed);
            run("lobby start starts the contract world the client got at the join", HeldContract);
            run("lobby start refuses an unstartable world", Unstartable);
            run("lobby start holds presses after a start until reset", StartHold);
            run("lobby start ignores a reply nobody asked for", UnaskedReply);
            run("lobby start ignores the late reply of a timed out check", LateReply);
            runTest("pending leave applies once and only to the refused session", PendingLeaveTest);
            run("lobby start tells a final oversized world apart from a starting host", Oversized);
        }

        private static byte[] Wire(Sync.HostWorld world)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true)) Sync.Write(w, world);
                return stream.ToArray();
            }
        }

        private static byte[] Wire(Sync.HostWorld world, int maximum)
        {
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, new System.Text.UTF8Encoding(false), true)) Sync.Write(w, world, maximum);
                return stream.ToArray();
            }
        }

        private static Sync.HostWorld Settings(int seed, bool final = true)
        {
            NewGameSettings settings = NewGameSettings.CreateNaturalGeneration();
            settings.Seed = seed;
            FrozenNewGameSettings frozen = settings.Freeze();
            frozen.CentralPreviewFingerprint = "fp";
            return Sync.FromSettings(frozen, new GameDesc { starNameLCID = 1033, playerProto = 1, creationVersion = new global::Version(0, 10, 35) })
                .WithFinal(final);
        }

        private static string Ids(params Sync.HostWorld[] worlds) =>
            string.Join(";", Array.ConvertAll(worlds, Sync.Identity));

        // A client in the lobby holding this world.
        private static LobbyStart Client(Sync.HostWorld held)
        {
            Sync.Import(held);
            return new LobbyStart();
        }

        private static void DoublePress()
        {
            try
            {
                LobbyStart start = Client(Settings(1));
                Check(start.Press(0) && start.Current == LobbyStart.Phase.Checking, "first press checks");
                Check(!start.Press(0.1) && !start.Press(9.9), "later presses are ignored");
                Sync.HostWorld host = Settings(1);
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), 1) == LobbyStart.Outcome.Start, "start");
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), 1.1) == LobbyStart.Outcome.Ignored, "the second reply of a double press");
            }
            finally { Sync.Clear(); }
        }

        private static void MissingReply()
        {
            try
            {
                LobbyStart start = Client(Settings(1));
                Check(start.Press(0), "check");
                Check(!start.Press(LobbyStart.CheckTimeout - 0.1), "still waiting");
                Check(start.Press(LobbyStart.CheckTimeout), "a new check after the timeout");
                Sync.HostWorld host = Settings(1);
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), LobbyStart.CheckTimeout + 1) == LobbyStart.Outcome.Start, "its reply starts");
            }
            finally { Sync.Clear(); }
        }

        private static void NotFinal()
        {
            try
            {
                Sync.HostWorld held = Settings(1);
                LobbyStart start = Client(held);
                start.Press(0);
                Sync.HostWorld other = Settings(2, final: false);
                Check(start.Reply(start.PendingId, Ids(other), Wire(other), 1) == LobbyStart.Outcome.NotFinal, "not final");
                Check(Sync.Identity(Sync.Current) == Sync.Identity(held), "the client keeps its world");
                Check(LobbyStart.Message(LobbyStart.Outcome.NotFinal).Contains("still starting"), "message");
                Check(start.Current == LobbyStart.Phase.Idle && start.Press(2), "the next press checks again");
            }
            finally { Sync.Clear(); }
        }

        private static void Changed()
        {
            try
            {
                LobbyStart start = Client(Settings(1));
                start.Press(0);
                Sync.HostWorld host = Settings(2);
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), 1) == LobbyStart.Outcome.Changed, "changed");
                Check(Sync.Identity(Sync.Current) == Sync.Identity(host) && Sync.Current.Final, "the host's world is imported");
                Check(LobbyStart.Message(LobbyStart.Outcome.Changed).Contains("Press Start again"), "message");
                Check(start.Press(2), "the player presses again");
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), 3) == LobbyStart.Outcome.Start, "and starts");

                // The host started from the preview the client holds: its contract is adopted and no redraw is needed.
                Sync.Clear();
                Sync.HostWorld preview = Settings(3);
                start = Client(preview);
                start.Press(0);
                Sync.HostWorld contract = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true)).WithFinal(true);
                Check(start.Reply(start.PendingId, Ids(contract, preview), Wire(contract), 1) == LobbyStart.Outcome.Start &&
                    Sync.Current.Kind == Sync.Kind.Contract, "the started preview");
            }
            finally { Sync.Clear(); }
        }

        // The host exports its running world anew for every reply; the join's copy must still match it.
        private static void HeldContract()
        {
            try
            {
                P2Contract contract = SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true);
                LobbyStart start = Client(Sync.Parse(Wire(Sync.FromContract(contract).WithFinal(true))));
                Thread.Sleep(2);
                Sync.HostWorld host = Sync.FromContract(contract).WithFinal(true);
                Check(start.Press(0) && start.Reply(start.PendingId, Ids(host), Wire(host), 1) == LobbyStart.Outcome.Start, "starts at once");
            }
            finally { Sync.Clear(); }
        }

        private static void Unstartable()
        {
            var previous = TitanWorlds.Plugin.TitanWorldsPlugin.Identity;
            try
            {
                LobbyStart start = Client(Settings(1));
                start.Press(0);
                Sync.HostWorld bad = new Sync.HostWorld { Kind = Sync.Kind.Unsupported, Reason = "no", Final = true };
                Check(start.Reply(start.PendingId, Ids(bad), Wire(bad), 1) == LobbyStart.Outcome.Unstartable, "unsupported");
                Check(Sync.Current.Kind == Sync.Kind.Unsupported && start.Press(2), "the reason is held and a new check is possible");

                // A contract this install cannot adopt fails the shared pre-check at import.
                Sync.HostWorld contract = Sync.FromContract(SizeMultiplierTests.CreateContract(P2Profile.CreateNewGeneration(), false, true)).WithFinal(true);
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = null;
                Check(start.Reply(start.PendingId, Ids(contract), Wire(contract), 3) == LobbyStart.Outcome.Unstartable &&
                    Sync.Current.Kind == Sync.Kind.Unsupported, "pre-check failure");
            }
            finally
            {
                TitanWorlds.Plugin.TitanWorldsPlugin.Identity = previous;
                Sync.Clear();
            }
        }

        private static void StartHold()
        {
            try
            {
                Sync.HostWorld host = Settings(1);
                LobbyStart start = Client(host);
                start.Press(0);
                start.Reply(start.PendingId, Ids(host), Wire(host), 1);
                Check(start.Current == LobbyStart.Phase.Starting && !start.Press(2) && !start.Press(1 + LobbyStart.StartHold - 0.1), "held");
                Check(start.Press(1 + LobbyStart.StartHold), "free after the hold");
                start.Reply(start.PendingId, Ids(host), Wire(host), 7);
                start.Reset();
                Check(start.Current == LobbyStart.Phase.Idle && start.Press(7.1), "the selector closed");
            }
            finally { Sync.Clear(); }
        }

        private static void UnaskedReply()
        {
            try
            {
                Sync.HostWorld host = Settings(2);
                LobbyStart start = Client(Settings(1));
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), 0) == LobbyStart.Outcome.Ignored, "idle");
                Check(Sync.Identity(Sync.Current) == Sync.Identity(Settings(1)), "nothing imported");
                start.Press(0);
                start.Reset();
                Check(start.Reply(start.PendingId, Ids(host), Wire(host), 1) == LobbyStart.Outcome.Ignored, "after the session ended");
            }
            finally { Sync.Clear(); }
        }

        private static void LateReply()
        {
            try
            {
                Sync.HostWorld held = Settings(1);
                LobbyStart start = Client(held);
                Check(start.Press(0), "check A");
                int a = start.PendingId;
                Check(start.Press(LobbyStart.CheckTimeout), "check B after the timeout");
                int b = start.PendingId;
                Check(a != b, "a new id");
                Sync.HostWorld other = Settings(2);
                Check(start.Reply(a, Ids(other), Wire(other), LobbyStart.CheckTimeout + 1) == LobbyStart.Outcome.Ignored, "A's late reply");
                Check(Sync.Identity(Sync.Current) == Sync.Identity(held) && start.Current == LobbyStart.Phase.Checking, "nothing imported, still checking");
                Sync.HostWorld host = Settings(1);
                Check(start.Reply(b, Ids(host), Wire(host), LobbyStart.CheckTimeout + 2) == LobbyStart.Outcome.Start, "B's reply starts");

                // The id survives a reset and the next session's check.
                Check(start.Press(100), "a check");
                int last = start.PendingId;
                start.Reset();
                Check(start.Reply(last, Ids(host), Wire(host), 101) == LobbyStart.Outcome.Ignored, "reply after the selector closed");
                Check(new LobbyStart().Press(0), "another session");
                Check(start.Press(102) && start.PendingId != last, "ids never repeat");
            }
            finally { Sync.Clear(); }
        }

        private static void PendingLeaveTest()
        {
            object a = new object(), b = new object();
            var leave = new PendingLeave();
            Check(!leave.Take(a), "nothing pending");
            leave.Note(a);
            Check(leave.Take(a) && !leave.Take(a), "once");
            leave.Note(a);
            leave.Clear();
            Check(!leave.Take(a), "the session ended");
            leave.Note(a);
            Check(!leave.Take(b) && !leave.Take(a), "another session is current");
            leave.Note(a);
            Check(!leave.Take(null), "no session");
        }

        private static void Oversized()
        {
            try
            {
                const string tooLarge = "too large to synchronize";
                Sync.HostWorld big = Settings(2);
                int limit = Wire(Settings(2)).Length - 8;
                LobbyStart start = Client(Settings(1));
                start.Press(0);
                byte[] wire = Wire(big, limit);
                Check(Sync.Parse(wire).Final, "the flag survives");
                Check(start.Reply(start.PendingId, Ids(big), wire, 1) == LobbyStart.Outcome.Unstartable, "final");
                Check(Sync.Current.Kind == Sync.Kind.Unsupported && Sync.Current.Reason.Contains(tooLarge), "the size reason is held");

                start = Client(Settings(1));
                start.Press(0);
                Sync.HostWorld notFinal = Settings(2, final: false);
                Check(start.Reply(start.PendingId, Ids(notFinal), Wire(notFinal, limit), 1) == LobbyStart.Outcome.NotFinal, "not final");
            }
            finally { Sync.Clear(); }
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
