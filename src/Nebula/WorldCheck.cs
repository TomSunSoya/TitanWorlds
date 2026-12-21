using NebulaAPI.Networking;
using NebulaAPI.Packets;
using TitanWorlds.Persistence;

namespace TitanWorlds.Nebula
{
    /// <summary>Client to host, no data: which Titan Worlds worlds may a lobby client start with?</summary>
    public class WorldCheckRequest
    {
    }

    /// <summary>The host's acceptable world ids (';'-joined) and the host's world, marked final once its game is loaded.</summary>
    public class WorldCheckReply
    {
        public string Ids { get; set; } = "";
        public byte[] World { get; set; } = new byte[0];
    }

    // The host answers the sending connection directly: a lobby player is not Connected, so a broadcast would miss it.
    [RegisterPacketProcessor]
    internal sealed class WorldCheckRequestProcessor : BasePacketProcessor<WorldCheckRequest>
    {
        public override void ProcessPacket(WorldCheckRequest packet, INebulaConnection conn)
        {
            if (!IsHost) return;
            HostWorldSync.Reply(TitanWorldsNebulaPlugin.HostLoaded, out string ids, out byte[] world);
            conn.SendPacket(new WorldCheckReply { Ids = ids, World = world });
        }
    }

    [RegisterPacketProcessor]
    internal sealed class WorldCheckReplyProcessor : BasePacketProcessor<WorldCheckReply>
    {
        public override void ProcessPacket(WorldCheckReply packet, INebulaConnection conn)
        {
            if (IsClient) LobbyStartCheck.OnReply(packet.Ids, packet.World);
        }
    }
}
