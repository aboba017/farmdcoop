using System;
using System.IO;
using UnityEngine;

namespace FarmCOOP.Utils
{
    [Serializable]
    public class PlayerData
    {
        public int PlayerId { get; set; }
        public string PlayerName { get; set; }
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float RotY { get; set; }
        public int AnimationState { get; set; }
        public bool IsHost { get; set; }
        public long LastHeartbeat { get; set; }

        public PlayerData()
        {
            PlayerName = "Player";
            LastHeartbeat = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        public PlayerData(int id, string name, bool isHost = false)
        {
            PlayerId = id;
            PlayerName = name;
            IsHost = isHost;
            LastHeartbeat = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        public Vector3 GetPosition()
        {
            return new Vector3(PosX, PosY, PosZ);
        }

        public void SetPosition(Vector3 pos)
        {
            PosX = pos.x;
            PosY = pos.y;
            PosZ = pos.z;
        }

        public byte[] Serialize()
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(ms))
            {
                writer.Write(PlayerId);
                writer.Write(PlayerName ?? "Player");
                writer.Write(PosX);
                writer.Write(PosY);
                writer.Write(PosZ);
                writer.Write(RotY);
                writer.Write(AnimationState);
                writer.Write(IsHost);
                writer.Write(LastHeartbeat);
                return ms.ToArray();
            }
        }

        public static PlayerData Deserialize(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data))
            using (BinaryReader reader = new BinaryReader(ms))
            {
                PlayerData pd = new PlayerData();
                pd.PlayerId = reader.ReadInt32();
                pd.PlayerName = reader.ReadString();
                pd.PosX = reader.ReadSingle();
                pd.PosY = reader.ReadSingle();
                pd.PosZ = reader.ReadSingle();
                pd.RotY = reader.ReadSingle();
                pd.AnimationState = reader.ReadInt32();
                pd.IsHost = reader.ReadBoolean();
                pd.LastHeartbeat = reader.ReadInt64();
                return pd;
            }
        }

        public static byte[] SerializeMultiple(PlayerData[] players)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(ms))
            {
                writer.Write(players.Length);
                foreach (PlayerData p in players)
                {
                    byte[] pData = p.Serialize();
                    writer.Write(pData.Length);
                    writer.Write(pData);
                }
                return ms.ToArray();
            }
        }

        public static PlayerData[] DeserializeMultiple(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream(data))
            using (BinaryReader reader = new BinaryReader(ms))
            {
                int count = reader.ReadInt32();
                PlayerData[] players = new PlayerData[count];
                for (int i = 0; i < count; i++)
                {
                    int len = reader.ReadInt32();
                    byte[] pData = reader.ReadBytes(len);
                    players[i] = Deserialize(pData);
                }
                return players;
            }
        }
    }
}