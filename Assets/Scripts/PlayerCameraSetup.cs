using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

/// <summary>
/// First person camera + mouse look. Only the OWNER of the toy gets an active camera and AudioListener.
/// While the toy is playing dead (lying on the floor) the mouse look is paused, so it doesn't fight the physics.
///
/// SPECTATOR MODE: when this toy dies (the Cat took all its HP), its player can watch through the cameras of
/// the toys that are still playing, one after the other, and also through its own camera:
///   Left mouse button  : next toy
///   Right mouse button : previous toy
/// Nothing else has to be set up: it uses the camera of each toy prefab.
/// </summary>
public class PlayerCameraSetup : NetworkBehaviour
{
    [Header("References")]
    [SerializeField] private Camera playerCamera;
    [SerializeField] private AudioListener audioListener;

    [Header("Look Settings")]
    [SerializeField] private float lookSensitivity = 0.1f;
    [SerializeField] private float maxPitch = 80f;

    [Header("Spectator (after this toy dies)")]
    [Tooltip("Shows 'SPECTATING: ...' at the bottom of the screen")]
    [SerializeField] private bool showSpectatorHud = true;

    // How far this toy's camera looks up / down. Only the owner writes it, everybody reads it,
    // so a spectator sees where the toy is really looking (the body turning is already synced by NetworkTransform).
    private readonly NetworkVariable<float> netPitch = new NetworkVariable<float>(
        0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    private float pitch;
    private float lastSentPitch;
    private float shownPitch;     // smoothed pitch of the toys we are watching
    private Player player;

    // Spectator state (owner only)
    private bool spectating;
    private PlayerCameraSetup viewTarget; // whose camera I am looking through right now
    private GUIStyle spectateStyle;

    private void Awake()
    {
        player = GetComponent<Player>();

        // Every copy of the toy starts with camera + listener OFF.
        // Only the owner turns them on in OnNetworkSpawn.
        playerCamera.enabled = false;
        audioListener.enabled = false;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!IsOwner) return;

        // Turn off every other camera / listener (scene camera, other toys' cameras)
        foreach (var cam in FindObjectsByType<Camera>(FindObjectsSortMode.None))
            if (cam != playerCamera) cam.enabled = false;

        foreach (var al in FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
            if (al != audioListener) al.enabled = false;

        playerCamera.enabled = true;
        audioListener.enabled = true;

        // Hide own body from yourself (the shadow stays visible)
        foreach (var r in GetComponentsInChildren<Renderer>())
            r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;

        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    public override void OnNetworkDespawn()
    {
        if (IsOwner)
        {
            // Give the camera of the toy we were watching back
            if (viewTarget != null && viewTarget != this) viewTarget.SetViewActive(false);

            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        base.OnNetworkDespawn();
    }

    private void Update()
    {
        if (!IsOwner || Mouse.current == null) return;

        UpdateSpectatorState();

        // Esc frees the mouse, a click locks it again (useful while testing)
        bool justRelocked = false;
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame && !ToyUIState.Blocking)
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        if (Mouse.current.leftButton.wasPressedThisFrame && Cursor.lockState != CursorLockMode.Locked && !ToyUIState.Blocking)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            justRelocked = true; // this click only locked the mouse, it must not also switch the view
        }
        if (Cursor.lockState != CursorLockMode.Locked) return;

        // Dead: click to watch the next / previous toy
        if (spectating && !justRelocked) HandleSpectatorInput();

        // Lying on the floor (playing dead): no looking around, the physics is in charge of the toy
        if (player != null && player.IsPlayingDead()) return;

        // Watching somebody else: don't turn our own (dead) body with the mouse
        if (spectating && viewTarget != this) return;

        Vector2 delta = Mouse.current.delta.ReadValue() * lookSensitivity;

        // Left/right: turn the whole body
        transform.Rotate(0f, delta.x, 0f);

        // Up/down: turn the camera only
        pitch = Mathf.Clamp(pitch - delta.y, -maxPitch, maxPitch);
        playerCamera.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);

        // Tell the others how far up / down we look (only when it really changed)
        if (Mathf.Abs(pitch - lastSentPitch) > 0.5f)
        {
            lastSentPitch = pitch;
            netPitch.Value = pitch;
        }
    }

