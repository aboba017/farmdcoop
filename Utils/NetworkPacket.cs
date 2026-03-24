using System;
using System.IO;
using System.Text;

namespace FarmCOOP.Utils
{
    public enum PacketType : byte
    {
        ConnectionRequest = 1,
        ConnectionAccepted = 2,
        ConnectionDenied = 3,
        Disconnect = 4,
        Kick = 5,
        Heartbeat = 6,
        HeartbeatResponse = 7,
        PlayerJoined = 10,
        PlayerLeft = 11,
        PlayerList = 12,
        PlayerPosition = 13,
        PlayerAnimation = 14,
        PlayerAction = 15,
        WorldState = 20,
        ChatMessage = 21,
        WorldObjectSync = 22,
        WorldObjectBatch = 23,
        WorldSyncRequest = 24,
        WorldSyncComplete = 25,
    }

    public class NetworkPacket
    {
        public PacketType Type { get; set; }
        public int SenderId { get; set; }
        public byte[] Data { get; set; }
        public long Timestamp { get; set; }

        private static readonly byte[] MAGIC = Encoding.ASCII.GetBytes("FCOP");

        public NetworkPacket()
        {
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Data = Array.Empty<byte>();
        }

        public NetworkPacket(PacketType type, int senderId, byte[] data = null)
        {
            Type = type;
            SenderId = senderId;
            Data = data ?? Array.Empty<byte>();
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        public byte[] Serialize()
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(ms))
            {
                writer.Write(MAGIC);
                writer.Write((byte)Type);
                writer.Write(SenderId);
                writer.Write(Timestamp);
                writer.Write(Data.Length);
                if (Data.Length > 0)
                    writer.Write(Data);
                return ms.ToArray();
            }
        }

        public static NetworkPacket Deserialize(byte[] raw)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream(raw))
                using (BinaryReader reader = new BinaryReader(ms))
                {
                    byte[] magic = reader.ReadBytes(4);
                    if (magic.Length < 4 ||
                        magic[0] != MAGIC[0] || magic[1] != MAGIC[1] ||
                        magic[2] != MAGIC[2] || magic[3] != MAGIC[3])
                        return null;

                    NetworkPacket packet = new NetworkPacket();
                    packet.Type = (PacketType)reader.ReadByte();
                    packet.SenderId = reader.ReadInt32();
                    packet.Timestamp = reader.ReadInt64();
                    int dataLen = reader.ReadInt32();
                    if (dataLen > 0 && dataLen < 4 * 1024 * 1024)
                        packet.Data = reader.ReadBytes(dataLen);
                    else
                        packet.Data = Array.Empty<byte>();

                    return packet;
                }
            }
            catch
            {
                return null;
            }
        }

        public string GetDataAsString()
        {
            if (Data == null || Data.Length == 0) return string.Empty;
            return Encoding.UTF8.GetString(Data);
        }

        public static byte[] StringToData(string str)
        {
            if (string.IsNullOrEmpty(str)) return Array.Empty<byte>();
            return Encoding.UTF8.GetBytes(str);
        }
    }
}