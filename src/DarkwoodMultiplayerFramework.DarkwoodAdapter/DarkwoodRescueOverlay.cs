using UnityEngine;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

/// <summary>Screen-space strip anchored to the target in the game camera.</summary>
public sealed class DarkwoodRescueOverlay : MonoBehaviour
{
    private Camera? gameCamera;
    private GUIStyle? prompt;
    private Font? font;

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return;
        var runtime = DarkwoodAdapterRuntime.Instance;
        if (runtime == null || runtime.Combat == null || DarkwoodDownedPatch.AllDowned) return;
        var progress = runtime.LastRescueProgress;
        var target = progress.Active ? progress.TargetId : runtime.Combat.NearbyDowned;
        if (target < 0 || !runtime.TryGetKnownPlayerPosition(target, out var position)) return;
        if (gameCamera == null || !gameCamera.isActiveAndEnabled)
        {
            var main = Singleton<CamMain>.Instance;
            gameCamera = main != null ? main.GetComponent<Camera>() : Camera.main;
        }
        if (gameCamera == null) return;
        var screen = gameCamera.WorldToScreenPoint(position);
        if (screen.z <= 0f || screen.x < 0f || screen.y < 0f || screen.x > Screen.width || screen.y > Screen.height) return;

        var scale = Mathf.Clamp(Screen.height / 900f, 0.85f, 1.6f);
        var width = Mathf.Round(52f * scale);
        var height = Mathf.Round(9.6f * scale);
        var x = Mathf.Round(Mathf.Clamp(screen.x - width * 0.5f, 4f, Screen.width - width - 4f));
        var y = Mathf.Round(Mathf.Max(4f, Screen.height - screen.y - 66f * scale));
        var color = GUI.color;
        var depth = GUI.depth;
        try
        {
            GUI.depth = -100;
            if (!progress.Active)
            {
                if (prompt == null)
                {
                    font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "SimHei", "Arial" }, 16);
                    prompt = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, font = font };
                    prompt.normal.textColor = Color.white;
                }
                prompt.fontSize = Mathf.RoundToInt(15f * scale);
                var labelWidth = Mathf.Round(82f * scale);
                var labelX = Mathf.Round(Mathf.Clamp(screen.x - labelWidth * 0.5f, 4f, Screen.width - labelWidth - 4f));
                var label = new Rect(labelX, y - 6f * scale, labelWidth, 28f * scale);
                GUI.color = new Color(0f, 0f, 0f, 0.85f);
                GUI.DrawTexture(label, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(label, DarkwoodMultiplayerPanel.English ? "F - Rescue" : "按F救援", prompt);
                return;
            }

            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(x, y, width, height), Texture2D.whiteTexture);
            var fill = Mathf.Round((width - 4f) * Mathf.Clamp01(progress.Progress));
            if (fill > 0f)
            {
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(x + 2f, y + 2f, fill, height - 4f), Texture2D.whiteTexture);
            }
        }
        finally
        {
            GUI.color = color;
            GUI.depth = depth;
        }
    }

    private void OnDestroy()
    {
        if (font != null) Destroy(font);
    }
}
