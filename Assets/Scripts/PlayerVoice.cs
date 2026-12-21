using System;
using Unity.Collections;
using Unity.Netcode;
using Unity.Services.Authentication;
using Unity.Services.Multiplayer;
using Unity.Services.Vivox;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.InputSystem;

/// <summary>
/// Voice chat for one toy (Vivox). Put this on EVERY toy prefab, next to Player.
///
///   - Joins a voice channel that belongs to the current session (players of other sessions never hear you).
///   - Proximity ON : you only hear the toys that are close (3D). Proximity OFF: everybody hears everybody.
///   - M : mute / unmute YOUR microphone.
///   - V : turn the FUNNY VOICE FILTER on / off for YOUR voice (squirrel voice). It is optional, each player decides.
///   - Voice attracts the Cat: when you speak the Cat can hear you. Muting your mic = no voice noise.
///
/// How the funny filter works (important to understand):
///   Vivox has no voice effects, and it does not let us change the microphone sound before it is sent.
///   So the effect is added on the LISTENER's side: every player hears the other toys through a Unity AudioMixer.
///   When you press V, everybody else hears YOU through the "Funny" mixer group (a Pitch Shifter).
///   You do NOT hear your own filtered voice (Vivox never plays your own voice back).
///
/// Setup for the filter (once, in the Editor):
///   1. Create a folder  Assets/Resources
///   2. Inside it: right click > Create > Audio Mixer, and name it exactly:  VoiceMixer
///   3. Open it (Window > Audio > Audio Mixer), add a group under Master and name it exactly:  Funny
///   4. Select the Funny group, in the Inspector click "Add..." and choose Pitch Shifter, set Pitch to about 1.6
///   If the mixer is missing, the voice still works, only the filter does nothing (a warning appears in the Console).
///
/// Other setup (once): Vivox enabled in the Dashboard, the Vivox package installed, credentials in Project Settings > Services.
/// Testing: Multiplayer Play Mode players on ONE computer share the SAME microphone. Test the voice with two computers.
/// </summary>
[RequireComponent(typeof(Player))]
public class PlayerVoice : NetworkBehaviour
{
    [Header("Voice mode")]
    [Tooltip("ON: you only hear toys that are close (3D). OFF: everybody hears everybody")]
    [SerializeField] private bool proximityVoice = true;

    [Header("Proximity (only when Proximity Voice is ON)")]
    [Tooltip("Beyond this distance (meters) a toy can't be heard at all")]
    [SerializeField] private int audibleDistance = 25;
    [Tooltip("Inside this distance the voice is at full volume, then it starts to fade")]
    [SerializeField] private int conversationalDistance = 4;
    [Tooltip("Higher = the voice fades faster with distance")]
    [SerializeField, Range(0.1f, 3f)] private float fadeIntensity = 1f;
    [SerializeField] private AudioFadeModel fadeModel = AudioFadeModel.InverseByDistance;
    [Tooltip("How often your position is sent to Vivox (seconds)")]
    [SerializeField] private float positionUpdateInterval = 0.1f;

    [Header("Mic")]
    [SerializeField] private Key muteKey = Key.M;
    [SerializeField] private bool startMuted = false;

    [Header("Funny voice filter")]
    [Tooltip("ON: the other toys' voices are played through Unity (needed for the filter). OFF: plain Vivox voice, no filter at all")]
    [SerializeField] private bool enableVoiceFilter = true;
    [SerializeField] private Key filterKey = Key.V;
    [Tooltip("Start the game with the filter already ON for this toy")]
    [SerializeField] private bool startWithFilter = false;
    [Tooltip("Where the voice comes from, above the toy's feet (meters)")]
    [SerializeField] private float voiceHeight = 0.5f;

    [Header("Voice attracts the Cat")]
    [SerializeField] private bool voiceAttractsCat = true;
    [Tooltip("Noise radius of a quiet voice")]
    [SerializeField] private float voiceNoiseMin = 2f;
    [Tooltip("Noise radius of a loud voice (the server never accepts more than this)")]
    [SerializeField] private float voiceNoiseMax = 6f;
    [SerializeField] private float voiceNoiseInterval = 0.25f;

    [Header("HUD (owner only)")]
    [SerializeField] private bool showMicStatus = true;

