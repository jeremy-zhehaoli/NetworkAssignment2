// =================================================================================================
//  Lab 9 - Latency and jitter: THE CHECKS AND THE WORLD
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  Given. Nothing to modify. LatencyWorld is a server and a client through the simulator, with the
//  Lab 8 header, acks and reliable channels (Lab9Network.cs) underneath: your player A, predicted,
//  and a bot B walking along x, drawn by interpolation, and your shots at B, rewound on the server.
//  The checks run it on a virtual clock, so every run is the same. The live view runs it in real
//  time. Each check is PASS, FAIL or SKIPPED, a check is SKIPPED while a TODO it needs is not done.
//  Plain C#, no Unity calls but Vector3.
//
// =================================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Lab9
{
    // ------------------------------------------------------------------ the code under test

    // Swappable, so the solution, or a broken version, can be checked.
    public class Predictor
    {
        public Func<Vector3> position;
        public Action<Vector3> setPosition;
        public Func<float, float, PlayerInput> predict;
        public Action<Vector3, int> reconcile;
        public Func<int> pending;
    }

    public class Interp
    {
        public object raw;
        public Action<int, Vector3> add;
        public Func<float, Vector3> at;
    }

    public class Impl
    {
        public Func<Predictor> predictor;
        public Func<Interp> interp;
        public Func<Shot, Interp, float, bool> hits;

        public static Impl Student()
        {
            return new Impl
            {
                predictor = () =>
                {
                    var p = new PredictedPlayer();
                    return new Predictor { position = () => p.position, setPosition = v => p.position = v, predict = p.Predict,
                                           reconcile = p.Reconcile, pending = () => p.Pending };
                },
                interp = () => { var i = new Interpolation(); return new Interp { raw = i, add = i.Add, at = i.At }; },
                hits = (s, i, r) => LagCompensation.Hits(s, (Interpolation)i.raw, r),
            };
        }

        public static Impl Solution()
        {
            return new Impl
            {
                predictor = () =>
                {
                    var p = new PredictedPlayerSolution();
                    return new Predictor { position = () => p.position, setPosition = v => p.position = v, predict = p.Predict,
                                           reconcile = p.Reconcile, pending = () => p.Pending };
                },
                interp = () => { var i = new InterpolationSolution(); return new Interp { raw = i, add = i.Add, at = i.At }; },
                hits = (s, i, r) => LagCompensationSolution.Hits(s, (InterpolationSolution)i.raw, r),
            };
        }
    }

    // ------------------------------------------------------------------ one machine

    public class VClock { public float t; }

    // One side of a connection: its manager and the Lab 8 network layer (Lab 8 slides 20 and 21).
    public class Peer
    {
        public readonly DeliveryNotificationManager dnm = new DeliveryNotificationManager();
        public Peer other;
        public Action<BinaryReader> onPacket = r => { };
        readonly Lab9NetSim m_sim;
        readonly Action<byte[]> m_receive;

        public Peer(Lab9NetSim sim, Func<float> clock) { m_sim = sim; dnm.clock = clock; m_receive = Receive; }

        public int SendPacket(byte[] bytes)
        {
            MemoryStream stream = new MemoryStream();
            BinaryWriter writer = new BinaryWriter(stream);
            int sequence = dnm.WriteSequenceNumber(writer);
            dnm.WritePendingAcks(writer);
            writer.Write(bytes);
            m_sim.Send(stream.ToArray(), other.m_receive);
            return sequence;
        }

        void Receive(byte[] bytes)
        {
            BinaryReader reader = new BinaryReader(new MemoryStream(bytes));
            if (!dnm.ProcessSequenceNumber(reader)) return;
            dnm.ProcessAcks(reader);
            onPacket(reader);
        }
    }

    // ------------------------------------------------------------------ the world

    // A server and one client, 20 ticks per second each. The client steers A and fires at B.
    // The switches turn each technique off, to see what it fixes.
    public class LatencyWorld
    {
        public bool predict = true, reconcile = true, interpolate = true, rewind = true;
        public float wall = float.MaxValue;                         // a rule only the server knows
        public const float Radius = 0.5f;

        public readonly Lab9NetSim sim;
        public readonly Predictor me;
        public readonly RenderClock clock = new RenderClock();

        // what the client draws
        public Vector3 shownMe, shownB, serverCopyOfMe;
        public bool hasB;
        public float shownTick, lastStepB;
        // what the server has
        public Vector3 serverA, serverB, lastRewoundB;
        public int serverTick, lastInput = -1;
        // counters
        public int corrections, shots, hits, maxPending, clientTicks;
        public float maxCorrection, firstPress = -1f, firstShown = -1f, lastShotTime = -1f;
        public bool lastShotHit;
        public Vector3 lastShotOrigin, lastShotDirection;

        readonly Impl m_impl;
        readonly Func<float> m_clock;
        readonly Peer m_client, m_server;
        readonly ReliableChannel m_inputOut = new ReliableChannel(MsgType.Input), m_shotOut = new ReliableChannel(MsgType.Events);
        readonly ReliableChannel m_inputIn = new ReliableChannel(MsgType.Input), m_shotIn = new ReliableChannel(MsgType.Events);
        readonly Queue<PlayerInput> m_queued = new Queue<PlayerInput>();
        readonly Interp m_history;
        Interp m_remoteB;
        Vector3 m_rawB;
        int m_lastTick = -1, m_dumbInput;
        float m_nextClientTick, m_nextServerTick, m_botDir = 1f;
        bool m_fire;
        readonly Vector3 m_start;

        public LatencyWorld(Impl impl, Func<float> clockFn, Vector3 start, int seed = 9)
        {
            m_impl = impl;
            m_clock = clockFn;
            m_start = start;
            sim = new Lab9NetSim { clock = clockFn, rng = new System.Random(seed) };
            m_client = new Peer(sim, clockFn);
            m_server = new Peer(sim, clockFn);
            m_client.other = m_server; m_server.other = m_client;
            me = impl.predictor();
            me.setPosition(start);
            serverA = shownMe = serverCopyOfMe = start;
            m_nextClientTick = clockFn();
            m_nextServerTick = clockFn() + 0.013f;
            m_history = impl.interp();
            m_history.add(0, serverB);

            m_client.dnm.onDeliverySuccess = p => { m_inputOut.HandleDeliverySuccess(p); m_shotOut.HandleDeliverySuccess(p); };
            m_client.dnm.onDeliveryFailure = p => { m_inputOut.HandleDeliveryFailure(p); m_shotOut.HandleDeliveryFailure(p); };
            m_server.onPacket = ServerReceive;
            m_client.onPacket = ClientReceive;
        }

        public void Fire() { m_fire = true; }

        // Every frame. x and z are the keys held, -1 to 1.
        public void Frame(float deltaTime, float x, float z)
        {
            float t = m_clock();
            sim.Update();
            m_client.dnm.ProcessTimedOutPackets();
            m_server.dnm.ProcessTimedOutPackets();
            if (t >= m_nextServerTick) { m_nextServerTick += Movement.tick; ServerTick(); }
            if (t >= m_nextClientTick) { m_nextClientTick += Movement.tick; ClientTick(t, x, z); }

            shownMe = predict ? me.position() : serverCopyOfMe;
            if (firstPress >= 0f && firstShown < 0f && Vector3.Distance(shownMe, m_start) > 1e-4f) firstShown = t;
            if (m_remoteB == null) return;
            clock.Update(deltaTime);
            Vector3 b = interpolate ? m_remoteB.at(clock.ShownTick) : m_rawB;
            lastStepB = hasB ? Vector3.Distance(b, shownB) : 0f;
            shownB = b;
            shownTick = interpolate ? clock.ShownTick : m_lastTick;
            hasB = true;
        }

        void ServerTick()
        {
            while (m_queued.Count > 0)                              // slide 10
            {
                PlayerInput input = m_queued.Dequeue();
                serverA = Movement.Move(serverA, input);
                if (serverA.x > wall) serverA.x = wall;
                lastInput = input.number;
            }
            serverB = serverB + new Vector3(m_botDir, 0f, 0f) * (Movement.speed * Movement.tick);
            if (Math.Abs(serverB.x) >= 30f) m_botDir = -m_botDir;
            serverTick++;
            m_history.add(serverTick, serverB);                     // slide 31

            MemoryStream s = new MemoryStream(); BinaryWriter w = new BinaryWriter(s);
            w.Write((byte)MsgType.Replication); w.Write(serverTick);
            w.Write(serverA.x); w.Write(serverA.y); w.Write(serverA.z); w.Write(lastInput);
            w.Write(serverB.x); w.Write(serverB.y); w.Write(serverB.z);
            m_server.SendPacket(s.ToArray());
        }

        void ClientTick(float t, float x, float z)
        {
            if (x != 0f || z != 0f) { if (firstPress < 0f) firstPress = t; }
            PlayerInput input = predict ? me.predict(x, z) : new PlayerInput { number = m_dumbInput++, x = x, z = z };
            maxPending = Math.Max(maxPending, me.pending());
            MemoryStream s = new MemoryStream(); input.Write(new BinaryWriter(s));
            m_inputOut.Send(s.ToArray());
            m_inputOut.OnSent(m_client.SendPacket(m_inputOut.WritePacket()));

            if (m_fire && hasB)                                     // aim at B where it is drawn
            {
                Vector3 origin = shownMe, d = shownB - origin;
                if (d.magnitude > 1e-3f)
                {
                    d = d * (1f / d.magnitude);
                    MemoryStream ss = new MemoryStream(); BinaryWriter w = new BinaryWriter(ss);
                    w.Write(shownTick); w.Write(origin.x); w.Write(origin.y); w.Write(origin.z);
                    w.Write(d.x); w.Write(d.y); w.Write(d.z);
                    m_shotOut.Send(ss.ToArray());
                }
            }
            m_fire = false;
            byte[] shot = m_shotOut.WritePacket();                  // every tick while a shot is unacked
            if (shot != null) m_shotOut.OnSent(m_client.SendPacket(shot));
            clientTicks++;
        }

        void ServerReceive(BinaryReader r)
        {
            MsgType type = (MsgType)r.ReadByte();
            if (type == MsgType.Input)
                m_inputIn.ReadPacket(r, d => m_queued.Enqueue(PlayerInput.Read(new BinaryReader(new MemoryStream(d)))));
            else if (type == MsgType.Events)
                m_shotIn.ReadPacket(r, d =>
                {
                    BinaryReader sr = new BinaryReader(new MemoryStream(d));
                    Shot shot = new Shot
                    {
                        tick = sr.ReadSingle(),
                        origin = new Vector3(sr.ReadSingle(), sr.ReadSingle(), sr.ReadSingle()),
                        direction = new Vector3(sr.ReadSingle(), sr.ReadSingle(), sr.ReadSingle()),
                    };
                    shots++;
                    lastRewoundB = rewind ? m_history.at(shot.tick) : serverB;
                    lastShotHit = rewind ? m_impl.hits(shot, m_history, Radius)
                                         : LagCompensation.DistanceToRay(serverB, shot.origin, shot.direction) < Radius;
                    if (lastShotHit) hits++;
                    lastShotTime = m_clock(); lastShotOrigin = shot.origin; lastShotDirection = shot.direction;
                });
        }

        void ClientReceive(BinaryReader r)
        {
            if ((MsgType)r.ReadByte() != MsgType.Replication) return;
            int tick = r.ReadInt32();
            if (tick <= m_lastTick) return;                         // Lab 7, older than what we have
            m_lastTick = tick;
            clock.OnPacket(tick);
            Vector3 a = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            int last = r.ReadInt32();
            Vector3 b = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            serverCopyOfMe = a;
            if (predict)
            {
                Vector3 before = me.position();
                if (reconcile) me.reconcile(a, last); else me.setPosition(a);
                float c = Vector3.Distance(before, me.position());
                if (c > 1e-4f) corrections++;
                maxCorrection = Math.Max(maxCorrection, c);
            }
            m_rawB = b;
            if (m_remoteB == null) { m_remoteB = m_impl.interp(); clock.renderTick = tick - 2f; }
            m_remoteB.add(tick, b);
        }
    }

    // ------------------------------------------------------------------ the checks

    public class Result
    {
        public int pass, fail, skipped;
        public readonly HashSet<int> skippedTodos = new HashSet<int>();
    }

    public static class LatencyChecks
    {
        public const int Checks = 13;

        class Played
        {
            public LatencyWorld w;
            public float maxStepInterp, behindSum;
            public int jumps, stalls, behindN;
        }

        // seconds of scripted play, then 3 s of clean network. A starts at (0, 0, -10). Random moves
        // after 1 s standing still; with a wall, always right; when shooting, A stands still and fires
        // at B every 10 client ticks after 1.5 s.
        static Played Play(Impl impl, float drop, float seconds, bool predict = true, bool shoot = false,
                        bool rewind = true, bool interpolate = true, float wall = float.MaxValue, int seed = 9)
        {
            var vc = new VClock();
            var run = new Played();
            var w = run.w = new LatencyWorld(impl, () => vc.t, new Vector3(0f, 0f, -10f), seed)
            { predict = predict, rewind = rewind, interpolate = interpolate, wall = wall };
            w.sim.dropChance = drop; w.sim.latency = 0.1f; w.sim.jitter = 0.03f;
            var inputs = new System.Random(seed + 1);
            float frame = 1f / 60f, x = 0f, z = 0f;
            int lastTick = -1;
            for (int f = 0; f * frame < seconds + 3f; f++)
            {
                float t = vc.t = f * frame;
                bool clean = t >= seconds;
                if (clean) w.sim.dropChance = 0f;
                if (w.clientTicks != lastTick)                     // choose the next tick's keys
                {
                    lastTick = w.clientTicks;
                    int k = w.clientTicks;
                    x = z = 0f;
                    if (!clean && !shoot && k >= 20 && (k / 10) % 5 != 0)
                    {
                        if (k % 10 == 0) { s_x = inputs.Next(3) - 1; s_z = inputs.Next(3) - 1; }
                        x = s_x; z = s_z;
                    }
                    if (wall < float.MaxValue) { x = clean ? 0f : 1f; z = 0f; }   // reaches the wall at x 15
                    if (shoot && !clean && k % 10 == 5 && t > 1.5f) w.Fire();
                }
                w.Frame(frame, x, z);
                if (w.hasB && t > 1.5f && !clean)
                {
                    run.maxStepInterp = Math.Max(run.maxStepInterp, w.lastStepB);
                    if (w.lastStepB > 0.5f) run.jumps++;
                    if (w.lastStepB < 1e-4f) run.stalls++;
                    run.behindSum += t / Movement.tick - w.shownTick; run.behindN++;
                }
            }
            return run;
        }
        static float s_x, s_z;

        public static Result Run(Impl impl, Action<string> log)
        {
            var r = new Result();

            void Check(string what, Func<string> body)
            {
                string got;
                try { got = body(); }
                catch (Lab9TodoException e)
                {
                    if (r.skippedTodos.Add(e.number))
                        log("  " + Tag("SKIPPED") + " [TODO " + e.number + "] not done yet. " + e.Message);
                    r.skipped++;
                    log("    " + Tag("SKIPPED") + " " + what + "   (waits for TODO " + e.number + ")");
                    return;
                }
                catch (Exception e) { got = e.GetType().Name + ". " + e.Message; }
                bool ok = got.StartsWith("ok");
                if (ok) r.pass++; else r.fail++;
                log("    " + Tag(ok ? "PASS" : "FAIL") + " " + what + "   (" + (ok ? got.Substring(2).Trim(' ', ',') : got) + ")");
            }

            log("[Prediction and reconciliation] TODO 1 and 2");

            Check("(a) the theory's example: x 10, two inputs right, the server's late answers, 10 11 12 12 12", () =>
            {
                Predictor p = impl.predictor();
                p.setPosition(new Vector3(10f, 0f, 0f));
                var seen = new List<float> { p.position().x };
                p.predict(1f, 0f); seen.Add(p.position().x);
                p.predict(1f, 0f); seen.Add(p.position().x);
                p.reconcile(new Vector3(11f, 0f, 0f), 0); seen.Add(p.position().x);
                p.reconcile(new Vector3(12f, 0f, 0f), 1); seen.Add(p.position().x);
                string s = string.Join(" ", seen);
                if (s == "10 11 12 11 12") return s + ". You take the server's position and do not replay input 1 (TODO 2, slide 13)";
                if (s != "10 11 12 12 12") return s;
                return p.pending() == 0 ? "ok " + s : p.pending() + " inputs still pending, remove those up to lastInput (TODO 1)";
            });

            Check("(b) N=0, no inputs, the server's position is taken as it is", () =>
            {
                Predictor p = impl.predictor();
                p.reconcile(new Vector3(5f, 0f, 0f), -1);
                return p.position().x == 5f ? "ok" : "x " + p.position().x + ", expected 5";
            });

            Check("(e) pressing to seeing your player move: dumb client a round trip, predicted 0 ms", () =>
            {
                Played dumb = Play(impl, 0f, 6f, predict: false, interpolate: false), pred = Play(impl, 0f, 6f, interpolate: false);
                float d = (dumb.w.firstShown - dumb.w.firstPress) * 1000f, q = (pred.w.firstShown - pred.w.firstPress) * 1000f;
                return d > 150f && q < 1f ? $"ok dumb {d:F0} ms, predicted {q:F0} ms" : $"dumb {d:F0} ms, predicted {q:F0} ms";
            });

            Check("(f) clean network, 60 s of random moves: 0 corrections, client = server", () =>
            {
                Played g = Play(impl, 0f, 60f, interpolate: false);
                float e = Vector3.Distance(g.w.me.position(), g.w.serverA);
                return g.w.corrections == 0 && e == 0f ? $"ok at most {g.w.maxPending} inputs pending"
                     : $"{g.w.corrections} corrections, error {e}. Replay every pending input (TODO 2)";
            });

            Check("(g) 20 % loss and jitter, 60 s: 0 corrections, client = server after 3 s clean", () =>
            {
                Played g = Play(impl, 0.2f, 60f, interpolate: false);
                float e = Vector3.Distance(g.w.me.position(), g.w.serverA);
                return g.w.corrections == 0 && e == 0f ? $"ok at most {g.w.maxPending} inputs pending"
                     : $"{g.w.corrections} corrections, biggest {g.w.maxCorrection:F2}, error {e}";
            });

            Check("(h) a wall at x 15 only the server knows: corrected, both end at 15", () =>
            {
                Played g = Play(impl, 0f, 5f, interpolate: false, wall: 15f);
                float e = Vector3.Distance(g.w.me.position(), g.w.serverA);
                return g.w.corrections > 0 && e == 0f && g.w.serverA.x == 15f ? $"ok {g.w.corrections} corrections, biggest {g.w.maxCorrection:F1}"
                     : $"{g.w.corrections} corrections, client x {g.w.me.position().x}, server x {g.w.serverA.x}";
            });

            log("[Interpolation] TODO 3");

            Check("(c) tick 40 x 3, tick 41 x 4: At(40.25) = 3.25, before the first 3, after the newest 4", () =>
            {
                Interp i = impl.interp();
                i.add(40, new Vector3(3f, 0f, 0f)); i.add(41, new Vector3(4f, 0f, 0f));
                float m = i.at(40.25f).x, before = i.at(38f).x, after = i.at(43f).x;
                return m == 3.25f && before == 3f && after == 4f ? "ok" : $"{m}, {before}, {after}";
            });

            Check("(d) tick 41 lost: At(41) between tick 40 x 3 and tick 42 x 6 = 4.5", () =>
            {
                Interp i = impl.interp();
                i.add(40, new Vector3(3f, 0f, 0f)); i.add(42, new Vector3(6f, 0f, 0f));
                float m = i.at(41f).x;
                return m == 4.5f ? "ok" : $"{m}";
            });

            Played lossy = null;
            Check("(i) the bot at 20 % loss: drawn smoothly, rarely a jump, almost never still", () =>
            {
                lossy = Play(impl, 0.2f, 60f, predict: false);
                var raw = Play(impl, 0.2f, 60f, predict: false, interpolate: false);
                string s = $"frames that jump more than 0.5: {lossy.jumps} against {raw.jumps} drawing the newest, frames still: {lossy.stalls} against {raw.stalls}";
                return lossy.jumps * 20 < raw.jumps && lossy.stalls * 20 < raw.stalls ? "ok " + s : s + ". Lerp between the two states around the tick";
            });

            Check("(j) the bot is drawn 2 ticks + latency + up to 1 tick behind the server", () =>
            {
                if (lossy == null) Play(impl, 0.2f, 60f, predict: false);   // throws the same TODO
                float ms = lossy.behindSum / lossy.behindN * Movement.tick * 1000f;
                return ms > 150f && ms < 250f ? $"ok {ms:F0} ms" : $"{ms:F0} ms";
            });

            log("[Lag compensation] TODO 4");

            Check("(k) shots at the bot where it is drawn, rewound on the server: all hit", () =>
            {
                Played clean = Play(impl, 0f, 60f, predict: false, shoot: true), bad = Play(impl, 0.2f, 60f, predict: false, shoot: true);
                string s = $"clean {clean.w.hits} of {clean.w.shots}, 20 % loss {bad.w.hits} of {bad.w.shots}";
                return clean.w.shots > 100 && clean.w.hits == clean.w.shots && bad.w.hits == bad.w.shots ? "ok " + s : s;
            });

            Check("(l) control: the same shots against the bot's present position miss", () =>
            {
                Played g = Play(impl, 0f, 60f, predict: false, shoot: true, rewind: false);
                return g.w.hits < g.w.shots / 5 ? $"ok {g.w.hits} of {g.w.shots} hit" : $"{g.w.hits} of {g.w.shots} hit";
            });

            Check("(m) a shot claiming tick 100 when the server is at 200: rewound 1 s only, to 181", () =>
            {
                Interp h = impl.interp();
                for (int k = 0; k <= 200; k++) h.add(k, new Vector3(k, 0f, 0f));
                Shot at181 = new Shot { tick = 100f, origin = new Vector3(181f, 0f, -10f), direction = new Vector3(0f, 0f, 1f) };
                Shot at100 = new Shot { tick = 100f, origin = new Vector3(100f, 0f, -10f), direction = new Vector3(0f, 0f, 1f) };
                bool a = impl.hits(at181, h, 0.5f), b = impl.hits(at100, h, 0.5f);
                return a && !b ? "ok" : $"hits at x 181 {a}, at x 100 {b}. Ask the buffer with At(shot.tick)";
            });

            log("");
            log("TOTAL  " + Tag("PASS") + " " + r.pass + "   " + Tag("FAIL") + " " + r.fail + "   " + Tag("SKIPPED") + " " + r.skipped);
            return r;
        }

        public static string Plain(string line) { return System.Text.RegularExpressions.Regex.Replace(line, "<.*?>", ""); }

        static string Tag(string t)
        {
            string color = t == "PASS" ? "#5fd35f" : t == "FAIL" ? "#ff6060" : "#e0c050";
            return "<color=" + color + ">" + t + "</color>";
        }
    }
}
