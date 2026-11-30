using UnityEngine;

[RequireComponent(typeof(NetBullet))]
public class Bullet : MonoBehaviour
{
    public int damage = 25;
    public float lifetime = 3f;
    public float hitRadius = 0.1f;
    public float clientStateTimeout = 1f;

    NetBullet m_net;
    float m_spawnTime;
    bool m_done;

    void Awake()
    {
        m_net = GetComponent<NetBullet>();
        m_spawnTime = Time.time;
    }

    void Update()
    {
        if (m_done) return;

        Vector3 from = transform.position;
        Vector3 step = m_net.Velocity * Time.deltaTime;

        if (m_net.IsServer)
        {
            ServerSweep(from, step);
            if (m_done) return;

            transform.position = from + step;

            if (Time.time - m_spawnTime > lifetime)
            {
                m_done = true;
                m_net.server.OnBulletHit(m_net, null);
            }
        }
        else
        {
            transform.position = from + step;

            if (Time.time - m_net.LastStateTime > clientStateTimeout)
                Destroy(gameObject);
        }
    }

    void ServerSweep(Vector3 from, Vector3 step)
    {
        float distance = step.magnitude;
        if (distance <= 0f) return;

        RaycastHit[] hits = Physics.SphereCastAll(from, hitRadius, step / distance, distance,
                                                  ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (RaycastHit hit in hits)
        {
            NetPlayer player = hit.collider.GetComponentInParent<NetPlayer>();
            if (player != null && player.id == m_net.ownerId) continue;

            m_done = true;
            transform.position = from + step / distance * hit.distance;
            m_net.server.OnBulletHit(m_net, player);
            return;
        }
    }
}
