using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// The lobby "stage": every player who joined appears as a toy standing in front of the lobby camera,
/// with his name and READY / not ready above his head. Players are lined up from left to right (player 1 on the left),
/// centered around this object. Toys slide to their new place when somebody joins or leaves.
/// A toy that is READY plays its JUMP animation in a loop (the script never moves the toy up and down).
///
/// It only DRAWS what the LobbyManager already knows. It is not a network object (nothing to spawn or register):
/// every machine builds the same picture on its own.
///
/// Setup (Lobby scene):
///   - Put this on an empty GameObject placed on the floor where the toys should stand.
///   - Drag the lobby camera into "Lobby Camera". The toys line up facing it.
///   - Optional: drag a model for each toy into "Toy Models" (visual only, see the tooltip).
///     Empty = simple colored capsules.
/// </summary>
public class LobbyStage : MonoBehaviour
{
    private class Entry
    {
        public ulong id;
        public int slot;
        public GameObject go;
        public Vector3 basePos;
        public Animator[] animators;
    }

    [Header("Camera")]
    [Tooltip("The camera that looks at the toys. The toys face it and line up across its view")]
    [SerializeField] private Camera lobbyCamera;

    [Header("Toy models (VISUAL ONLY)")]
    [Tooltip("Slot 0 = Giraffe, 1 = Fairy, 2 = Robot, 3 = Bunny (player 1 gets slot 0, like in the game). " +
             "Use ONLY the visual model (mesh, materials, animator). NOT the real toy prefab: it has Netcode, Player and a camera. " +
             "Leave empty to use simple colored capsules.")]
    [SerializeField] private List<GameObject> toyModels = new List<GameObject>();

    [Header("Layout")]
    [Tooltip("Distance between two toys")]
    [SerializeField] private float spacing = 2f;
    [Tooltip("How fast a toy slides to its place")]
    [SerializeField] private float moveSpeed = 8f;
    [Tooltip("Height of the name above the floor")]
    [SerializeField] private float labelHeight = 2.1f;

    [Header("Ready animation (the Animator of each lobby model)")]
    [Tooltip("State names tried, in order, for the jump. The first one the lobby controller has is used")]
    [SerializeField] private string[] jumpStates = { "Jump", "Giraffe_Jump", "Fairy_Jump_Baked", "Robot_Jump_Baked" };
    [Tooltip("State names tried, in order, for a toy that is NOT ready. If none exists, the toy stands frozen on the first frame of the jump")]
    [SerializeField] private string[] idleStates = { "Idle", "Fariy_looby_idel_Baked", "Robot_Idel_Baked" };
    [SerializeField] private float animationBlend = 0.1f;

    private readonly Dictionary<ulong, Entry> entries = new Dictionary<ulong, Entry>();
    private readonly List<ulong> removeBuffer = new List<ulong>();
    [Tooltip("Font of the name and READY labels (drag Comfortaa-Bold here)")]
    [SerializeField] private Font labelFont;

    private GUIStyle nameStyle;
    private GUIStyle stateStyle;

    // Colors of the capsules used while no model is assigned
    private static readonly Color[] FallbackColors =
    {
        new Color(1f, 0.85f, 0.2f),   // 0 Giraffe: yellow
        new Color(1f, 0.55f, 0.8f),   // 1 Fairy: pink
        new Color(0.5f, 0.7f, 1f),    // 2 Robot: blue
        new Color(0.95f, 0.95f, 0.95f) // 3 Bunny: white
    };

    private void Start()
    {
        if (lobbyCamera == null) lobbyCamera = Camera.main;
    }

    private void OnDestroy()
    {
        ClearAll();
    }

