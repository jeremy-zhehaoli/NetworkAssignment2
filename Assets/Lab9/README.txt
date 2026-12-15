LAB 9 - LATENCY AND JITTER
XJO - Xarxes per a Jocs Online

WHAT IS IN THIS HANDOUT
  Scenes/S_LatencyTest                     a test scene. No game, no lobby, works on its own
  Scripts/PredictedPlayer.cs               your own player, prediction and reconciliation (slides 9 to 13). TODO 1 and 2
  Scripts/Interpolation.cs                 the other players, interpolation and the render clock (slides 20 to 23). TODO 3
  Scripts/LagCompensation.cs               your shots, rewound on the server (slides 29 and 30). TODO 4
  Scripts/PlayerInput.cs                   the input and the one Move both sides use (slides 7 and 8). Nothing to do
  Scripts/Lab9Network.cs                   the finished Lab 8 header, acks, reliable channel and simulator. Nothing to do
  Scripts/LatencyChecks.cs                 the checks and the live view's world. Nothing to do
  Scripts/LatencyTest.cs                   runs the checks, then draws the live view. Nothing to do
  Scripts/*Solution.cs                     the finished code of the three files with TODOs
  Everything is in the namespace Lab9, so it does not clash with your own classes or with Lab 8.

IN CLASS, PART 1 (slide 34)
  Open S_LatencyTest and press Play. Every check says PASS, FAIL or SKIPPED.
  Do TODO 1 and 2 in PredictedPlayer.cs, TODO 3 in Interpolation.cs, TODO 4 in LagCompensation.cs,
  until all 13 checks say PASS.
  Stuck? Disable the GameObject LatencyTest, enable LatencyTestSolution, press Play and compare.
  When all checks pass, the live view starts. Your screen on the left, the server on the right,
  a simulated network in between. Move A with the arrows or WASD, fire at B with Space.
  Turn each switch off and on: prediction, reconciliation, interpolation, lag compensation.
  With all on, at 100 ms and 20 % loss, A reacts at once, B glides, and your shots hit.

IN CLASS, PART 2 (slide 35)
  Put Move in one place, used by client and server (slide 8).
  Number your inputs, keep them pending, reconcile your own player (slides 9 to 14).
  Interpolate every other object (slides 20 to 24).
  If your game shoots, rewind on the server (slides 28 to 31).
  Before you leave: simulator at 100 ms, your player reacts at once, the others glide.

DELIVERABLE 5
  Latency and jitter, 20 %, all on the code you hand in. The final demo is not graded. Requirements and grading on slides 37 to 40.
