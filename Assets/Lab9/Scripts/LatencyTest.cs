// =================================================================================================
//  Lab 9 - Latency and jitter: TEST SCENE
//  XJO - Xarxes per a Jocs Online
// =================================================================================================
//
//  Given. Nothing to modify. First it runs the checks of LatencyChecks.cs on your PredictedPlayer
//  (TODO 1 and 2), Interpolation (TODO 3) and LagCompensation (TODO 4), and prints PASS, FAIL or
//  SKIPPED per check.
//  Then the live view: your player A (arrow keys or WASD, Space fires at B) and a bot B, on the
//  client's screen on the left and on the server on the right, through a simulated network with
//  loss, latency and jitter sliders, and one switch per technique (slide 34).
//  'useSolution' runs the *Solution classes instead of yours.
//  Command line (test builds only), -solution forces useSolution, -quitwhendone quits after the
//  checks, -resultfile <path> also writes the check lines to that file, -livefor <s> runs the live
//  view for s seconds at 100 ms, 30 ms jitter and 20 % loss, walking and firing by itself, then
//  2 s of clean network, logs its counters and quits. -capture <png> saves a screenshot halfway
//  (run without -batchmode).
//
// =================================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Lab9
{
    public class LatencyTest : MonoBehaviour
    {
        public bool useSolution = false;

        readonly List<string> m_log = new List<string>();
        readonly HashSet<KeyCode> m_held = new HashSet<KeyCode>();
        Vector2 m_scroll;
        Impl m_impl;
        LatencyWorld m_world;
        string m_error;
        bool m_auto;
        float m_loss = 0.1f, m_latency = 0.1f, m_jitter = 0.03f, m_nextAutoShot, m_autoTurn;
        float m_autoX = 1f;

        System.Collections.IEnumerator Start()
        {
            string[] args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "-solution") >= 0) useSolution = true;
            bool quit = Array.IndexOf(args, "-quitwhendone") >= 0;
            if (quit) Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);

            m_impl = useSolution ? Impl.Solution() : Impl.Student();
            LatencyChecks.Run(m_impl, Log);

            int rf = Array.IndexOf(args, "-resultfile");
            if (rf >= 0 && rf + 1 < args.Length) File.WriteAllLines(args[rf + 1], m_log.Select(LatencyChecks.Plain));

            if (quit) { Application.Quit(); yield break; }
            Restart();

            int lf = Array.IndexOf(args, "-livefor");
            if (lf < 0 || lf + 1 >= args.Length) yield break;
            m_auto = true; m_loss = 0.2f; m_latency = 0.1f; m_jitter = 0.03f;
            float liveFor = float.Parse(args[lf + 1], System.Globalization.CultureInfo.InvariantCulture);
            int cap = Array.IndexOf(args, "-capture");
            if (cap >= 0 && cap + 1 < args.Length)
            {
                yield return new WaitForSeconds(liveFor / 2f);
                ScreenCapture.CaptureScreenshot(args[cap + 1]);
                yield return new WaitForSeconds(liveFor / 2f);
            }
            else yield return new WaitForSeconds(liveFor);
            m_auto = false; m_loss = 0f; m_jitter = 0f;
            yield return new WaitForSeconds(2f);
            var w = m_world;
            var lines = new List<string>
            {
                "[Live] error " + (m_error ?? "none"),
                "[Live] corrections " + w.corrections + ", pending " + w.me.pending() + ", client x " + w.me.position().x.ToString("F2") +
                    " z " + w.me.position().z.ToString("F2") + ", server x " + w.serverA.x.ToString("F2") + " z " + w.serverA.z.ToString("F2"),
                "[Live] shots " + w.shots + ", hits " + w.hits,
                "[Live] packets " + w.sim.sent + ", lost " + w.sim.dropped + ", out of order " + w.sim.reordered,
            };
            foreach (string l in lines) Debug.Log(l);
            if (rf >= 0 && rf + 1 < args.Length) File.AppendAllLines(args[rf + 1], lines);
            Application.Quit();
        }

        void Restart()
        {
            bool p = true, r = true, i = true, lc = true;
            if (m_world != null) { p = m_world.predict; r = m_world.reconcile; i = m_world.interpolate; lc = m_world.rewind; }
            m_world = new LatencyWorld(m_impl, () => Time.time, new Vector3(0f, 0f, -10f), Environment.TickCount)
            { predict = p, reconcile = r, interpolate = i, rewind = lc };
            m_error = null;
        }

        void Update()
        {
            if (m_world == null || m_error != null) return;
            float x = 0f, z = 0f;
            if (m_auto)                                             // -livefor: walk left and right, fire twice a second
            {
                if (Time.time > m_autoTurn) { m_autoTurn = Time.time + 1.5f; m_autoX = -m_autoX; }
                x = m_autoX;
                if (Time.time > m_nextAutoShot) { m_nextAutoShot = Time.time + 0.5f; m_world.Fire(); }
            }
            else
            {
                if (Held(KeyCode.RightArrow, KeyCode.D)) x += 1f;
                if (Held(KeyCode.LeftArrow, KeyCode.A)) x -= 1f;
                if (Held(KeyCode.UpArrow, KeyCode.W)) z += 1f;
                if (Held(KeyCode.DownArrow, KeyCode.S)) z -= 1f;
            }
            m_world.sim.dropChance = m_loss; m_world.sim.latency = m_latency; m_world.sim.jitter = m_jitter;
            try { m_world.Frame(Time.deltaTime, x, z); }
            catch (Lab9TodoException e) { m_error = "[TODO " + e.number + "] not done yet. " + e.Message + ". Switch that technique off, or finish the TODO."; }
            catch (Exception e) { m_error = e.GetType().Name + ". " + e.Message; }
        }

        bool Held(KeyCode a, KeyCode b) { return m_held.Contains(a) || m_held.Contains(b); }

        void Log(string line)
        {
            Debug.Log(LatencyChecks.Plain(line));
            m_log.Add(line);
        }

        // ---------------------------------------------------------------- the live view

        static readonly Color ColA = new Color(0.35f, 0.65f, 1f), ColB = new Color(1f, 0.45f, 0.35f);

        void OnGUI()
        {
            Event e = Event.current;                                // keys through OnGUI: works with either input system
            if (e.isKey && e.keyCode != KeyCode.None)
            {
                if (e.type == EventType.KeyDown) { m_held.Add(e.keyCode); if (e.keyCode == KeyCode.Space && m_world != null) m_world.Fire(); }
                if (e.type == EventType.KeyUp) m_held.Remove(e.keyCode);
            }

            var style = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = true, fontSize = 14 };
            float w = Screen.width, h = Screen.height;
            GUILayout.BeginArea(new Rect(10, 10, w - 20, h * 0.34f));
            GUILayout.Label("<b>LAB 9 LATENCY TEST</b>   " + (useSolution ? "running the solution" : "running your code"), style);
            m_scroll = GUILayout.BeginScrollView(m_scroll);
            foreach (string line in m_log) GUILayout.Label(line, style);
            GUILayout.EndScrollView();
            GUILayout.EndArea();

            if (m_world == null) return;
            var lw = m_world;
            float top = h * 0.34f + 20, panelH = h - top - 120, panelW = (w - 30) / 2;
            var left = new Rect(10, top, panelW, panelH);
            var right = new Rect(20 + panelW, top, panelW, panelH);
            GUI.Box(left, ""); GUI.Box(right, "");
            GUI.Label(new Rect(left.x + 6, left.y + 4, panelW - 12, 22), "<b>CLIENT</b>, your screen. Arrows or WASD move A, Space fires at B", style);
            GUI.Label(new Rect(right.x + 6, right.y + 4, panelW - 12, 22), "<b>SERVER</b>, the truth", style);

            if (m_error != null)
                GUI.Label(new Rect(left.x + 6, left.y + 30, w - 40, 60), "<color=#e0c050>" + m_error + "</color>", style);
            else
            {
                var lv = new Rect(left.x + 6, left.y + 30, panelW - 12, panelH - 36);
                var rv = new Rect(right.x + 6, right.y + 30, panelW - 12, panelH - 36);
                if (!lw.predict) Dot(lv, lw.serverCopyOfMe, ColA, "A");
                else { Dot(lv, lw.serverCopyOfMe, new Color(ColA.r, ColA.g, ColA.b, 0.25f), ""); Dot(lv, lw.shownMe, ColA, "A"); }
                if (lw.hasB) Dot(lv, lw.shownB, ColB, "B");
                Dot(rv, lw.serverA, ColA, "A");
                Dot(rv, lw.serverB, ColB, "B");
                if (lw.lastShotTime >= 0f && Time.time - lw.lastShotTime < 0.6f)
                {
                    Dot(rv, lw.lastRewoundB, new Color(1f, 1f, 1f, 0.35f), "");
                    GUI.Label(new Rect(rv.x, rv.yMax - 26, rv.width, 24), lw.lastShotHit ? "<color=#5fd35f><b>HIT</b></color> (the pale dot: B where you saw it)"
                                                                                        : "<color=#ff6060><b>MISS</b></color> (the pale dot: B where the server checked)", style);
                }
                GUI.Label(new Rect(lv.x, lv.yMax - 46, lv.width, 44),
                    "Pending inputs " + lw.me.pending() + ", corrections " + lw.corrections + ". Pale A: the server's copy of you\n" +
                    "B drawn " + Mathf.RoundToInt((Time.time / Movement.tick - lw.shownTick) * Movement.tick * 1000f) + " ms behind. Shots " + lw.shots + ", hits " + lw.hits, style);
            }

            float y = top + panelH + 8;
            m_loss = Slider(new Rect(10, y, 420, 24), "Loss " + Mathf.RoundToInt(m_loss * 100) + " %", m_loss, 0f, 0.5f, style);
            m_latency = Slider(new Rect(10, y + 26, 420, 24), "Latency " + Mathf.RoundToInt(m_latency * 1000) + " ms", m_latency, 0f, 0.4f, style);
            m_jitter = Slider(new Rect(10, y + 52, 420, 24), "Jitter " + Mathf.RoundToInt(m_jitter * 1000) + " ms", m_jitter, 0f, 0.1f, style);
            float tx = 450;
            lw.predict = GUI.Toggle(new Rect(tx, y, 260, 22), lw.predict, " Prediction (slides 6 to 9)");
            lw.reconcile = GUI.Toggle(new Rect(tx, y + 24, 260, 22), lw.reconcile, " Reconciliation (slide 13)");
            lw.interpolate = GUI.Toggle(new Rect(tx + 270, y, 260, 22), lw.interpolate, " Interpolation (slide 21)");
            lw.rewind = GUI.Toggle(new Rect(tx + 270, y + 24, 260, 22), lw.rewind, " Lag compensation (slide 30)");
            if (GUI.Button(new Rect(tx, y + 54, 120, 26), "Restart")) Restart();
            GUI.Label(new Rect(tx + 130, y + 54, w - tx - 140, 60),
                "Turn one switch off and watch what it fixes. Prediction off: A moves a round trip late. Reconciliation off: A shakes. " +
                "Interpolation off: B jumps. Lag compensation off: your shots miss.", style);
        }

        // A dot at a world position: x from -35 to 35, z from -20 to 20.
        static void Dot(Rect view, Vector3 p, Color c, string label)
        {
            float sx = view.x + (p.x + 35f) / 70f * view.width, sy = view.y + (20f - p.z) / 40f * (view.height - 50);
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(new Rect(sx - 9, sy - 9, 18, 18), Texture2D.whiteTexture);
            GUI.color = old;
            if (label != "") GUI.Label(new Rect(sx - 5, sy - 10, 20, 20), "<b>" + label + "</b>");
        }

        static float Slider(Rect r, string label, float value, float min, float max, GUIStyle style)
        {
            GUI.Label(new Rect(r.x, r.y, 140, r.height), label, style);
            return GUI.HorizontalSlider(new Rect(r.x + 145, r.y + 6, r.width - 145, r.height), value, min, max);
        }
    }
}
