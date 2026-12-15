using System.IO;
using UnityEngine;

public class NetPlayer : NetObject
{
    public const int MaxHealth = 100;

    [Header("Replicated (server -> clients)")]
    public int health = MaxHealth;
    public int kills;
    public int deaths;
    public byte slot;
    public string playerName = "";
    public int respawnCount;
    public Vector3 respawnPosition;

    [Header("Server only")]
    public float fireCooldown = 0.25f;
    public float invulnerableAfterRespawn = 1.5f;
    public float respawnAckTimeout = 2f;

    float m_lastShotTime = -999f;
    float m_lastRespawnTime = -999f;
    bool m_waitingRespawnAck;

    bool m_readOnce;
    int m_lastRespawnSeen;

    //Interpolation Part
    public int lastInput = -1;
    public System.Action<Vector3, int> OnOwnState;

    public bool IsAlive { get { return health > 0; } }

    public override void Write(BinaryWriter w)
    {
        base.Write(w);
        w.Write(health);
        w.Write(kills);
        w.Write(deaths);
        w.Write(slot);
        w.Write(playerName ?? "");
        w.Write(respawnCount);
        w.Write(respawnPosition.x);
        w.Write(respawnPosition.y);
        w.Write(respawnPosition.z);
        w.Write(lastInput);
    }

    public override void Read(BinaryReader r)
    {
        base.Read(r);
        health = r.ReadInt32();
        kills = r.ReadInt32();
        deaths = r.ReadInt32();
        slot = r.ReadByte();
        playerName = r.ReadString();
        int newRespawnCount = r.ReadInt32();
        respawnPosition = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        if (!m_readOnce)
        {
            m_readOnce = true;
            m_lastRespawnSeen = newRespawnCount;
        }
        else if (newRespawnCount != m_lastRespawnSeen)
        {
            m_lastRespawnSeen = newRespawnCount;
            if (isMine) TeleportLocal(respawnPosition);
        }
        respawnCount = newRespawnCount;
        lastInput = r.ReadInt32();
        if (isMine) 
        {
            OnOwnState(pos, lastInput);
        }

    }

    void TeleportLocal(Vector3 position)
    {
        Rigidbody rb = GetComponent<Rigidbody>();
        if (rb != null)
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            rb.position = position;
        }
        transform.position = position;
    }

    void OnEnable() { ScoreboardUI.Register(this); }
    void OnDisable() { ScoreboardUI.Unregister(this); }

    public bool CanShoot()
    {
        if (!IsAlive) return false;
        if (Time.time - m_lastShotTime < fireCooldown) return false;
        m_lastShotTime = Time.time;
        return true;
    }

    public bool IsInvulnerable { get { return Time.time - m_lastRespawnTime < invulnerableAfterRespawn; } }

    public bool TakeDamage(int amount)
    {
        if (!IsAlive || IsInvulnerable) return false;
        health = Mathf.Max(0, health - amount);
        return health == 0;
    }

    public void Respawn(Vector3 position)
    {
        deaths++;
        health = MaxHealth;
        respawnCount++;
        respawnPosition = position;
        m_lastRespawnTime = Time.time;
        m_waitingRespawnAck = true;
        transform.position = position;
    }

    public bool AcceptClientPosition(Vector3 position)
    {
        if (!m_waitingRespawnAck) return true;
        if ((position - respawnPosition).sqrMagnitude < 1.5f * 1.5f ||
            Time.time - m_lastRespawnTime > respawnAckTimeout)
        {
            m_waitingRespawnAck = false;
            return true;
        }
        return false;
    }
}
