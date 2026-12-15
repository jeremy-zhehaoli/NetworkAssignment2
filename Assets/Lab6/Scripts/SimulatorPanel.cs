using System;
using System.Globalization;
using UnityEngine;

public static class SimulatorPanel
{
    public static float latency = 0.1f;
    public static float jitter = 0.03f;
    public static float loss = 0.1f;
    public static bool on = true;

    static bool s_registered;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        latency = 0.1f;
        jitter = 0.03f;
        loss = 0.1f;
        on = true;
        s_registered = false;
    }

    public static void Show()
    {
        if (UnityEngine.Object.FindAnyObjectByType<NetDebugOverlay>() == null)
        {
            GameObject overlay = new GameObject("NetDebugOverlay");
            overlay.AddComponent<NetDebugOverlay>();
            UnityEngine.Object.DontDestroyOnLoad(overlay);
        }

        if (s_registered) return;
        s_registered = true;

        ParseCommandLine();

        NetDebugOverlay.AddSlider("Latency (s)", () => latency, v => latency = v, 0f, 0.5f);
        NetDebugOverlay.AddSlider("Jitter (s)", () => jitter, v => jitter = v, 0f, 0.1f);
        NetDebugOverlay.AddSlider("Loss (0-1)", () => loss, v => loss = v, 0f, 0.5f);
        NetDebugOverlay.AddButton("Simulator ON / OFF", () => on = !on);
    }

    public static void Apply(NetSim sim)
    {
        if (sim == null) return;
        sim.latency = latency;
        sim.jitter = Mathf.Min(jitter, latency);
        sim.dropChance = loss;
    }

    public static void UpdateLine(NetSim sim)
    {
        string state = on
            ? Mathf.RoundToInt(latency * 1000f) + " ms +-" + Mathf.RoundToInt(jitter * 1000f) + " ms, " +
              Mathf.RoundToInt(loss * 100f) + " % loss"
            : "OFF";
        if (sim != null) state += ", queued " + sim.Pending + ", dropped " + sim.Dropped;
        NetDebugOverlay.SetLine("Simulator", state);
    }

    static void ParseCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            float value;
            if (!float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out value)) continue;

            if (args[i] == "-latency") latency = value;
            else if (args[i] == "-jitter") jitter = value;
            else if (args[i] == "-loss") loss = value;
        }
        if (Array.IndexOf(args, "-nosim") >= 0) on = false;
    }
}
