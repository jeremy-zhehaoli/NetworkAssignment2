// =================================================================================================
//  Lab 9 - Latency and jitter: CLIENT-SIDE PREDICTION AND SERVER RECONCILIATION
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  THE EXERCISE
//    Your own player, on your own screen (slides 6 to 14). Every client tick, Predict applies the
//    input at once and keeps it in m_pending. When the server's copy of your player arrives, it
//    says where the server has you and which input it applied last. Reconcile starts from there
//    and applies again the inputs the server has not seen yet.
//    The theory's example (slides 11 and 12): x 10, two inputs right, you are at x 12. The server
//    says "x 11, last input 0". Without the replay you go back to 11. With it you stay at 12.
//    Given: Predict (slide 9).
//
//  HOW TO RUN IT
//    Open the scene S_LatencyTest and press Play. Each check says PASS, FAIL or SKIPPED.
//
//  WHAT YOU HAVE TO DO
//    TODO 1 and 2 below. Delete the Lab9Todo.NotDone(...) line and write yours.
//    Then TODO 3 in Interpolation.cs and TODO 4 in LagCompensation.cs.
//    Stuck? Disable the GameObject "LatencyTest", enable "LatencyTestSolution", and compare.
//    Its code is in PredictedPlayerSolution.cs.
//
//  THEN, IN YOUR GAME (slide 14)
//    One PredictedPlayer for your own player. Every client tick, Predict with your keys, and write
//    the input into the Lab 8 input channel. The server applies every input with the same Move and
//    replicates lastInput with the player. When your own player's state arrives, Reconcile.
//
// =================================================================================================

using System.Collections.Generic;
using UnityEngine;

namespace Lab9
{
    public class PredictedPlayer
    {
        public Vector3 position;                                    // your player's transform
        int m_nextInput;
        readonly List<PlayerInput> m_pending = new List<PlayerInput>();   // sent, not applied by the server yet

        // For your debug overlay and the test scene.
        public int Pending { get { return m_pending.Count; } }


        public PlayerInput Predict(float x, float z)                // every client tick
        {
            PlayerInput input = new PlayerInput { number = m_nextInput++, x = x, z = z };
            m_pending.Add(input);
            position = Movement.Move(position, input);
            return input;                                           // the caller sends it on the input channel
        }


        public void Reconcile(Vector3 serverPosition, int lastInput)
        {

            m_pending.RemoveAll(i => i.number <= lastInput);
            position = serverPosition;

            foreach (PlayerInput input in m_pending)
                position = Movement.Move(position, input);
        }
    }
}
