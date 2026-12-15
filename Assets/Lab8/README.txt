LAB 8 - RELIABILITY OVER UDP
XJO - Xarxes per a Jocs Online

WHAT IS IN THIS HANDOUT
  Scenes/S_ReliabilityTest                         a test scene. No game, no lobby, works on its own
  Scripts/DeliveryNotificationManager.cs           the header, acks, success and failure (slides 8 to 17). TODO 1 to 4
  Scripts/ReliableChannel.cs                       events and inputs, every one, once, in order (slides 24 to 27). TODO 5 and 6
  Scripts/Lab8NetSim.cs                            the finished Lab 6 simulator, in memory. Nothing to do
  Scripts/ReliabilityChecks.cs                     the checks and the live view's two machines. Nothing to do
  Scripts/ReliabilityTest.cs                       runs the checks, then draws the live view. Nothing to do
  Scripts/DeliveryNotificationManagerSolution.cs   the finished manager
  Scripts/ReliableChannelSolution.cs               the finished channel
  Everything is in the namespace Lab8, so it does not clash with your own classes.

IN CLASS, PART 1 (slide 33)
  Open S_ReliabilityTest and press Play. Every check says PASS, FAIL or SKIPPED.
  Do TODO 1 to 4 in DeliveryNotificationManager.cs, then TODO 5 and 6 in ReliableChannel.cs,
  until all 13 checks say PASS.
  Stuck? Disable the GameObject ReliabilityTest, enable ReliabilityTestSolution,
  press Play and compare. The code is in the two *Solution.cs files.
  When all checks pass, the live view starts. The server on the left sends events, the client on
  the right sends one input per tick, a simulated network in between. Turn loss to 30 % and
  jitter up. Copies and out of order must stay at 0, and every event still arrives.

IN CLASS, PART 2 (slide 34)
  Put the header in your network layer (slides 19 to 21), one manager per connection, and call
  ProcessTimedOutPackets every frame. Both sides send at least one packet every tick (slide 22).
  Move your events to a ReliableChannel, then your inputs.
  Replace Lab 7's 1 s repeat with HandleDeliveryFailure in your replication manager (slide 29).
  Before you leave: simulator at 20 %, no ghost, every shot heard.

NO DELIVERABLE TODAY
  This prepares Deliverable 5 (latency and jitter, final demo, 20 %), presented in Lab 9.
