// =================================================================================================
//  Lab 9 - Latency and jitter: ONE INPUT, ONE MOVE
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  Given. Nothing to modify. The input the client sends every tick (slide 7) and the one function
//  that moves a player, used by the client and by the server (slide 8).
//
//  THEN, IN YOUR GAME
//    Put your movement in one function like Move: a position and an input in, a position out,
//    a fixed step of one tick, no Time.deltaTime, no physics. Client and server both call it.
//
// =================================================================================================

using System;
using System.IO;
using UnityEngine;

namespace Lab9
{
    public struct PlayerInput
    {
        public int number;          // 0, 1, 2... one per client tick
        public float x, z;          // the move axes, -1 to 1

        public void Write(BinaryWriter w) { w.Write(number); w.Write(x); w.Write(z); }

        public static PlayerInput Read(BinaryReader r)
        {
            return new PlayerInput { number = r.ReadInt32(), x = r.ReadSingle(), z = r.ReadSingle() };
        }
    }

    public static class Movement
    {
        public const float speed = 20f;     // units per second
        public const float tick = 0.05f;    // 20 ticks per second

        public static Vector3 Move(Vector3 position, PlayerInput input)
        {
            return position + new Vector3(input.x, 0f, input.z) * (speed * tick);
        }
    }

    // The message types of this handout. In your game, add Shot to yours.
    public enum MsgType : byte { Replication = 4, Events = 5, Input = 6 }

    // Thrown by a TODO you have not done yet. The test scene catches it and reports SKIPPED.
    // Not called Todo or Lab8Todo, so it does not clash with the other handouts.
    public class Lab9TodoException : Exception
    {
        public readonly int number;
        public Lab9TodoException(int number, string detail) : base(detail) { this.number = number; }
    }

    public static class Lab9Todo
    {
        public static void NotDone(int number, string detail) { throw new Lab9TodoException(number, detail); }
    }
}
