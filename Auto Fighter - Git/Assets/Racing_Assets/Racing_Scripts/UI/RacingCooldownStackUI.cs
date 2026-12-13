using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Stack of text boxes above the health bar. Each live ability cooldown gets a box.
/// The cooldown that started most recently sits on top.
/// </summary>
[DisallowMultipleComponent]
public class RacingCooldownStackUI : MonoBehaviour
{
    const float RowPadX = 8f;
    const float RowPadY = 3f;
    const float RowGap = 3f;
    const float GapAboveHealth = 4f;
    const float MinShownSeconds = 0.05f;
    // A turret shot interval is a fire rate, not a wait the player reads.
    const float MinTurretDurationToShow = 0.75f;

    struct Sample
    {
        public string id;
        public string label;
        public float remaining;
    }

    sealed class Row
    {
        public string id;
        public RectTransform rect;
        public TMP_Text text;
        public float startedAt;
        public float lastRemaining;
        public string shown;
    }

    readonly List<Sample> _samples = new List<Sample>(8);
    readonly List<Row> _rows = new List<Row>(8);
    readonly List<Row> _order = new List<Row>(8);

    RectTransform _rect;
    TMP_FontAsset _font;
    Material _fontMaterial;
    float _fontSize = 13f;
    Sprite _boxSprite;
    CoinCollectingFriend _friend;
    int _friendCarId;
    float _nextFriendSearch;

    public void Refresh(CarController car, RectTransform healthBar, TMP_Text healthText)
    {
        if (_rect == null)
            _rect = (RectTransform)transform;

        if (car == null || healthBar == null)
        {
            HideAll();
            return;
        }

        CopyFont(healthText);
        if (_boxSprite == null)
        {
            Image barImage = healthBar.GetComponent<Image>();
            if (barImage != null)
                _boxSprite = barImage.sprite;
        }

        Collect(car);
        SyncRows();
        Layout(healthBar, healthText);
    }

