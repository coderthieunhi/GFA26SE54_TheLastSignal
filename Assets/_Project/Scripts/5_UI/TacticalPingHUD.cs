using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    public enum TacticalPingType : byte
    {
        Attention = 0,
        Repair = 1,
        Revive = 2,
        Threat = 3,
        Exit = 4
    }

    /// <summary>
    /// 1-button tactical ping system ([G] or Middle Mouse) for non-verbal squad coordination,
    /// supporting world markers, off-screen edge indicators, and Recon Drone hostile auto-reveals.
    /// </summary>
    public class TacticalPingHUD : MonoBehaviour
    {
        public static TacticalPingHUD Instance { get; private set; }

        private const int MaxActivePings = 8;
        private const float LocalPingCooldown = 1.6f;

        private struct PingEntry
        {
            public Vector2 WorldPosition;
            public TacticalPingType Type;
            public string SenderLabel;
            public float ExpireTime;
            public float Duration;
        }

        private sealed class PingWidget
        {
            public GameObject Root;
            public RectTransform Rect;
            public Image BadgeBg;
            public Image DiamondCore;
            public TextMeshProUGUI LabelText;
        }

        private readonly List<PingEntry> activePings = new List<PingEntry>();
        private readonly List<PingWidget> widgets = new List<PingWidget>();

        private Canvas overlayCanvas;
        private Transform markerContainer;
        private AudioSource audioSource;
        private AudioClip pingClip;
        private AudioClip threatPingClip;
        private float lastPingSentTime = -10f;
        private float lastPingAudioTime = -10f;
        private UnityEngine.Camera cachedMainCamera;
        private PlayerController cachedLocalPlayer;
        private PlayerHealth cachedLocalHealth;

        public static TacticalPingHUD GetOrCreate()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (Instance != null) return Instance;

            TacticalPingHUD existing = FindAnyObjectByType<TacticalPingHUD>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                existing.EnsureUI();
                return existing;
            }

            GameObject go = new GameObject("TacticalPingHUD");
            DontDestroyOnLoad(go);
            TacticalPingHUD created = go.AddComponent<TacticalPingHUD>();
            created.EnsureUI();
            return created;
        }

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                Destroy(gameObject);
                return;
            }

            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            EnsureUI();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (pingClip != null) Destroy(pingClip);
            if (threatPingClip != null) Destroy(threatPingClip);
        }

        private void Update()
        {
            EnsureUI();

            bool isPlaying = GameManager.Instance == null || GameManager.Instance.IsPlaying;
            PlayerController local = PlayerController.Local;
            if (cachedLocalPlayer != local)
            {
                cachedLocalPlayer = local;
                cachedLocalHealth = local != null ? local.GetComponent<PlayerHealth>() : null;
            }
            PlayerHealth localHealth = cachedLocalHealth;

            bool canDisplay =
                local != null &&
                !local.IsMonster &&
                isPlaying &&
                !RoomLobbyUI.IsLobbyVisible &&
                !PauseMenuUI.IsPaused &&
                !HUDManager.IsEndMatchVisible &&
                !HUDManager.IsAnyGameplayModalOpen;

            if (canDisplay &&
                (localHealth == null || localHealth.IsAlive) &&
                !SurvivorChatUI.IsTyping &&
                !HUDManager.IsAnyGameplayModalOpen)
            {
                CheckPingInput(local);
            }

            RefreshPingMarkers(canDisplay, local);
        }

        private void CheckPingInput(PlayerController local)
        {
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;

            bool pressedG = kb != null && kb.gKey.wasPressedThisFrame;
            bool pressedMidMouse = mouse != null && mouse.middleButton.wasPressedThisFrame;
            if (!pressedG && !pressedMidMouse) return;

            if (Time.unscaledTime - lastPingSentTime < LocalPingCooldown) return;
            lastPingSentTime = Time.unscaledTime;

            Vector2 worldPos = ResolvePointerWorldPosition(local);
            TacticalPingType pingType = ResolveContextPingType(worldPos);
            string senderName = ResolveSenderLabel(local);

            local.SendTacticalPing(worldPos, pingType, senderName);
        }

        public void ClearAllPings()
        {
            activePings.Clear();
            for (int i = 0; i < widgets.Count; i++)
            {
                if (widgets[i].Root != null && widgets[i].Root.activeSelf)
                {
                    widgets[i].Root.SetActive(false);
                }
            }
        }

        public static void SpawnPing(Vector2 worldPosition, TacticalPingType type, string senderLabel, float duration = 5.5f)
        {
            TacticalPingHUD hud = GetOrCreate();
            if (hud == null) return;
            hud.AddPingInternal(worldPosition, type, senderLabel, duration);
        }

        private void AddPingInternal(Vector2 worldPosition, TacticalPingType type, string senderLabel, float duration)
        {
            // Refresh existing nearby ping from same sender/type to keep HUD clean
            for (int i = 0; i < activePings.Count; i++)
            {
                if (activePings[i].Type == type &&
                    Vector2.Distance(activePings[i].WorldPosition, worldPosition) < 2.2f)
                {
                    activePings[i] = new PingEntry
                    {
                        WorldPosition = worldPosition,
                        Type = type,
                        SenderLabel = senderLabel,
                        ExpireTime = Time.unscaledTime + duration,
                        Duration = duration
                    };
                    PlayPingSfx(type);
                    return;
                }
            }

            if (activePings.Count >= MaxActivePings)
            {
                activePings.RemoveAt(0);
            }

            activePings.Add(new PingEntry
            {
                WorldPosition = worldPosition,
                Type = type,
                SenderLabel = senderLabel,
                ExpireTime = Time.unscaledTime + duration,
                Duration = duration
            });

            PlayPingSfx(type);
        }

        private void RefreshPingMarkers(bool canDisplay, PlayerController local)
        {
            float now = Time.unscaledTime;
            for (int i = activePings.Count - 1; i >= 0; i--)
            {
                if (now >= activePings[i].ExpireTime)
                {
                    activePings.RemoveAt(i);
                }
            }

            if (activePings.Count == 0)
            {
                for (int i = 0; i < widgets.Count; i++)
                {
                    if (widgets[i].Root.activeSelf) widgets[i].Root.SetActive(false);
                }
                return;
            }

            if (cachedMainCamera == null || !cachedMainCamera.isActiveAndEnabled)
            {
                cachedMainCamera = UnityEngine.Camera.main;
            }

            if (!canDisplay || cachedMainCamera == null || local == null)
            {
                for (int i = 0; i < widgets.Count; i++)
                {
                    if (widgets[i].Root.activeSelf) widgets[i].Root.SetActive(false);
                }
                return;
            }

            UnityEngine.Camera cam = cachedMainCamera;
            Vector2 playerPos = local.transform.position;

            for (int i = 0; i < activePings.Count; i++)
            {
                PingEntry ping = activePings[i];
                PingWidget widget = GetOrCreateWidget(i);
                widget.Root.SetActive(true);

                Vector3 vp = cam.WorldToViewportPoint(new Vector3(ping.WorldPosition.x, ping.WorldPosition.y, 0f));
                bool inFront = vp.z > 0f;
                bool onScreen = inFront && vp.x >= 0.05f && vp.x <= 0.95f && vp.y >= 0.08f && vp.y <= 0.92f;

                if (onScreen)
                {
                    widget.Rect.anchorMin = new Vector2(vp.x, vp.y);
                    widget.Rect.anchorMax = new Vector2(vp.x, vp.y);
                    widget.Rect.anchoredPosition = new Vector2(0f, 18f);
                }
                else
                {
                    if (!inFront)
                    {
                        vp.x = 1f - vp.x;
                        vp.y = 1f - vp.y;
                    }

                    Vector2 dir = new Vector2(vp.x - 0.5f, vp.y - 0.5f);
                    if (dir.sqrMagnitude < 0.0001f) dir = Vector2.up;

                    float scaleX = Mathf.Abs(dir.x) > 0.0001f ? 0.44f / Mathf.Abs(dir.x) : 99f;
                    float scaleY = Mathf.Abs(dir.y) > 0.0001f ? 0.38f / Mathf.Abs(dir.y) : 99f;
                    float scale = Mathf.Min(scaleX, scaleY);

                    Vector2 clamped = new Vector2(
                        Mathf.Clamp(0.5f + dir.x * scale, 0.05f, 0.95f),
                        Mathf.Clamp(0.5f + dir.y * scale, 0.10f, 0.88f));

                    widget.Rect.anchorMin = clamped;
                    widget.Rect.anchorMax = clamped;
                    widget.Rect.anchoredPosition = Vector2.zero;
                }

                Color pingColor = GetPingColor(ping.Type);
                float pulse = 0.78f + 0.22f * Mathf.Sin(now * 8f);
                float remain = Mathf.Clamp01((ping.ExpireTime - now) / Mathf.Max(0.1f, ping.Duration));
                float alpha = remain < 0.25f ? (remain / 0.25f) : 1f;

                widget.DiamondCore.color = new Color(pingColor.r, pingColor.g, pingColor.b, alpha * pulse);
                widget.BadgeBg.color = new Color(0.04f, 0.07f, 0.11f, 0.85f * alpha);

                float distMeters = Vector2.Distance(playerPos, ping.WorldPosition);
                string title = GetPingTitle(ping.Type);
                string localizedSender = string.IsNullOrEmpty(ping.SenderLabel)
                    ? string.Empty
                    : (string.Equals(ping.SenderLabel, "DRONE", System.StringComparison.OrdinalIgnoreCase)
                        ? "DRONE"
                        : GameLocalization.LocalizeRoleKey(ping.SenderLabel));
                string sender = string.IsNullOrEmpty(localizedSender) ? "" : $" [{localizedSender}]";
                widget.LabelText.text = $"{title}{sender}\n{distMeters:0}m";
                widget.LabelText.color = new Color(pingColor.r, pingColor.g, pingColor.b, alpha);
            }

            for (int i = activePings.Count; i < widgets.Count; i++)
            {
                if (widgets[i].Root.activeSelf) widgets[i].Root.SetActive(false);
            }
        }

        private Vector2 ResolvePointerWorldPosition(PlayerController local)
        {
            UnityEngine.Camera cam = UnityEngine.Camera.main;
            Mouse mouse = Mouse.current;
            if (cam != null && mouse != null)
            {
                Vector2 screenPos = mouse.position.ReadValue();
                float zDepth = Mathf.Abs(cam.transform.position.z - local.transform.position.z);
                Vector3 wp = cam.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, zDepth));
                return new Vector2(wp.x, wp.y);
            }

            if (DroneController.IsLocalOperatorFlying)
            {
                DroneController drone = FindAnyObjectByType<DroneController>();
                if (drone != null) return drone.transform.position;
            }

            return (Vector2)local.transform.position + (local.FacingDirection * 1.5f);
        }

        private TacticalPingType ResolveContextPingType(Vector2 worldPos)
        {
            // 1. Check nearby AI or Player Monster
            var aiShades = ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                if (aiShades[i] != null && Vector2.Distance(worldPos, aiShades[i].transform.position) <= 2.4f)
                {
                    return TacticalPingType.Threat;
                }
            }

            var players = PlayerHealth.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerHealth ph = players[i];
                if (ph == null) continue;
                float dist = Vector2.Distance(worldPos, ph.transform.position);
                if (dist > 2.2f) continue;

                if (ph.TryGetComponent(out PlayerController pc) && pc.IsMonster && ph.IsAlive)
                {
                    return TacticalPingType.Threat;
                }
                if (ph.IsDowned)
                {
                    return TacticalPingType.Revive;
                }
            }

            // 2. Check nearby repair station
            var stations = TaskLocation.AllStations;
            for (int i = 0; i < stations.Count; i++)
            {
                TaskLocation st = stations[i];
                if (st != null && st.IsActiveForMatch && !st.IsCompleted &&
                    Vector2.Distance(worldPos, st.transform.position) <= 2.4f)
                {
                    return TacticalPingType.Repair;
                }
            }

            // 3. Check nearby ExitZone when unlocked
            bool exitsUnlocked = GameManager.Instance != null && GameManager.Instance.AreEmergencyExitsUnlocked;
            if (exitsUnlocked)
            {
                ExitZone[] exits = FindObjectsByType<ExitZone>(FindObjectsInactive.Exclude);
                for (int i = 0; i < exits.Length; i++)
                {
                    if (exits[i] != null && Vector2.Distance(worldPos, exits[i].transform.position) <= 3.0f)
                    {
                        return TacticalPingType.Exit;
                    }
                }
            }

            return TacticalPingType.Attention;
        }

        private static string ResolveSenderLabel(PlayerController local)
        {
            if (local == null) return string.Empty;
            if (local.TryGetComponent(out PlayerRole role))
            {
                return role.Role.ToString();
            }
            return "Crew";
        }

        private static Color GetPingColor(TacticalPingType type)
        {
            return type switch
            {
                TacticalPingType.Threat => new Color(1.0f, 0.28f, 0.28f),
                TacticalPingType.Revive => new Color(1.0f, 0.62f, 0.16f),
                TacticalPingType.Repair => new Color(0.20f, 0.90f, 1.0f),
                TacticalPingType.Exit => new Color(0.25f, 1.0f, 0.55f),
                _ => new Color(0.98f, 0.90f, 0.38f)
            };
        }

        private static string GetPingTitle(TacticalPingType type)
        {
            return type switch
            {
                TacticalPingType.Threat => "! THE SHADE",
                TacticalPingType.Revive => GameLocalization.Text("+ CỨU ĐỒNG ĐỘI", "+ REVIVE"),
                TacticalPingType.Repair => GameLocalization.Text("[*] SỬA MÁY", "[*] REPAIR"),
                TacticalPingType.Exit => GameLocalization.Text(">> LỐI THOÁT", ">> EXIT"),
                _ => GameLocalization.Text("[!] CHÚ Ý", "[!] ALERT")
            };
        }

        private void EnsureUI()
        {
            if (overlayCanvas != null) return;

            overlayCanvas = GetComponent<Canvas>();
            if (overlayCanvas == null) overlayCanvas = gameObject.AddComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            overlayCanvas.sortingOrder = 105;

            CanvasScaler scaler = GetComponent<CanvasScaler>();
            if (scaler == null) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            GameObject container = new GameObject("TacticalPings", typeof(RectTransform));
            container.transform.SetParent(transform, false);
            RectTransform rt = container.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            markerContainer = container.transform;

            audioSource = GetComponent<AudioSource>();
            if (audioSource == null) audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f;

            pingClip = CreateBlipClip("Tactical_Ping", 880f, 1180f, 0.10f);
            threatPingClip = CreateBlipClip("Tactical_Threat", 720f, 440f, 0.16f);
        }

        private PingWidget GetOrCreateWidget(int index)
        {
            while (widgets.Count <= index)
            {
                GameObject root = new GameObject($"PingMarker_{widgets.Count}", typeof(RectTransform));
                root.transform.SetParent(markerContainer, false);
                RectTransform rt = root.GetComponent<RectTransform>();
                rt.sizeDelta = new Vector2(180f, 52f);
                rt.pivot = new Vector2(0.5f, 0.5f);

                GameObject diamondGo = new GameObject("Diamond", typeof(RectTransform), typeof(Image));
                diamondGo.transform.SetParent(root.transform, false);
                RectTransform drt = diamondGo.GetComponent<RectTransform>();
                drt.anchorMin = new Vector2(0.5f, 1f);
                drt.anchorMax = new Vector2(0.5f, 1f);
                drt.pivot = new Vector2(0.5f, 1f);
                drt.anchoredPosition = Vector2.zero;
                drt.sizeDelta = new Vector2(14f, 14f);
                drt.localEulerAngles = new Vector3(0f, 0f, 45f);
                Image diamondImg = diamondGo.GetComponent<Image>();
                diamondImg.raycastTarget = false;

                GameObject pillGo = new GameObject("Badge", typeof(RectTransform), typeof(Image));
                pillGo.transform.SetParent(root.transform, false);
                RectTransform prt = pillGo.GetComponent<RectTransform>();
                prt.anchorMin = new Vector2(0.5f, 0f);
                prt.anchorMax = new Vector2(0.5f, 0f);
                prt.pivot = new Vector2(0.5f, 0f);
                prt.anchoredPosition = Vector2.zero;
                prt.sizeDelta = new Vector2(174f, 34f);
                Image bgImg = pillGo.GetComponent<Image>();
                bgImg.raycastTarget = false;

                GameObject txtGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
                txtGo.transform.SetParent(pillGo.transform, false);
                RectTransform trt = txtGo.GetComponent<RectTransform>();
                trt.anchorMin = Vector2.zero;
                trt.anchorMax = Vector2.one;
                trt.offsetMin = new Vector2(4f, 2f);
                trt.offsetMax = new Vector2(-4f, -2f);
                TextMeshProUGUI label = txtGo.GetComponent<TextMeshProUGUI>();
                label.fontSize = 12f;
                label.fontStyle = FontStyles.Bold;
                label.alignment = TextAlignmentOptions.Center;
                label.raycastTarget = false;

                VietnameseUiFontUtility.EnsureValidFonts(root);
                root.SetActive(false);

                widgets.Add(new PingWidget
                {
                    Root = root,
                    Rect = rt,
                    BadgeBg = bgImg,
                    DiamondCore = diamondImg,
                    LabelText = label
                });
            }

            return widgets[index];
        }

        private void PlayPingSfx(TacticalPingType type)
        {
            if (AudioListener.pause) return;
            if (Time.unscaledTime - lastPingAudioTime < 0.16f) return;
            lastPingAudioTime = Time.unscaledTime;

            AudioClip clip = type == TacticalPingType.Threat ? threatPingClip : pingClip;
            if (clip != null)
            {
                TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayUiOneShot(
                    clip,
                    type == TacticalPingType.Threat ? 0.34f : 0.26f,
                    Random.Range(0.95f, 1.05f));
            }
        }

        private static AudioClip CreateBlipClip(string name, float f1, float f2, float duration)
        {
            const int sampleRate = 22050;
            int samples = Mathf.Max(256, Mathf.RoundToInt(sampleRate * duration));
            float[] data = new float[samples];
            float phase = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)samples;
                float freq = Mathf.Lerp(f1, f2, t);
                phase += (2f * Mathf.PI * freq) / sampleRate;
                float env = Mathf.Sin(Mathf.Min(1f, t * 10f) * Mathf.PI * 0.5f) * (1f - t);
                data[i] = Mathf.Sin(phase) * env * 0.65f;
            }

            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip(name, data, sampleRate, 0.004f, 0.012f, 0.78f);
        }
    }
}
