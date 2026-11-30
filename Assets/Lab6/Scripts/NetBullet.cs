using System.IO;
using UnityEngine;

public class NetBullet : NetObject
{
    [Header("Replicated (server -> clients)")]
    public float speed = 15f;
    public Vector3 direction = Vector3.forward;
    public int ownerId;

    [HideInInspector] public SocketsUDPServer server;
    public bool IsServer { get { return server != null; } }

    public float LastStateTime { get; private set; }

    bool m_readOnce;

    void Awake() { LastStateTime = Time.time; }

    public Vector3 Velocity { get { return direction * speed; } }

    public override void Write(BinaryWriter w)
    {
        base.Write(w);
        w.Write(speed);
        w.Write(direction.x);
        w.Write(direction.y);
        w.Write(direction.z);
        w.Write(ownerId);
    }

    public override void Read(BinaryReader r)
    {
        Vector3 position = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        Vector3 euler = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        speed = r.ReadSingle();
        direction = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        ownerId = r.ReadInt32();

        LastStateTime = Time.time;

        if (!m_readOnce || (transform.position - position).sqrMagnitude > 1f)
        {
            transform.position = position;
            transform.rotation = Quaternion.Euler(euler);
        }
        m_readOnce = true;
    }
}
