using System;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Health of ONE toy. Put this on every toy prefab (Giraffe, Fairy, Robot, Bunny) next to Player.
/// Each prefab has its own numbers in the Inspector, so every character can be tougher or weaker.
///
/// GDD 5.4: every Cat catch reduces HP. At 0 HP the toy dies and the player becomes a spectator.
/// A dead toy can be brought back by its friends (see ReviveStation): ServerRevive.
///
/// Rules of thumb (same as Player):
///   - Only the SERVER changes the health (NetworkVariables).
///   - Everybody can read it (HUD, sounds, the Cat, spectator logic).
///
/// Who calls what:
///   Cat (server)    -> health.ServerTakeDamage(amount)           (or player.ServerTakeDamage, it forwards here)
///   ReviveStation   -> player.ServerRevive(fraction)             (forwards here)
///   Day reset       -> health.ServerResetHealth()
///   Future healing  -> health.ServerHeal(amount)
///   Player / HUD    -> subscribe to HealthChanged / Died
/// </summary>
[RequireComponent(typeof(Player))]
public class PlayerHealth : NetworkBehaviour
{
    [Header("Health (set different values per toy prefab)")]
    [SerializeField] private int maxHealth = 100;

    [Header("Damage rules")]
    [Tooltip("1 = normal. Below 1 = this toy is tougher, above 1 = weaker")]
    [SerializeField] private float damageMultiplier = 1f;
    [Tooltip("After a hit the toy cannot be hit again for this long (so one Cat catch = one hit)")]
    [SerializeField] private float invulnerabilityTime = 1.5f;

    [Header("Revive")]
    [Tooltip("After being brought back to life the toy cannot be hit for this long, so the Cat can't kill it again right away")]
    [SerializeField] private float reviveProtectionSeconds = 3f;

    [Header("Regeneration (optional, 0 = off)")]
    [Tooltip("Seconds without damage before health starts coming back")]
    [SerializeField] private float regenDelay = 0f;
    [SerializeField] private float regenPerSecond = 0f;

    [Header("HUD (owner only)")]
    [SerializeField] private bool showHealthBar = true;

    // Shared state (server writes, everybody reads)
    private readonly NetworkVariable<int> netHealth = new NetworkVariable<int>(100);
    private readonly NetworkVariable<bool> netDead = new NetworkVariable<bool>(false);

    // Server only
    private float lastHitTime = -999f;
    private float regenBuffer;

    private Player player;

    // Events (run on every machine, because they come from the synced values)
    public event Action<int, int> HealthChanged; // old, new
    public event Action Died;

    public int CurrentHealth => netHealth.Value;
    public int MaxHealth => maxHealth;
    public float Normalized => maxHealth > 0 ? (float)netHealth.Value / maxHealth : 0f;
    public bool IsDead => netDead.Value;
    public bool IsInvulnerable => Time.time - lastHitTime < invulnerabilityTime;

    private void Awake()
    {
        player = GetComponent<Player>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();

        netHealth.OnValueChanged += OnHealthValueChanged;
        netDead.OnValueChanged += OnDeadValueChanged;

        if (IsServer) ServerResetHealth();
    }

    public override void OnNetworkDespawn()
    {
        netHealth.OnValueChanged -= OnHealthValueChanged;
        netDead.OnValueChanged -= OnDeadValueChanged;
        base.OnNetworkDespawn();
    }

    #region Server API

    /// <summary>Called by the Cat (server). Returns true if the hit really took health.</summary>
    public bool ServerTakeDamage(int amount)
    {
        if (!IsServer || !IsSpawned) return false;
        if (netDead.Value || amount <= 0) return false;
        if (IsInvulnerable) return false;

        int final = Mathf.Max(1, Mathf.RoundToInt(amount * damageMultiplier));
        netHealth.Value = Mathf.Max(0, netHealth.Value - final);
        lastHitTime = Time.time;
        regenBuffer = 0f;

        if (netHealth.Value <= 0) Die();
        return true;
    }

    public void ServerHeal(int amount)
    {
        if (!IsServer || netDead.Value || amount <= 0) return;
        netHealth.Value = Mathf.Min(maxHealth, netHealth.Value + amount);
    }

    /// <summary>New day: full health, alive again.</summary>
    public void ServerResetHealth()
    {
        if (!IsServer) return;
        netDead.Value = false;
        netHealth.Value = maxHealth;
        lastHitTime = -999f;
        regenBuffer = 0f;
    }

    /// <summary>
    /// The toy comes back to life (called through Player.ServerRevive by the ReviveStation).
    /// fraction = how much health it gets back (0.5 = half). It is protected from hits for a few seconds.
    /// </summary>
    public void ServerRevive(float fraction)
    {
        if (!IsServer || !IsSpawned) return;

        netDead.Value = false;
        netHealth.Value = Mathf.Clamp(Mathf.RoundToInt(maxHealth * fraction), 1, maxHealth);

        // IsInvulnerable is true while (Time.time - lastHitTime) < invulnerabilityTime
        lastHitTime = Time.time - invulnerabilityTime + reviveProtectionSeconds;
        regenBuffer = 0f;
    }

    private void Die()
    {
        netDead.Value = true;
        player.ServerBecomeSpectator(); // Player owns the spectator state
    }

    private void Update()
    {
        // Optional regeneration (server only)
        if (!IsServer || !IsSpawned || netDead.Value) return;
        if (regenPerSecond <= 0f || netHealth.Value >= maxHealth) return;
        if (Time.time - lastHitTime < regenDelay) return;

        regenBuffer += regenPerSecond * Time.deltaTime;
        int whole = Mathf.FloorToInt(regenBuffer);
        if (whole > 0)
        {
            regenBuffer -= whole;
            netHealth.Value = Mathf.Min(maxHealth, netHealth.Value + whole);
        }
    }

    #endregion

    #region Callbacks (every machine)

    private void OnHealthValueChanged(int oldHp, int newHp)
    {
        HealthChanged?.Invoke(oldHp, newHp);
    }

    private void OnDeadValueChanged(bool oldVal, bool newVal)
    {
        if (newVal) Died?.Invoke();
    }

    #endregion

    #region Simple HUD (owner only, replace with a Canvas later)

    private void OnGUI()
    {
        if (ToyUIState.CanvasHud) return; // the Canvas HUD is on
        if (!showHealthBar || !IsSpawned || !IsOwner) return;

        GUI.matrix = Matrix4x4.identity; // the connection menu scales the matrix

        const float w = 240f, h = 22f;
        Rect back = new Rect(20f, Screen.height - 50f, w, h);

        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.DrawTexture(back, Texture2D.whiteTexture);

        float n = Normalized;
        GUI.color = Color.Lerp(Color.red, Color.green, n);
        GUI.DrawTexture(new Rect(back.x + 2f, back.y + 2f, (w - 4f) * n, h - 4f), Texture2D.whiteTexture);

        GUI.color = Color.white;
        GUI.Label(new Rect(back.x + 6f, back.y - 1f, w, h), $"HP {netHealth.Value}/{maxHealth}");
    }

    #endregion
}
