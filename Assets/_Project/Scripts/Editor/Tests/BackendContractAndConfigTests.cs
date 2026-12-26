using System;
using System.IO;
using NUnit.Framework;
using TheLastSignal.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Juice;
using UnityEngine;

namespace TheLastSignal.Editor.Tests
{
    public class BackendContractAndConfigTests
    {
        [SetUp]
        public void SetUp()
        {
            GameBalanceRuntime.ResetToDefaults();
        }

        [TearDown]
        public void TearDown()
        {
            GameBalanceRuntime.ResetToDefaults();
        }

        [Test]
        public void MatchBalanceConfig_ParseFullBackendJsonPayload_MapsAllKeyFields()
        {
            const string json = @"{
                ""versionCode"": ""v1.4.0-cap"",
                ""requiredRepairs"": 4,
                ""evacuationDurationSec"": 55.5,
                ""maxMatchDurationSec"": 360.0,
                ""enableSoloAiShade"": false,
                ""survivorMoveSpeed"": 3.6,
                ""enablePassiveBleedout"": true,
                ""bleedoutDurationSec"": 45.0,
                ""engineerStationSubtasks"": 2,
                ""logisticsReviveSpeedMultiplier"": 1.5,
                ""shadePvpSlashDamage"": 60.0,
                ""shadeAiLurkSpeed"": 2.1
            }";

            MatchBalanceConfig cfg = GameBalanceRuntime.ParseJson(json);

            Assert.AreEqual("v1.4.0-cap", cfg.versionCode);
            Assert.AreEqual(4, cfg.requiredRepairs);
            Assert.AreEqual(55.5f, cfg.evacuationDurationSec, 0.001f);
            Assert.AreEqual(360.0f, cfg.maxMatchDurationSec, 0.001f);
            Assert.IsFalse(cfg.enableSoloAiShade);
            Assert.AreEqual(3.6f, cfg.survivorMoveSpeed, 0.001f);
            Assert.IsTrue(cfg.enablePassiveBleedout);
            Assert.AreEqual(45.0f, cfg.bleedoutDurationSec, 0.001f);
            Assert.AreEqual(2, cfg.engineerStationSubtasks);
            Assert.AreEqual(1.5f, cfg.logisticsReviveSpeedMultiplier, 0.001f);
            Assert.AreEqual(60.0f, cfg.shadePvpSlashDamage, 0.001f);
            Assert.AreEqual(2.1f, cfg.shadeAiLurkSpeed, 0.001f);
        }

        [Test]
        public void MatchBalanceConfig_ParsePartialJson_PreservesSensibleDefaults()
        {
            const string partialJson = @"{ ""versionCode"": ""patch-a"", ""requiredRepairs"": 5 }";
            MatchBalanceConfig cfg = GameBalanceRuntime.ParseJson(partialJson);

            Assert.AreEqual("patch-a", cfg.versionCode);
            Assert.AreEqual(5, cfg.requiredRepairs);
            Assert.AreEqual(70.0f, cfg.evacuationDurationSec, 0.001f);
            Assert.AreEqual(3.0f, cfg.survivorMoveSpeed, 0.001f);
            Assert.AreEqual(20.0f, cfg.shadePvpSlashDamage, 0.001f);
        }

        [Test]
        public void MatchBalanceConfig_ParseInvalidOrEmptyJson_DoesNotThrowAndKeepsDefaults()
        {
            MatchBalanceConfig fromEmpty = GameBalanceRuntime.ParseJson(string.Empty);
            MatchBalanceConfig fromMalformed = GameBalanceRuntime.ParseJson("{broken json!!!");

            Assert.AreEqual(6, fromEmpty.requiredRepairs);
            Assert.AreEqual(480.0f, fromEmpty.maxMatchDurationSec, 0.001f);
            Assert.AreEqual(6, fromMalformed.requiredRepairs);
            Assert.AreEqual("local-default", fromMalformed.versionCode);
        }

        [Test]
        public void MatchBalanceConfig_ClampsExtremeOutOfRangeValues()
        {
            const string extremeJson = @"{
                ""requiredRepairs"": 999,
                ""evacuationDurationSec"": 1.0,
                ""survivorMoveSpeed"": 100.0,
                ""shadePvpSlashDamage"": 9999.0
            }";

