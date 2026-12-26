using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Audio;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities.Monster
{
    /// <summary>
    /// Visual and FX controller for The Shade (Xenomorph Chitin Apex Predator).
    /// Features:
    /// 1. Dynamic directional sprite swapping: Overrides body with authentic 8-directional
    ///    Xenomorph Chitin sprites (8-dir Idle and 8-frame Run cycles for all 8 directions).
    /// 2. Real-time predator crimson eye glow via 2D Point Light (Light2D) cutting through darkness.
    /// 3. Visceral 128x128 3-claw bloody laceration FX (FX_Shade_ClawSlash).
    /// 4. Dark matter shadow burst FX (FX_Shade_ShadowBurst) and afterimage trail on Shadow Dash.
    /// 5. Procedural spatial audio integration for slashes, flesh impacts, and shadow whooshes.
    /// </summary>
    public class ShadeVisualView : MonoBehaviour
    {
        private PlayerController controller;
        private ShadeStunState stunState;
        private SpriteRenderer bodyRenderer;
        private AudioSource audioSource;

        // Optional AI control override (used in Offline Solo mode when Shade has no PlayerController)
        private bool aiVisualControlled = false;
        private Vector2 aiFacing = Vector2.down;
        private bool aiMoving = false;
        private bool aiStunnedVisual = false;

        private GameObject redEyesObject;
        private SpriteRenderer eyesRenderer;
        private Light2D predatorEyeLight;
        private Color originalBodyColor = Color.white;
        private Vector3 baseScale = Vector3.one;
        private bool isShadeActive = false;
        private float animTimer = 0f;

        // Runtime combat/dash visual state (LateUpdate respects these instead of overwriting)
        private Color activeBodyColor = Color.white;
        private float activeEyeIntensityScale = 1f;
        private float skillPoseTimer = 0f;
        private Vector2 skillPoseDir = Vector2.down;
        private bool isDashingVisual = false;
        private Coroutine slashMotionCoroutine;
        private Coroutine dashDissolveCoroutine;
        private Coroutine dashTrailCoroutine;

        // Cached Sprite Assets
        private readonly Dictionary<string, Sprite> idleSprites = new Dictionary<string, Sprite>();
        private readonly Dictionary<string, Sprite[]> runSprites = new Dictionary<string, Sprite[]>();
        private static Sprite cachedClawFx;
        private static Sprite cachedBurstFx;
        private static Sprite cachedShadowRingFx;
        private static Sprite cachedShadowWispFx;
        private static Sprite[] cachedBloodFx;
        private static readonly List<GameObject> activeBloodDecals = new List<GameObject>();
        private bool aiAudioConfigured = false;
        private float lastStepCueTime = -10f;
        private float nextStepCueInterval = 0.45f;
        private bool isLightExposedVisual = false;
        private bool isStrongLightVisual = false;
        private float lightBurnSmokeTimer = 0f;
        private float currentStealthAlpha = 1f;
        private Color skinBaseTint = Color.white;
        private Color skinEyeColor = new Color(0.20f, 0.88f, 0.95f, 1.0f);

        // Predator eye glint in pitch darkness & oily claw/void footprints
        private struct TrailDecalEntry
        {
            public GameObject Go;
            public SpriteRenderer Renderer;
            public float SpawnTime;
            public float InitialAlpha;
            public float Lifetime;
        }

        private const int MaxTrailDecals = 14;
        private const float TrailLifetimeSeconds = 4.2f;
        private readonly List<TrailDecalEntry> activeTrailDecals = new List<TrailDecalEntry>(MaxTrailDecals);
        private float nextEyeGlintTime = 4.2f;
        private float eyeGlintEndTime = -1f;
        private float eyeGlintDuration = 0.26f;
        private float nextTrailSpawnTime;
        private float nextVoidWispTime;
        private bool trailLeftFoot;
        private static Sprite cachedTrailPrintSprite;
        private static Texture2D cachedTrailPrintTex;

        public void SetSkinCode(string skinCode)
        {
            if (string.Equals(skinCode, "SKIN_SHADE_VOID_WRAITH", System.StringComparison.OrdinalIgnoreCase))
            {
                skinBaseTint = new Color(0.76f, 0.56f, 1.0f, 1f);
                skinEyeColor = new Color(0.84f, 0.24f, 1.0f, 1f);
            }
            else
            {
                skinBaseTint = Color.white;
                skinEyeColor = new Color(0.20f, 0.88f, 0.95f, 1.0f);
            }

            if (predatorEyeLight != null)
            {
                predatorEyeLight.color = skinEyeColor;
            }
        }

        private static bool IsDedicatedHeadless =>
            SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null ||
            TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer;

        private void Awake()
        {
            if (IsDedicatedHeadless)
            {
                enabled = false;
                return;
            }

            controller = GetComponent<PlayerController>();
            stunState = GetComponent<ShadeStunState>();
            baseScale = transform.localScale.sqrMagnitude > 0.0001f ? transform.localScale : Vector3.one;
            bodyRenderer = GetComponentInChildren<SpriteRenderer>();
            if (bodyRenderer != null)
            {
                originalBodyColor = bodyRenderer.color;
            }

            audioSource = GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }
            ProceduralAudioUtility.Configure3DSource(audioSource, 1.8f, 16.5f);

            LoadShadeSprites();
            EnsureEyesHierarchy();

            if (stunState != null)
            {
                stunState.OnStunApplied += HandleEmpStunApplied;
            }
        }

        private void OnDestroy()
        {
            if (stunState != null)
            {
                stunState.OnStunApplied -= HandleEmpStunApplied;
            }
            ClearTrailDecals();
        }

        private void HandleEmpStunApplied(float durationSeconds)
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }

            ProceduralAudioUtility.PlayWorldOneShot(ShadeAudioSynthesizer.GetShadeGrowlClip(), transform.position, 0.36f, 0.82f, 2.0f, 16.5f);

            StartCoroutine(EmpSparkBurstRoutine(durationSeconds));
        }

        private IEnumerator EmpSparkBurstRoutine(float durationSeconds)
        {
            float elapsed = 0f;
            float nextSparkTime = 0f;

            while (elapsed < durationSeconds && stunState != null && stunState.IsStunned)
            {
                elapsed += Time.deltaTime;
                if (elapsed >= nextSparkTime)
                {
                    nextSparkTime = elapsed + UnityEngine.Random.Range(0.14f, 0.26f);
                    SpawnEmpSpark();
                }
                yield return null;
            }
        }

        private void SpawnEmpSpark()
        {
            GameObject sparkGo = new GameObject("FX_EMP_Spark");
            Vector2 jitter = UnityEngine.Random.insideUnitCircle * 0.45f;
            sparkGo.transform.position = (Vector2)transform.position + new Vector2(jitter.x, jitter.y + 0.25f);
            sparkGo.transform.localScale = Vector3.one * UnityEngine.Random.Range(0.35f, 0.65f);

            SpriteRenderer sr = sparkGo.AddComponent<SpriteRenderer>();
            sr.sprite = cachedBurstFx != null ? cachedBurstFx : GetClawSlashFallbackSprite();
            sr.sortingLayerName = "Characters";
            sr.sortingOrder = 16;
            sr.color = new Color(0.15f, 0.92f, 1.0f, 0.9f);

            StartCoroutine(FadeBurstCoroutine(sparkGo, sr));
        }

        private IEnumerator FadeBurstCoroutine(GameObject go, SpriteRenderer sr)
        {
            float duration = 0.28f;
            float elapsed = 0f;
            while (elapsed < duration)
            {
                if (go == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = elapsed / duration;
                Color c = sr.color;
                c.a = Mathf.Lerp(0.85f, 0f, t);
                sr.color = c;
                go.transform.localScale = Vector3.Lerp(Vector3.one * 0.8f, Vector3.one * 1.5f, t);
                yield return null;
            }
            if (go != null) Destroy(go);
        }

        private void OnDisable()
        {
            ResetActiveSkillVisuals();
        }

        private void ResetActiveSkillVisuals()
        {
            if (slashMotionCoroutine != null)
            {
                StopCoroutine(slashMotionCoroutine);
                slashMotionCoroutine = null;
            }
            if (dashDissolveCoroutine != null)
            {
                StopCoroutine(dashDissolveCoroutine);
                dashDissolveCoroutine = null;
            }
            if (dashTrailCoroutine != null)
            {
                StopCoroutine(dashTrailCoroutine);
                dashTrailCoroutine = null;
            }

            isDashingVisual = false;
            skillPoseTimer = 0f;
            activeBodyColor = Color.white;
            activeEyeIntensityScale = 1f;
            transform.localScale = baseScale;
        }

        private void LoadShadeSprites()
        {
            // 1. Load 8-directional idle sprites
            Sprite[] idles = Resources.LoadAll<Sprite>("Monster/Shade_Idle_8Dir");
            if (idles != null)
            {
                for (int i = 0; i < idles.Length; i++)
                {
                    string name = idles[i].name;
                    if (name.Contains("SouthEast")) idleSprites["SouthEast"] = idles[i];
                    else if (name.Contains("SouthWest")) idleSprites["SouthWest"] = idles[i];
                    else if (name.Contains("South")) idleSprites["South"] = idles[i];
                    else if (name.Contains("NorthEast")) idleSprites["NorthEast"] = idles[i];
                    else if (name.Contains("NorthWest")) idleSprites["NorthWest"] = idles[i];
                    else if (name.Contains("North")) idleSprites["North"] = idles[i];
                    else if (name.Contains("East")) idleSprites["East"] = idles[i];
                    else if (name.Contains("West")) idleSprites["West"] = idles[i];
                }
            }

            // 2. Load 8-directional run animations (8 frames each)
            string[] directions = { "South", "SouthEast", "East", "NorthEast", "North", "NorthWest", "West", "SouthWest" };
            for (int i = 0; i < directions.Length; i++)
            {
                string dir = directions[i];
                Sprite[] frames = Resources.LoadAll<Sprite>($"Monster/Shade_Run_{dir}");
                if (frames != null && frames.Length > 0)
                {
                    // Sort frames numerically by suffix _0.._7
                    System.Array.Sort(frames, (a, b) => string.CompareOrdinal(a.name, b.name));
                    runSprites[dir] = frames;
                }
            }

            // 3. Load combat FX sprites
            if (cachedClawFx == null)
            {
                cachedClawFx = Resources.Load<Sprite>("Monster/FX_Shade_ClawSlash");
            }

            if (cachedBurstFx == null)
            {
                cachedBurstFx = Resources.Load<Sprite>("Monster/FX_Shade_ShadowBurst");
            }

            if (cachedBloodFx == null || cachedBloodFx.Length == 0)
            {
                var b1 = Resources.Load<Sprite>("Monster/FX_Blood_Splash");
                var b2 = Resources.Load<Sprite>("Monster/FX_Blood_Droplets");
                var bList = new List<Sprite>();
                if (b1 != null) bList.Add(b1);
                if (b2 != null) bList.Add(b2);
                cachedBloodFx = bList.ToArray();
            }
        }

        private void EnsureEyesHierarchy()
        {
            if (IsDedicatedHeadless) return;

            Transform found = transform.Find("ShadeRedEyes");
            if (found != null)
            {
                redEyesObject = found.gameObject;
                eyesRenderer = redEyesObject.GetComponent<SpriteRenderer>();
                if (eyesRenderer != null) eyesRenderer.enabled = false;

                predatorEyeLight = redEyesObject.GetComponent<Light2D>();
                if (predatorEyeLight == null)
                {
                    predatorEyeLight = redEyesObject.AddComponent<Light2D>();
                    predatorEyeLight.lightType = Light2D.LightType.Point;
                    predatorEyeLight.color = skinEyeColor;
                    predatorEyeLight.intensity = 0.80f;
                    predatorEyeLight.pointLightInnerRadius = 0.2f;
                    predatorEyeLight.pointLightOuterRadius = 1.8f;
                    predatorEyeLight.falloffIntensity = 0.75f;
                    predatorEyeLight.volumetricEnabled = true;
                    predatorEyeLight.volumeIntensity = 0.08f;
                    TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(predatorEyeLight);
                }
                else
                {
                    predatorEyeLight.color = skinEyeColor;
                    predatorEyeLight.volumetricEnabled = true;
                    predatorEyeLight.volumeIntensity = 0.08f;
                    TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(predatorEyeLight);
                }
            }
            else
            {
                redEyesObject = new GameObject("ShadeRedEyes");
                redEyesObject.transform.SetParent(transform, false);
                redEyesObject.transform.localPosition = new Vector3(0f, 0.38f, -0.05f);

                eyesRenderer = redEyesObject.AddComponent<SpriteRenderer>();
                eyesRenderer.sortingLayerName = "Characters";
                eyesRenderer.sortingOrder = 14;
                eyesRenderer.enabled = false; // Native face pixels already feature detailed eyes

                // Add 2D Point Light for predator eye glow cutting through darkness (Cyan bioluminescence)
                predatorEyeLight = redEyesObject.AddComponent<Light2D>();
                predatorEyeLight.lightType = Light2D.LightType.Point;
                predatorEyeLight.color = skinEyeColor;
                predatorEyeLight.intensity = 0.80f;
                predatorEyeLight.pointLightInnerRadius = 0.2f;
                predatorEyeLight.pointLightOuterRadius = 1.8f;
                predatorEyeLight.falloffIntensity = 0.75f;
                predatorEyeLight.volumetricEnabled = true;
                predatorEyeLight.volumeIntensity = 0.08f;
                TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(predatorEyeLight);
            }

            redEyesObject.SetActive(false);
        }

        public void SetAiState(Vector2 facing, bool moving, bool isStunned)
        {
            if (!aiAudioConfigured)
            {
                aiAudioConfigured = true;
                ConfigureAudioForAI();
            }

            aiVisualControlled = true;
            if (facing.sqrMagnitude > 0.001f)
            {
                aiFacing = facing.normalized;
            }
            aiMoving = moving;
            aiStunnedVisual = isStunned;

            if (!isShadeActive)
            {
                SetShadeAppearance(true);
            }
        }

        public void ConfigureAudioForAI()
        {
            if (audioSource == null) return;
            ProceduralAudioUtility.Configure3DSource(audioSource, 1.8f, 16.5f);
        }

        public void CancelSkillVisuals()
        {
            ResetActiveSkillVisuals();
        }

        public void TriggerDetectionAlert()
        {
            if (audioSource != null)
            {
                audioSource.PlayOneShot(ShadeAudioSynthesizer.GetShadeGrowlClip(), 0.42f);
            }
        }

        public void PlayProximityStepCue(bool stalking)
        {
            if (!isShadeActive || AudioListener.pause) return;

            if (Time.time - lastStepCueTime < nextStepCueInterval) return;
            lastStepCueTime = Time.time;
            nextStepCueInterval = stalking ? UnityEngine.Random.Range(0.40f, 0.48f) : UnityEngine.Random.Range(0.58f, 0.68f);

            float pitch = stalking ? UnityEngine.Random.Range(0.92f, 1.09f) : UnityEngine.Random.Range(0.84f, 0.98f);
            float vol = stalking ? UnityEngine.Random.Range(0.36f, 0.44f) : UnityEngine.Random.Range(0.26f, 0.34f);
            bool isLocalMonsterOwner = !aiVisualControlled && controller != null && (!controller.IsSpawned || controller.IsOwner);
            if (isLocalMonsterOwner)
            {
                ProceduralAudioUtility.PlayUiOneShot(ShadeAudioSynthesizer.GetShadeStepClip(), vol * 0.55f, pitch);
            }
            else
            {
                ProceduralAudioUtility.PlayWorldOneShot(ShadeAudioSynthesizer.GetShadeStepClip(), transform.position, vol, pitch, 3.2f, 20.0f);
            }
        }

        public void TriggerDoorScratchFeedback(Vector2 doorDir)
        {
            if (audioSource != null)
            {
                audioSource.PlayOneShot(ShadeAudioSynthesizer.GetClawScrapeClip(), 0.62f);
            }

            Vector2 dir = doorDir.sqrMagnitude > 0.001f ? doorDir.normalized : aiFacing;
            if (dir.sqrMagnitude > 0.001f)
            {
                aiFacing = dir;
                skillPoseDir = dir;
                skillPoseTimer = 0.22f;
                ApplyImmediateSkillSprite(dir);
                SpawnDoorScratchSparks(dir);
            }
        }

        private void SpawnDoorScratchSparks(Vector2 doorDir)
        {
            GameObject sparkGo = new GameObject("FX_DoorScratch");
            sparkGo.transform.position = (Vector2)transform.position + doorDir * 0.58f;
            float baseAngle = (Mathf.Atan2(doorDir.y, doorDir.x) * Mathf.Rad2Deg) - 90f;
            sparkGo.transform.rotation = Quaternion.Euler(0f, 0f, baseAngle + UnityEngine.Random.Range(-18f, 18f));

            SpriteRenderer sr = sparkGo.AddComponent<SpriteRenderer>();
            sr.sprite = cachedClawFx != null ? cachedClawFx : GetClawSlashFallbackSprite();
            sr.sortingLayerName = GetBodySortingLayer();
            sr.sortingOrder = GetBodySortingOrder() + 5;
            sr.color = new Color(1.0f, 0.55f, 0.22f, 0.92f);

            Light2D sparkLight = sparkGo.AddComponent<Light2D>();
            sparkLight.lightType = Light2D.LightType.Point;
            sparkLight.color = new Color(1.0f, 0.45f, 0.15f, 1.0f);
            sparkLight.intensity = 1.6f;
            sparkLight.pointLightInnerRadius = 0.15f;
            sparkLight.pointLightOuterRadius = 1.6f;
            sparkLight.falloffIntensity = 0.7f;
            TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(sparkLight);

            StartCoroutine(AnimateDoorScratchCoroutine(sparkGo, sr, sparkLight));
        }

        private IEnumerator AnimateDoorScratchCoroutine(GameObject go, SpriteRenderer sr, Light2D light)
        {
            float duration = 0.20f;
            float elapsed = 0f;
            Vector3 startScale = new Vector3(0.45f, 0.45f, 1f);
            Vector3 endScale = new Vector3(0.76f, 0.76f, 1f);
            Color c = sr.color;
            float startInt = light != null ? light.intensity : 0f;

            while (elapsed < duration)
            {
                if (go == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                go.transform.localScale = Vector3.Lerp(startScale, endScale, t);
                sr.color = new Color(c.r, c.g, c.b, Mathf.Lerp(c.a, 0f, t));
                if (light != null) light.intensity = Mathf.Lerp(startInt, 0f, t);
                yield return null;
            }

            if (go != null) Destroy(go);
        }

        public void TriggerAttackTelegraphFeedback(Vector2 aimDir, bool isDash)
        {
            if (aimDir.sqrMagnitude > 0.001f)
            {
                skillPoseDir = aimDir.normalized;
                skillPoseTimer = isDash ? 0.30f : 0.24f;
                ApplyImmediateSkillSprite(skillPoseDir);
            }

            if (audioSource != null)
            {
                audioSource.PlayOneShot(ShadeAudioSynthesizer.GetClawScrapeClip(), isDash ? 0.65f : 0.45f);
            }

            if (!isDashingVisual)
            {
                transform.localScale = new Vector3(baseScale.x * 0.90f, baseScale.y * 1.10f, baseScale.z);
                activeEyeIntensityScale = 1.6f;
            }
        }

        private void Update()
        {
            if (IsDedicatedHeadless) return;
            if (!aiVisualControlled && controller == null) return;

            bool shouldBeShade = aiVisualControlled || (controller != null && controller.IsMonster);
            if (shouldBeShade != isShadeActive)
            {
                SetShadeAppearance(shouldBeShade);
            }

            if (skillPoseTimer > 0f)
            {
                skillPoseTimer = Mathf.Max(0f, skillPoseTimer - Time.deltaTime);
                if (skillPoseTimer <= 0f && !isDashingVisual)
                {
                    activeEyeIntensityScale = 1f;
                    transform.localScale = baseScale;
                }
            }

            if (isShadeActive && redEyesObject != null && redEyesObject.activeSelf)
            {
                Vector2 rawFacing = aiVisualControlled ? aiFacing : controller.FacingDirection;
                Vector2 facing = (isDashingVisual || skillPoseTimer > 0f) ? skillPoseDir : rawFacing;
                redEyesObject.transform.localPosition = new Vector3(facing.x * 0.14f, 0.38f + (facing.y * 0.08f), -0.05f);

                // Menacing pulsing predator eye glow (short-circuits/dims when EMP stunned)
                bool isStunned = aiStunnedVisual || (stunState != null && stunState.IsStunned);
                float pulse = isStunned
                    ? (Mathf.Sin(Time.time * 42f) > 0f ? 0.25f : 0.05f)
                    : (0.80f + (0.20f * Mathf.Sin(Time.time * 7f)));
                if (predatorEyeLight != null)
                {
                    float dirFactor = facing.y > 0.5f ? 0.45f : 0.80f;
                    float stunDim = isStunned ? 0.25f : 1.0f;
                    predatorEyeLight.intensity = dirFactor * pulse * activeEyeIntensityScale * stunDim;
                }
            }

            UpdateTrailDecals();
        }

        private void LateUpdate()
        {
            if (IsDedicatedHeadless) return;
            if (!isShadeActive || bodyRenderer == null) return;
            if (!aiVisualControlled && controller == null) return;

            Vector2 currentFacing = aiVisualControlled ? aiFacing : controller.FacingDirection;
            bool isMovingNow = aiVisualControlled ? aiMoving : controller.IsMoving;

            if (isDashingVisual || skillPoseTimer > 0f)
            {
                string skillDirKey = ResolveDirectionKey(skillPoseDir);
                Sprite actionSprite = ResolveActionPoseSprite(skillDirKey);
                if (actionSprite != null)
                {
                    bodyRenderer.sprite = actionSprite;
                }
            }
            else if (isMovingNow && !aiStunnedVisual)
            {
                string dirKey = ResolveDirectionKey(currentFacing);
                animTimer += Time.deltaTime * 10f;
                int frameIndex = Mathf.FloorToInt(animTimer) % 8;

                if (runSprites.TryGetValue(dirKey, out Sprite[] frames) && frames != null && frames.Length > 0)
                {
                    int safeIndex = Mathf.Clamp(frameIndex, 0, frames.Length - 1);
                    bodyRenderer.sprite = frames[safeIndex];
                }
                else if (idleSprites.TryGetValue(dirKey, out Sprite idleSprite))
                {
                    bodyRenderer.sprite = idleSprite;
                }
            }
            else
            {
                string dirKey = ResolveDirectionKey(currentFacing);
                if (idleSprites.TryGetValue(dirKey, out Sprite idleSprite))
                {
                    bodyRenderer.sprite = idleSprite;
                }
            }

            // For remote networked Player Shade proxies (whose owner runs ShadeCombatController),
            // mirror light exposure locally so Survivors visibly uncover stealth when shining a flashlight.
            if (!aiVisualControlled && controller != null && controller.IsSpawned && !controller.IsOwner)
            {
                Vector2 pos = transform.position;
                bool inSafe = TheLastSignal.Entities.Environment.Interactables.SafeLightJunction.IsPositionInSafeZone(pos);
                bool inSub = TheLastSignal.Entities.Environment.ContestedPowerSubstation.IsPositionInPoweredZone(pos, out _);
                bool inScene = TheLastSignal.Systems.Lighting.LightingController.EvaluateSceneLightSources(pos);
                isStrongLightVisual = inSafe || inSub;
                isLightExposedVisual = isStrongLightVisual || inScene;
            }

            // Preserve active skill tint/transparency, electric cyan flicker on EMP stun, or light/shadow stealth
            bool isStunnedVisual = aiStunnedVisual || (stunState != null && stunState.IsStunned);
            if (!aiVisualControlled && controller != null && isMovingNow && !isStunnedVisual && !isDashingVisual && skillPoseTimer <= 0f)
            {
                PlayProximityStepCue(controller.IsSprinting);
            }
            bool inStealthDarkness = !isLightExposedVisual && !isStunnedVisual && !isDashingVisual && skillPoseTimer <= 0f;
            float targetAlpha = 1f;
            if (inStealthDarkness)
            {
                // Near-invisible when lurking still in darkness; very faint translucent silhouette when prowling
                bool isLocalMonsterOwner = !aiVisualControlled && controller != null && (!controller.IsSpawned || controller.IsOwner);
                float hiddenAlpha = isMovingNow ? 0.15f : 0.06f;
                targetAlpha = isLocalMonsterOwner ? Mathf.Max(0.38f, hiddenAlpha) : hiddenAlpha;
            }
            currentStealthAlpha = Mathf.MoveTowards(currentStealthAlpha, targetAlpha, Time.deltaTime * (isLightExposedVisual ? 10f : 3.2f));

            if (isStunnedVisual && !isDashingVisual)
            {
                float spark = 0.5f + 0.5f * Mathf.Sin(Time.time * 36f);
                bodyRenderer.color = Color.Lerp(new Color(0.25f, 0.90f, 1.0f, 1f), Color.white, spark * 0.65f);
                if (predatorEyeLight != null) predatorEyeLight.intensity = 0.85f;
            }
            else if (isLightExposedVisual && !isDashingVisual && skillPoseTimer <= 0f)
            {
                if (isStrongLightVisual)
                {
                    float burnFlicker = 0.5f + 0.5f * Mathf.Sin(Time.time * 22f);
                    bodyRenderer.color = Color.Lerp(
                        new Color(1.0f, 0.56f, 0.24f, 0.90f),
                        new Color(1.0f, 0.94f, 0.78f, 0.98f),
                        burnFlicker);

                    if (predatorEyeLight != null) predatorEyeLight.intensity = 0.30f;

                    lightBurnSmokeTimer -= Time.deltaTime;
                    if (lightBurnSmokeTimer <= 0f)
                    {
                        lightBurnSmokeTimer = 0.28f;
                        SpawnLightBurnWisp();
                    }
                }
                else
                {
                    bodyRenderer.color = new Color(0.92f * skinBaseTint.r, 0.88f * skinBaseTint.g, 0.82f * skinBaseTint.b, currentStealthAlpha);
                    if (predatorEyeLight != null) predatorEyeLight.intensity = 0.58f;
                }
            }
            else
            {
                Color c = activeBodyColor * skinBaseTint;
                c.a = Mathf.Min(activeBodyColor.a, currentStealthAlpha);
                bodyRenderer.color = c;

                float glintBoost = 0f;
                if (inStealthDarkness && !isStunnedVisual && isShadeActive)
                {
                    float now = Time.time;
                    if (eyeGlintEndTime < 0f && now >= nextEyeGlintTime)
                    {
                        eyeGlintDuration = 0.26f;
                        eyeGlintEndTime = now + eyeGlintDuration;
                        nextEyeGlintTime = now + UnityEngine.Random.Range(3.5f, 6.5f);
                    }

                    if (now <= eyeGlintEndTime)
                    {
                        float p = 1f - Mathf.Clamp01((eyeGlintEndTime - now) / eyeGlintDuration);
                        glintBoost = Mathf.Sin(p * Mathf.PI);
                    }
                    else
                    {
                        eyeGlintEndTime = -1f;
                    }
                }
                else
                {
                    eyeGlintEndTime = -1f;
                }

                if (predatorEyeLight != null)
                {
                    float baseDark = isMovingNow ? 0.36f : 0.24f;
                    predatorEyeLight.intensity = inStealthDarkness
                        ? Mathf.Lerp(baseDark, 1.15f, glintBoost)
                        : (0.80f * activeEyeIntensityScale);
                }
                if (eyesRenderer != null)
                {
                    Color ec = eyesRenderer.color;
                    ec.a = inStealthDarkness ? Mathf.Lerp(0.55f, 1.0f, glintBoost) : 1.0f;
                    eyesRenderer.color = ec;
                    eyesRenderer.transform.localScale = Vector3.one * Mathf.Lerp(1.0f, 1.32f, glintBoost);
                }
            }

            // Oily claw-prints & subtle void wisps trailing The Shade while prowling
            if (isShadeActive && isMovingNow && !isStunnedVisual && !isDashingVisual)
            {
                float now = Time.time;
                if (now >= nextTrailSpawnTime)
                {
                    nextTrailSpawnTime = now + (inStealthDarkness ? 1.05f : 0.65f);
                    SpawnTrailDecal(currentFacing, inStealthDarkness);
                }

                if (!inStealthDarkness && now >= nextVoidWispTime)
                {
                    nextVoidWispTime = now + UnityEngine.Random.Range(0.28f, 0.46f);
                    SpawnDarkTrailWisp();
                }
            }
        }

        private void SpawnTrailDecal(Vector2 facing, bool inStealth)
        {
            if (activeTrailDecals.Count >= MaxTrailDecals)
            {
                TrailDecalEntry oldest = activeTrailDecals[0];
                activeTrailDecals.RemoveAt(0);
                if (oldest.Go != null) Destroy(oldest.Go);
            }

            Vector2 dir = facing.sqrMagnitude > 0.001f ? facing.normalized : Vector2.down;
            Vector2 right = new Vector2(-dir.y, dir.x);
            trailLeftFoot = !trailLeftFoot;
            Vector2 footOffset = right * (trailLeftFoot ? -0.14f : 0.14f) + new Vector2(0f, -0.24f);

            GameObject go = new GameObject("FX_Shade_TrailPrint");
            go.transform.position = (Vector2)transform.position + footOffset;
            float angle = (Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg) - 90f;
            go.transform.rotation = Quaternion.Euler(0f, 0f, angle + UnityEngine.Random.Range(-10f, 10f));
            go.transform.localScale = Vector3.one * UnityEngine.Random.Range(0.26f, 0.34f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = GetTrailPrintSprite();
            sr.sortingLayerName = "Floor";
            sr.sortingOrder = 13;
            float initAlpha = inStealth ? 0.16f : 0.38f;
            sr.color = new Color(0.05f, 0.02f, 0.06f, initAlpha);

            activeTrailDecals.Add(new TrailDecalEntry
            {
                Go = go,
                Renderer = sr,
                SpawnTime = Time.time,
                InitialAlpha = initAlpha,
                Lifetime = TrailLifetimeSeconds
            });
        }

        private void UpdateTrailDecals()
        {
            if (activeTrailDecals.Count == 0) return;
            float now = Time.time;
            for (int i = activeTrailDecals.Count - 1; i >= 0; i--)
            {
                TrailDecalEntry entry = activeTrailDecals[i];
                if (entry.Go == null || entry.Renderer == null)
                {
                    activeTrailDecals.RemoveAt(i);
                    continue;
                }

                float age = now - entry.SpawnTime;
                if (age >= entry.Lifetime)
                {
                    Destroy(entry.Go);
                    activeTrailDecals.RemoveAt(i);
                    continue;
                }

                float fade = 1f - Mathf.Clamp01(age / entry.Lifetime);
                Color c = entry.Renderer.color;
                c.a = entry.InitialAlpha * fade * fade;
                entry.Renderer.color = c;
            }
        }

        private void ClearTrailDecals()
        {
            for (int i = 0; i < activeTrailDecals.Count; i++)
            {
                if (activeTrailDecals[i].Go != null)
                {
                    Destroy(activeTrailDecals[i].Go);
                }
            }
            activeTrailDecals.Clear();
        }

        private void SpawnDarkTrailWisp()
        {
            GameObject wispGo = new GameObject("FX_Shade_VoidWisp");
            Vector2 jitter = UnityEngine.Random.insideUnitCircle * 0.24f;
            wispGo.transform.position = (Vector2)transform.position + new Vector2(jitter.x, jitter.y - 0.18f);
            wispGo.transform.localScale = Vector3.one * UnityEngine.Random.Range(0.24f, 0.42f);

            SpriteRenderer sr = wispGo.AddComponent<SpriteRenderer>();
            sr.sprite = cachedShadowWispFx != null ? cachedShadowWispFx : (cachedBurstFx != null ? cachedBurstFx : GetTrailPrintSprite());
            sr.sortingLayerName = GetBodySortingLayer();
            sr.sortingOrder = Mathf.Max(0, GetBodySortingOrder() - 1);
            sr.color = new Color(0.08f, 0.04f, 0.12f, 0.42f);

            StartCoroutine(FadeLightBurnWispCoroutine(wispGo, sr));
        }

        private static float SmoothStep01(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Sprite GetTrailPrintSprite()
        {
            if (cachedTrailPrintSprite != null) return cachedTrailPrintSprite;

            const int size = 32;
            cachedTrailPrintTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    // Oily palm + 3 sharp forward claw marks
                    float palm = SmoothStep01(0.55f, 0.12f, Vector2.Distance(new Vector2(nx, ny), new Vector2(0f, -0.35f)));
                    float c1 = SmoothStep01(0.18f, 0.04f, Vector2.Distance(new Vector2(nx * 1.6f, ny * 0.85f), new Vector2(-0.55f, 0.30f)));
                    float c2 = SmoothStep01(0.18f, 0.04f, Vector2.Distance(new Vector2(nx * 1.6f, ny * 0.78f), new Vector2(0.0f, 0.48f)));
                    float c3 = SmoothStep01(0.18f, 0.04f, Vector2.Distance(new Vector2(nx * 1.6f, ny * 0.85f), new Vector2(0.55f, 0.30f)));
                    float a = Mathf.Clamp01(Mathf.Max(palm * 0.82f, Mathf.Max(c1, Mathf.Max(c2, c3))));
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            cachedTrailPrintTex.SetPixels(px);
            cachedTrailPrintTex.Apply(false, true);
            cachedTrailPrintSprite = Sprite.Create(cachedTrailPrintTex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size);
            cachedTrailPrintSprite.hideFlags = HideFlags.HideAndDontSave;
            return cachedTrailPrintSprite;
        }

        /// <summary>
        /// Drives visible Shade weakness/burn feedback when caught in normal or strong light sources.
        /// </summary>
        public void SetLightExposureVisual(bool isExposed, bool isStrongLight)
        {
            isLightExposedVisual = isExposed;
            isStrongLightVisual = isExposed && isStrongLight;
            if (!isStrongLightVisual)
            {
                lightBurnSmokeTimer = 0.05f;
            }
        }

        private void SpawnLightBurnWisp()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer) return;

            GameObject wispGo = new GameObject("FX_ShadeLightBurn");
            Vector2 jitter = UnityEngine.Random.insideUnitCircle * 0.32f;
            wispGo.transform.position = (Vector2)transform.position + new Vector2(jitter.x, jitter.y + 0.20f);
            wispGo.transform.localScale = Vector3.one * UnityEngine.Random.Range(0.28f, 0.52f);

            SpriteRenderer sr = wispGo.AddComponent<SpriteRenderer>();
            sr.sprite = cachedBurstFx != null ? cachedBurstFx : GetClawSlashFallbackSprite();
            sr.sortingLayerName = GetBodySortingLayer();
            sr.sortingOrder = GetBodySortingOrder() + 4;
            sr.color = new Color(1.0f, 0.70f, 0.32f, 0.78f);

            StartCoroutine(FadeLightBurnWispCoroutine(wispGo, sr));
        }

        private IEnumerator FadeLightBurnWispCoroutine(GameObject go, SpriteRenderer sr)
        {
            float duration = 0.35f;
            float elapsed = 0f;
            Vector3 startPos = go.transform.position;
            Vector3 startScale = go.transform.localScale;
            Color c = sr.color;

            while (elapsed < duration)
            {
                if (go == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                go.transform.position = startPos + Vector3.up * (0.45f * t);
                go.transform.localScale = startScale * (1f + 0.6f * t);
                sr.color = new Color(c.r, c.g, c.b, Mathf.Lerp(c.a, 0f, t));
                yield return null;
            }

            if (go != null) Destroy(go);
        }

        private void ApplyImmediateSkillSprite(Vector2 dir)
        {
            if (bodyRenderer == null) return;
            Sprite s = ResolveActionPoseSprite(ResolveDirectionKey(dir));
            if (s != null)
            {
                bodyRenderer.sprite = s;
            }
        }

        private Sprite ResolveActionPoseSprite(string dirKey)
        {
            if (runSprites.TryGetValue(dirKey, out Sprite[] frames) && frames != null && frames.Length > 0)
            {
                // Frame 2 showcases the outstretched forward pounce silhouette best
                int poseIdx = Mathf.Min(2, frames.Length - 1);
                if (frames[poseIdx] != null) return frames[poseIdx];
            }

            if (idleSprites.TryGetValue(dirKey, out Sprite idleSprite))
            {
                return idleSprite;
            }

            return bodyRenderer != null ? bodyRenderer.sprite : null;
        }

        private string ResolveDirectionKey(Vector2 dir)
        {
            if (dir.sqrMagnitude < 0.001f) return "South";

            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            if (angle < 0) angle += 360f;

            if (angle >= 337.5f || angle < 22.5f) return "East";
            if (angle >= 22.5f && angle < 67.5f) return "NorthEast";
            if (angle >= 67.5f && angle < 112.5f) return "North";
            if (angle >= 112.5f && angle < 157.5f) return "NorthWest";
            if (angle >= 157.5f && angle < 202.5f) return "West";
            if (angle >= 202.5f && angle < 247.5f) return "SouthWest";
            if (angle >= 247.5f && angle < 292.5f) return "South";
            return "SouthEast"; // 292.5f to 337.5f
        }

        public void SetShadeAppearance(bool active)
        {
            isShadeActive = active;

            if (idleSprites.Count == 0)
            {
                LoadShadeSprites();
            }

            if (redEyesObject == null)
            {
                EnsureEyesHierarchy();
            }

            if (bodyRenderer == null)
            {
                bodyRenderer = GetComponentInChildren<SpriteRenderer>();
                if (bodyRenderer != null)
                {
                    originalBodyColor = bodyRenderer.color;
                }
            }

            if (bodyRenderer != null)
            {
                if (active)
                {
                    activeBodyColor = Color.white;
                    bodyRenderer.color = Color.white;
                    Vector2 dirVec = aiVisualControlled ? aiFacing : (controller != null ? controller.FacingDirection : Vector2.down);
                    string dirKey = ResolveDirectionKey(dirVec);
                    if (idleSprites.TryGetValue(dirKey, out Sprite s) && s != null)
                    {
                        bodyRenderer.sprite = s;
                    }
                }
                else
                {
                    ResetActiveSkillVisuals();
                    bodyRenderer.color = originalBodyColor;
                    if (controller != null)
                    {
                        controller.SpeedMultiplier = 1.0f;
                    }
                }
            }

            if (redEyesObject != null)
            {
                redEyesObject.SetActive(active);
            }

            // Hide normal survivor flashlight cone if acting as The Shade
            Transform flashlight = transform.Find("FlashlightCone") ?? transform.Find("DroneFlashlight");
            if (flashlight != null)
            {
                flashlight.gameObject.SetActive(!active);
            }
        }

        private string GetBodySortingLayer()
        {
            return bodyRenderer != null ? bodyRenderer.sortingLayerName : "Characters";
        }

        private int GetBodySortingOrder()
        {
            return bodyRenderer != null ? bodyRenderer.sortingOrder : 0;
        }

        /// <summary>
        /// Instantiates a forward-oriented claw slash arc with swipe rotation, non-destructive lunge feedback, and blood decals.
        /// </summary>
        public void PlaySlashEffect(Vector2 position, Vector2 aimDirection, bool hitSurvivor)
        {
            if (IsDedicatedHeadless) return;

            Vector2 dir = aimDirection.sqrMagnitude > 0.0001f ? aimDirection.normalized : Vector2.down;

            // 1. Play cutting whoosh & flesh tearing impact sounds without digital clipping
            ProceduralAudioUtility.PlayWorldOneShot(ShadeAudioSynthesizer.GetClawSlashClip(), position, 0.60f, UnityEngine.Random.Range(0.94f, 1.06f), 1.8f, 16.5f);
            if (hitSurvivor)
            {
                ProceduralAudioUtility.PlayWorldOneShot(ShadeAudioSynthesizer.GetFleshImpactClip(), position, 0.62f, UnityEngine.Random.Range(0.95f, 1.05f), 2.0f, 16.5f);
                ProceduralAudioUtility.PlayWorldOneShot(ShadeAudioSynthesizer.GetSurvivorPainClip(), position, 0.52f, UnityEngine.Random.Range(0.96f, 1.04f), 2.0f, 16.5f);
            }

            // 2. Non-destructive strike pose + forward phantom lunge echo (never shifts Player transform/Collider2D)
            if (slashMotionCoroutine != null)
            {
                StopCoroutine(slashMotionCoroutine);
                transform.localScale = baseScale;
            }
            ApplyImmediateSkillSprite(dir);
            slashMotionCoroutine = StartCoroutine(AnimateSlashPoseCoroutine(dir, hitSurvivor));

            // 3. Camera Shake on hit or heavy attack
            if (hitSurvivor)
            {
                TheLastSignal.Entities.Camera.CameraFollow.Shake(0.14f, 0.20f);
            }
            else
            {
                TheLastSignal.Entities.Camera.CameraFollow.Shake(0.05f, 0.07f);
            }

            // 4. Spawn visual claw slash arc aligned directly along aimDirection (-90 deg compensates +Y art orientation)
            GameObject slashGo = new GameObject("FX_ClawSlash");
            slashGo.transform.position = position - (dir * 0.28f);

            float baseAngle = (Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg) - 90f;
            slashGo.transform.rotation = Quaternion.Euler(0f, 0f, baseAngle + 14f);

            SpriteRenderer sr = slashGo.AddComponent<SpriteRenderer>();
            sr.sprite = cachedClawFx != null ? cachedClawFx : GetClawSlashFallbackSprite();
            sr.sortingLayerName = GetBodySortingLayer();
            sr.sortingOrder = GetBodySortingOrder() + 5;
            sr.color = hitSurvivor ? new Color(1.0f, 0.94f, 0.95f, 1.0f) : new Color(0.96f, 0.76f, 0.80f, 0.95f);

            // 5. Dynamic Light2D Crimson Flash in darkness
            Light2D slashLight = slashGo.AddComponent<Light2D>();
            slashLight.lightType = Light2D.LightType.Point;
            slashLight.color = hitSurvivor ? new Color(1.0f, 0.14f, 0.20f, 1.0f) : new Color(0.95f, 0.22f, 0.32f, 0.85f);
            slashLight.intensity = hitSurvivor ? 2.8f : 1.5f;
            slashLight.pointLightInnerRadius = 0.25f;
            slashLight.pointLightOuterRadius = 2.2f;
            slashLight.falloffIntensity = 0.65f;
            TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(slashLight);

            StartCoroutine(AnimateSlashCoroutine(slashGo, sr, slashLight, baseAngle, hitSurvivor));

            // 6. Spawn Blood Decal on Floor when hitting a Survivor
            if (hitSurvivor)
            {
                SpawnBloodSplatterDecal(position, dir);
            }
        }

        private IEnumerator AnimateSlashPoseCoroutine(Vector2 aimDirection, bool hitSurvivor)
        {
            skillPoseDir = aimDirection;
            skillPoseTimer = 0.14f;

            if (!isDashingVisual)
            {
                SpawnForwardStrikeEcho(aimDirection, hitSurvivor);
            }

            Vector3 windupScale = new Vector3(baseScale.x * 0.92f, baseScale.y * 1.07f, baseScale.z);
            Vector3 strikeScale = new Vector3(baseScale.x * 1.15f, baseScale.y * 0.88f, baseScale.z);

            float windupTime = 0.03f;
            float strikeTime = 0.05f;
            float settleTime = 0.08f;
            float elapsed = 0f;

            while (elapsed < windupTime)
            {
                if (isDashingVisual) yield break;
                elapsed += Time.deltaTime;
                transform.localScale = Vector3.Lerp(baseScale, windupScale, Mathf.Clamp01(elapsed / windupTime));
                yield return null;
            }

            elapsed = 0f;
            while (elapsed < strikeTime)
            {
                if (isDashingVisual) yield break;
                elapsed += Time.deltaTime;
                transform.localScale = Vector3.Lerp(windupScale, strikeScale, Mathf.Clamp01(elapsed / strikeTime));
                yield return null;
            }

            elapsed = 0f;
            while (elapsed < settleTime)
            {
                if (isDashingVisual) yield break;
                elapsed += Time.deltaTime;
                transform.localScale = Vector3.Lerp(strikeScale, baseScale, Mathf.Clamp01(elapsed / settleTime));
                yield return null;
            }

            if (!isDashingVisual)
            {
                transform.localScale = baseScale;
            }
            slashMotionCoroutine = null;
        }

        private void SpawnForwardStrikeEcho(Vector2 aimDirection, bool hitSurvivor)
        {
            string dirKey = ResolveDirectionKey(aimDirection);
            Sprite poseSprite = ResolveActionPoseSprite(dirKey);
            if (poseSprite == null) return;

            GameObject echoGo = new GameObject("FX_SlashStrikeEcho");
            Vector3 startPos = transform.position;
            Vector3 endPos = startPos + (Vector3)(aimDirection * 0.28f);
            echoGo.transform.position = startPos;
            echoGo.transform.localScale = baseScale;

            SpriteRenderer sr = echoGo.AddComponent<SpriteRenderer>();
            sr.sprite = poseSprite;
            sr.sortingLayerName = GetBodySortingLayer();
            sr.sortingOrder = GetBodySortingOrder() - 1;
            sr.color = hitSurvivor
                ? new Color(0.85f, 0.14f, 0.28f, 0.58f)
                : new Color(0.32f, 0.14f, 0.45f, 0.50f);

            StartCoroutine(AnimateStrikeEchoCoroutine(echoGo, sr, startPos, endPos));
        }

        private IEnumerator AnimateStrikeEchoCoroutine(GameObject echoGo, SpriteRenderer sr, Vector3 startPos, Vector3 endPos)
        {
            float duration = 0.12f;
            float elapsed = 0f;
            Color startColor = sr.color;

            while (elapsed < duration)
            {
                if (echoGo == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float ease = 1f - (1f - t) * (1f - t);

                echoGo.transform.position = Vector3.Lerp(startPos, endPos, ease);
                sr.color = new Color(startColor.r, startColor.g, startColor.b, Mathf.Lerp(startColor.a, 0f, t));
                yield return null;
            }

            if (echoGo != null) Destroy(echoGo);
        }

        private IEnumerator AnimateSlashCoroutine(GameObject slashGo, SpriteRenderer sr, Light2D light, float baseAngle, bool hitSurvivor)
        {
            float duration = 0.18f;
            float elapsed = 0f;
            Vector3 startScale = new Vector3(0.52f, 0.52f, 1f);
            Vector3 targetScale = hitSurvivor ? new Vector3(1.08f, 1.08f, 1f) : new Vector3(0.96f, 0.96f, 1f);
            float startLightIntensity = light != null ? light.intensity : 0f;
            Color startColor = sr.color;

            while (elapsed < duration)
            {
                if (slashGo == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float easeOut = 1f - (1f - t) * (1f - t);

                // Sweep the claw arc through a fast 28 deg strike motion
                float sweepAngle = Mathf.Lerp(baseAngle + 14f, baseAngle - 14f, easeOut);
                slashGo.transform.rotation = Quaternion.Euler(0f, 0f, sweepAngle);
                slashGo.transform.localScale = Vector3.Lerp(startScale, targetScale, easeOut);

                float alpha = t < 0.35f ? 1f : Mathf.Clamp01(1f - Mathf.Pow((t - 0.35f) / 0.65f, 1.4f));
                sr.color = new Color(startColor.r, startColor.g, startColor.b, startColor.a * alpha);

                if (light != null)
                {
                    light.intensity = Mathf.Lerp(startLightIntensity, 0f, t * t);
                }

                yield return null;
            }

            if (slashGo != null) Destroy(slashGo);
        }

        public static void ClearAllBloodDecals()
        {
            for (int i = activeBloodDecals.Count - 1; i >= 0; i--)
            {
                if (activeBloodDecals[i] != null)
                {
                    Destroy(activeBloodDecals[i]);
                }
            }
            activeBloodDecals.Clear();
        }

        private void SpawnBloodSplatterDecal(Vector2 position, Vector2 aimDirection)
        {
            GameObject bloodGo = new GameObject("Decal_BloodSplatter");
            activeBloodDecals.Add(bloodGo);
            Vector2 offset = aimDirection.normalized * UnityEngine.Random.Range(0.2f, 0.5f);
            bloodGo.transform.position = position + offset;
            bloodGo.transform.rotation = Quaternion.Euler(0f, 0f, UnityEngine.Random.Range(0f, 360f));
            float scale = UnityEngine.Random.Range(0.65f, 1.15f);
            bloodGo.transform.localScale = new Vector3(scale, scale, 1f);

            SpriteRenderer sr = bloodGo.AddComponent<SpriteRenderer>();
            if (cachedBloodFx != null && cachedBloodFx.Length > 0)
            {
                sr.sprite = cachedBloodFx[UnityEngine.Random.Range(0, cachedBloodFx.Length)];
            }
            else
            {
                sr.sprite = GetBloodSplatterFallbackSprite();
            }

            sr.sortingLayerName = "Floor";
            sr.sortingOrder = 15; // Above floor tiles, below obstacles/characters
            sr.color = new Color(0.85f, 0.05f, 0.08f, 0.92f);

            StartCoroutine(FadeBloodDecalCoroutine(bloodGo, sr));
        }

        private IEnumerator FadeBloodDecalCoroutine(GameObject bloodGo, SpriteRenderer sr)
        {
            yield return new WaitForSeconds(14f);
            if (bloodGo == null || sr == null)
            {
                activeBloodDecals.Remove(bloodGo);
                yield break;
            }
            float fadeDuration = 3f;
            float elapsed = 0f;
            Color c = sr.color;

            while (elapsed < fadeDuration)
            {
                if (bloodGo == null || sr == null)
                {
                    activeBloodDecals.Remove(bloodGo);
                    yield break;
                }
                elapsed += Time.deltaTime;
                float t = elapsed / fadeDuration;
                sr.color = new Color(c.r, c.g, c.b, Mathf.Lerp(c.a, 0f, t));
                yield return null;
            }
            activeBloodDecals.Remove(bloodGo);
            if (bloodGo != null) Destroy(bloodGo);
        }

        private static Sprite GetBloodSplatterFallbackSprite()
        {
            int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            Color clear = new Color(0, 0, 0, 0);
            Color blood = new Color(0.75f, 0.05f, 0.08f, 0.95f);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), new Vector2(16, 16));
                    float noise = Mathf.PerlinNoise(x * 0.2f, y * 0.2f) * 6f;
                    if (dist < (7f + noise))
                    {
                        tex.SetPixel(x, y, blood);
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 32f);
        }

        /// <summary>
        /// Spawns dark matter bursts, body shadow dissolve, and trajectory-matched afterimages during Shadow Dash.
        /// </summary>
        public void PlayDashEffect(Vector2 startPos, Vector2 endPos, float duration = 0.18f)
        {
            if (IsDedicatedHeadless) return;

            float safeDuration = Mathf.Max(0.05f, duration);
            Vector2 dashDir = endPos - startPos;
            if (dashDir.sqrMagnitude < 0.0001f)
            {
                if (aiVisualControlled && aiFacing.sqrMagnitude > 0.001f)
                {
                    dashDir = aiFacing.normalized;
                }
                else
                {
                    dashDir = controller != null && controller.FacingDirection.sqrMagnitude > 0.001f
                        ? controller.FacingDirection.normalized
                        : Vector2.down;
                }
            }
            else
            {
                dashDir.Normalize();
            }

            if (audioSource != null)
            {
                audioSource.PlayOneShot(ShadeAudioSynthesizer.GetShadowDashClip(), 0.72f);
            }

            // Screen Dash Impulse
            TheLastSignal.Entities.Camera.CameraFollow.Shake(0.08f, 0.11f);

            if (slashMotionCoroutine != null)
            {
                StopCoroutine(slashMotionCoroutine);
                slashMotionCoroutine = null;
            }
            if (dashDissolveCoroutine != null)
            {
                StopCoroutine(dashDissolveCoroutine);
            }
            if (dashTrailCoroutine != null)
            {
                StopCoroutine(dashTrailCoroutine);
            }

            skillPoseDir = dashDir;
            ApplyImmediateSkillSprite(dashDir);
            Sprite dashSprite = ResolveActionPoseSprite(ResolveDirectionKey(dashDir));

            // Spawn launch dark matter burst behind Shade
            SpawnBurstFx(startPos, dashDir, false);

            // Dissolve body into dark matter shadow across the exact dash duration
            dashDissolveCoroutine = StartCoroutine(DissolveBodyDuringDashCoroutine(safeDuration, endPos, dashDir));

            // Trail follows the same ease-out quadratic curve as PerformDashCoroutine
            dashTrailCoroutine = StartCoroutine(SpawnShadowTrailCoroutine(startPos, endPos, dashSprite, safeDuration));
        }

        private IEnumerator DissolveBodyDuringDashCoroutine(float duration, Vector2 endPos, Vector2 dashDir)
        {
            isDashingVisual = true;

            Color phantomColor = new Color(0.38f, 0.22f, 0.58f, 0.36f);
            Vector3 dashStretch = new Vector3(baseScale.x * 1.18f, baseScale.y * 0.85f, baseScale.z);

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);

                if (t < 0.22f)
                {
                    float phase = t / 0.22f;
                    activeBodyColor = Color.Lerp(Color.white, phantomColor, phase);
                    activeEyeIntensityScale = Mathf.Lerp(1f, 0.45f, phase);
                    transform.localScale = Vector3.Lerp(baseScale, dashStretch, phase);
                }
                else if (t < 0.78f)
                {
                    activeBodyColor = phantomColor;
                    activeEyeIntensityScale = 0.45f;
                    transform.localScale = dashStretch;
                }
                else
                {
                    float phase = (t - 0.78f) / 0.22f;
                    activeBodyColor = Color.Lerp(phantomColor, Color.white, phase);
                    activeEyeIntensityScale = Mathf.Lerp(0.45f, 1f, phase);
                    transform.localScale = Vector3.Lerp(dashStretch, baseScale, phase);
                }

                yield return null;
            }

            isDashingVisual = false;
            activeBodyColor = Color.white;
            activeEyeIntensityScale = 1f;
            transform.localScale = baseScale;
            dashDissolveCoroutine = null;

            // Re-materialize brake SFX and arrival burst at exact landing
            if (audioSource != null)
            {
                audioSource.PlayOneShot(ShadeAudioSynthesizer.GetClawScrapeClip(), 0.58f);
            }

            Vector2 landingPos = ((Vector2)transform.position - endPos).sqrMagnitude < 1.5f
                ? (Vector2)transform.position
                : endPos;
            SpawnBurstFx(landingPos, -dashDir, true);
        }

        private void SpawnBurstFx(Vector2 pos, Vector2 biasDir, bool isLanding)
        {
            string sortLayer = GetBodySortingLayer();
            int burstOrder = GetBodySortingOrder() - 2;

            // 1. Hollow dark-matter shockwave ring behind The Shade
            GameObject ringGo = new GameObject("FX_ShadowBurst");
            ringGo.transform.position = pos;
            ringGo.transform.localScale = Vector3.one * (isLanding ? 0.65f : 0.50f);

            SpriteRenderer ringSr = ringGo.AddComponent<SpriteRenderer>();
            ringSr.sprite = GetShadowRingSprite();
            ringSr.sortingLayerName = sortLayer;
            ringSr.sortingOrder = burstOrder;
            ringSr.color = isLanding
                ? new Color(0.72f, 0.14f, 0.30f, 0.85f)
                : new Color(0.38f, 0.16f, 0.56f, 0.80f);

            Light2D burstLight = ringGo.AddComponent<Light2D>();
            burstLight.lightType = Light2D.LightType.Point;
            burstLight.color = isLanding ? new Color(0.90f, 0.16f, 0.28f, 1f) : new Color(0.45f, 0.18f, 0.65f, 1f);
            burstLight.intensity = isLanding ? 1.4f : 1.0f;
            burstLight.pointLightInnerRadius = 0.15f;
            burstLight.pointLightOuterRadius = 1.6f;
            burstLight.falloffIntensity = 0.7f;
            TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(burstLight);

            StartCoroutine(AnimateShadowRingCoroutine(ringGo, ringSr, burstLight, isLanding ? 1.25f : 1.05f));

            // 2. Radial dark-matter smoke wisps behind The Shade
            int wispCount = 6;
            Sprite wispSprite = GetShadowWispSprite();
            for (int i = 0; i < wispCount; i++)
            {
                float baseAngle = (i / (float)wispCount) * Mathf.PI * 2f + UnityEngine.Random.Range(-0.25f, 0.25f);
                Vector2 dir = new Vector2(Mathf.Cos(baseAngle), Mathf.Sin(baseAngle));
                Vector2 vel = (dir + biasDir * 0.35f).normalized * UnityEngine.Random.Range(0.45f, 0.85f);

                GameObject wispGo = new GameObject("FX_ShadowWisp");
                wispGo.transform.position = pos + dir * 0.12f;
                wispGo.transform.localScale = Vector3.one * UnityEngine.Random.Range(0.55f, 0.85f);

                SpriteRenderer wispSr = wispGo.AddComponent<SpriteRenderer>();
                wispSr.sprite = wispSprite;
                wispSr.sortingLayerName = sortLayer;
                wispSr.sortingOrder = burstOrder;
                wispSr.color = (i % 2 == 0)
                    ? new Color(0.10f, 0.06f, 0.18f, 0.88f)
                    : new Color(0.52f, 0.12f, 0.32f, 0.72f);

                StartCoroutine(AnimateShadowWispCoroutine(wispGo, wispSr, vel));
            }
        }

        private IEnumerator AnimateShadowRingCoroutine(GameObject go, SpriteRenderer sr, Light2D light, float endScale)
        {
            float duration = 0.22f;
            float elapsed = 0f;
            Vector3 startScaleVec = go.transform.localScale;
            Vector3 endScaleVec = Vector3.one * endScale;
            Color startCol = sr.color;
            float startIntensity = light != null ? light.intensity : 0f;

            while (elapsed < duration)
            {
                if (go == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float ease = 1f - (1f - t) * (1f - t);

                go.transform.localScale = Vector3.Lerp(startScaleVec, endScaleVec, ease);
                sr.color = new Color(startCol.r, startCol.g, startCol.b, Mathf.Lerp(startCol.a, 0f, t));
                if (light != null) light.intensity = Mathf.Lerp(startIntensity, 0f, t);
                yield return null;
            }

            if (go != null) Destroy(go);
        }

        private IEnumerator AnimateShadowWispCoroutine(GameObject go, SpriteRenderer sr, Vector2 driftVelocity)
        {
            float duration = 0.22f;
            float elapsed = 0f;
            Vector3 startPos = go.transform.position;
            Vector3 startScaleVec = go.transform.localScale;
            Color startCol = sr.color;

            while (elapsed < duration)
            {
                if (go == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float ease = 1f - (1f - t) * (1f - t);

                go.transform.position = startPos + (Vector3)(driftVelocity * (ease * 0.7f));
                go.transform.localScale = Vector3.Lerp(startScaleVec, startScaleVec * 0.3f, t);
                sr.color = new Color(startCol.r, startCol.g, startCol.b, Mathf.Lerp(startCol.a, 0f, t));
                yield return null;
            }

            if (go != null) Destroy(go);
        }

        private IEnumerator SpawnShadowTrailCoroutine(Vector2 startPos, Vector2 endPos, Sprite dashSprite, float duration)
        {
            int steps = 6;
            float interval = duration / steps;
            string sortLayer = GetBodySortingLayer();
            int afterimageOrder = GetBodySortingOrder() - 1;

            for (int i = 0; i < steps; i++)
            {
                float t = Mathf.Clamp01((float)i / steps);
                // Match PerformDashCoroutine's ease-out quadratic motion curve
                float curve = 1f - (1f - t) * (1f - t);
                Vector2 ghostPos = Vector2.Lerp(startPos, endPos, curve);

                GameObject ghost = new GameObject("FX_ShadowAfterimage");
                ghost.transform.position = ghostPos;
                ghost.transform.localScale = baseScale;

                SpriteRenderer sr = ghost.AddComponent<SpriteRenderer>();
                sr.sprite = dashSprite != null ? dashSprite : (bodyRenderer != null ? bodyRenderer.sprite : null);
                sr.sortingLayerName = sortLayer;
                sr.sortingOrder = afterimageOrder;
                sr.color = new Color(0.34f, 0.18f, 0.56f, 0.72f);

                StartCoroutine(FadeGhostCoroutine(ghost, sr));
                yield return new WaitForSeconds(interval);
            }

            dashTrailCoroutine = null;
        }

        private IEnumerator FadeGhostCoroutine(GameObject ghost, SpriteRenderer sr)
        {
            float duration = 0.24f;
            float elapsed = 0f;
            if (ghost == null || sr == null) yield break;
            Color startColor = sr.color;
            Vector3 startScaleVec = ghost.transform.localScale;

            while (elapsed < duration)
            {
                if (ghost == null || sr == null) yield break;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                sr.color = new Color(startColor.r, startColor.g, startColor.b, Mathf.Lerp(startColor.a, 0f, t));
                ghost.transform.localScale = Vector3.Lerp(startScaleVec, startScaleVec * 0.84f, t);
                yield return null;
            }

            if (ghost != null) Destroy(ghost);
        }

        private static Sprite GetShadowRingSprite()
        {
            if (cachedShadowRingFx != null) return cachedShadowRingFx;

            int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            Color clear = new Color(0, 0, 0, 0);
            float center = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), new Vector2(center, center));
                    float ringDist = Mathf.Abs(dist - 24f);
                    if (ringDist < 5.5f)
                    {
                        float alpha = Mathf.Clamp01(1f - (ringDist / 5.5f));
                        tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha * alpha));
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }
            tex.Apply();
            cachedShadowRingFx = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 48f);
            return cachedShadowRingFx;
        }

        private static Sprite GetShadowWispSprite()
        {
            if (cachedShadowWispFx != null) return cachedShadowWispFx;

            int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            Color clear = new Color(0, 0, 0, 0);
            float center = (size - 1) * 0.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), new Vector2(center, center));
                    float norm = dist / (center * 0.9f);
                    if (norm < 1f)
                    {
                        float alpha = Mathf.Pow(1f - norm, 1.8f);
                        tex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }
            tex.Apply();
            cachedShadowWispFx = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 48f);
            return cachedShadowWispFx;
        }

        private static Sprite GetClawSlashFallbackSprite()
        {
            int size = 48;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Point;
            Color clear = new Color(0, 0, 0, 0);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    tex.SetPixel(x, y, clear);
                }
            }

            // Draw upward-opening (+Y) 3-claw arcs to match FX_Shade_ClawSlash orientation (-90 deg compensated)
            Vector2 center = new Vector2(24, 10);
            Color brightRed = new Color(1.0f, 0.25f, 0.30f, 1.0f);
            Color darkRed = new Color(0.65f, 0.06f, 0.12f, 0.85f);

            float[] radii = new float[] { 20f, 24f, 28f };
            foreach (float r in radii)
            {
                for (float a = -0.7f; a <= 0.7f; a += 0.02f)
                {
                    int px = (int)(center.x + Mathf.Sin(a) * (r * 0.85f));
                    int py = (int)(center.y + Mathf.Cos(a) * r);
                    if (px >= 0 && px < size && py >= 0 && py < size)
                    {
                        tex.SetPixel(px, py, brightRed);
                        if (py - 1 >= 0) tex.SetPixel(px, py - 1, darkRed);
                    }
                }
            }

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 32f);
        }
    }
}
