using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class ScoreboardUI : MonoBehaviour
{
    public const int MaxSlots = 4;
    public RectTransform[] slotTransforms = new RectTransform[MaxSlots];
    public int fontSize = 22;
    public Color[] slotColors =
    {
        new Color(1f, 0.35f, 0.35f), new Color(0.4f, 0.7f, 1f),
        new Color(0.45f, 1f, 0.45f), new Color(1f, 0.9f, 0.3f)
    };

    static ScoreboardUI s_instance;

    readonly Dictionary<NetPlayer, Text> m_texts = new Dictionary<NetPlayer, Text>();
    Font m_font;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() { s_instance = null; }

    public static void Register(NetPlayer player)
    {
        if (!Application.isPlaying) return;
        GetOrCreate().Add(player);
    }

    public static void Unregister(NetPlayer player)
    {
        if (s_instance != null) s_instance.Remove(player);
    }

    static ScoreboardUI GetOrCreate()
    {
        if (s_instance != null) return s_instance;
        s_instance = FindFirstObjectByType<ScoreboardUI>();
        if (s_instance == null)
            s_instance = new GameObject("ScoreboardUI").AddComponent<ScoreboardUI>();
        s_instance.Init();
        return s_instance;
    }

    void Awake()
    {
        if (s_instance != null && s_instance != this) { Destroy(gameObject); return; }
        s_instance = this;
        Init();
    }

    void OnDestroy() { if (s_instance == this) s_instance = null; }

    bool m_initialized;
    void Init()
    {
        if (m_initialized) return;
        m_initialized = true;

        m_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        if (slotTransforms == null || slotTransforms.Length < MaxSlots)
            System.Array.Resize(ref slotTransforms, MaxSlots);

        bool missing = false;
        foreach (RectTransform t in slotTransforms) if (t == null) missing = true;
        if (missing) BuildDefaultSlots();
    }

    void BuildDefaultSlots()
    {
        Canvas canvas = GetComponentInChildren<Canvas>();
        if (canvas == null)
        {
            GameObject canvasGo = new GameObject("ScoreboardCanvas", typeof(RectTransform));
            canvasGo.transform.SetParent(transform, false);
            canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
        }

        for (int i = 0; i < MaxSlots; i++)
        {
            if (slotTransforms[i] != null) continue;
            RectTransform slot = new GameObject("Slot " + (i + 1), typeof(RectTransform)).GetComponent<RectTransform>();
            slot.SetParent(canvas.transform, false);
            slot.anchorMin = slot.anchorMax = new Vector2(1f, 1f);
            slot.pivot = new Vector2(1f, 1f);
            slot.sizeDelta = new Vector2(380f, 60f);
            slot.anchoredPosition = new Vector2(-10f, -10f - i * 65f);
            slotTransforms[i] = slot;
        }
    }

    void Add(NetPlayer player)
    {
        if (player == null || m_texts.ContainsKey(player)) return;

        GameObject go = new GameObject("PlayerText", typeof(RectTransform));
        Text text = go.AddComponent<Text>();
        text.font = m_font;
        text.fontSize = fontSize;
        text.alignment = TextAnchor.UpperRight;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        go.AddComponent<Outline>().effectColor = Color.black;

        m_texts[player] = text;
        PlaceText(player, text);
        Refresh(player, text);
    }

    void Remove(NetPlayer player)
    {
        Text text;
        if (m_texts.TryGetValue(player, out text))
        {
            if (text != null) Destroy(text.gameObject);
            m_texts.Remove(player);
        }
    }

    void PlaceText(NetPlayer player, Text text)
    {
        int slot = Mathf.Clamp(player.slot, 0, MaxSlots - 1);
        RectTransform rt = text.rectTransform;
        rt.SetParent(slotTransforms[slot], false);
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        text.color = slotColors[slot % slotColors.Length];
    }

    void Refresh(NetPlayer player, Text text)
    {
        string name = string.IsNullOrEmpty(player.playerName) ? "Player " + (player.slot + 1) : player.playerName;
        text.text = "P" + (player.slot + 1) + "  " + name + (player.isMine ? " (you)" : "") +
                    "\nKills: " + player.kills + "   Deaths: " + player.deaths + "   HP: " + player.health;
    }

    void LateUpdate()
    {
        foreach (KeyValuePair<NetPlayer, Text> kv in m_texts)
        {
            if (kv.Key == null || kv.Value == null) continue;
            if (kv.Value.rectTransform.parent != slotTransforms[Mathf.Clamp(kv.Key.slot, 0, MaxSlots - 1)])
                PlaceText(kv.Key, kv.Value);
            Refresh(kv.Key, kv.Value);
        }
    }
}
