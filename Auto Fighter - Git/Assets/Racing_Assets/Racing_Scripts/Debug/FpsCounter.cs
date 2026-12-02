using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Play-mode FPS readout. Press C to show or hide it. Created automatically; no scene setup.
/// Uses unscaled time so a pause or slow-mo does not fake a low frame rate.
/// </summary>
public sealed class FpsCounter : MonoBehaviour
{
    private const KeyCode ToggleKey = KeyCode.C;
    private const float SampleWindow = 0.25f;

    private static FpsCounter _instance;

    private bool _visible = true;
    private int _frames;
    private float _accum;
    private float _minDelta = float.MaxValue;
    private float _displayFps;
    private float _displayMs;
    private float _displayWorstMs;
    private GUIStyle _style;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        Ensure();
    }

    private static void OnSceneLoaded(Scene _, LoadSceneMode __) => Ensure();

    private static void Ensure()
    {
        if (_instance != null)
            return;

        var go = new GameObject(nameof(FpsCounter));
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<FpsCounter>();
    }

    private void OnDestroy()
    {
        if (_instance == this)
            _instance = null;
    }

    private void Update()
    {
        if (Input.GetKeyDown(ToggleKey))
            _visible = !_visible;

        if (!_visible)
            return;

        float dt = Time.unscaledDeltaTime;
        if (dt <= 0f)
            return;

        _frames++;
        _accum += dt;
        if (dt < _minDelta)
            _minDelta = dt;

        if (_accum < SampleWindow)
            return;

        _displayFps = _frames / _accum;
        _displayMs = (_accum / _frames) * 1000f;
        _displayWorstMs = _minDelta * 1000f;
        _frames = 0;
        _accum = 0f;
        _minDelta = float.MaxValue;
    }

    private void OnGUI()
    {
        if (!_visible || !Application.isPlaying)
            return;

        if (_style == null)
        {
            _style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperLeft,
                richText = false
            };
        }

        string text = _displayFps <= 0f
            ? "FPS  --\nms   --\nC hides"
            : $"{_displayFps:0} FPS\n{_displayMs:0.0} ms   worst {_displayWorstMs:0.0}\nC hides";

        _style.normal.textColor = ColorForFps(_displayFps);

        const float width = 220f;
        const float height = 62f;
        float x = Screen.width - width - 12f;
        var rect = new Rect(x, 10f, width, height);

        int previousDepth = GUI.depth;
        GUI.depth = -1000;
        Color previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.55f);
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = previous;
        GUI.Label(new Rect(rect.x + 8f, rect.y + 4f, width - 12f, height - 8f), text, _style);
        GUI.depth = previousDepth;
    }

    private static Color ColorForFps(float fps)
    {
        if (fps <= 0f)
            return Color.white;
        if (fps >= 55f)
            return new Color(0.45f, 1f, 0.45f);
        if (fps >= 30f)
            return new Color(1f, 0.85f, 0.25f);
        return new Color(1f, 0.35f, 0.3f);
    }
}
