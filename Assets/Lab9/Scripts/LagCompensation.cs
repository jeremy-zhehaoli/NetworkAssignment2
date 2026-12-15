// =================================================================================================
//  Lab 9 - Latency and jitter: LAG COMPENSATION
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  THE EXERCISE
//    Your shots (slides 27 to 31). You aim at the other players where you draw them, about 180 ms
//    in the past. The shot carries the tick you were drawing (ShownTick). The server keeps every
//    player's states of the last second in an Interpolation, puts the target back where it was at
//    that tick, and checks the ray there.
//    Given: Shot (end of this file) and DistanceToRay (slide 29).
//
//  WHAT YOU HAVE TO DO
//    TODO 4 below, after TODO 3 in Interpolation.cs.
//    Stuck? Its code is in LagCompensationSolution.cs.
//
//  THEN, IN YOUR GAME (slide 31)
//    Server, every tick: c.player.history.Add(tick, c.player.position) for every player.
//    A Shot arrives on the events channel: Hits for every other player. Check that the shot's
//    origin is close to the shooter, or a cheater fires from anywhere.
//
// =================================================================================================

using UnityEngine;

namespace Lab9
{
    public static class LagCompensation
    {

        public static float DistanceToRay(Vector3 point, Vector3 origin, Vector3 direction)
        {
            float along = Vector3.Dot(point - origin, direction);
            if (along < 0f) return float.MaxValue;                  // behind the shooter
            return Vector3.Distance(point, origin + direction * along);
        }

        public static bool Hits(Shot shot, Interpolation target, float radius)
        {
            Vector3 then = target.At(shot.tick);
            return DistanceToRay(then, shot.origin, shot.direction) < radius;
        }
    }

    public struct Shot
    {
        public float tick;                  // ShownTick when you fired
        public Vector3 origin, direction;   // direction of length 1
    }
}
