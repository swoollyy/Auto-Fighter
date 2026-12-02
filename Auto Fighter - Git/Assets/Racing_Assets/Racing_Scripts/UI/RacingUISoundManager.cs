using FMODUnity;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// One-shot FMOD hub. Assign events here and call Play* — do not add a Studio Event Emitter per sound.
/// Emitters are only for looping / world-attached audio.
/// </summary>
[DefaultExecutionOrder(-50)]
[DisallowMultipleComponent]
public class RacingUISoundManager : MonoBehaviour
{
    public static RacingUISoundManager Instance { get; private set; }

    [Header("UI")]
    [SerializeField] private EventReference hoverEvent;
    [SerializeField] private EventReference purchaseEvent;
    [SerializeField] private EventReference unableToPurchaseEvent;

    [Header("Coins")]
    [SerializeField] private EventReference coinCollectEvent;
    [SerializeField] private EventReference coinDepositEvent;
    [SerializeField] private EventReference runCompleteCoinEvent;

    [Header("Goo Iris")]
    [SerializeField] private EventReference gooStartEvent;
    [SerializeField] private EventReference gooPersistEvent;
    [SerializeField] private EventReference gooFinishEvent;

    [Header("Void Wall")]
    [Tooltip("Looping dread while looking back at the void. Leave empty to reuse Goo Persist.")]
    [SerializeField] private EventReference voidPersistEvent;

    [Header("Fuel")]
    [SerializeField] private EventReference outOfFuelEvent;

    public EventReference CoinCollectEvent => coinCollectEvent;
    public EventReference GooStartEvent => gooStartEvent;
    public EventReference GooPersistEvent => gooPersistEvent;
    public EventReference GooFinishEvent => gooFinishEvent;
    public EventReference VoidPersistEvent => voidPersistEvent;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstallFmodListenerHook()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        EnsureFmodListeners();
    }

    private static void OnSceneLoaded(Scene _, LoadSceneMode __) => EnsureFmodListeners();

    /// <summary>
    /// Player builds do not invent an FMOD listener. Without one, every 3D event
    /// is attenuated from the origin and the run is silent. The editor still sounds
    /// fine because content starts near that default listener.
    /// </summary>
    public static void EnsureFmodListeners()
    {
        AudioListener[] listeners = Object.FindObjectsOfType<AudioListener>(true);
        for (int i = 0; i < listeners.Length; i++)
        {
            AudioListener listener = listeners[i];
            if (listener == null) continue;
            if (listener.GetComponent<StudioListener>() != null) continue;
            listener.gameObject.AddComponent<StudioListener>();
        }
    }

    public static RacingUISoundManager Get()
    {
        if (Instance != null) return Instance;
        Instance = FindObjectOfType<RacingUISoundManager>();
        return Instance;
    }

    void Awake()
    {
        if (Instance && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    public void PlayHover() => Play(hoverEvent);

    public void PlayUnableToPurchase() => Play(unableToPurchaseEvent);

    public void PlayPurchaseSkill() => Play(purchaseEvent);

    public void PlayCoinCollect(Vector3 worldPos, float volume = 1f, float pitch = 1f)
    {
        Play(coinCollectEvent, worldPos, spatial: true, volume, pitch);
    }

    public void PlayCoinCollect(EventReference evt, Vector3 worldPos, float volume = 1f, float pitch = 1f)
    {
        Play(evt.IsNull ? coinCollectEvent : evt, worldPos, spatial: true, volume, pitch);
    }

    public void PlayCoinDeposit() => Play(coinDepositEvent);

    public void PlayRunCompleteCoin() => Play(runCompleteCoinEvent);

    public void PlayGooStart() => Play(gooStartEvent);

    public void PlayGooFinish() => Play(gooFinishEvent);

    public void PlayOutOfFuel() => Play(outOfFuelEvent);

    public static void Play(EventReference evt)
    {
        if (evt.IsNull) return;
        RuntimeManager.PlayOneShot(evt);
    }

    public static void Play(EventReference evt, Vector3 worldPos, bool spatial, float volume = 1f, float pitch = 1f)
    {
        if (evt.IsNull) return;

        bool useDefaults = Mathf.Approximately(volume, 1f) && Mathf.Approximately(pitch, 1f);
        if (useDefaults)
        {
            if (spatial) RuntimeManager.PlayOneShot(evt, worldPos);
            else RuntimeManager.PlayOneShot(evt);
            return;
        }

        try
        {
            var instance = RuntimeManager.CreateInstance(evt);
            if (spatial)
                instance.set3DAttributes(RuntimeUtils.To3DAttributes(worldPos));
            instance.setVolume(Mathf.Clamp01(volume));
            instance.setPitch(Mathf.Max(0.01f, pitch));
            instance.start();
            instance.release();
        }
        catch (EventNotFoundException)
        {
        }
    }
}
