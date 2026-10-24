using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// A dot in the middle of the screen (the crosshair), so you can see where you aim when you click or grab
/// something (the paper corners, the plate, the Robot's hand...).
///
/// No setup: it creates itself when the game starts and stays between the scenes.
/// It shows only while a toy is playing (the mouse is locked and the toy is alive and standing),
/// so it is not drawn in the menu or in the lobby.
///
/// The dot gets BIGGER and GREEN when the Left mouse button can reach something: an object on the Player's
/// "Interactable Layer", within the Player's "Interact Range", that has an OnInteract method.
/// (It reads those two values from the Player, so it shows exactly what the click reaches.)
/// If the dot does not turn green on something that should work, the Layer is wrong or you are too far.
///
/// If you want to change the size or the colors, add this script by hand to an empty object in the FIRST scene
/// (the menu scene) and edit the values there. Only one crosshair lives at a time.
/// </summary>
public class Crosshair : MonoBehaviour
{
    private static Crosshair instance;

    [Header("Dot (size in pixels at 720p height, it scales with the screen)")]
    [SerializeField] private float dotSize = 6f;
    [SerializeField] private float aimingSize = 11f;
    [SerializeField] private Color normalColor = new Color(1f, 1f, 1f, 0.9f);
    [SerializeField] private Color aimingColor = new Color(0.45f, 1f, 0.5f, 1f);
    [Tooltip("The dark border around the dot, so it is visible on any background")]
    [SerializeField] private float outline = 1.5f;

    [Header("Highlight")]
    [Tooltip("ON: the dot turns green when you aim at something you can click")]
    [SerializeField] private bool highlightInteractables = true;
    [Tooltip("Used only if the Player's Interact Range can't be read")]
    [SerializeField] private float fallbackRange = 2f;

    // The Player's private settings (the click uses them). Read once, so the dot matches the real click
    private static readonly FieldInfo layerField =
        typeof(Player).GetField("interactableLayer", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo rangeField =
        typeof(Player).GetField("interactRange", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly Dictionary<Type, bool> receiverCache = new Dictionary<Type, bool>();
    private static readonly List<MonoBehaviour> buffer = new List<MonoBehaviour>();

    private Player localPlayer;
    private Camera localCamera;
    private Texture2D circle;
    private bool visible;
    private bool aimingAtInteractable;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoCreate()
    {
        if (instance != null) return;
        if (FindFirstObjectByType<Crosshair>() != null) return; // one was added by hand

        GameObject go = new GameObject("Crosshair (auto)");
        go.AddComponent<Crosshair>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(this); // only one crosshair
            return;
        }

        instance = this;
        if (transform.parent == null) DontDestroyOnLoad(gameObject);
    }

    private void OnDestroy()
    {
        if (instance == this) instance = null;
        if (circle != null) Destroy(circle);
    }

    private void Update()
    {
        visible = false;
        aimingAtInteractable = false;

        NetworkManager nm = NetworkManager.Singleton;
        if (nm == null || !nm.IsListening || nm.LocalClient == null || nm.LocalClient.PlayerObject == null) return;

        // Only while the mouse is locked (Esc frees it)
        if (Cursor.lockState != CursorLockMode.Locked) return;

        // The toy of this player (it can change when a new scene loads)
        GameObject toy = nm.LocalClient.PlayerObject.gameObject;
        if (localPlayer == null || localPlayer.gameObject != toy)
        {
            localPlayer = toy.GetComponent<Player>();
            localCamera = null;
        }

        // Alive, standing, and in control (not dead, not playing dead, not caught)
        if (localPlayer == null || !localPlayer.CanAct) return;

        visible = true;
        if (highlightInteractables) aimingAtInteractable = CheckInteractable();
    }

    // Does the click reach something right now? The same ray the Player uses for the Interact
    private bool CheckInteractable()
    {
        if (localCamera == null || !localCamera.enabled)
            localCamera = localPlayer.GetComponentInChildren<Camera>();
        if (localCamera == null) return false;

        LayerMask mask = ~0;
        float range = fallbackRange;
        if (layerField != null) mask = (LayerMask)layerField.GetValue(localPlayer);
        if (rangeField != null) range = (float)rangeField.GetValue(localPlayer);

        Transform cam = localCamera.transform;
        if (!Physics.Raycast(cam.position, cam.forward, out RaycastHit hit, range, mask)) return false;

        return HasInteractReceiver(hit.collider.gameObject);
    }

    // The click calls "OnInteract" on the object that has the collider. Does that object have such a method?
    private static bool HasInteractReceiver(GameObject go)
    {
        go.GetComponents(buffer);

        for (int i = 0; i < buffer.Count; i++)
        {
            MonoBehaviour behaviour = buffer[i];
            if (behaviour == null) continue;

            Type type = behaviour.GetType();
            if (!receiverCache.TryGetValue(type, out bool has))
            {
                try
                {
                    has = type.GetMethod("OnInteract",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null;
                }
                catch (AmbiguousMatchException)
                {
                    has = true; // the method exists (it has more than one version)
                }
                receiverCache[type] = has;
            }

            if (has) return true;
        }
        return false;
    }

    private void OnGUI()
    {
        if (!visible || Event.current.type != EventType.Repaint) return;

        if (circle == null) circle = MakeCircle(64);

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts scale the matrix

        float scale = Mathf.Max(0.75f, Screen.height / 720f);
        float size = (aimingAtInteractable ? aimingSize : dotSize) * scale;
        float border = outline * scale;
        float cx = Screen.width * 0.5f;
        float cy = Screen.height * 0.5f;

        // The dark border
        GUI.color = new Color(0f, 0f, 0f, 0.75f);
        GUI.DrawTexture(new Rect(cx - size * 0.5f - border, cy - size * 0.5f - border, size + border * 2f, size + border * 2f), circle);

        // The dot
        GUI.color = aimingAtInteractable ? aimingColor : normalColor;
        GUI.DrawTexture(new Rect(cx - size * 0.5f, cy - size * 0.5f, size, size), circle);

        GUI.color = Color.white;
    }

    // A white circle with a soft edge (the color is set when it is drawn)
    private static Texture2D MakeCircle(int resolution)
    {
        Texture2D tex = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.HideAndDontSave
        };

        float radius = resolution * 0.5f;
        Color32[] pixels = new Color32[resolution * resolution];

        for (int y = 0; y < resolution; y++)
        {
            for (int x = 0; x < resolution; x++)
            {
                float dx = x + 0.5f - radius;
                float dy = y + 0.5f - radius;
                float distance = Mathf.Sqrt(dx * dx + dy * dy);
                float alpha = Mathf.Clamp01((radius - distance) / 1.5f); // soft edge

                pixels[y * resolution + x] = new Color32(255, 255, 255, (byte)(alpha * 255f));
            }
        }

        tex.SetPixels32(pixels);
        tex.Apply();
        return tex;
    }
}