    private void Update()
    {
        LobbyManager lobby = LobbyManager.Instance;
        if (lobby == null)
        {
            ClearAll(); // not in a session yet
            return;
        }

        ulong[] ids = lobby.PlayerIds;
        bool[] ready = lobby.PlayerReady;

        // 1. Remove the toys of players who left
        removeBuffer.Clear();
        foreach (var kv in entries)
            if (System.Array.IndexOf(ids, kv.Key) < 0) removeBuffer.Add(kv.Key);

        foreach (ulong id in removeBuffer)
        {
            if (entries[id].go != null) Destroy(entries[id].go);
            entries.Remove(id);
        }

        // 2. Place every player
        GetLayout(out Vector3 center, out Vector3 right, out Quaternion facing);

        for (int i = 0; i < ids.Length; i++)
        {
            ulong id = ids[i];
            Vector3 target = center + right * ((i - (ids.Length - 1) * 0.5f) * spacing);

            if (!entries.TryGetValue(id, out Entry entry) || entry.slot != i)
            {
                // New player, or his toy changed because somebody before him left: (re)build his model
                Vector3 start = entry != null ? entry.basePos : target;
                if (entry != null && entry.go != null) Destroy(entry.go);

                GameObject model = CreateModel(i, start, facing);
                entry = new Entry { id = id, slot = i, basePos = start, go = model, animators = model.GetComponentsInChildren<Animator>(true) };
                foreach (Animator a in entry.animators) a.applyRootMotion = false; // the script places the toy, not the animation
                entries[id] = entry;
            }

            // Slide to the place
            entry.basePos = Vector3.Lerp(entry.basePos, target, 1f - Mathf.Exp(-moveSpeed * Time.deltaTime));

            // The position only slides on the floor. The jump comes from the animation
            entry.go.transform.SetPositionAndRotation(entry.basePos, facing);

            bool isReady = i < ready.Length && ready[i];
            DriveAnimation(entry, isReady);
        }
    }

    // READY: the jump animation in a loop. Not ready: idle (or the first frame of the jump if there is no idle state)
    private void DriveAnimation(Entry entry, bool isReady)
    {
        if (entry.animators == null) return;

        foreach (Animator a in entry.animators)
        {
            if (a == null || a.runtimeAnimatorController == null) continue;

            int jump = FindState(a, jumpStates);
            int idle = FindState(a, idleStates);
            AnimatorStateInfo info = a.GetCurrentAnimatorStateInfo(0);

            if (isReady && jump != 0)
            {
                a.speed = 1f;
                if (info.shortNameHash != jump) a.CrossFadeInFixedTime(jump, animationBlend, 0, 0f);
                else if (!a.IsInTransition(0) && info.normalizedTime >= 1f) a.Play(jump, 0, 0f); // loop, even if the clip is not set to loop
            }
            else if (idle != 0)
            {
                a.speed = 1f;
                if (info.shortNameHash != idle) a.CrossFadeInFixedTime(idle, animationBlend, 0, 0f);
            }
            else if (jump != 0)
            {
                // No idle state: stand still on the first frame of the jump
                if (a.speed != 0f) { a.Play(jump, 0, 0f); a.speed = 0f; }
            }
        }
    }

    private static int FindState(Animator a, string[] names)
    {
        if (names == null) return 0;
        foreach (string n in names)
        {
            if (string.IsNullOrEmpty(n)) continue;
            int hash = Animator.StringToHash(n);
            if (a.HasState(0, hash)) return hash;
        }
        return 0;
    }

    // Where the toys stand and which way they look: in a line across the camera's view, facing the camera
    private void GetLayout(out Vector3 center, out Vector3 right, out Quaternion facing)
    {
        center = transform.position;

        if (lobbyCamera != null)
        {
            Transform cam = lobbyCamera.transform;

            right = cam.right;
            right.y = 0f;
            right = right.sqrMagnitude < 0.001f ? Vector3.right : right.normalized;

            Vector3 toCamera = cam.position - center;
            toCamera.y = 0f;
            if (toCamera.sqrMagnitude < 0.001f) toCamera = -cam.forward;
            toCamera.y = 0f;
            if (toCamera.sqrMagnitude < 0.001f) toCamera = Vector3.back;

            facing = Quaternion.LookRotation(toCamera.normalized, Vector3.up);
        }
        else
        {
            // No camera assigned: use this object's own axes
            right = transform.right;
            facing = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
        }
    }

