using UnityEngine;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Drives the player's visual appearance:
    /// 1. Feeds IsMoving/MoveX/MoveY into the Animator for blend trees.
    /// 2. Dynamically swaps the SpriteRenderer's sprite between 8 directional idle frames
    ///    and plays 8 authentic dedicated running animations (8 frames each) for all 8 directions.
    /// 3. Guarantees Unlit material and correct color at runtime to prevent black silhouettes.
    /// </summary>
    [RequireComponent(typeof(Animator))]
    public class PlayerAnimator : MonoBehaviour
    {
        private static readonly int IsMovingParam = Animator.StringToHash("IsMoving");
        private static readonly int MoveXParam = Animator.StringToHash("MoveX");
        private static readonly int MoveYParam = Animator.StringToHash("MoveY");

        [SerializeField] private PlayerController playerController;
        [SerializeField] private SpriteRenderer spriteRenderer;

        [Header("8-Directional Idle Sprites")]
        [SerializeField] private Sprite idleSouth;
        [SerializeField] private Sprite idleSouthEast;
        [SerializeField] private Sprite idleEast;
        [SerializeField] private Sprite idleNorthEast;
        [SerializeField] private Sprite idleNorth;
        [SerializeField] private Sprite idleNorthWest;
        [SerializeField] private Sprite idleWest;
        [SerializeField] private Sprite idleSouthWest;

        [Header("8-Directional Run Animations (8 frames each)")]
        [SerializeField] private float animationFps = 10f;
        [SerializeField] private Sprite[] runEast = new Sprite[8];
        [SerializeField] private Sprite[] runNorthEast = new Sprite[8];
        [SerializeField] private Sprite[] runNorth = new Sprite[8];
        [SerializeField] private Sprite[] runNorthWest = new Sprite[8];
        [SerializeField] private Sprite[] runWest = new Sprite[8];
        [SerializeField] private Sprite[] runSouthWest = new Sprite[8];
        [SerializeField] private Sprite[] runSouth = new Sprite[8];
        [SerializeField] private Sprite[] runSouthEast = new Sprite[8];

        [Header("Idle Breathing Animation")]
        [SerializeField] private bool enableIdleBreathing = false;
        [SerializeField] private float breatheFrequency = 2.5f;
        [SerializeField] private float breatheAmplitude = 0.025f;

        private Animator animator;
        private PlayerRole playerRole;
        private string loadedCharacterPrefix;
        private float animTimer = 0f;
        private Vector3 initialScale;

        public Sprite IdleSouth => idleSouth;
        public Sprite IdleSouthEast => idleSouthEast;
        public Sprite IdleEast => idleEast;
        public Sprite IdleNorthEast => idleNorthEast;
        public Sprite IdleNorth => idleNorth;
        public Sprite IdleNorthWest => idleNorthWest;
        public Sprite IdleWest => idleWest;
        public Sprite IdleSouthWest => idleSouthWest;

        private static bool IsDedicatedHeadless =>
            SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null ||
            Core.Bootstrap.GameBootstrap.CurrentMode == Core.Bootstrap.LaunchMode.DedicatedServer;

        private void Awake()
        {
            if (IsDedicatedHeadless)
            {
                enabled = false;
                return;
            }

            animator = GetComponent<Animator>();
            if (playerController == null)
            {
                playerController = GetComponent<PlayerController>();
            }

            if (spriteRenderer == null)
            {
                spriteRenderer = GetComponent<SpriteRenderer>();
            }

            playerRole = GetComponent<PlayerRole>();
            if (playerRole != null)
            {
                playerRole.OnRoleChanged += HandleRoleChanged;
            }

            initialScale = transform.localScale;

            // Cleanup any EquippedTool child if present
            Transform toolChild = transform.Find("EquippedTool");
            if (toolChild != null)
            {
                Destroy(toolChild.gameObject);
            }

            ApplyCharacterSpritesForRole(playerRole != null ? playerRole.Role : Core.SurvivorRole.Engineer, forceReload: false);

            // Fallback 3: Ensure sprite renderer is white and has valid 2D material
            if (spriteRenderer != null)
            {
                spriteRenderer.color = Color.white;

                if (spriteRenderer.sharedMaterial == null ||
                    spriteRenderer.sharedMaterial.name.StartsWith("Sprite-Lit-Default", System.StringComparison.OrdinalIgnoreCase))
                {
                    Material pixelSmoothMat = Resources.Load<Material>("Materials/M_Sprite_Lit_PixelSmooth_Runtime");
                    if (pixelSmoothMat != null)
                    {
                        spriteRenderer.sharedMaterial = pixelSmoothMat;
                    }
                    else if (spriteRenderer.sharedMaterial == null)
                    {
                        Shader litShader = Shader.Find("Universal Render Pipeline/2D/Sprite-Lit-Default") ?? Shader.Find("Sprites/Default");
                        if (litShader != null)
                        {
                            spriteRenderer.material = new Material(litShader);
                        }
                    }
                }

                if (idleSouth != null && (spriteRenderer.sprite == null || spriteRenderer.sprite.name.Contains("Placeholder") || (spriteRenderer.sprite.texture != null && spriteRenderer.sprite.texture.width <= 16)))
                {
                    spriteRenderer.sprite = idleSouth;
                }
            }
        }

        private void OnDestroy()
        {
            if (playerRole != null)
            {
                playerRole.OnRoleChanged -= HandleRoleChanged;
            }
        }

        private void HandleRoleChanged(Core.SurvivorRole newRole)
        {
            ApplyCharacterSpritesForRole(newRole, forceReload: true);
        }

        private void ApplyCharacterSpritesForRole(Core.SurvivorRole role, bool forceReload)
        {
            bool isLogistics = role == Core.SurvivorRole.Logistics;
            bool isDroneOperator = role == Core.SurvivorRole.DroneOperator;
            string prefix = isLogistics ? "Logistics" : (isDroneOperator ? "DroneOperator" : "Engineer");
            int cellSize = (isLogistics || isDroneOperator) ? 96 : 92;
            float ppu = (isLogistics || isDroneOperator) ? 67f : 64f;

            if (forceReload && loadedCharacterPrefix == prefix)
            {
                return;
            }

            if (forceReload || idleSouth == null || isLogistics || isDroneOperator)
            {
                LoadIdleSpritesFromResources(prefix, cellSize, ppu);
            }

            bool needRunLoad = forceReload || isLogistics || isDroneOperator;
            if (needRunLoad || runEast == null || runEast.Length == 0 || runEast[0] == null) runEast = LoadAnimationFrames($"{prefix}_Run_East", cellSize, ppu);
            if (needRunLoad || runNorthEast == null || runNorthEast.Length == 0 || runNorthEast[0] == null) runNorthEast = LoadAnimationFrames($"{prefix}_Run_NorthEast", cellSize, ppu);
            if (needRunLoad || runNorth == null || runNorth.Length == 0 || runNorth[0] == null) runNorth = LoadAnimationFrames($"{prefix}_Run_North", cellSize, ppu);
            if (needRunLoad || runNorthWest == null || runNorthWest.Length == 0 || runNorthWest[0] == null) runNorthWest = LoadAnimationFrames($"{prefix}_Run_NorthWest", cellSize, ppu);
            if (needRunLoad || runWest == null || runWest.Length == 0 || runWest[0] == null) runWest = LoadAnimationFrames($"{prefix}_Run_West", cellSize, ppu);
            if (needRunLoad || runSouthWest == null || runSouthWest.Length == 0 || runSouthWest[0] == null) runSouthWest = LoadAnimationFrames($"{prefix}_Run_SouthWest", cellSize, ppu);
            if (needRunLoad || runSouth == null || runSouth.Length == 0 || runSouth[0] == null) runSouth = LoadAnimationFrames($"{prefix}_Run_South", cellSize, ppu);
            if (needRunLoad || runSouthEast == null || runSouthEast.Length == 0 || runSouthEast[0] == null) runSouthEast = LoadAnimationFrames($"{prefix}_Run_SouthEast", cellSize, ppu);

            loadedCharacterPrefix = prefix;

            if (spriteRenderer != null && idleSouth != null)
            {
                Vector2 facing = playerController != null ? playerController.FacingDirection : Vector2.down;
                spriteRenderer.sprite = GetDirectionalSprite(facing) ?? idleSouth;
            }
        }

        private void LoadIdleSpritesFromResources(string prefix, int cellSize, float ppu)
        {
            idleSouth = idleSouthEast = idleEast = idleNorthEast = null;
            idleNorth = idleNorthWest = idleWest = idleSouthWest = null;

            Sprite[] loaded = Resources.LoadAll<Sprite>($"{prefix}_Idle_8Dir");
            if (loaded != null && loaded.Length > 0)
            {
                foreach (var s in loaded)
                {
                    if (s.name == $"{prefix}_Idle_South") idleSouth = s;
                    else if (s.name == $"{prefix}_Idle_SouthEast") idleSouthEast = s;
                    else if (s.name == $"{prefix}_Idle_East") idleEast = s;
                    else if (s.name == $"{prefix}_Idle_NorthEast") idleNorthEast = s;
                    else if (s.name == $"{prefix}_Idle_North") idleNorth = s;
                    else if (s.name == $"{prefix}_Idle_NorthWest") idleNorthWest = s;
                    else if (s.name == $"{prefix}_Idle_West") idleWest = s;
                    else if (s.name == $"{prefix}_Idle_SouthWest") idleSouthWest = s;
                }
            }

            // Fallback: If sliced sprites could not be loaded via Resources.LoadAll, slice directly from Texture2D
            if (idleSouth == null)
            {
                Texture2D tex = Resources.Load<Texture2D>($"{prefix}_Idle_8Dir");
                if (tex != null)
                {
                    idleSouth = Sprite.Create(tex, new Rect(0, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleSouth.name = $"{prefix}_Idle_South";
                    idleSouthEast = Sprite.Create(tex, new Rect(cellSize, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleSouthEast.name = $"{prefix}_Idle_SouthEast";
                    idleEast = Sprite.Create(tex, new Rect(cellSize * 2, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleEast.name = $"{prefix}_Idle_East";
                    idleNorthEast = Sprite.Create(tex, new Rect(cellSize * 3, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleNorthEast.name = $"{prefix}_Idle_NorthEast";
                    idleNorth = Sprite.Create(tex, new Rect(cellSize * 4, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleNorth.name = $"{prefix}_Idle_North";
                    idleNorthWest = Sprite.Create(tex, new Rect(0, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleNorthWest.name = $"{prefix}_Idle_NorthWest";
                    idleWest = Sprite.Create(tex, new Rect(cellSize, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleWest.name = $"{prefix}_Idle_West";
                    idleSouthWest = Sprite.Create(tex, new Rect(cellSize * 2, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    idleSouthWest.name = $"{prefix}_Idle_SouthWest";
                }
            }
        }

        private Sprite[] LoadAnimationFrames(string sheetName, int cellSize = 92, float ppu = 64f)
        {
            Sprite[] loaded = Resources.LoadAll<Sprite>(sheetName);
            if (loaded != null && loaded.Length > 0)
            {
                int maxIndex = -1;
                foreach (var s in loaded)
                {
                    int underscore = s.name.LastIndexOf('_');
                    if (underscore >= 0 && int.TryParse(s.name.Substring(underscore + 1), out int parsedIdx))
                    {
                        if (parsedIdx > maxIndex) maxIndex = parsedIdx;
                    }
                }

                int total = (maxIndex >= 0) ? (maxIndex + 1) : 8;
                Sprite[] frames = new Sprite[total];
                foreach (var s in loaded)
                {
                    for (int i = 0; i < total; i++)
                    {
                        if (s.name.EndsWith($"_{i}"))
                        {
                            frames[i] = s;
                            break;
                        }
                    }
                }
                if (frames[0] != null) return frames;
            }

            // Fallback: Slice directly from Texture2D
            Texture2D tex = Resources.Load<Texture2D>(sheetName);
            if (tex != null)
            {
                Sprite[] frames = new Sprite[8];
                bool isHorizontalStrip = tex.height <= cellSize && tex.width >= cellSize * 8;
                if (isHorizontalStrip)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        frames[i] = Sprite.Create(tex, new Rect(cellSize * i, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    }
                }
                else
                {
                    frames[0] = Sprite.Create(tex, new Rect(0, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[1] = Sprite.Create(tex, new Rect(cellSize, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[2] = Sprite.Create(tex, new Rect(cellSize * 2, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[3] = Sprite.Create(tex, new Rect(cellSize * 3, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[4] = Sprite.Create(tex, new Rect(cellSize * 4, cellSize, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[5] = Sprite.Create(tex, new Rect(0, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[6] = Sprite.Create(tex, new Rect(cellSize, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                    frames[7] = Sprite.Create(tex, new Rect(cellSize * 2, 0, cellSize, cellSize), new Vector2(0.5f, 0.5f), ppu);
                }
                return frames;
            }

            return new Sprite[8];
        }

        private void Update()
        {
            if (playerController == null || playerController.IsMonster)
            {
                return;
            }

            Vector2 facing = playerController.FacingDirection;
            bool isMoving = playerController.IsMoving;

            // Feed Animator parameters
            if (animator != null)
            {
                animator.SetBool(IsMovingParam, isMoving);
                animator.SetFloat(MoveXParam, facing.x);
                animator.SetFloat(MoveYParam, facing.y);
            }

            // Update SpriteRenderer
            if (spriteRenderer != null)
            {
                if (isMoving)
                {
                    if (enableIdleBreathing && transform.localScale != initialScale)
                    {
                        transform.localScale = initialScale;
                    }

                    float speedRatio = 1f;
                    if (playerController != null && playerController.MoveSpeed > 0.001f)
                    {
                        if (!playerController.IsSpawned || playerController.IsOwner)
                        {
                            speedRatio = Mathf.Clamp(playerController.CurrentVelocity.magnitude / playerController.MoveSpeed, 0.25f, 1.25f);
                        }
                        else
                        {
                            speedRatio = playerController.IsSprinting ? 1.2f : 1.0f;
                        }
                    }

                    animTimer += Time.deltaTime * speedRatio;
                    int frameIndex = (int)(animTimer * animationFps);
                    UpdateMovingSprite(facing, frameIndex);
                }
                else
                {
                    animTimer = 0f;
                    spriteRenderer.flipX = false;
                    Sprite targetSprite = GetDirectionalSprite(facing);
                    if (targetSprite != null && spriteRenderer.sprite != targetSprite)
                    {
                        spriteRenderer.sprite = targetSprite;
                    }

                    if (enableIdleBreathing)
                    {
                        float breathe = Mathf.Sin(Time.time * breatheFrequency) * breatheAmplitude;
                        transform.localScale = new Vector3(
                            initialScale.x * (1f - breathe * 0.35f),
                            initialScale.y * (1f + breathe),
                            initialScale.z
                        );
                    }
                    else if (initialScale != Vector3.zero && transform.localScale != initialScale)
                    {
                        transform.localScale = initialScale;
                    }
                }
            }
        }

        private void OnDisable()
        {
            if (initialScale != Vector3.zero)
            {
                transform.localScale = initialScale;
            }
        }

        private void UpdateMovingSprite(Vector2 direction, int frameIndex)
        {
            float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            if (angle < 0f) angle += 360f;

            int octant = (int)((angle + 22.5f) / 45f) % 8;
            Sprite frame = null;

            // All 8 directions have dedicated drawn animations - no flip needed!
            switch (octant)
            {
                case 0: // East (0 deg)
                    frame = GetFrame(runEast, frameIndex);
                    break;
                case 1: // NorthEast (45 deg)
                    frame = GetFrame(runNorthEast, frameIndex);
                    break;
                case 2: // North (90 deg)
                    frame = GetFrame(runNorth, frameIndex);
                    break;
                case 3: // NorthWest (135 deg)
                    frame = GetFrame(runNorthWest, frameIndex);
                    break;
                case 4: // West (180 deg)
                    frame = GetFrame(runWest, frameIndex);
                    break;
                case 5: // SouthWest (225 deg)
                    frame = GetFrame(runSouthWest, frameIndex);
                    break;
                case 6: // South (270 deg)
                    frame = GetFrame(runSouth, frameIndex);
                    break;
                case 7: // SouthEast (315 deg)
                    frame = GetFrame(runSouthEast, frameIndex);
                    break;
            }

            if (frame != null)
            {
                spriteRenderer.sprite = frame;
            }
            spriteRenderer.flipX = false;
        }

        private Sprite GetFrame(Sprite[] frames, int index)
        {
            if (frames != null && frames.Length > 0)
            {
                int validCount = 0;
                while (validCount < frames.Length && frames[validCount] != null)
                {
                    validCount++;
                }

                if (validCount > 0)
                {
                    int safeIndex = (index >= 0 ? index : 0) % validCount;
                    return frames[safeIndex];
                }
            }
            return idleSouth;
        }

        public Sprite GetDirectionalSprite(Vector2 direction)
        {
            if (direction.sqrMagnitude < 0.0001f)
            {
                return idleSouth;
            }

            float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            if (angle < 0f)
            {
                angle += 360f;
            }

            int octant = (int)((angle + 22.5f) / 45f) % 8;
            return octant switch
            {
                0 => idleEast ?? idleSouth,
                1 => idleNorthEast ?? idleSouth,
                2 => idleNorth ?? idleSouth,
                3 => idleNorthWest ?? idleSouth,
                4 => idleWest ?? idleSouth,
                5 => idleSouthWest ?? idleSouth,
                6 => idleSouth,
                7 => idleSouthEast ?? idleSouth,
                _ => idleSouth
            };
        }

#if UNITY_EDITOR
        private void Reset()
        {
            if (playerController == null) playerController = GetComponent<PlayerController>();
            if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();
            AutoPopulateSprites();
        }

        private void OnValidate()
        {
            if (idleSouth == null || runSouth == null || runSouth.Length == 0 || runSouth[0] == null)
            {
                AutoPopulateSprites();
            }
        }

        private void AutoPopulateSprites()
        {
            var assets = UnityEditor.AssetDatabase.LoadAllAssetsAtPath("Assets/_Project/Sprites/Characters/Engineer_Idle_8Dir.png");
            if (assets != null && assets.Length > 0)
            {
                foreach (var asset in assets)
                {
                    if (asset is Sprite s)
                    {
                        switch (s.name)
                        {
                            case "Engineer_Idle_South": idleSouth = s; break;
                            case "Engineer_Idle_SouthEast": idleSouthEast = s; break;
                            case "Engineer_Idle_East": idleEast = s; break;
                            case "Engineer_Idle_NorthEast": idleNorthEast = s; break;
                            case "Engineer_Idle_North": idleNorth = s; break;
                            case "Engineer_Idle_NorthWest": idleNorthWest = s; break;
                            case "Engineer_Idle_West": idleWest = s; break;
                            case "Engineer_Idle_SouthWest": idleSouthWest = s; break;
                        }
                    }
                }
            }

            PopulateRunArray("Engineer_Run_East", ref runEast);
            PopulateRunArray("Engineer_Run_NorthEast", ref runNorthEast);
            PopulateRunArray("Engineer_Run_North", ref runNorth);
            PopulateRunArray("Engineer_Run_NorthWest", ref runNorthWest);
            PopulateRunArray("Engineer_Run_West", ref runWest);
            PopulateRunArray("Engineer_Run_SouthWest", ref runSouthWest);
            PopulateRunArray("Engineer_Run_South", ref runSouth);
            PopulateRunArray("Engineer_Run_SouthEast", ref runSouthEast);
        }

        private void PopulateRunArray(string sheetName, ref Sprite[] target)
        {
            var assets = UnityEditor.AssetDatabase.LoadAllAssetsAtPath($"Assets/_Project/Sprites/Characters/{sheetName}.png");
            if (assets == null || assets.Length == 0) return;

            Sprite[] frames = new Sprite[8];
            foreach (var asset in assets)
            {
                if (asset is Sprite s)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        if (s.name.EndsWith($"_{i}"))
                        {
                            frames[i] = s;
                            break;
                        }
                    }
                }
            }
            if (frames[0] != null)
            {
                target = frames;
            }
        }
#endif
    }
}
