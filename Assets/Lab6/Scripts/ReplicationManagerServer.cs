using UnityEngine;
using System.Collections.Generic;
using System.IO;

public class ReplicationManagerServer
{
    public enum ReplicationAction : byte { Create = 1, Update = 2, Destroy = 3 }
    readonly Dictionary<int, ReplicationAction> m_pending = new Dictionary<int, ReplicationAction>();
    readonly Dictionary<int, ReplicationAction> m_reliablePending = new Dictionary<int, ReplicationAction>();
    readonly LinkingContext m_linking;

    int m_sequence;
    public ReplicationManagerServer(LinkingContext linking)
    {
        m_linking = linking;
    }
    public void MarkCreate(int id) 
    {
        m_reliablePending[id] = ReplicationAction.Create;
    }
    public void MarkDestroy(int id) 
    {
        m_pending.Remove(id);
        m_reliablePending[id] = ReplicationAction.Destroy;
    }
    public void MarkUpdate(int id)
    {
        if (!m_pending.ContainsKey(id)) 
            m_pending[id] = ReplicationAction.Update;
    }

    byte[] SerializeReliableAction(int id, ReplicationAction action)
    {
        GameObject go = m_linking.Find(id);

        if (action == ReplicationAction.Create && go == null)
        {
            return null;
        }

        using (MemoryStream stream = new MemoryStream())
        using (BinaryWriter writer = new BinaryWriter(stream))
        {
            writer.Write((byte)MsgType.ReliableReplication);

            writer.Write(id);

            writer.Write((byte)action);

            if (action == ReplicationAction.Create)
            {
                NetObject obj = go.GetComponent<NetObject>();

                writer.Write(obj.prefabType);

                obj.Write(writer);
            }

            return stream.ToArray();
        }
    }

    public List<byte[]> WriteReliableMessages()
    {
        List<byte[]> messages = new List<byte[]>();

        foreach (var entry in m_reliablePending)
        {
            byte[] message = SerializeReliableAction(entry.Key, entry.Value);

            if (message != null)
            {
                messages.Add(message);
            }
        }

        m_reliablePending.Clear();

        return messages;
    }

    public List<byte[]> WriteFullSnapshot()
    {
        List<byte[]> messages = new List<byte[]>();

        foreach (var entry in m_linking.Objects)
        {
            if (entry.Value == null)
                continue;

            byte[] message = SerializeReliableAction(entry.Key, ReplicationAction.Create);

            if (message != null)
            {
                messages.Add(message);
            }
        }

        return messages;
    }

    public byte[] WritePacket() 
    {
        MemoryStream stream = new MemoryStream();
        BinaryWriter writer = new BinaryWriter(stream);
        writer.Write((byte)MsgType.Replication); 
        writer.Write(m_sequence++);
        writer.Write(m_pending.Count);
        foreach (KeyValuePair<int, ReplicationAction> entry in m_pending)
        {
            writer.Write(entry.Key); 
            writer.Write((byte)entry.Value);
            if (entry.Value == ReplicationAction.Destroy) continue; 
            NetObject obj = m_linking.Find(entry.Key).GetComponent<NetObject>();
            writer.Write(obj.prefabType);
            using (MemoryStream stateStream = new MemoryStream())
            using (BinaryWriter stateWriter = new BinaryWriter(stateStream))
            {
                obj.Write(stateWriter);

                byte[] state = stateStream.ToArray();

                writer.Write(state.Length);

                writer.Write(state);
            }
        }
        m_pending.Clear();
        return stream.ToArray();
    }

}