    private void LateUpdate()
    {
        // The camera of a toy that is not ours (we are spectating it): copy the owner's up / down look
        if (IsOwner || !playerCamera.enabled) return;

        shownPitch = Mathf.Lerp(shownPitch, netPitch.Value, 1f - Mathf.Exp(-15f * Time.deltaTime));
        playerCamera.transform.localRotation = Quaternion.Euler(shownPitch, 0f, 0f);
    }

    #region Spectator mode

    // Starts / ends spectating and moves away from a toy that died or left
    private void UpdateSpectatorState()
    {
        bool dead = player != null && player.IsDeadSpectator();

        if (dead && !spectating)
        {
            // We just died: start by looking through our own camera, click to move on
            spectating = true;
            viewTarget = this;
        }
        else if (!dead && spectating)
        {
            // Alive again (new day): back to our own camera
            SwitchViewTo(this);
            spectating = false;
        }

        if (spectating && viewTarget != this)
        {
            bool targetGone = viewTarget == null || !viewTarget.IsSpawned
                              || viewTarget.player == null || viewTarget.player.IsDeadSpectator();
            if (targetGone) SwitchViewTo(PickTarget(1));
        }
    }

    private void HandleSpectatorInput()
    {
        bool next = Mouse.current.leftButton.wasPressedThisFrame;
        bool previous = Mouse.current.rightButton.wasPressedThisFrame;
        if (!next && !previous) return;

        SwitchViewTo(PickTarget(next ? 1 : -1));
    }

    // The next (step = 1) or previous (step = -1) toy to watch. The list includes ourselves, so our own screen is part of the loop.
    private PlayerCameraSetup PickTarget(int step)
    {
        List<PlayerCameraSetup> list = new List<PlayerCameraSetup>();

        foreach (PlayerCameraSetup cs in FindObjectsByType<PlayerCameraSetup>(FindObjectsSortMode.None))
        {
            if (cs == null || !cs.IsSpawned || cs.player == null) continue;
            if (cs != this && cs.player.IsDeadSpectator()) continue; // a dead teammate has nothing to show
            list.Add(cs);
        }

        if (list.Count == 0) return this;

        list.Sort((a, b) => a.OwnerClientId.CompareTo(b.OwnerClientId)); // same order on every click

        int index = list.IndexOf(viewTarget);
        if (index < 0) return list[0];

        index = (index + step + list.Count) % list.Count;
        return list[index];
    }

    private void SwitchViewTo(PlayerCameraSetup target)
    {
        if (target == null) target = this;
        if (viewTarget == target) return;

        // Only ONE camera and ONE audio listener may be on at a time
        if (viewTarget != null) viewTarget.SetViewActive(false);
        viewTarget = target;
        viewTarget.SetViewActive(true);
    }

    // Turns this toy's camera + audio listener on / off on THIS machine (used to watch the toy)
    private void SetViewActive(bool active)
    {
        playerCamera.enabled = active;
        audioListener.enabled = active;

        // We look from inside the other toy's head, so its body must not block the view
        // (our own body is already hidden from us in OnNetworkSpawn)
        if (!IsOwner)
        {
            foreach (var r in GetComponentsInChildren<Renderer>())
                r.shadowCastingMode = active ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.On;
        }
    }

    private void OnGUI()
    {
        if (!showSpectatorHud || !IsSpawned || !IsOwner || !spectating) return;

        string who = "yourself";
        if (viewTarget != null && viewTarget != this && viewTarget.player != null)
            who = viewTarget.player.GetCharacterType().ToString();

        string text = $"SPECTATING: {who}      [Left Click] Next      [Right Click] Previous";

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts (the connection menu) scale the matrix

        if (spectateStyle == null)
        {
            spectateStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 22,
                fontStyle = FontStyle.Bold
            };
            spectateStyle.normal.textColor = Color.white;
        }

        Rect r = new Rect(0f, Screen.height - 100f, Screen.width, 40f);

        GUI.color = Color.black; // simple shadow so the text is readable on any background
        GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, spectateStyle);
        GUI.color = Color.white;
        GUI.Label(r, text, spectateStyle);
    }

    #endregion
}