// =================================================================================================
//  Lab 9 - Latency and jitter: ENTITY INTERPOLATION
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  THE EXERCISE
//    The other players (slides 16 to 24). Do not draw the newest state, draw a moment between the
//    two states around it, 2 ticks behind the newest (slide 18). Each state is kept with the server
//    tick it was made at. At(40.25) is a quarter of the way from tick 40 to tick 41: with x 3 at
//    tick 40 and x 4 at tick 41, x 3.25 (slide 19).
//    The server keeps the same buffer for every player, for lag compensation (slide 31).
//    Given: Add (slide 20) and RenderClock (slide 23, at the end of this file).
//
//  WHAT YOU HAVE TO DO
//    TODO 3 below, after TODO 1 and 2 in PredictedPlayer.cs.
//    Stuck? Its code is in InterpolationSolution.cs.
//
//  THEN, IN YOUR GAME (slide 24)
//    One Interpolation per object that is not yours. In Read, Add the state with the packet's tick
//    instead of moving the transform. Every frame: clock.Update(Time.deltaTime), then
//    transform.position = interpolation.At(clock.ShownTick). Your replication packet's sequence
//    number becomes the server's tick, the same for every client.
//
// =================================================================================================

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lab9
{
    public class Interpolation
    {
        readonly List<(int tick, Vector3 position)> m_states = new List<(int, Vector3)>();   // oldest first

        // For the test scene.
        public int Count { get { return m_states.Count; } }

        // ---------------------------------------------------------------- given, slide 20 ---

        public void Add(int tick, Vector3 position)
        {
            m_states.Add((tick, position));
            if (m_states.Count > 20) m_states.RemoveAt(0);          // keep 1 s
        }

        // ----------------------------------------------------------------------------- TODO 3 ---
        //  Goal: where was this object at `tick` (slide 21)?
        //    Older than the oldest state kept: the oldest.
        //    Otherwise find the first state at or after `tick`, b, and the one before it, a, and
        //    Vector3.Lerp from a to b by (tick - a's tick) / (b's tick - a's tick).
        //    Newer than every state: the newest. Hold it, do not guess.
        //  Test scene when it works:  (c) tick 40 x 3, tick 41 x 4, At(40.25) = 3.25
        public Vector3 At(float tick)
        {
            if (tick <= m_states[0].tick) return m_states[0].position;
            for (int i = 1; i < m_states.Count; i++)
            {
                if (m_states[i].tick < tick) continue;
                var (aTick, a) = m_states[i - 1];
                var (bTick, b) = m_states[i];
                return Vector3.Lerp(a, b, (tick - aTick) / (bTick - aTick));
            }
            return m_states[m_states.Count - 1].position;           
        }
    }

    // ===================================================================== shared by the handout ===

    // Given, slide 23. The client's clock, in server ticks, 2 ticks behind the newest state.
    public class RenderClock
    {
        public float renderTick;
        public int newestTick;

        public void Update(float deltaTime)                         // every frame
        {
            renderTick += deltaTime / Movement.tick;
        }

        // The tick to draw, and to send with a shot. Past the newest state, the newest.
        public float ShownTick { get { return Math.Min(renderTick, newestTick); } }

        public void OnPacket(int tick)                              // a newer replication packet
        {
            newestTick = tick;
            float target = tick - 2f;                               // 2 ticks, 100 ms behind
            if (Math.Abs(renderTick - target) > 2f) renderTick = target;
        }
    }
}
