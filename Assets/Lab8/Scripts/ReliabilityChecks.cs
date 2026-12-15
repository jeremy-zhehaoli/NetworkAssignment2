// =================================================================================================
//  Lab 8 - Reliability over UDP: THE CHECKS
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  Given. Nothing to modify. The checks the test scene runs on your DeliveryNotificationManager
//  (TODO 1 to 4) and ReliableChannel (TODO 5 and 6): exact situations (a gap, an old packet, a
//  lost ack, a late ack) and long runs on a bad network. Each check is PASS, FAIL or SKIPPED, a
//  check is SKIPPED while a TODO it needs is not done.
//  Also the live view's two machines (ReliabilityLive), drawn by ReliabilityTest.cs.
//  Plain C#, no Unity calls, with its own clock, so every run is the same.
//
// =================================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Lab8
{
    // ------------------------------------------------------------------ the code under test

    // Swappable, so the solution, or a broken version, can be checked.
    public class Dnm
    {
        public Func<BinaryWriter, int> writeSequenceNumber;
        public Action<BinaryWriter> writePendingAcks;
        public Func<BinaryReader, bool> processSequenceNumber;
        public Action<BinaryReader> processAcks;
        public Action processTimedOutPackets;
        public Action<Action<int>> setOnSuccess, setOnFailure;
        public Func<int> inFlight, pendingAcks, dispatched, delivered, dropped;
        public Func<float> rtt, loss;
    }

    public class Chan
    {
        public Action<byte[]> send;
        public Func<byte[]> writePacket;
        public Action<int> onSent, handleSuccess, handleFailure;
        public Action<BinaryReader, Action<byte[]>> readPacket;
        public Func<int> unacked, timesWritten;
    }

    public class Impl
    {
        public Func<Func<float>, Dnm> dnm;
        public Func<MsgType, Chan> channel;

        public static Impl Student()
        {
            return new Impl
            {
                dnm = clock =>
                {
                    var m = new DeliveryNotificationManager { clock = clock };
                    return new Dnm
                    {
                        writeSequenceNumber = m.WriteSequenceNumber, writePendingAcks = m.WritePendingAcks,
                        processSequenceNumber = m.ProcessSequenceNumber, processAcks = m.ProcessAcks,
                        processTimedOutPackets = m.ProcessTimedOutPackets,
                        setOnSuccess = a => m.onDeliverySuccess = a, setOnFailure = a => m.onDeliveryFailure = a,
                        inFlight = () => m.InFlight, pendingAcks = () => m.PendingAcks,
                        dispatched = () => m.dispatched, delivered = () => m.delivered, dropped = () => m.dropped,
                        rtt = () => m.rtt, loss = () => m.Loss,
                    };
                },
                channel = type =>
                {
                    var c = new ReliableChannel(type);
                    return new Chan
                    {
                        send = c.Send, writePacket = c.WritePacket, onSent = c.OnSent,
                        handleSuccess = c.HandleDeliverySuccess, handleFailure = c.HandleDeliveryFailure,
                        readPacket = c.ReadPacket, unacked = () => c.Unacked, timesWritten = () => c.timesWritten,
                    };
                },
            };
        }

        public static Impl Solution()
        {
            return new Impl
            {
                dnm = clock =>
                {
                    var m = new DeliveryNotificationManagerSolution { clock = clock };
                    return new Dnm
                    {
                        writeSequenceNumber = m.WriteSequenceNumber, writePendingAcks = m.WritePendingAcks,
                        processSequenceNumber = m.ProcessSequenceNumber, processAcks = m.ProcessAcks,
                        processTimedOutPackets = m.ProcessTimedOutPackets,
                        setOnSuccess = a => m.onDeliverySuccess = a, setOnFailure = a => m.onDeliveryFailure = a,
                        inFlight = () => m.InFlight, pendingAcks = () => m.PendingAcks,
                        dispatched = () => m.dispatched, delivered = () => m.delivered, dropped = () => m.dropped,
                        rtt = () => m.rtt, loss = () => m.Loss,
                    };
                },
                channel = type =>
                {
                    var c = new ReliableChannelSolution(type);
                    return new Chan
                    {
                        send = c.Send, writePacket = c.WritePacket, onSent = c.OnSent,
                        handleSuccess = c.HandleDeliverySuccess, handleFailure = c.HandleDeliveryFailure,
                        readPacket = c.ReadPacket, unacked = () => c.Unacked, timesWritten = () => c.timesWritten,
                    };
                },
            };
        }
    }

    // ------------------------------------------------------------------ one machine

    public class VClock { public float t; }

    // One side of a connection: its manager and the network layer of slides 20 and 21.
    public class Peer
    {
        public readonly Dnm dnm;
        public Peer other;
        public Action<BinaryReader> onPacket = r => { };
        public int received;                                        // packets handed to the game
        readonly Lab8NetSim m_sim;
        readonly Action<byte[]> m_receive;

        public Peer(Impl impl, Lab8NetSim sim, Func<float> clock)
        {
            dnm = impl.dnm(clock);
            m_sim = sim;
            m_receive = Receive;
        }

        public int SendPacket(byte[] bytes)                         // slide 20
        {
            MemoryStream stream = new MemoryStream();
            BinaryWriter writer = new BinaryWriter(stream);
            int sequence = dnm.writeSequenceNumber(writer);
            dnm.writePendingAcks(writer);
            writer.Write(bytes);
            m_sim.Send(stream.ToArray(), other.m_receive);
            return sequence;
        }

        public void Receive(byte[] bytes)                           // slide 21
        {
            BinaryReader reader = new BinaryReader(new MemoryStream(bytes));
            if (!dnm.processSequenceNumber(reader)) return;         // old packet, dropped
            dnm.processAcks(reader);
            received++;
            onPacket(reader);
        }
    }

    // ------------------------------------------------------------------ the checks

    public class Result
    {
        public int pass, fail, skipped;
        public readonly HashSet<int> skippedTodos = new HashSet<int>();
    }

    public static class ReliabilityChecks
    {
        public const int Checks = 13;

        class Net
        {
            public VClock c = new VClock();
            public Lab8NetSim sim;
            public Peer a, b;
            public void Frame(int frame) { c.t = frame / 60f; }
            public void Step() { sim.Update(); a.dnm.processTimedOutPackets(); b.dnm.processTimedOutPackets(); }
        }

        static Net Pair(Impl impl, float drop = 0f, float jitter = 0.03f)
        {
            var n = new Net();
            n.sim = new Lab8NetSim { dropChance = drop, jitter = jitter, latency = 0.1f, rng = new Random(8), clock = () => n.c.t };
            n.a = new Peer(impl, n.sim, () => n.c.t);
            n.b = new Peer(impl, n.sim, () => n.c.t);
            n.a.other = n.b; n.b.other = n.a;
            return n;
        }

        // The next ack range a manager would write: (start, count), or (-1, 0) when it has none.
        static (int start, int count) PeekRange(Peer e)
        {
            MemoryStream s = new MemoryStream();
            e.dnm.writePendingAcks(new BinaryWriter(s));
            BinaryReader r = new BinaryReader(new MemoryStream(s.ToArray()));
            if (!r.ReadBoolean()) return (-1, 0);
            return (r.ReadInt32(), r.ReadByte());
        }

        // A packet from the other side: its sequence, no acks, one payload byte.
        static byte[] Header(int seq)
        {
            MemoryStream s = new MemoryStream(); BinaryWriter w = new BinaryWriter(s);
            w.Write(seq); w.Write(false); w.Write((byte)0);
            return s.ToArray();
        }

        static string R((int start, int count) r) { return r.start < 0 ? "none" : "[" + r.start + ", " + r.count + "]"; }

        public static Result Run(Impl impl, Action<string> log)
        {
            var r = new Result();
            s_inputs = s_inputInfo = null; s_todo = null;

            void Check(string what, Func<string> body)
            {
                string got;
                try { got = body(); }
                catch (Lab8TodoException e)
                {
                    if (r.skippedTodos.Add(e.number))
                        log("  " + Tag("SKIPPED") + " [TODO " + e.number + "] not done yet. " + e.Message);
                    r.skipped++;
                    log("    " + Tag("SKIPPED") + " " + what + "   (waits for TODO " + e.number + ")");
                    return;
                }
                catch (Exception e)
                {
                    got = e.GetType().Name + ". " + e.Message +
                          (e is EndOfStreamException ? ". Read exactly what was written, header first, on both sides (slide 35)" :
                           e is KeyNotFoundException ? ". Use Remove(packet, out ...), the packet may not be this channel's (slide 35)" : "");
                }
                bool ok = got == "";
                if (ok) r.pass++; else r.fail++;
                log("    " + Tag(ok ? "PASS" : "FAIL") + " " + what + (ok ? "" : "   (" + got + ")"));
            }

            log("[Header] TODO 1 and 2");

            Check("(a) header 5 bytes without acks, 10 with a range, numbered 0 then 1", () =>
            {
                var n = Pair(impl);
                MemoryStream s1 = new MemoryStream(); BinaryWriter w1 = new BinaryWriter(s1);
                int q0 = n.a.dnm.writeSequenceNumber(w1); n.a.dnm.writePendingAcks(w1);
                MemoryStream s1b = new MemoryStream(); BinaryWriter w1b = new BinaryWriter(s1b);
                int q1 = n.a.dnm.writeSequenceNumber(w1b);
                n.b.Receive(Header(0)); n.b.Receive(Header(1));
                MemoryStream s2 = new MemoryStream(); BinaryWriter w2 = new BinaryWriter(s2);
                n.b.dnm.writeSequenceNumber(w2); n.b.dnm.writePendingAcks(w2);
                if (s1.Length != 5) return "without acks the header is " + s1.Length + " bytes, sequence 4 + hasAcks 1 (slide 8)";
                if (q0 != 0 || q1 != 1) return "WriteSequenceNumber returned " + q0 + " then " + q1;
                if (BitConverter.ToInt32(s1b.ToArray(), 0) != 1) return "the second header does not start with 1";
                if (n.a.dnm.inFlight() != 2) return n.a.dnm.inFlight() + " packets in flight after 2 sent, m_inFlight.Add";
                if (s2.Length != 10) return "with a range the header is " + s2.Length + " bytes, 4 + 1 + 4 + 1 (slide 10)";
                return "";
            });

            Check("(b) N=0, no packets, no callbacks, hasAcks false", () =>
            {
                var n = Pair(impl);
                int fails = 0; n.a.dnm.setOnFailure(q => fails++);
                n.c.t = 5f; n.a.dnm.processTimedOutPackets();
                MemoryStream s = new MemoryStream(); n.a.dnm.writePendingAcks(new BinaryWriter(s));
                return n.a.dnm.inFlight() == 0 && fails == 0 && s.ToArray()[0] == 0 ? ""
                     : "in flight " + n.a.dnm.inFlight() + ", failures " + fails;
            });

            Check("(c) received 0, 1, 3, ranges [0, 2] then [3, 1], then none", () =>
            {
                var n = Pair(impl);
                foreach (int q in new[] { 0, 1, 3 }) n.b.Receive(Header(q));
                var r1 = PeekRange(n.b); var r2 = PeekRange(n.b); var r3 = PeekRange(n.b);
                return r1 == (0, 2) && r2 == (3, 1) && r3 == (-1, 0) ? ""
                     : "ranges " + R(r1) + ", " + R(r2) + ", " + R(r3) + ". 2 was lost, so 3 starts a new range (slide 11)";
            });

            Check("(d) received 0, 2, 1, packet 1 dropped as old, ranges [0, 1] then [2, 1]", () =>
            {
                var n = Pair(impl);
                foreach (int q in new[] { 0, 2, 1 }) n.b.Receive(Header(q));
                var r1 = PeekRange(n.b); var r2 = PeekRange(n.b); var r3 = PeekRange(n.b);
                if (n.b.received != 2) return n.b.received + " packets handed to the game, 1 is older than 2, return false (slide 12)";
                return r1 == (0, 1) && r2 == (2, 1) && r3 == (-1, 0) ? "" : "ranges " + R(r1) + ", " + R(r2) + ", " + R(r3);
            });

            Check("(e) duplicate packet 6 dropped, one range [5, 2]", () =>
            {
                var n = Pair(impl);
                foreach (int q in new[] { 5, 6, 6 }) n.b.Receive(Header(q));
                var r1 = PeekRange(n.b); var r2 = PeekRange(n.b);
                if (n.b.received != 2) return n.b.received + " packets handed to the game, the second 6 is old";
                return r1 == (5, 2) && r2 == (-1, 0) ? "" : "ranges " + R(r1) + ", " + R(r2);
            });

            log("");
            log("[Acks and deadlines] TODO 3 and 4");
            string info = null;

            Check("(f) clean link, 200 packets, 200 delivered once each, 0 failed", () =>
            {
                var n = Pair(impl);
                var seen = new Dictionary<int, int>();
                n.a.dnm.setOnSuccess(q => seen[q] = seen.TryGetValue(q, out int k) ? k + 1 : 1);
                int fails = 0; n.a.dnm.setOnFailure(q => fails++);
                for (int frame = 0; frame < 60 * 12; frame++)
                {
                    n.Frame(frame);
                    if (frame % 3 == 0 && frame < 600) { n.a.SendPacket(new byte[1]); n.b.SendPacket(new byte[1]); }
                    if (frame % 3 == 0 && frame >= 600) n.b.SendPacket(new byte[1]);
                    n.Step();
                }
                info = "rtt " + (n.a.dnm.rtt() * 1000).ToString("F0") + " ms at 100 ms latency, one tick of waiting included (slide 32)";
                int twice = seen.Values.Count(k => k > 1);
                return seen.Count == 200 && twice == 0 && fails == 0 ? ""
                     : seen.Count + " delivered, " + twice + " more than once, " + fails + " failed. Every packet of the range, not only the first (slide 16)";
            });
            if (info != null) { log("        " + info); info = null; }

            Check("(g) packet 0 lost, failure(0) once, from the next range, before the 0.5 s deadline", () =>
            {
                var n = Pair(impl, jitter: 0f);
                var lost = new List<int>(); float when = -1f;
                n.a.dnm.setOnFailure(q => { lost.Add(q); if (when < 0) when = n.c.t; });
                n.sim.dropChance = 1f; n.a.SendPacket(new byte[1]); n.sim.dropChance = 0f;
                for (int frame = 1; frame < 60 * 3; frame++)
                {
                    n.Frame(frame);
                    if (frame % 3 == 0) { n.a.SendPacket(new byte[1]); n.b.SendPacket(new byte[1]); }
                    n.Step();
                }
                return lost.Count == 1 && lost[0] == 0 && when < 0.5f ? ""
                     : "failures [" + string.Join(", ", lost) + "] at " + when.ToString("F2") + " s. Older than the acked one is lost (slide 14)";
            });

            Check("(h) a lost ack packet, what it acked is reported failed, though it arrived", () =>
            {
                var n = Pair(impl, jitter: 0f);
                var fails = new List<int>(); n.a.dnm.setOnFailure(q => fails.Add(q));
                for (int frame = 0; frame < 60 * 3; frame++)
                {
                    n.Frame(frame);
                    if (frame % 3 == 0)
                    {
                        if (frame < 60) n.a.SendPacket(new byte[1]);
                        n.sim.dropChance = frame == 15 ? 1f : 0f;     // B's packet of this tick is lost
                        n.b.SendPacket(new byte[1]);
                        n.sim.dropChance = 0f;
                    }
                    n.Step();
                }
                return fails.Count >= 1 && n.sim.dropped == 1 && n.b.received == 20 ? ""
                     : fails.Count + " reported failed, B received " + n.b.received + " of 20";
            });

            Check("(i) ack later than 0.5 s, failure once, success never", () =>
            {
                var n = Pair(impl, jitter: 0f);
                n.sim.latency = 0.4f;
                int fails = 0, ok = 0;
                n.a.dnm.setOnFailure(q => fails++); n.a.dnm.setOnSuccess(q => ok++);
                n.a.SendPacket(new byte[1]);
                for (int frame = 1; frame < 60 * 3; frame++)
                {
                    n.Frame(frame);
                    if (frame % 3 == 0) n.b.SendPacket(new byte[1]);
                    n.Step();
                }
                return fails == 1 && ok == 0 ? ""
                     : "failures " + fails + ", successes " + ok + ". Past the deadline it failed, the late ack is skipped (slides 15 and 16)";
            });

            Check("(j) control, the other side sends once per second, failures with 0 % loss", () =>
            {
                var n = Pair(impl, jitter: 0f);
                for (int frame = 0; frame < 60 * 6; frame++)
                {
                    n.Frame(frame);
                    if (frame % 3 == 0) n.a.SendPacket(new byte[1]);
                    if (frame % 60 == 0) n.b.SendPacket(new byte[1]);
                    n.Step();
                }
                info = n.a.dnm.dropped() + " of " + n.a.dnm.dispatched() + " reported failed, " + n.sim.dropped +
                       " really lost. Both sides send every tick (slide 22)";
                return n.a.dnm.dropped() > 0 && n.sim.dropped == 0 ? "" : info;
            });
            if (info != null) { log("        " + info); info = null; }

            log("");
            log("[Reliable channel] TODO 5 and 6");

            Check("(k) no events, WritePacket is null. A success for a packet it never sent changes nothing", () =>
            {
                Chan ch = impl.channel(MsgType.Events);
                if (ch.writePacket() != null) return "WritePacket wrote a packet with nothing waiting";
                ch.send(new byte[] { 1 });
                ch.writePacket(); ch.onSent(7);
                ch.handleSuccess(3);                                  // another channel's packet
                if (ch.unacked() != 1) return "a success for packet 3 confirmed packet 7's message";
                ch.handleSuccess(7);
                if (ch.unacked() != 0) return "packet 7 arrived, its message is still unacked (slide 26)";
                return ch.writePacket() == null ? "" : "confirmed, but WritePacket still writes it";
            });

            Check("(l) events at 20 % loss, all arrive, once, in order, none left unacked", () =>
            {
              try
              {
                var n = Pair(impl, drop: 0.2f, jitter: 0.03f);
                Chan events = impl.channel(MsgType.Events), inputs = impl.channel(MsgType.Input);       // A to B, B to A
                Chan eventsIn = impl.channel(MsgType.Events), inputsIn = impl.channel(MsgType.Input);   // the receiving sides
                n.a.dnm.setOnSuccess(q => events.handleSuccess(q)); n.a.dnm.setOnFailure(q => events.handleFailure(q));
                n.b.dnm.setOnSuccess(q => inputs.handleSuccess(q)); n.b.dnm.setOnFailure(q => inputs.handleFailure(q));
                var gotEvents = new List<int>(); var gotInputs = new List<int>();
                n.b.onPacket = rd => { if ((MsgType)rd.ReadByte() == MsgType.Events) eventsIn.readPacket(rd, d => gotEvents.Add(BitConverter.ToInt32(d, 0))); };
                n.a.onPacket = rd => { if ((MsgType)rd.ReadByte() == MsgType.Input) inputsIn.readPacket(rd, d => gotInputs.Add(BitConverter.ToInt32(d, 0))); };
                int nextEvent = 0, nextInput = 0;
                for (int frame = 0; frame < 60 * 60; frame++)
                {
                    n.Frame(frame);
                    if (frame % 3 == 0)
                    {
                        bool sending = frame < 60 * 50;
                        if (sending) for (int k = n.sim.rng.Next(0, 3); k > 0 && nextEvent < 1000; k--) events.send(BitConverter.GetBytes(nextEvent++));
                        if (sending) inputs.send(BitConverter.GetBytes(nextInput++));
                        if (frame > 60 * 55) n.sim.dropChance = 0f;  // clean network at the end
                        byte[] ev = events.writePacket();
                        if (ev != null) events.onSent(n.a.SendPacket(ev)); else n.a.SendPacket(new byte[] { 0 });
                        byte[] inp = inputs.writePacket();
                        if (inp != null) inputs.onSent(n.b.SendPacket(inp)); else n.b.SendPacket(new byte[] { 0 });
                    }
                    n.Step();
                }
                string ev2 = Stream("events", nextEvent, gotEvents, events);
                string in2 = Stream("inputs", nextInput, gotInputs, inputs);
                info = nextEvent + " events, " + n.sim.dropped + " of " + n.sim.sent + " packets lost, " + n.sim.reordered +
                       " out of order, each event written " + (events.timesWritten() / (float)Math.Max(1, nextEvent)).ToString("F1") + " times";
                s_inputs = in2 == "" ? "" : in2;
                s_inputInfo = nextInput + " inputs, each written " + (inputs.timesWritten() / (float)Math.Max(1, nextInput)).ToString("F1") +
                              " times, loss seen by A " + (n.a.dnm.loss() * 100).ToString("F0") + " % for 20 % real, rtt " +
                              (n.a.dnm.rtt() * 1000).ToString("F0") + " ms (slide 32)";
                return ev2;
              }
              catch (Lab8TodoException e) { s_todo = e; throw; }
            });
            if (info != null) { log("        " + info); info = null; }

            Check("(m) inputs at 20 % loss, all applied, once, in order", () =>
            {
                if (s_todo != null) { var e = s_todo; s_todo = null; throw e; }   // same run as (l)
                if (s_inputs == null) return "(l) did not run to the end";
                info = s_inputInfo;
                return s_inputs;
            });
            if (info != null) log("        " + info);
            s_inputs = s_inputInfo = null;

            log("");
            log("TOTAL  " + Tag("PASS") + " " + r.pass + "   " + Tag("FAIL") + " " + r.fail + "   " + Tag("SKIPPED") + " " + r.skipped);
            return r;
        }

        static string s_inputs, s_inputInfo;                        // (m) is measured by the run of (l)
        static Lab8TodoException s_todo;

        // "" when the receiver got 0, 1, 2 ... count - 1, each once, and the sender has none left.
        static string Stream(string what, int count, List<int> got, Chan sender)
        {
            int dup = got.Count - got.Distinct().Count();
            if (dup > 0) return dup + " " + what + " handled twice or more. Skip ids lower than m_nextExpected (slide 27)";
            if (!got.SequenceEqual(Enumerable.Range(0, count)))
                return got.Count + " of " + count + " " + what + " handled" + (got.Count == count ? ", not in order" : "");
            return sender.unacked() == 0 ? "" : sender.unacked() + " " + what + " still unacked after 5 s of clean network (slide 26)";
        }

        public static string Plain(string line) { return System.Text.RegularExpressions.Regex.Replace(line, "<.*?>", ""); }

        static string Tag(string t)
        {
            string color = t == "PASS" ? "#5fd35f" : t == "FAIL" ? "#ff6060" : "#e0c050";
            return "<color=" + color + ">" + t + "</color>";
        }
    }

    // ------------------------------------------------------------------ the live view's world

    // What one receiver got: in order, copies, out of order. Copies and gaps must stay at 0.
    public class Received
    {
        public int sent, handled, duplicates, outOfOrder, last = -1;
        public readonly List<(int id, bool ok)> recent = new List<(int, bool)>();

        public void Handle(int id)
        {
            handled++;
            bool ok = id == last + 1;
            if (id <= last) duplicates++;
            else if (!ok) outOfOrder++;
            last = Math.Max(last, id);
            recent.Add((id, ok));
            if (recent.Count > 40) recent.RemoveAt(0);
        }
    }

    // A server and a client through the simulator, 20 ticks per second. The server sends events
    // (a shot, a hit, a pickup), the client one input per tick. Both send a packet every tick.
    public class ReliabilityLive
    {
        public float loss = 0.1f, latency = 0.1f, jitter = 0.03f;
        public string error;
        public readonly Lab8NetSim sim;
        public readonly Peer server, client;
        public readonly Chan eventsOut, inputsOut;
        public readonly Received events = new Received(), inputs = new Received();
        public static readonly string[] Kinds = { "shot", "hit", "pickup" };
        public readonly List<int> recentKinds = new List<int>();

        readonly Func<float> m_clock;
        readonly Random m_rng = new Random(8);
        float m_nextTick;

        public ReliabilityLive(Impl impl, Func<float> clock)
        {
            m_clock = clock;
            sim = new Lab8NetSim { clock = clock, rng = new Random(8) };
            server = new Peer(impl, sim, clock);
            client = new Peer(impl, sim, clock);
            server.other = client; client.other = server;
            eventsOut = impl.channel(MsgType.Events);
            inputsOut = impl.channel(MsgType.Input);
            Chan eventsIn = impl.channel(MsgType.Events), inputsIn = impl.channel(MsgType.Input);
            server.dnm.setOnSuccess(eventsOut.handleSuccess); server.dnm.setOnFailure(eventsOut.handleFailure);
            client.dnm.setOnSuccess(inputsOut.handleSuccess); client.dnm.setOnFailure(inputsOut.handleFailure);
            client.onPacket = r =>
            {
                if ((MsgType)r.ReadByte() != MsgType.Events) return;
                eventsIn.readPacket(r, d =>
                {
                    events.Handle(BitConverter.ToInt32(d, 0));
                    recentKinds.Add(d[4]);
                    if (recentKinds.Count > 40) recentKinds.RemoveAt(0);
                });
            };
            server.onPacket = r =>
            {
                if ((MsgType)r.ReadByte() != MsgType.Input) return;
                inputsIn.readPacket(r, d => inputs.Handle(BitConverter.ToInt32(d, 0)));
            };
        }

        public void Update()                                        // every frame
        {
            if (error != null) return;
            try
            {
                sim.dropChance = loss; sim.latency = latency; sim.jitter = jitter;
                if (m_clock() >= m_nextTick) { m_nextTick = m_clock() + 0.05f; Tick(); }
                sim.Update();
                server.dnm.processTimedOutPackets();
                client.dnm.processTimedOutPackets();
            }
            catch (Lab8TodoException e) { error = "[TODO " + e.number + "] not done yet. " + e.Message + ". Finish TODO 1 to 6 to see the live view."; }
            catch (Exception e) { error = e.GetType().Name + ". " + e.Message; }
        }

        void Tick()
        {
            if (m_rng.NextDouble() < 0.4)                           // the game makes an event
            {
                byte[] d = new byte[5];
                BitConverter.GetBytes(events.sent++).CopyTo(d, 0);
                d[4] = (byte)m_rng.Next(Kinds.Length);
                eventsOut.send(d);
            }
            inputsOut.send(BitConverter.GetBytes(inputs.sent++));    // one input per tick

            byte[] ev = eventsOut.writePacket();                     // both sides send every tick (slide 22)
            if (ev != null) eventsOut.onSent(server.SendPacket(ev)); else server.SendPacket(new byte[] { 0 });
            byte[] inp = inputsOut.writePacket();
            if (inp != null) inputsOut.onSent(client.SendPacket(inp)); else client.SendPacket(new byte[] { 0 });
        }
    }
}
