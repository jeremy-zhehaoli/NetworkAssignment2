// =================================================================================================
//  Lab 8 - Reliability over UDP: TEST SCENE
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  Given. Nothing to modify. First it runs the checks of ReliabilityChecks.cs on your
//  DeliveryNotificationManager (TODO 1 to 4) and ReliableChannel (TODO 5 and 6), and prints PASS,
//  FAIL or SKIPPED per check.
//  Then the live view: a server on the left sends events (a shot, a hit, a pickup), a client on the
//  right sends one input per tick, both through a simulated network with loss, latency and jitter
//  sliders. Every event and every input must arrive, once, in order (slide 33).
//  'useSolution' runs the *Solution classes instead of yours.
//  Command line (test builds only), -solution forces useSolution, -quitwhendone quits after the
//  checks, -resultfile <path> also writes the check lines to that file, -livefor <s> runs the live
//  view for s seconds at 30 % loss, then 2 s of clean network, logs its counters and quits.
//
// =================================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Lab8
{
    public class ReliabilityTest : MonoBehaviour
    {
        public bool useSolution = false;

        readonly List<string> m_log = new List<string>();
        Vector2 m_scroll;
        ReliabilityLive m_live;

        System.Collections.IEnumerator Start()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "-solution") >= 0) useSolution = true;
            bool quit = Array.IndexOf(args, "-quitwhendone") >= 0;
            if (quit) Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);

            Impl impl = useSolution ? Impl.Solution() : Impl.Student();
            ReliabilityChecks.Run(impl, Log);

            int rf = Array.IndexOf(args, "-resultfile");
            if (rf >= 0 && rf + 1 < args.Length) File.WriteAllLines(args[rf + 1], m_log.Select(ReliabilityChecks.Plain));

            if (quit) { Application.Quit(); yield break; }
            m_live = new ReliabilityLive(impl, () => Time.time);

            int lf = Array.IndexOf(args, "-livefor");
            if (lf < 0 || lf + 1 >= args.Length) yield break;
            m_live.loss = 0.3f; m_live.jitter = 0.06f;
            yield return new WaitForSeconds(float.Parse(args[lf + 1], System.Globalization.CultureInfo.InvariantCulture));
            m_live.loss = 0f; m_live.jitter = 0f;
            yield return new WaitForSeconds(2f);
            var lines = new List<string>
            {
                "[Live] error " + (m_live.error ?? "none"),
                Counters("events", m_live.events, m_live.eventsOut),
                Counters("inputs", m_live.inputs, m_live.inputsOut),
                "[Live] packets " + m_live.sim.sent + ", lost " + m_live.sim.dropped + ", out of order " + m_live.sim.reordered,
            };
            foreach (string l in lines) Debug.Log(l);
            if (rf >= 0 && rf + 1 < args.Length) File.AppendAllLines(args[rf + 1], lines);
            Application.Quit();
        }

        static string Counters(string name, Received r, Chan ch)
        {
            return "[Live] " + name + " sent " + r.sent + ", handled " + r.handled + ", duplicates " + r.duplicates +
                   ", out of order " + r.outOfOrder + ", unacked " + ch.unacked();
        }

        void Update()
        {
            if (m_live != null) m_live.Update();
        }

        void Log(string line)
        {
            Debug.Log(ReliabilityChecks.Plain(line));                // console without the color tags
            m_log.Add(line);
        }

        // ---------------------------------------------------------------- the live view

        static readonly Color[] KindColor = { new Color(1f, 0.85f, 0.3f), new Color(1f, 0.45f, 0.35f), new Color(0.4f, 0.85f, 0.4f) };

        void OnGUI()
        {
            var style = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true, fontSize = 14 };
            float w = Screen.width, h = Screen.height;
            GUILayout.BeginArea(new Rect(10, 10, w - 20, h * 0.42f));
            GUILayout.Label("<b>LAB 8 RELIABILITY TEST</b>   " + (useSolution ? "running the solution" : "running your code"), style);
            m_scroll = GUILayout.BeginScrollView(m_scroll);
            foreach (string line in m_log) GUILayout.Label(line, style);
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            if (m_live == null) return;
            float top = h * 0.42f + 20, panelH = h - top - 100, panelW = (w - 30) / 2;
            var left = new Rect(10, top, panelW, panelH);
            var right = new Rect(20 + panelW, top, panelW, panelH);
            GUI.Box(left, "");
            GUI.Box(right, "");
            GUI.Label(new Rect(left.x + 6, left.y + 4, panelW - 12, 22), "<b>SERVER</b>, sends events, applies inputs", style);
            GUI.Label(new Rect(right.x + 6, right.y + 4, panelW - 12, 22), "<b>CLIENT</b>, sends inputs, handles events", style);

            if (m_live.error != null)
            {
                GUI.Label(new Rect(left.x + 6, left.y + 30, w - 40, 60), "<color=#e0c050>" + m_live.error + "</color>", style);
            }
            else
            {
                Dnm s = m_live.server.dnm, c = m_live.client.dnm;
                GUI.Label(new Rect(left.x + 6, left.y + 30, panelW - 12, panelH - 36),
                    "Events sent " + m_live.events.sent + ", waiting for an ack " + m_live.eventsOut.unacked() + "\n" +
                    Line("Inputs", m_live.inputs, "applied") + "\n\n" +
                    "Packets in flight " + s.inFlight() + ", rtt " + Mathf.RoundToInt(s.rtt() * 1000) + " ms, " +
                    "reported loss " + Mathf.RoundToInt(s.loss() * 100) + " %", style);
                GUI.Label(new Rect(right.x + 6, right.y + 30, panelW - 12, 70),
                    Line("Events", m_live.events, "handled") + "\n" +
                    "Inputs sent " + m_live.inputs.sent + ", waiting for an ack " + m_live.inputsOut.unacked(), style);
                DrawEvents(new Rect(right.x + 6, right.y + 104, panelW - 12, 60), style);
                GUI.Label(new Rect(right.x + 6, right.y + 170, panelW - 12, panelH - 176),
                    "Packets in flight " + c.inFlight() + ", rtt " + Mathf.RoundToInt(c.rtt() * 1000) + " ms, " +
                    "reported loss " + Mathf.RoundToInt(c.loss() * 100) + " %", style);
            }

            float y = top + panelH + 8;
            m_live.loss = Slider(new Rect(10, y, 420, 24), "Loss " + Mathf.RoundToInt(m_live.loss * 100) + " %", m_live.loss, 0f, 0.5f, style);
            m_live.latency = Slider(new Rect(10, y + 26, 420, 24), "Latency " + Mathf.RoundToInt(m_live.latency * 1000) + " ms", m_live.latency, 0f, 0.4f, style);
            m_live.jitter = Slider(new Rect(10, y + 52, 420, 24), "Jitter " + Mathf.RoundToInt(m_live.jitter * 1000) + " ms", m_live.jitter, 0f, 0.2f, style);
            GUI.Label(new Rect(450, y, w - 460, 90),
                "Packets sent " + m_live.sim.sent + ", lost " + m_live.sim.dropped + ", out of order " + m_live.sim.reordered + "\n" +
                "Copies and out of order must stay at 0, whatever the sliders say. The reported loss reads higher " +
                "than the slider, a lost ack looks like a lost packet (slide 32)", style);
        }

        static string Line(string what, Received r, string verb)
        {
            string bad = r.duplicates + r.outOfOrder > 0 ? "#ff6060" : "#5fd35f";
            return what + " " + verb + " " + r.handled + ", <color=" + bad + ">copies " + r.duplicates +
                   ", out of order " + r.outOfOrder + "</color>";
        }

        // The last events the client handled, oldest left. A red frame is a copy or a gap.
        void DrawEvents(Rect area, GUIStyle style)
        {
            Color old = GUI.color;
            var recent = m_live.events.recent;
            float size = Mathf.Min(26f, area.width / 40f - 2f);
            for (int i = 0; i < recent.Count; i++)
            {
                var r = new Rect(area.x + i * (size + 2), area.y, size, size);
                int kind = i < m_live.recentKinds.Count ? m_live.recentKinds[i] : 0;
                if (!recent[i].ok) { GUI.color = new Color(1f, 0.2f, 0.2f); GUI.DrawTexture(new Rect(r.x - 2, r.y - 2, size + 4, size + 4), Texture2D.whiteTexture); }
                GUI.color = KindColor[kind];
                GUI.DrawTexture(r, Texture2D.whiteTexture);
            }
            GUI.color = old;
            GUI.Label(new Rect(area.x, area.y + size + 4, area.width, 22),
                "<color=#ffd94d>shot</color>  <color=#ff7359>hit</color>  <color=#66d966>pickup</color>, the last 40 events, oldest left", style);
        }

        static float Slider(Rect r, string label, float value, float min, float max, GUIStyle style)
        {
            GUI.Label(new Rect(r.x, r.y, 140, r.height), label, style);
            return GUI.HorizontalSlider(new Rect(r.x + 145, r.y + 6, r.width - 145, r.height), value, min, max);
        }
    }
}
