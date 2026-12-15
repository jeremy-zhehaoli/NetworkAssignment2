using Lab9;
using System;
using System.Collections.Generic;
using System.IO;
using Unity.VisualScripting;
using UnityEngine;

public class ReplicationManagerClient
{
    readonly LinkingContext m_linking;
    readonly GameObject[] m_prefabs; //SAME ORDER!!!
    int m_lastSequence = -1;
    readonly HashSet<int> m_destroyedObjects = new HashSet<int>();

    public Action<NetObject> OnCreated;

    public readonly RenderClock clock = new RenderClock();
    public int packetTick;

    public ReplicationManagerClient(LinkingContext linking, GameObject[] prefabs)
    {
        m_linking = linking;
        m_prefabs = prefabs;
    }

    public void ReadReliableMessage(byte[] data)
    {
        if (data == null || data.Length < 6)
            return;

        using (MemoryStream stream = new MemoryStream(data))
        using (BinaryReader reader = new BinaryReader(stream))
        {
            MsgType type = (MsgType)reader.ReadByte();

            if (type != MsgType.ReliableReplication)
                return;

            int id = reader.ReadInt32();

            ReplicationAction action = (ReplicationAction)reader.ReadByte();

            GameObject go = m_linking.Find(id);

            if (action == ReplicationAction.Destroy)
            {
                m_destroyedObjects.Add(id);

                if (go != null)
                {
                    UnityEngine.Object.Destroy(go);
                    m_linking.Unregister(id);
                }

                return;
            }

            if (action != ReplicationAction.Create)
                return;

            if (m_destroyedObjects.Contains(id))
                return;

            byte prefabType = reader.ReadByte();

            if (prefabType >= m_prefabs.Length || m_prefabs[prefabType] == null)
            {
                return;
            }

            if (go != null)
                return;

            go = UnityEngine.Object.Instantiate(m_prefabs[prefabType]);

            NetObject netObject = go.GetComponent<NetObject>();

            netObject.id = id;
            netObject.prefabType = prefabType;

            m_linking.Register(go, id);

            OnCreated?.Invoke(netObject);

            netObject.readTick = packetTick;
            netObject.Read(reader);
        }
    }

    public void ReadPacket(BinaryReader reader)
    {
        int sequence = reader.ReadInt32();
        if (sequence <= m_lastSequence) return; // older than what we have
        m_lastSequence = sequence;

        packetTick = sequence;
        clock.OnPacket(sequence);

        int count = reader.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            int id = reader.ReadInt32();
            ReplicationAction action = (ReplicationAction)reader.ReadByte();
            GameObject go = m_linking.Find(id);
            if (action == ReplicationAction.Destroy)
            {
                m_destroyedObjects.Add(id);

                if (go != null)
                { 
                    UnityEngine.Object.Destroy(go);
                    m_linking.Unregister(id); 
                }
                continue; // unknown ID, already gone
            }
            byte type = reader.ReadByte();
            int stateLength = reader.ReadInt32();


            if (stateLength < 0 || stateLength > reader.BaseStream.Length - reader.BaseStream.Position)
            {
                return;
            }

            byte[] state = reader.ReadBytes(stateLength);

            if (m_destroyedObjects.Contains(id))
                continue;

            if (go == null)
                continue;
            using (MemoryStream stateStream = new MemoryStream(state))

            using (BinaryReader stateReader = new BinaryReader(stateStream))
            {
                NetObject netObj = go.GetComponent<NetObject>();
                netObj.readTick = sequence;
                netObj.Read(stateReader);
            }
        }
    }
}
