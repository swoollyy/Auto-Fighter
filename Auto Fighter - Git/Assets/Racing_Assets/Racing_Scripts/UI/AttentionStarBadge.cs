using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Corner alert for the Quests and Inventory buttons: a red 10-point star,
/// black then white outline, yellow exclamation.
/// </summary>
[DisallowMultipleComponent]
public sealed class AttentionStarBadge : MonoBehaviour
{
    public static bool QuestAlert { get; private set; }
    public static bool InventoryAlert { get; private set; }
    public static event Action Changed;

    static bool _gaveQuestAlert;
    static readonly HashSet<RacingQuestRunItem> AnnouncedItems = new HashSet<RacingQuestRunItem>();
    static Sprite _sprite;

    const int Prongs = 10;
    const int TexSize = 128;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStaticsForPlayMode()
    {
        QuestAlert = false;
        InventoryAlert = false;
        _gaveQuestAlert = false;
        AnnouncedItems.Clear();
        Changed = null;
        _sprite = null;
    }

    /// <summary>Play Mode wipe. Alerts come back the next time a quest or item is actually new.</summary>
    public static void ResetForNewSession()
    {
        _gaveQuestAlert = false;
        AnnouncedItems.Clear();
        bool changed = QuestAlert || InventoryAlert;
        QuestAlert = false;
        InventoryAlert = false;
        if (changed)
            Changed?.Invoke();
    }

    /// <summary>The quest board just became available. One alert until the panel is opened.</summary>
    public static void NotifyQuestsAvailable()
    {
        if (_gaveQuestAlert) return;
        _gaveQuestAlert = true;
        if (QuestPanelIsOpen()) return;
        SetQuest(true);
    }

    /// <summary>A quest just finished.</summary>
    public static void NotifyQuestCompleted()
    {
        if (QuestPanelIsOpen()) return;
        SetQuest(true);
    }

    public static void AcknowledgeQuests()
    {
        _gaveQuestAlert = true;
        SetQuest(false);
    }

    /// <summary>An item just became something the player can take out of the bag.</summary>
    public static void NotifyNewItem(RacingQuestRunItem item)
    {
        if (item == RacingQuestRunItem.None) return;
        if (!AnnouncedItems.Add(item)) return;

        var panel = FindObjectOfType<RacingRunInventoryPanelUI>(true);
        if (panel != null && panel.IsPanelOpen) return;
        SetInventory(true);
    }

    static bool QuestPanelIsOpen()
    {
        var panel = FindObjectOfType<RacingQuestsPanelUI>(true);
        return panel != null && panel.IsPanelOpen;
    }

    public static void AcknowledgeInventory()
    {
        SetInventory(false);
    }

    public static AttentionStarBadge Create(Transform button)
    {
        if (button == null) return null;

        var existing = button.GetComponentInChildren<AttentionStarBadge>(true);
        if (existing != null) return existing;

        var go = new GameObject("Attention Star", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(AttentionStarBadge));
        go.transform.SetParent(button, false);
        go.transform.SetAsLastSibling();

        var rt = (RectTransform)go.transform;
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0.28f, 0.72f);
        rt.sizeDelta = new Vector2(22f, 22f);
        rt.anchoredPosition = Vector2.zero;
        rt.localScale = Vector3.one;

        var image = go.GetComponent<Image>();
        image.sprite = SharedSprite();
        image.color = Color.white;
        image.raycastTarget = false;
        image.preserveAspect = true;
        image.maskable = false;

        var badge = go.GetComponent<AttentionStarBadge>();
        go.SetActive(false);
        return badge;
    }

    public void SetVisible(bool visible)
    {
        if (gameObject.activeSelf != visible)
            gameObject.SetActive(visible);
    }

    static void SetQuest(bool value)
    {
        if (QuestAlert == value) return;
        QuestAlert = value;
        Changed?.Invoke();
    }

    static void SetInventory(bool value)
    {
        if (InventoryAlert == value) return;
        InventoryAlert = value;
        Changed?.Invoke();
    }

    static Sprite SharedSprite()
    {
        if (_sprite != null) return _sprite;

        var tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, false)
        {
            name = "AttentionStar",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        var black = BuildStar(1f);
        var white = BuildStar(0.82f);
        var red = BuildStar(0.64f);
        var pixels = new Color32[TexSize * TexSize];
        var clear = new Color32(0, 0, 0, 0);
        var blackC = new Color32(8, 8, 8, 255);
        var whiteC = new Color32(245, 245, 245, 255);
        var redC = new Color32(214, 18, 28, 255);
        var yellowC = new Color32(255, 220, 32, 255);
        float half = (TexSize - 1) * 0.5f;
        float radius = TexSize * 0.46f;

        for (int y = 0; y < TexSize; y++)
        {
            for (int x = 0; x < TexSize; x++)
            {
                int insideBlack = 0;
                int insideWhite = 0;
                int insideRed = 0;
                int insideMark = 0;
                const int samples = 2;
                for (int sy = 0; sy < samples; sy++)
                {
                    for (int sx = 0; sx < samples; sx++)
                    {
                        float px = x + (sx + 0.5f) / samples;
                        float py = y + (sy + 0.5f) / samples;
                        var p = new Vector2((px - half) / radius, (py - half) / radius);
                        if (InsideExclamation(p)) insideMark++;
                        else if (Contains(red, p)) insideRed++;
                        else if (Contains(white, p)) insideWhite++;
                        else if (Contains(black, p)) insideBlack++;
                    }
                }

                int total = samples * samples;
                int covered = insideMark + insideRed + insideWhite + insideBlack;
                if (covered == 0)
                {
                    pixels[y * TexSize + x] = clear;
                    continue;
                }

                Color32 rgb = insideMark > 0 ? yellowC
                    : insideRed > 0 ? redC
                    : insideWhite > 0 ? whiteC
                    : blackC;
                rgb.a = (byte)Mathf.Clamp(Mathf.RoundToInt(255f * covered / total), 0, 255);
                pixels[y * TexSize + x] = rgb;
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        _sprite = Sprite.Create(tex, new Rect(0f, 0f, TexSize, TexSize), new Vector2(0.5f, 0.5f), TexSize);
        _sprite.name = "AttentionStar";
        _sprite.hideFlags = HideFlags.HideAndDontSave;
        return _sprite;
    }

    static Vector2[] BuildStar(float scale)
    {
        int count = Prongs * 2;
        var pts = new Vector2[count];
        float step = Mathf.PI * 2f / count;
        float rot = -Mathf.PI * 0.5f;
        const float inner = 0.36f;
        for (int i = 0; i < count; i++)
        {
            float ang = rot + step * i;
            float r = ((i & 1) == 0 ? 1f : inner) * scale;
            pts[i] = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * r;
        }
        return pts;
    }

    static bool Contains(Vector2[] poly, Vector2 p)
    {
        bool inside = false;
        for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
        {
            Vector2 a = poly[i];
            Vector2 b = poly[j];
            if ((a.y > p.y) == (b.y > p.y)) continue;
            float t = (p.y - a.y) / (b.y - a.y);
            if (p.x < a.x + (b.x - a.x) * t)
                inside = !inside;
        }
        return inside;
    }

    static bool InsideExclamation(Vector2 p)
    {
        bool bar = Mathf.Abs(p.x) <= 0.075f && p.y >= -0.02f && p.y <= 0.40f;
        float dx = p.x;
        float dy = p.y + 0.28f;
        bool dot = dx * dx + dy * dy <= 0.075f * 0.075f;
        return bar || dot;
    }
}