    private GameObject CreateModel(int slot, Vector3 position, Quaternion rotation)
    {
        GameObject prefab = slot < toyModels.Count ? toyModels[slot] : null;
        if (prefab != null) return Instantiate(prefab, position, rotation);

        // No model assigned yet: a colored capsule with a small "nose" so you can see where it looks
        GameObject root = new GameObject("LobbyToy_" + slot);
        root.transform.SetPositionAndRotation(position, rotation);

        GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        body.transform.SetParent(root.transform, false);
        body.transform.localPosition = new Vector3(0f, 0.8f, 0f);
        body.transform.localScale = Vector3.one * 0.8f;
        Destroy(body.GetComponent<Collider>());
        body.GetComponent<Renderer>().material.color = FallbackColors[slot % FallbackColors.Length];

        GameObject nose = GameObject.CreatePrimitive(PrimitiveType.Cube);
        nose.transform.SetParent(root.transform, false);
        nose.transform.localPosition = new Vector3(0f, 1.1f, 0.38f);
        nose.transform.localScale = Vector3.one * 0.25f;
        Destroy(nose.GetComponent<Collider>());
        nose.GetComponent<Renderer>().material.color = new Color(0.2f, 0.2f, 0.2f);

        return root;
    }

    private void ClearAll()
    {
        if (entries.Count == 0) return;

        foreach (var kv in entries)
            if (kv.Value.go != null) Destroy(kv.Value.go);
        entries.Clear();
    }

    #region Names above the toys

    private void OnGUI()
    {
        LobbyManager lobby = LobbyManager.Instance;
        if (lobby == null || lobbyCamera == null || entries.Count == 0) return;

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts scale the matrix

        if (nameStyle == null)
        {
            nameStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 22, fontStyle = FontStyle.Bold };
            stateStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 18, fontStyle = FontStyle.Bold };
            if (labelFont != null) { nameStyle.font = labelFont; stateStyle.font = labelFont; }
        }

        ulong[] ids = lobby.PlayerIds;
        bool[] ready = lobby.PlayerReady;
        ulong me = NetworkManager.Singleton != null ? NetworkManager.Singleton.LocalClientId : ulong.MaxValue;

        for (int i = 0; i < ids.Length; i++)
        {
            if (!entries.TryGetValue(ids[i], out Entry entry) || entry.go == null) continue;

            Vector3 screen = lobbyCamera.WorldToScreenPoint(entry.basePos + Vector3.up * labelHeight);
            if (screen.z <= 0f) continue; // behind the camera

            float x = screen.x;
            float y = Screen.height - screen.y;

            string label = "Player " + (i + 1);
            if (ids[i] == NetworkManager.ServerClientId) label += " (host)";
            if (ids[i] == me) label += " (you)";

            bool isReady = i < ready.Length && ready[i];

            DrawLabel(new Rect(x - 120f, y - 26f, 240f, 28f), label, Color.white, nameStyle);
            DrawLabel(new Rect(x - 120f, y, 240f, 24f), isReady ? "READY" : "not ready",
                      isReady ? new Color(0.3f, 1f, 0.3f) : new Color(1f, 0.8f, 0.3f), stateStyle);
        }
    }

    private static void DrawLabel(Rect rect, string text, Color color, GUIStyle style)
    {
        GUI.color = Color.black; // shadow so the text is readable on any background
        GUI.Label(new Rect(rect.x + 2f, rect.y + 2f, rect.width, rect.height), text, style);
        GUI.color = color;
        GUI.Label(rect, text, style);
        GUI.color = Color.white;
    }

    #endregion

    // The four places in the Scene view (a line across the camera's view, centered on this object)
    private void OnDrawGizmos()
    {
        Camera cam = lobbyCamera != null ? lobbyCamera : Camera.main;
        Camera saved = lobbyCamera;
        lobbyCamera = cam;
        GetLayout(out Vector3 center, out Vector3 right, out Quaternion facing);
        lobbyCamera = saved;

        Gizmos.color = Color.cyan;
        for (int i = 0; i < 4; i++)
        {
            Vector3 p = center + right * ((i - 1.5f) * spacing);
            Gizmos.DrawWireSphere(p + Vector3.up * 0.8f, 0.4f);
            Gizmos.DrawLine(p + Vector3.up * 0.8f, p + Vector3.up * 0.8f + facing * Vector3.forward * 0.8f);
        }
    }
}