using System;
using NUnit.Framework;
using TheLastSignal.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Bootstrap;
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
    }
}
