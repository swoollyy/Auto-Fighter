using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

public class RacingSkillUIEntry : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    [Header("UI")]
    [SerializeField] private TMP_Text nameText;
    [SerializeField] private TMP_Text descText;
    [SerializeField] private TMP_Text levelText;
    [SerializeField] private TMP_Text effectText;
    [SerializeField] private TMP_Text costText;
    [SerializeField] private Button buyButton; // disabled (buy in detail panel)

    [SerializeField] private Image button; // disabled (buy in detail panel)

    [SerializeField] private Color affordableColor = Color.green;
    [SerializeField] private Color unaffordableColor = Color.red;
    [SerializeField] private Color maxedColor = new Color(0.7f, 0.7f, 0.7f, 1f);

    private SkillDefinition def;
    private RacingSkillTreeManager mgr;
    private TMP_Text nodeButtonLabel;

    public System.Action<SkillDefinition> Hovered;
    public System.Action<SkillDefinition> Unhovered;
    public System.Action<SkillDefinition> Clicked;

    public SkillDefinition GetDefinition() => def;

    public void Bind(SkillDefinition definition, RacingSkillTreeManager manager)
    {
        def = definition;
        mgr = manager;

        CacheNodeButtonLabel();
        SetNodeButtonLabel(def != null ? def.displayName : string.Empty);

        if (nameText) nameText.text = def.displayName;
        if (descText) descText.text = def.description;

        if (buyButton)
        {
            buyButton.onClick.RemoveAllListeners();
            buyButton.interactable = false;
            buyButton.gameObject.SetActive(false);
        }

        var rootBtn = GetComponent<Button>();
        if (rootBtn)
        {
            // Critical for controller-cursor behavior: prevent Unity from auto-targeting
            // neighboring selectables ("nearest button") when submit/click focus shifts.
            var nav = rootBtn.navigation;
            nav.mode = Navigation.Mode.None;
            rootBtn.navigation = nav;

            rootBtn.onClick.RemoveAllListeners();
            rootBtn.onClick.AddListener(() => { if (def != null) Clicked?.Invoke(def); });
        }

        // TMP often has Raycast Target on by default → steals hits from overlapping skill nodes / wrong pick order.
        foreach (var tmp in GetComponentsInChildren<TMPro.TMP_Text>(true))
        {
            if (tmp != null) tmp.raycastTarget = false;
        }

        // Extra decorative Image: must not steal rays from the Button's targetGraphic.
        if (button != null && rootBtn != null && rootBtn.targetGraphic != button)
            button.raycastTarget = false;

        Refresh();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (def != null) Hovered?.Invoke(def);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (def != null) Unhovered?.Invoke(def);
    }

    public void NotifyHovered()
    {
        if (def != null) Hovered?.Invoke(def);
    }

    private void CacheNodeButtonLabel()
    {
        if (nodeButtonLabel != null) return;
        var rootBtn = GetComponent<Button>();
        if (rootBtn == null) return;

        TMP_Text[] labels = rootBtn.GetComponentsInChildren<TMP_Text>(true);
        for (int i = 0; i < labels.Length; i++)
        {
            TMP_Text candidate = labels[i];
            if (candidate == null) continue;
            if (nameText != null && candidate == nameText) continue;
            if (descText != null && candidate == descText) continue;
            if (levelText != null && candidate == levelText) continue;
            if (effectText != null && candidate == effectText) continue;
            if (costText != null && candidate == costText) continue;

            nodeButtonLabel = candidate;
            break;
        }
    }

    private void SetNodeButtonLabel(string labelText)
    {
        if (nodeButtonLabel == null) return;
        nodeButtonLabel.text = labelText ?? string.Empty;
    }

    public void Refresh()
    {
        if (!def || mgr == null) return;

        int lvl = mgr.GetLevel(def.type);
        bool isMaxed = lvl >= def.maxLevel;

        if (levelText) levelText.text = $"Lv {lvl}/{def.maxLevel}";
        if (effectText) effectText.text = $"Effect: {FormatEffect(def.type)}";

        if (!costText) return;

        if (isMaxed)
        {
            costText.text = "Maxed";
            costText.color = maxedColor;
            return;
        }

        // Show cost with currency type
        int cost = mgr.GetNextLevelCostSmart(def.type);
        string currencyName = mgr.GetCurrencyNameForSkill(def.type);
        costText.text = $"{cost} {currencyName}";

        // Color based on affordability
        bool canAfford = mgr.CanAffordNextLevel(def.type);
        costText.color = canAfford ? affordableColor : unaffordableColor;
    }

    public void ColorChange()
    {
        if (!def || mgr == null) return;

        int lvl = mgr.GetLevel(def.type);
        bool isMaxed = lvl >= def.maxLevel;

        if (button)
        {
            if (isMaxed)
            {
                button.color = maxedColor;
            }
            else
            {
                // Use smart affordability check
                bool canAfford = mgr.CanAffordNextLevel(def.type);
                button.color = canAfford ? affordableColor : unaffordableColor;
            }
        }
    }

    public void LateUpdate()
    {
        ColorChange();
    }

    private int GetRelevantCurrency()
    {
        if (mgr == null || def == null) return 0;
        return def.usesSprockets ? mgr.Sprockets : mgr.Currency;
    }

    private string FormatEffect(SkillType type)
    {
        var mgr = RacingSkillTreeManager.Instance;
        if (mgr == null) return "x1";

        switch (type)
        {
            case SkillType.Acceleration: return $"x{mgr.GetAccelerationMultiplier():0.##}";
            case SkillType.MaxSpeed: return $"x{mgr.GetMaxSpeedMultiplier():0.##}";
            case SkillType.FuelEfficiency: return $"x{mgr.GetFuelEfficiencyMultiplier():0.##}";
            case SkillType.SteeringResponsiveness: return $"x{mgr.GetSteeringMultiplier():0.##}";
            case SkillType.CoinSpawnRate_Add:
            case SkillType.CoinSpawnRate_Mul:
                return $"Spawn x{mgr.GetCoinSpawnRateMultiplier():0.##}";
            case SkillType.CoinDoubleChance_Add:
            case SkillType.CoinDoubleChance_Mul:
                return $"Double {(mgr.GetCoinDoubleChance() * 100f):0.#}%";
            default:
                return "x1";
        }
    }
}