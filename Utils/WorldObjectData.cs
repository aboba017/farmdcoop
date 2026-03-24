using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace FarmCOOP.Utils
{
    [Serializable]
    public class WorldObjectData
    {
        public string ObjectName { get; set; }
        public string ObjectPath { get; set; }
        public float PosX { get; set; }
        public float PosY { get; set; }
        public float PosZ { get; set; }
        public float RotX { get; set; }
        public float RotY { get; set; }
        public float RotZ { get; set; }
        public float RotW { get; set; }
        public float ScaleX { get; set; }
        public float ScaleY { get; set; }
        public float ScaleZ { get; set; }
        public bool IsActive { get; set; }

        public WorldObjectData() { }

        public WorldObjectData(GameObject obj)
        {
            ObjectName = obj.name;
            ObjectPath = GetGameObjectPath(obj);
            Vector3 pos = obj.transform.position;
            PosX = pos.x;
            PosY = pos.y;
            PosZ = pos.z;
            Quaternion rot = obj.transform.rotation;
            RotX = rot.x;
            RotY = rot.y;
            RotZ = rot.z;
            RotW = rot.w;
            Vector3 scale = obj.transform.localScale;
            ScaleX = scale.x;
            ScaleY = scale.y;
            ScaleZ = scale.z;
            IsActive = obj.activeSelf;
        }

        public byte[] Serialize()
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(ObjectName ?? "");
                w.Write(ObjectPath ?? "");
                w.Write(PosX); w.Write(PosY); w.Write(PosZ);
                w.Write(RotX); w.Write(RotY); w.Write(RotZ); w.Write(RotW);
                w.Write(ScaleX); w.Write(ScaleY); w.Write(ScaleZ);
                w.Write(IsActive);
                return ms.ToArray();
            }
        }

        public static WorldObjectData Deserialize(byte[] data, int offset, out int bytesRead)
        {
            using (MemoryStream ms = new MemoryStream(data, offset, data.Length - offset))
            using (BinaryReader r = new BinaryReader(ms))
            {
                WorldObjectData obj = new WorldObjectData();
                obj.ObjectName = r.ReadString();
                obj.ObjectPath = r.ReadString();
                obj.PosX = r.ReadSingle(); obj.PosY = r.ReadSingle(); obj.PosZ = r.ReadSingle();
                obj.RotX = r.ReadSingle(); obj.RotY = r.ReadSingle();
                obj.RotZ = r.ReadSingle(); obj.RotW = r.ReadSingle();
                obj.ScaleX = r.ReadSingle(); obj.ScaleY = r.ReadSingle(); obj.ScaleZ = r.ReadSingle();
                obj.IsActive = r.ReadBoolean();
                bytesRead = (int)ms.Position;
                return obj;
            }
        }

        public static WorldObjectData Deserialize(byte[] data)
        {
            int bytesRead;
            return Deserialize(data, 0, out bytesRead);
        }

        public static byte[] SerializeBatch(List<WorldObjectData> objects)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(objects.Count);
                foreach (WorldObjectData obj in objects)
                {
                    byte[] objData = obj.Serialize();
                    w.Write(objData.Length);
                    w.Write(objData);
                }
                return ms.ToArray();
            }
        }

        public static List<WorldObjectData> DeserializeBatch(byte[] data)
        {
            List<WorldObjectData> result = new List<WorldObjectData>();
            using (MemoryStream ms = new MemoryStream(data))
            using (BinaryReader r = new BinaryReader(ms))
            {
                int count = r.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    int len = r.ReadInt32();
                    byte[] objData = r.ReadBytes(len);
                    result.Add(Deserialize(objData));
                }
            }
            return result;
        }

        public static string GetGameObjectPath(GameObject obj)
        {
            string path = obj.name;
            Transform parent = obj.transform.parent;
            while (parent != null)
            {
                path = parent.name + "/" + path;
                parent = parent.parent;
            }
            return path;
        }

        public void ApplyTo(GameObject obj)
        {
            if (obj == null) return;
            obj.transform.position = new Vector3(PosX, PosY, PosZ);
            obj.transform.rotation = new Quaternion(RotX, RotY, RotZ, RotW);
            obj.transform.localScale = new Vector3(ScaleX, ScaleY, ScaleZ);
            obj.SetActive(IsActive);
        }
    }
}