    // Does this toy's owner want the funny voice? Written by the owner, read by everybody.
    private readonly NetworkVariable<bool> netVoiceFilter = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // The owner's Unity player id. The listeners use it to find this toy's voice among the Vivox participants.
    private readonly NetworkVariable<FixedString64Bytes> netVoiceId = new NetworkVariable<FixedString64Bytes>(
        default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // Shared by all toys on this machine
    private static bool vivoxInitialized;
    private static string activeChannel;           // the channel this machine joined (null = not joined)
    private static AudioMixerGroup funnyGroup;
    private static bool mixerLoaded;

    private Player player;

    // Owner side
    private string channelName;
    private bool joined;
    private bool joining;
    private float nextPositionUpdate;
    private float nextVoiceNoise;
    private GameObject listenerObject; // the camera: gives the position AND the direction you are looking
    private VivoxParticipant self;
    private GUIStyle style;

    // Listener side (the copies of OTHER toys on this machine)
    private VivoxParticipant remoteParticipant;
    private GameObject remoteTapObject;
    private AudioSource remoteSource;
    private bool appliedFilter;
    private float remoteCheckTimer;
    private float nextWaitLog;

    private void Awake()
    {
        player = GetComponent<Player>();

        // Without this, a game window that is not in front stops running Update (so it stops sending its voice
        // position) and the voice only works after you click / press a key in that window. Needed for multiplayer tests.
        Application.runInBackground = true;
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        if (!IsOwner) return; // the copies of other toys only use the listener side (RemoteUpdate)

        Camera cam = GetComponentInChildren<Camera>(true);
        listenerObject = cam != null ? cam.gameObject : gameObject;

        JoinVoice();
    }

    public override void OnNetworkDespawn()
    {
        if (IsOwner && joined) LeaveVoice();
        DestroyRemoteTap();
        base.OnNetworkDespawn();
    }

    #region Join / leave (owner)

    // The channel name belongs to the session, so two different games never share a channel
    private string BuildChannelName()
    {
        string id = null;
        try
        {
            foreach (var s in MultiplayerService.Instance.Sessions.Values)
            {
                id = s.Id;
                break;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning("PlayerVoice: could not read the session id: " + e.Message);
        }

        if (string.IsNullOrEmpty(id))
        {
            Debug.LogWarning("PlayerVoice: no session found, using a shared test channel.");
            id = "test";
        }
        return "toys-" + id;
    }

    // Every toy gets a name in Vivox that we can recognize: "toy" + the player's client id
    private string VoiceName(ulong clientId) => "toy" + clientId;

    private async void JoinVoice()
    {
        if (joining || joined) return;
        joining = true;

        try
        {
            channelName = BuildChannelName();

            if (!vivoxInitialized)
            {
                await VivoxService.Instance.InitializeAsync();
                vivoxInitialized = true;
            }

            if (!VivoxService.Instance.IsLoggedIn)
                await VivoxService.Instance.LoginAsync(new LoginOptions { DisplayName = VoiceName(OwnerClientId) });

            if (proximityVoice)
            {
                var props = new Channel3DProperties(audibleDistance, conversationalDistance, fadeIntensity, fadeModel);
                await VivoxService.Instance.JoinPositionalChannelAsync(channelName, ChatCapability.AudioOnly, props);
            }
            else
            {
                await VivoxService.Instance.JoinGroupChannelAsync(channelName, ChatCapability.AudioOnly);
            }

            joined = true;
            activeChannel = channelName;

            // The mic is ON from the moment you join, unless "Start Muted" is ticked
            if (startMuted) VivoxService.Instance.MuteInputDevice();
            else VivoxService.Instance.UnmuteInputDevice();
            netVoiceFilter.Value = startWithFilter;
            netVoiceId.Value = new FixedString64Bytes(AuthenticationService.Instance.PlayerId);

            Debug.Log($"PlayerVoice: joined voice channel '{channelName}' ({(proximityVoice ? "proximity" : "everybody")})");
        }
        catch (Exception e)
        {
            Debug.LogError("PlayerVoice: could not join the voice channel: " + e.Message
                           + "  (is Vivox enabled in the Dashboard, and are the credentials set in Project Settings > Services?)");
        }

        joining = false;
    }

    private async void LeaveVoice()
    {
        joined = false;
        activeChannel = null;
        try
        {
            if (VivoxService.Instance != null && !string.IsNullOrEmpty(channelName))
                await VivoxService.Instance.LeaveChannelAsync(channelName);
        }
        catch (Exception e)
        {
            Debug.LogWarning("PlayerVoice: leave failed: " + e.Message);
        }
    }

    #endregion

    #region Update

    private void Update()
    {
        if (IsOwner) OwnerUpdate();
        else RemoteUpdate();
    }

    // ---------- Owner: my own microphone ----------

    private void OwnerUpdate()
    {
        if (!joined) return;

        if (Keyboard.current != null)
        {
            if (Keyboard.current[muteKey].wasPressedThisFrame) ToggleMic();
            if (enableVoiceFilter && Keyboard.current[filterKey].wasPressedThisFrame)
                netVoiceFilter.Value = !netVoiceFilter.Value;
        }

        // Tell Vivox where you are and where you look (needed for the 3D voice)
        if (proximityVoice && Time.time >= nextPositionUpdate)
        {
            nextPositionUpdate = Time.time + positionUpdateInterval;
            VivoxService.Instance.Set3DPosition(listenerObject, channelName);
        }

        // Your voice is a noise for the Cat
        if (voiceAttractsCat) EmitVoiceNoise();
    }

    private void ToggleMic()
    {
        if (VivoxService.Instance.IsInputDeviceMuted) VivoxService.Instance.UnmuteInputDevice();
        else VivoxService.Instance.MuteInputDevice();
    }

    private bool IsMuted => joined && VivoxService.Instance.IsInputDeviceMuted;

    // Finds YOUR participant in the channel (to read whether you are speaking, and how loud)
    private VivoxParticipant FindSelf()
    {
        if (self != null) return self;

        if (VivoxService.Instance.ActiveChannels.TryGetValue(channelName, out var participants))
        {
            foreach (var p in participants)
            {
                if (p.IsSelf)
                {
                    self = p;
                    break;
                }
            }
        }
        return self;
    }

    private bool IsSpeaking()
    {
        if (IsMuted) return false;
        VivoxParticipant me = FindSelf();
        return me != null && me.SpeechDetected;
    }

    private void EmitVoiceNoise()
    {
        if (Time.time < nextVoiceNoise) return;
        if (player.IsDeadSpectator() || !IsSpeaking()) return;

        nextVoiceNoise = Time.time + voiceNoiseInterval;

        // Louder voice = bigger noise radius
        float loud = Mathf.Clamp01((float)FindSelf().AudioEnergy * 2f);
        float radius = Mathf.Lerp(voiceNoiseMin, voiceNoiseMax, loud);

        if (IsServer) CatAI.BroadcastNoise(transform.position, radius);
        else VoiceNoiseRpc(transform.position, radius);
    }

    // The Cat AI runs on the server, so a client sends its voice noise to the server
    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
    private void VoiceNoiseRpc(Vector3 position, float radius)
    {
        CatAI.BroadcastNoise(position, Mathf.Min(radius, voiceNoiseMax));
    }

    #endregion

    #region Listener side: hear the other toys through Unity (needed for the funny filter)

    // Runs on the copy of ANOTHER toy on this machine. It plays that toy's voice from the toy's own position,
    // through a mixer group that is either plain (filter OFF) or the Funny pitch shifter (filter ON).
    private void RemoteUpdate()
    {
        if (!enableVoiceFilter || string.IsNullOrEmpty(activeChannel)) return;

        // Look for the voice (or check that it is still there) twice a second, not every frame
        remoteCheckTimer -= Time.deltaTime;
        if (remoteCheckTimer <= 0f)
        {
            remoteCheckTimer = 0.5f;

            if (remoteSource != null && !ParticipantStillInChannel()) DestroyRemoteTap();
            if (remoteSource == null) TryCreateRemoteTap();
        }

        if (remoteSource == null) return;

        remoteSource.volume = GameSettings.Voice; // the Voice slider of the settings

        // The owner pressed V
        bool wantFilter = netVoiceFilter.Value;
        if (wantFilter != appliedFilter) ApplyFilter(wantFilter);
    }

    private void TryCreateRemoteTap()
    {
        if (!VivoxService.Instance.ActiveChannels.TryGetValue(activeChannel, out var participants)) return;

        string wanted = VoiceName(OwnerClientId);
        string wantedId = netVoiceId.Value.ToString();
        string seen = "";

        foreach (var p in participants)
        {
            if (p.IsSelf) continue;
            seen += $"[name={p.DisplayName}, id={p.PlayerId}] ";

            bool sameId = !string.IsNullOrEmpty(wantedId) && p.PlayerId == wantedId;
            bool sameName = p.DisplayName == wanted;
            if (!sameId && !sameName) continue;

            // The tap gives us this toy's voice as an AudioSource, and silences it in the normal Vivox mix
            GameObject tap = p.CreateVivoxParticipantTap("VoiceTap_" + wanted, true);
            AudioSource source = p.ParticipantTapAudioSource;
            if (tap == null || source == null) return;

            remoteParticipant = p;
            remoteTapObject = tap;
            remoteSource = source;

            // The voice now comes from the toy's body
            tap.transform.SetParent(transform, false);
            tap.transform.localPosition = Vector3.up * voiceHeight;

            // Unity does the 3D sound now (same distances as the Vivox channel)
            source.spatialBlend = proximityVoice ? 1f : 0f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = Mathf.Max(0.1f, conversationalDistance);
            source.maxDistance = Mathf.Max(conversationalDistance + 1f, audibleDistance);
            source.dopplerLevel = 0f;
            if (!source.isPlaying) source.Play();

            Debug.Log($"PlayerVoice: voice tap created for '{wanted}' (filter is {(netVoiceFilter.Value ? "ON" : "OFF")}).");
            ApplyFilter(netVoiceFilter.Value);
            return;
        }

        // Not found yet: say what we are looking for and who is in the channel (once every few seconds)
        if (Time.time >= nextWaitLog)
        {
            nextWaitLog = Time.time + 4f;
            Debug.Log($"PlayerVoice: waiting for the voice of '{wanted}' (id='{wantedId}'). Others in the channel: {(seen.Length == 0 ? "nobody yet" : seen)}");
        }
    }

    private bool ParticipantStillInChannel()
    {
        if (remoteParticipant == null) return false;
        if (!VivoxService.Instance.ActiveChannels.TryGetValue(activeChannel, out var participants)) return false;

        foreach (var p in participants)
            if (p == remoteParticipant) return true;
        return false;
    }

    private void DestroyRemoteTap()
    {
        if (remoteTapObject != null) Destroy(remoteTapObject);
        remoteTapObject = null;
        remoteSource = null;
        remoteParticipant = null;
    }

    private void ApplyFilter(bool on)
    {
        appliedFilter = on;
        if (remoteSource == null) return;

        LoadMixerOnce();
        remoteSource.outputAudioMixerGroup = on ? funnyGroup : null;
        Debug.Log($"PlayerVoice: voice filter {(on ? "ON" : "OFF")} -> mixer group = {(remoteSource.outputAudioMixerGroup != null ? remoteSource.outputAudioMixerGroup.name : "none")}");
    }

    private static void LoadMixerOnce()
    {
        if (mixerLoaded) return;
        mixerLoaded = true;

        AudioMixer mixer = Resources.Load<AudioMixer>("VoiceMixer");
        if (mixer == null)
        {
            Debug.LogWarning("PlayerVoice: AudioMixer 'VoiceMixer' not found in a Resources folder. The funny filter will do nothing.");
            return;
        }

        AudioMixerGroup[] groups = mixer.FindMatchingGroups("Funny");
        if (groups.Length > 0) funnyGroup = groups[0];
        else Debug.LogWarning("PlayerVoice: the group 'Funny' was not found inside VoiceMixer. The funny filter will do nothing.");
    }

    #endregion

    #region HUD

    private void OnGUI()
    {
        if (!showMicStatus || !IsSpawned || !IsOwner || !joined) return;

        GUI.matrix = Matrix4x4.identity; // other OnGUI scripts scale the matrix

        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
        }

        bool muted = IsMuted;
        string mic = muted ? $"MIC: MUTED  [{muteKey}]" : (IsSpeaking() ? $"MIC: speaking...  [{muteKey}]" : $"MIC: ON  [{muteKey}]");
        style.normal.textColor = muted ? new Color(1f, 0.4f, 0.4f) : Color.white;
        DrawShadowed(new Rect(20f, Screen.height - 82f, 340f, 26f), mic);

        if (enableVoiceFilter)
        {
            string filter = netVoiceFilter.Value ? $"FUNNY VOICE: ON  [{filterKey}]" : $"FUNNY VOICE: OFF  [{filterKey}]";
            style.normal.textColor = netVoiceFilter.Value ? new Color(1f, 0.85f, 0.3f) : Color.white;
            DrawShadowed(new Rect(20f, Screen.height - 108f, 340f, 26f), filter);
        }
    }

    private void DrawShadowed(Rect r, string text)
    {
        GUI.color = Color.black;
        GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, style);
        GUI.color = Color.white;
        GUI.Label(r, text, style);
    }

    #endregion
}