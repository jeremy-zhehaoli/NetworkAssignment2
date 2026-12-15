// =================================================================================================
//  Lab 8 - Reliability over UDP: NETWORK SIMULATOR
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  Given. Nothing to modify. The finished Lab 6 NetSim (latency, jitter, loss), in memory instead
//  of a socket, so the test scene needs no network. Packets are handed to the receiver's function
//  when their time comes.
//  The clock and the random numbers are replaceable, so the test scene replays exact situations.
//
//  THEN, IN YOUR GAME
//    Keep your own Lab 6 NetSim, between SendPacket and the socket (slide 20).
//
// =================================================================================================

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lab8
{
    public class Lab8NetSim
    {
        public float latency = 0.1f, jitter = 0.03f, dropChance = 0f;   // seconds, seconds, 0 to 1
        public Func<float> clock = () => Time.time;
        public System.Random rng = new System.Random();

        public int sent, dropped, reordered;                         // reordered: left after a newer packet to the same place

        readonly List<(float at, byte[] data, Action<byte[]> to)> m_queue = new List<(float, byte[], Action<byte[]>)>();
        readonly Dictionary<Action<byte[]>, float> m_lastScheduled = new Dictionary<Action<byte[]>, float>();

        public int Pending { get { return m_queue.Count; } }

        public void Send(byte[] data, Action<byte[]> to)
        {
            sent++;
            if (rng.NextDouble() < dropChance) { dropped++; return; }              // lost
            float at = clock() + latency + (float)(rng.NextDouble() * 2 - 1) * jitter;   // jitter may reorder
            m_lastScheduled.TryGetValue(to, out float last);
            if (at < last) reordered++;
            m_lastScheduled[to] = Math.Max(last, at);
            m_queue.Add((at, data, to));
        }

        public void Update()                                         // every frame
        {
            for (int i = 0; i < m_queue.Count;)                      // forward, Lab 6 slide 21
            {
                if (m_queue[i].at <= clock())
                {
                    var p = m_queue[i];
                    m_queue.RemoveAt(i);
                    p.to(p.data);
                }
                else i++;
            }
        }
    }
}