    void HideAll()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].rect != null)
                _rows[i].rect.gameObject.SetActive(false);
        }
        if (_rect != null)
            _rect.sizeDelta = Vector2.zero;
    }

    void CopyFont(TMP_Text healthText)
    {
        if (healthText == null)
            return;
        _font = healthText.font;
        _fontMaterial = healthText.fontSharedMaterial;
        if (healthText.fontSize > 1f)
            _fontSize = Mathf.Max(12f, healthText.fontSize);
    }

    void Collect(CarController car)
    {
        _samples.Clear();

        if (car.IsBoostUnlocked && car.BoostCooldownRemaining > MinShownSeconds)
            Add("boost", "Boost", car.BoostCooldownRemaining);

        if (car.IsDriftUnlocked && car.DriftBoostCooldownRemaining > MinShownSeconds)
            Add("drift", "Drift Boost", car.DriftBoostCooldownRemaining);

        CoinCollectingFriend friend = FriendFor(car);
        if (friend != null && friend.CollectionCooldownRemaining > MinShownSeconds)
            Add("compadre", "Coin Compadre", friend.CollectionCooldownRemaining);

        CarForcefield field = car.GetComponent<CarForcefield>();
        if (field != null && field.CooldownHudVisible)
            Add("forcefield", "Forcefield", field.CooldownRemaining);

        GrappleHook hook = car.GetComponent<GrappleHook>();
        if (hook != null && hook.CooldownHudVisible)
            Add("grapple", "Grapple", hook.CooldownRemaining);

        CarTurretController turret = car.GetComponentInChildren<CarTurretController>(true);
        if (turret != null
            && turret.isActiveAndEnabled
            && turret.CooldownDuration >= MinTurretDurationToShow
            && turret.CooldownRemaining > MinShownSeconds)
            Add("turret", "Turret", turret.CooldownRemaining);
    }

    CoinCollectingFriend FriendFor(CarController car)
    {
        int id = car.GetInstanceID();
        if (_friendCarId != id)
        {
            _friend = null;
            _friendCarId = id;
            _nextFriendSearch = 0f;
        }

        if (_friend != null)
            return _friend;
        if (Time.unscaledTime < _nextFriendSearch)
            return null;

        _nextFriendSearch = Time.unscaledTime + 0.5f;
        _friend = car.GetComponentInChildren<CoinCollectingFriend>(true);
        if (_friend == null)
            _friend = FindObjectOfType<CoinCollectingFriend>();
        return _friend;
    }

    void Add(string id, string label, float remaining)
    {
        _samples.Add(new Sample { id = id, label = label, remaining = remaining });
    }

    void SyncRows()
    {
        float now = Time.unscaledTime;

        for (int i = 0; i < _samples.Count; i++)
        {
            Sample sample = _samples[i];
            Row row = FindRow(sample.id);
            if (row == null)
            {
                row = CreateRow(sample.id);
                row.startedAt = now;
                row.lastRemaining = sample.remaining;
                _rows.Add(row);
            }
            else if (sample.remaining > row.lastRemaining + 0.12f)
            {
                // Used again while a previous timer was still up. That makes it the newest.
                row.startedAt = now;
            }

            row.lastRemaining = sample.remaining;
            string text = sample.label + "  " + sample.remaining.ToString("0.0") + "s";
            if (row.shown != text)
            {
                row.shown = text;
                row.text.text = text;
                ResizeRow(row);
            }
            if (!row.rect.gameObject.activeSelf)
                row.rect.gameObject.SetActive(true);
        }

        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            if (SampleIndex(_rows[i].id) >= 0)
                continue;
            _rows[i].rect.gameObject.SetActive(false);
        }
    }

    int SampleIndex(string id)
    {
        for (int i = 0; i < _samples.Count; i++)
        {
            if (_samples[i].id == id)
                return i;
        }
        return -1;
    }

    Row FindRow(string id)
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].id == id)
                return _rows[i];
        }
        return null;
    }

    Row CreateRow(string id)
    {
        var go = new GameObject("Cooldown " + id, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        go.transform.SetParent(transform, false);

        var rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 0f);
        rect.pivot = new Vector2(0f, 0f);

        var image = go.GetComponent<Image>();
        image.sprite = _boxSprite;
        image.type = _boxSprite != null ? Image.Type.Sliced : Image.Type.Simple;
        image.color = new Color(0.04f, 0.05f, 0.07f, 0.82f);
        image.raycastTarget = false;

        var textGo = new GameObject("Label", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var textRt = (RectTransform)textGo.transform;
        textRt.anchorMin = Vector2.zero;
        textRt.anchorMax = Vector2.one;
        textRt.offsetMin = new Vector2(RowPadX, RowPadY);
        textRt.offsetMax = new Vector2(-RowPadX, -RowPadY);

        var text = textGo.AddComponent<TextMeshProUGUI>();
        if (_font != null)
            text.font = _font;
        if (_fontMaterial != null)
            text.fontSharedMaterial = _fontMaterial;
        text.fontSize = _fontSize;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Overflow;

        return new Row { id = id, rect = rect, text = text };
    }

    void ResizeRow(Row row)
    {
        row.text.ForceMeshUpdate();
        Vector2 preferred = row.text.GetPreferredValues(row.text.text);
        row.rect.sizeDelta = new Vector2(preferred.x + RowPadX * 2f, preferred.y + RowPadY * 2f);
    }

    void Layout(RectTransform healthBar, TMP_Text healthText)
    {
        _order.Clear();
        for (int i = 0; i < _rows.Count; i++)
        {
            if (_rows[i].rect.gameObject.activeSelf)
                _order.Add(_rows[i]);
        }

        if (_order.Count == 0)
        {
            _rect.sizeDelta = Vector2.zero;
            return;
        }

        // Oldest sits against the health bar. Newest is the top of the stack.
        _order.Sort((a, b) => a.startedAt.CompareTo(b.startedAt));

        float y = 0f;
        float width = 0f;
        for (int i = 0; i < _order.Count; i++)
        {
            RectTransform row = _order[i].rect;
            row.anchoredPosition = new Vector2(0f, y);
            y += row.sizeDelta.y + RowGap;
            if (row.sizeDelta.x > width)
                width = row.sizeDelta.x;
        }

        y -= RowGap;
        _rect.sizeDelta = new Vector2(width, Mathf.Max(0f, y));

        _rect.anchorMin = healthBar.anchorMin;
        _rect.anchorMax = healthBar.anchorMax;
        _rect.pivot = new Vector2(0f, 0f);

        Vector2 barSize = healthBar.rect.size;
        float barTop = healthBar.anchoredPosition.y + (1f - healthBar.pivot.y) * barSize.y;
        float textOverflow = TextOverflowAboveBar(healthBar, healthText);
        _rect.anchoredPosition = new Vector2(healthBar.anchoredPosition.x, barTop + textOverflow + GapAboveHealth);

        int barSibling = healthBar.GetSiblingIndex();
        if (_rect.GetSiblingIndex() < barSibling)
            _rect.SetSiblingIndex(barSibling + 1);
    }

    static float TextOverflowAboveBar(RectTransform bar, TMP_Text healthText)
    {
        if (healthText == null)
            return 0f;

        RectTransform textRt = healthText.rectTransform;
        Vector2 barSize = bar.rect.size;
        float anchorY = Mathf.Lerp(0f, barSize.y, textRt.anchorMin.y);
        float textTop = anchorY + textRt.anchoredPosition.y + (1f - textRt.pivot.y) * textRt.rect.height;
        return Mathf.Max(0f, textTop - barSize.y);
    }
}