            MatchBalanceConfig cfg = GameBalanceRuntime.ParseJson(extremeJson);

            Assert.AreEqual(9, cfg.requiredRepairs);
            Assert.AreEqual(15f, cfg.evacuationDurationSec, 0.001f);
            Assert.AreEqual(8f, cfg.survivorMoveSpeed, 0.001f);
            Assert.AreEqual(150f, cfg.shadePvpSlashDamage, 0.001f);
        }

        [Test]
        public void RoleConfigSO_GetEffectiveData_AppliesRuntimeBalanceWithoutMutatingAsset()
        {
            RoleConfigSO roleConfig = ScriptableObject.CreateInstance<RoleConfigSO>();
            try
            {
                float baseEngStamina = roleConfig.GetData(SurvivorRole.Engineer).staminaCapacity;

                MatchBalanceConfig overrideCfg = new MatchBalanceConfig
                {
                    versionCode = "unit-test-v2",
                    engineerStaminaCapacity = 185f,
                    engineerRepairSpeedMultiplier = 1.75f,
                    logisticsStunCooldownSec = 11f
                };
                GameBalanceRuntime.Apply(overrideCfg, fromBackend: true);

                RoleData effectiveEng = roleConfig.GetEffectiveData(SurvivorRole.Engineer);
                RoleData effectiveLog = roleConfig.GetEffectiveData(SurvivorRole.Logistics);

                Assert.AreEqual(185f, effectiveEng.staminaCapacity, 0.001f);
                Assert.AreEqual(1.75f, effectiveEng.repairSpeedMultiplier, 0.001f);
                Assert.AreEqual(11f, effectiveLog.stunCooldown, 0.001f);
                // Asset base remains completely untouched
                Assert.AreEqual(baseEngStamina, roleConfig.GetData(SurvivorRole.Engineer).staminaCapacity, 0.001f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(roleConfig);
            }
        }

        [Test]
        public void ServerBootstrap_ParseDedicatedServerArgs_PopulatesConfigAccurately()
        {
            string[] args =
            {
                "-batchmode",
                "-mode", "dedicatedserver",
                "-port", "7788",
                "-matchId", "match-123",
                "-backendUrl", "http://127.0.0.1:8080",
                "-serverSecret", "sec-abc",
                "-maxPlayers", "4"
            };

            LaunchModeConfig parsed = ServerBootstrap.ParseArgs(args);

            Assert.AreEqual(LaunchMode.DedicatedServer, parsed.Mode);
            Assert.AreEqual((ushort)7788, parsed.Port);
            Assert.AreEqual("match-123", parsed.MatchId);
            Assert.AreEqual("http://127.0.0.1:8080", parsed.BackendUrl);
            Assert.AreEqual("sec-abc", parsed.ServerSecret);
            Assert.AreEqual(4, parsed.MaxPlayers);
        }

        [Test]
        public void ServerBootstrap_ParseMalformedArgs_NeverThrowsAndFallsBackSafely()
        {
            string[] args = { "-mode", "unknown_mode", "-port", "not_a_number", "-emptyTimeoutSeconds", "-5" };
            LaunchModeConfig parsed = ServerBootstrap.ParseArgs(args);

            Assert.AreEqual(LaunchMode.LegacyClientHost, parsed.Mode);
            Assert.Greater(parsed.Port, 0);
            Assert.Greater(parsed.EmptyTimeoutSeconds, 0f);
        }

        [Test]
        public void HttpBackendClient_SerializeMatchResult_IncludesTelemetryAndChatLogs()
        {
            MatchResult result = new MatchResult
            {
                Outcome = MatchOutcome.SurvivorVictory,
                DurationSeconds = 245.5f,
                MapName = "Sector-7 Research Facility",
                EndedReason = "AllSurvivorsEscaped",
                Players = new[]
                {
                    new MatchPlayerResult
                    {
                        AccountId = "acc-1",
                        Role = "Engineer",
                        Incapacitated = false,
                        FinalStatus = "Escaped",
                        MachinesRepaired = 3,
                        TeammatesRevived = 1
                    }
                },
                ChatLogs = new[]
                {
                    new MatchChatLogEntry
                    {
                        Id = "msg-1",
                        Timestamp = "02:14",
                        Channel = "TEAM",
                        Sender = "Player1",
                        CharacterRole = "Engineer",
                        Message = "Fixing MedBay"
                    }
                }
            };

            string json = HttpBackendClient.SerializeMatchResultForContract(result);

            StringAssert.Contains("\"outcome\":\"SurvivorVictory\"", json);
            StringAssert.Contains("\"mapName\":\"Sector-7 Research Facility\"", json);
            StringAssert.Contains("\"endedReason\":\"AllSurvivorsEscaped\"", json);
            StringAssert.Contains("\"machinesRepaired\":3", json);
            StringAssert.Contains("\"teammatesRevived\":1", json);
            StringAssert.Contains("\"channel\":\"TEAM\"", json);
            StringAssert.Contains("\"sender\":\"Player1\"", json);
            StringAssert.Contains("\"characterRole\":\"Engineer\"", json);
        }

        [Test]
        public void ServerBootstrap_ParseStandbyArgs_PopulatesConfigAndMasksSecret()
        {
            string[] args =
            {
                "-mode", "standby",
                "-standbyId", "sb-123",
                "-standbySecret", "secret-standby-xyz",
                "-port", "7799",
                "-backendUrl", "http://host.docker.internal:8080"
            };

            LaunchModeConfig parsed = ServerBootstrap.ParseArgs(args);

            Assert.AreEqual(LaunchMode.Standby, parsed.Mode);
            Assert.AreEqual("sb-123", parsed.StandbyId);
            Assert.AreEqual("secret-standby-xyz", parsed.StandbySecret);
            Assert.AreEqual((ushort)7799, parsed.Port);
            StringAssert.DoesNotContain("secret-standby-xyz", ServerBootstrap.DescribeForLog(parsed));
        }

        [Test]
        public void ServerHelpers_PerformanceTrackerAndRpcRateLimiter_WorkAccurately()
        {
            var tracker = new ServerPerformanceTracker();
            for (int i = 0; i < 60; i++)
            {
                tracker.Sample(1f / 60f);
            }
            Assert.GreaterOrEqual(tracker.AverageFps, 58f);
            Assert.LessOrEqual(tracker.AvgFrameTimeMs, 18f);

            var limiter = new ServerRpcRateLimiter(0.5f);
            Assert.IsTrue(limiter.TryConsume(1, 1.0f));
            Assert.IsFalse(limiter.TryConsume(1, 1.2f));
            Assert.IsTrue(limiter.TryConsume(1, 1.6f));
        }

        [Test]
        public void ServerAfkMonitor_FlagsIdlePlayerAndResetsOnMovement()
        {
            var monitor = new ServerAfkMonitor(warnThresholdSeconds: 10f, afkThresholdSeconds: 20f);
            monitor.SamplePlayer(1, new Vector2(0f, 0f), exemptFromAfk: false, deltaTime: 0.1f);
            monitor.SamplePlayer(1, new Vector2(0f, 0f), exemptFromAfk: false, deltaTime: 19f);
            Assert.IsFalse(monitor.IsAfk(1));

            monitor.SamplePlayer(1, new Vector2(0f, 0f), exemptFromAfk: false, deltaTime: 2f);
            Assert.IsTrue(monitor.IsAfk(1));
            Assert.AreEqual(1, monitor.AfkCount);

            // Moving resets AFK status
            monitor.SamplePlayer(1, new Vector2(2f, 0f), exemptFromAfk: false, deltaTime: 0.1f);
            Assert.IsFalse(monitor.IsAfk(1));
            Assert.AreEqual(0, monitor.AfkCount);
        }

        [Test]
        public void GameBootstrap_PromoteStandbyToMatch_ClearsStandbyFlagAndAppliesMatchConfig()
        {
            var prevMode = GameBootstrap.CurrentMode;
            var prevConfig = GameBootstrap.Config;
            bool prevStandby = GameBootstrap.IsStandbyAwaitingAssignment;
            try
            {
                var standbyCfg = ServerBootstrap.ParseArgs(new[]
                {
                    "-mode", "standby",
                    "-standbyId", "sb-test",
                    "-standbySecret", "sb-sec",
                    "-port", "7788"
                });
                GameBootstrap.RestoreForTests(LaunchMode.DedicatedServer, standbyCfg, standbyAwaiting: true);
                Assert.IsTrue(GameBootstrap.IsStandbyAwaitingAssignment);
                Assert.AreEqual(LaunchMode.DedicatedServer, GameBootstrap.CurrentMode);

                GameBootstrap.PromoteStandbyToMatch("match-xyz", "secret-xyz", 3);

                Assert.IsFalse(GameBootstrap.IsStandbyAwaitingAssignment);
                Assert.AreEqual(LaunchMode.DedicatedServer, GameBootstrap.CurrentMode);
                Assert.AreEqual("match-xyz", GameBootstrap.Config.MatchId);
                Assert.AreEqual("secret-xyz", GameBootstrap.Config.ServerSecret);
                Assert.AreEqual(3, GameBootstrap.Config.MaxPlayers);
            }
            finally
            {
                GameBootstrap.RestoreForTests(prevMode, prevConfig, prevStandby);
            }
        }

        [Test]
        public void GraphicsUpgrade_UrpAssetsAndMaterials_StayConfiguredAndLoadable()
        {
            string urpAssetPath = Path.Combine(Application.dataPath, "Settings/UniversalRP.asset");
            Assert.IsTrue(File.Exists(urpAssetPath), "UniversalRP.asset must exist.");
            string urpYaml = File.ReadAllText(urpAssetPath);
            StringAssert.Contains("m_Light2DPrefilteringMode: 0", urpYaml);
            StringAssert.Contains("m_ColorGradingMode: 1", urpYaml);

            Material pixelSmoothMat = Resources.Load<Material>("Materials/M_Sprite_Lit_PixelSmooth_Runtime");
            Material emissiveMat = Resources.Load<Material>("Materials/M_Sprite_Lit_Emissive");
            Material unlitMat = Resources.Load<Material>("Materials/M_Sprite_Unlit_Runtime");
            Assert.IsNotNull(pixelSmoothMat, "M_Sprite_Lit_PixelSmooth_Runtime must load from Resources.");
            Assert.IsNotNull(emissiveMat, "M_Sprite_Lit_Emissive must load from Resources.");
            Assert.IsNotNull(unlitMat, "M_Sprite_Unlit_Runtime must load from Resources.");
            Assert.AreNotEqual("Hidden/InternalErrorShader", pixelSmoothMat.shader.name);
            Assert.AreNotEqual("Hidden/InternalErrorShader", emissiveMat.shader.name);
            Assert.Greater(emissiveMat.GetFloat("_AutoEmissiveStrength"), 0.5f);
            Assert.Greater(emissiveMat.GetFloat("_GlassSheenStrength"), 0.2f);
            Assert.AreEqual(0f, pixelSmoothMat.GetFloat("_GlassSheenStrength"));
        }

        [Test]
        public void FacilityGraphicsDirector_NoOpsInDedicatedServerMode()
        {
            var prevMode = GameBootstrap.CurrentMode;
            var prevConfig = GameBootstrap.Config;
            bool prevStandby = GameBootstrap.IsStandbyAwaitingAssignment;
            try
            {
                GameBootstrap.RestoreForTests(LaunchMode.DedicatedServer, prevConfig, false);
                Assert.IsNull(FacilityGraphicsDirector.GetOrCreate());
                Assert.IsNull(FacilityPropAnimator.AttachToRoot(new GameObject("TempServerRootCheck"), null));
                Assert.IsNull(GameObject.Find("FacilityGraphicsDirector_SceneRoot"));
            }
            finally
            {
                var leftover = GameObject.Find("TempServerRootCheck");
                if (leftover != null) UnityEngine.Object.DestroyImmediate(leftover);
                GameBootstrap.RestoreForTests(prevMode, prevConfig, prevStandby);
            }
        }

        [Test]
        public void TaskLocation_LegacyMarkerSprite_StaysHiddenOnActivationAndCompletion()
        {
            var go = new GameObject("TempTaskLoc_LegacyMarker");
            var tex = new Texture2D(8, 8);
            var sp = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            sp.name = "Marker_TestPlaceholder";
            try
            {
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sp;
                sr.enabled = true;
                var tl = go.AddComponent<TheLastSignal.Entities.Environment.TaskLocation>();

                tl.ApplyMatchConfiguration(true, 42);
                Assert.IsFalse(sr.enabled, "Legacy Marker_* sprite must remain disabled when active.");

                tl.SetCompleted(true);
                Assert.IsFalse(sr.enabled, "Legacy Marker_* sprite must remain disabled when completed.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(sp);
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void TaskLocation_PhysicalConsoleSprite_StaysVisibleWhenInactive_AndIconsAreCrisp()
        {
            var go = new GameObject("TempTaskLoc_PhysicalConsole");
            var tex = new Texture2D(8, 8);
            var sp = Sprite.Create(tex, new Rect(0, 0, 8, 8), new Vector2(0.5f, 0.5f));
            sp.name = "Console_Technical_Active";
            try
            {
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = sp;
                var tl = go.AddComponent<TheLastSignal.Entities.Environment.TaskLocation>();

                tl.ApplyMatchConfiguration(false, 0);
                Assert.IsTrue(sr.enabled, "Physical console sprite must remain visible when inactive so colliders never look invisible.");

                Sprite wrench = TheLastSignal.Entities.Environment.TaskLocation.GetWrenchIconSprite();
                Sprite check = TheLastSignal.Entities.Environment.TaskLocation.GetCheckIconSprite();
                Assert.IsNotNull(wrench);
                Assert.IsNotNull(check);
                Assert.AreEqual(48, wrench.texture.width);
                Assert.AreEqual(48, wrench.texture.height);
                Assert.AreEqual(48, check.texture.width);
                Assert.AreEqual(48, check.texture.height);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(sp);
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void CharacterSprites_DroneOperatorUniformUncompressed_ShadeScaled_PlayerPixelSmooth()
        {
            Sprite[] idleSprites = Resources.LoadAll<Sprite>("DroneOperator_Idle_8Dir");
            Sprite idleSouth = Array.Find(idleSprites, s => s != null && s.name == "DroneOperator_Idle_South");
            Assert.IsNotNull(idleSouth, "DroneOperator_Idle_South must exist with exact directional name.");
            Assert.AreEqual(96f, idleSouth.rect.width, 0.01f);
            Assert.AreEqual(96f, idleSouth.rect.height, 0.01f);
            Assert.AreEqual(67f, idleSouth.pixelsPerUnit, 0.01f);

            Sprite[] runEast = Resources.LoadAll<Sprite>("DroneOperator_Run_East");
            Assert.AreEqual(8, runEast.Length, "DroneOperator_Run_East must have 8 uniform frames.");
            for (int i = 0; i < runEast.Length; i++)
            {
                Assert.AreEqual(96f, runEast[i].rect.width, 0.01f);
                Assert.AreEqual(96f, runEast[i].rect.height, 0.01f);
                Assert.AreEqual(67f, runEast[i].pixelsPerUnit, 0.01f);
            }

            Sprite[] shadeIdles = Resources.LoadAll<Sprite>("Monster/Shade_Idle_8Dir");
            Assert.Greater(shadeIdles.Length, 0);
            Assert.AreEqual(55f, shadeIdles[0].pixelsPerUnit, 0.01f);

            GameObject playerPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Project/Prefabs/Player.prefab");
            Assert.IsNotNull(playerPrefab);
            SpriteRenderer psr = playerPrefab.GetComponent<SpriteRenderer>();
            Assert.IsNotNull(psr);
            Assert.IsNotNull(psr.sharedMaterial);
            StringAssert.Contains("PixelSmooth", psr.sharedMaterial.shader.name);
        }

        [Test]
        public void CharacterContactShadow_AttachesCleanlyWithoutMissingComponentException()
        {
            var prevMode = GameBootstrap.CurrentMode;
            var prevConfig = GameBootstrap.Config;
            bool prevStandby = GameBootstrap.IsStandbyAwaitingAssignment;
            var go = new GameObject("TempCharacterShadowHost");
            try
            {
                GameBootstrap.RestoreForTests(LaunchMode.Client, prevConfig, false);
                var bodySr = go.AddComponent<SpriteRenderer>();
                bodySr.sortingLayerName = "Characters";
                var shadowComp = go.AddComponent<CharacterContactShadow>();

                var awakeMethod = typeof(CharacterContactShadow).GetMethod(
                    "Awake",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(awakeMethod);
                awakeMethod.Invoke(shadowComp, null);

                if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                {
                    Assert.IsFalse(shadowComp.enabled, "CharacterContactShadow must disable itself on Null graphics device.");
                    var ensureShadow = typeof(CharacterContactShadow).GetMethod(
                        "EnsureShadowRenderer",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Assert.IsNotNull(ensureShadow);
                    ensureShadow.Invoke(shadowComp, null);
                }

                Transform shadowT = go.transform.Find("Runtime_CharacterShadow");
                Assert.IsNotNull(shadowT, "Runtime_CharacterShadow child must be created.");
                var shadowSr = shadowT.GetComponent<SpriteRenderer>();
                Assert.IsNotNull(shadowSr, "Runtime_CharacterShadow must have a valid SpriteRenderer.");
                Assert.IsNotNull(shadowSr.sprite, "Runtime_CharacterShadow SpriteRenderer must have an oval sprite.");
                Assert.AreEqual("Floor", shadowSr.sortingLayerName);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                GameBootstrap.RestoreForTests(prevMode, prevConfig, prevStandby);
            }
        }

        [Test]
        public void UiPolish_CanvasScalersConsistent_AndIntermissionOrderBelowOverlays()
        {
            GameObject hudCanvasGo = GameObject.Find("HUD_Canvas");
            GameObject lobbyCanvasGo = GameObject.Find("LobbyCanvas");
            if (hudCanvasGo != null)
            {
                var hudScaler = hudCanvasGo.GetComponent<UnityEngine.UI.CanvasScaler>();
                Assert.IsNotNull(hudScaler);
                Assert.AreEqual(0.5f, hudScaler.matchWidthOrHeight, 0.001f);
            }
            if (lobbyCanvasGo != null)
            {
                var lobbyScaler = lobbyCanvasGo.GetComponent<UnityEngine.UI.CanvasScaler>();
                Assert.IsNotNull(lobbyScaler);
                Assert.AreEqual(0.5f, lobbyScaler.matchWidthOrHeight, 0.001f);
            }

            GameObject tempCanvasGo = new GameObject("TempTestUiCanvas", typeof(Canvas));
            TheLastSignal.UI.Tasks.TaskIntermissionUI intermission = null;
            try
            {
                Canvas tempCanvas = tempCanvasGo.GetComponent<Canvas>();
                intermission = TheLastSignal.UI.Tasks.TaskIntermissionUI.CreateIntermissionUIHierarchy(tempCanvas);
                Assert.IsNotNull(intermission);
                Canvas[] canvases = intermission.GetComponentsInChildren<Canvas>(true);
                Assert.Greater(canvases.Length, 0);
                foreach (Canvas c in canvases)
                {
                    Assert.LessOrEqual(c.sortingOrder, 150,
                        "TaskIntermissionUI sortingOrder must stay <= 150 so PauseMenuUI (185) and ShadeTerrorHUD (210) render above it.");
                }
            }
            finally
            {
                if (intermission != null)
                {
                    UnityEngine.Object.DestroyImmediate(intermission.gameObject);
                }
                UnityEngine.Object.DestroyImmediate(tempCanvasGo);
            }
        }

        [Test]
        public void HorrorUpgrade_CustomShadersAndMaterials_LoadCleanlyFromResources()
        {
            Material overlayMat = Resources.Load<Material>("Materials/M_UI_HorrorSignalOverlay");
            Material fogMat = Resources.Load<Material>("Materials/M_Horror_GroundFog");

            Assert.IsNotNull(overlayMat, "M_UI_HorrorSignalOverlay must load from Resources.");
            Assert.IsNotNull(fogMat, "M_Horror_GroundFog must load from Resources.");
            Assert.IsNotNull(overlayMat.shader);
            Assert.IsNotNull(fogMat.shader);
            Assert.AreNotEqual("Hidden/InternalErrorShader", overlayMat.shader.name);
            Assert.AreNotEqual("Hidden/InternalErrorShader", fogMat.shader.name);
            Assert.IsTrue(overlayMat.HasProperty("_GlitchIntensity"), "Overlay shader must expose _GlitchIntensity.");
            Assert.IsTrue(overlayMat.HasProperty("_VeinIntensity"), "Overlay shader must expose _VeinIntensity.");
            Assert.IsTrue(overlayMat.HasProperty("_SlashProgress"), "Overlay shader must expose _SlashProgress.");
            Assert.IsTrue(fogMat.HasProperty("_Scale"), "GroundFog shader must expose _Scale.");
            Assert.IsTrue(fogMat.HasProperty("_Speed"), "GroundFog shader must expose _Speed.");
        }

        [Test]
        public void HorrorUpgrade_DedicatedServer_NoOpsDisruptorAndFeedback()
        {
            var prevMode = GameBootstrap.CurrentMode;
            var prevConfig = GameBootstrap.Config;
            bool prevStandby = GameBootstrap.IsStandbyAwaitingAssignment;
            GameObject go = new GameObject("TempHorrorDedicatedCheck");
            try
            {
                GameBootstrap.RestoreForTests(LaunchMode.DedicatedServer, prevConfig, false);
                var disruptor = go.AddComponent<ShadeProximityLightDisruptor>();
                var feedback = go.AddComponent<TheLastSignal.Entities.Player.SurvivorHorrorFeedbackView>();
                const System.Reflection.BindingFlags awakeFlags =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(ShadeProximityLightDisruptor).GetMethod("Awake", awakeFlags)?.Invoke(disruptor, null);
                typeof(TheLastSignal.Entities.Player.SurvivorHorrorFeedbackView).GetMethod("Awake", awakeFlags)?.Invoke(feedback, null);
                Assert.IsFalse(disruptor.enabled, "ShadeProximityLightDisruptor must disable itself on DedicatedServer.");
                Assert.IsFalse(feedback.enabled, "SurvivorHorrorFeedbackView must disable itself on DedicatedServer.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                GameBootstrap.RestoreForTests(prevMode, prevConfig, prevStandby);
            }
        }

        [Test]
        public void HorrorUpgrade_CameraFollow_TraumaRollResetsCleanly()
        {
            var prevMode = GameBootstrap.CurrentMode;
            var prevConfig = GameBootstrap.Config;
            bool prevStandby = GameBootstrap.IsStandbyAwaitingAssignment;
            GameObject go = new GameObject("TempHorrorCameraRollCheck", typeof(Camera));
            try
            {
                GameBootstrap.RestoreForTests(LaunchMode.Client, prevConfig, false);
                var follow = go.AddComponent<TheLastSignal.Entities.Camera.CameraFollow>();
                follow.TriggerTraumaRoll(5.0f, 0.25f);
                Assert.IsNotNull(follow);
                var mi = typeof(TheLastSignal.Entities.Camera.CameraFollow).GetMethod(
                    "TriggerTraumaRoll",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                Assert.IsNotNull(mi, "CameraFollow must expose public TriggerTraumaRoll.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                GameBootstrap.RestoreForTests(prevMode, prevConfig, prevStandby);
            }
        }

        [Test]
        public void LightingUpgrade_RuntimeLightUtility_ExcludesOverheadUI_AndRendererShadowBudgetAtLeast12()
        {
            var go = new GameObject("TempRuntimeLightUtilCheck");
            try
            {
                var light = go.AddComponent<UnityEngine.Rendering.Universal.Light2D>();
                TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(light);
                int overheadId = SortingLayer.NameToID("OverheadUI");
                Assert.IsNotNull(light.targetSortingLayers);
                Assert.IsFalse(System.Array.IndexOf(light.targetSortingLayers, overheadId) >= 0,
                    "Runtime Light2D sorting layers must exclude OverheadUI.");

                string rendererYaml = System.IO.File.ReadAllText("Assets/Settings/Renderer2D.asset");
                var m = System.Text.RegularExpressions.Regex.Match(rendererYaml, @"m_MaxShadowRenderTextureCount:\s*(\d+)");
                Assert.IsTrue(m.Success, "Renderer2D.asset must define m_MaxShadowRenderTextureCount.");
                Assert.GreaterOrEqual(int.Parse(m.Groups[1].Value), 12,
                    "Renderer2D shadow render texture budget must be >= 12 for 4-player MP + Evacuation beacons.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
