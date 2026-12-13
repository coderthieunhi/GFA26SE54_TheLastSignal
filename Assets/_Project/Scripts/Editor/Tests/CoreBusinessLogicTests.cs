using System;
using System.Collections.Generic;
using NUnit.Framework;
using TheLastSignal.Core;
using TheLastSignal.Core.Backend;
using TheLastSignal.Core.Scoring;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.Systems.Objectives;
using TheLastSignal.Systems.Sanity;
using UnityEngine;

namespace TheLastSignal.Editor.Tests
{
    public class CoreBusinessLogicTests
    {
        private SanityConfigSO sanityConfig;
        private LightingConfigSO lightingConfig;

        [SetUp]
        public void SetUp()
        {
            sanityConfig = ScriptableObject.CreateInstance<SanityConfigSO>();
            lightingConfig = ScriptableObject.CreateInstance<LightingConfigSO>();
            LightingController.ClearTemporaryBlackouts();
            GameBalanceRuntime.ResetToDefaults();
        }

        [TearDown]
        public void TearDown()
        {
            LightingController.ClearTemporaryBlackouts();
            GameBalanceRuntime.ResetToDefaults();
            if (sanityConfig != null) UnityEngine.Object.DestroyImmediate(sanityConfig);
            if (lightingConfig != null) UnityEngine.Object.DestroyImmediate(lightingConfig);
        }

        [Test]
        public void Sanity_DarknessDrainsAtConfiguredRate()
        {
            float result = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 80f,
                inLight: false,
                ownFlashlightOn: false,
                nearTeammate: false,
                tickSeconds: 2.0f);

            // Default drain is 0.65/s -> -1.30 in 2s
            Assert.AreEqual(78.7f, result, 0.001f);
        }

        [Test]
        public void Sanity_OwnFlashlightHalvesDarknessDrain()
        {
            float result = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 80f,
                inLight: false,
                ownFlashlightOn: true,
                nearTeammate: false,
                tickSeconds: 2.0f);

            // Default drain 0.65/s * 0.5 mult = 0.325/s -> -0.65 in 2s
            Assert.AreEqual(79.35f, result, 0.001f);
        }

        [Test]
        public void Sanity_InLightRecoversSanityAndClampsToMax()
        {
            float recovered = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 50f,
                inLight: true,
                ownFlashlightOn: false,
                nearTeammate: false,
                tickSeconds: 2.0f);

            float clamped = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 99.5f,
                inLight: true,
                ownFlashlightOn: false,
                nearTeammate: true,
                tickSeconds: 2.0f);

            Assert.AreEqual(52.0f, recovered, 0.001f);
            Assert.AreEqual(sanityConfig.MaxSanity, clamped, 0.001f);
        }

        [Test]
        public void Sanity_NearEngineerAppliesExtraAuraRecovery()
        {
            float withoutEng = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 60f,
                inLight: false,
                ownFlashlightOn: false,
                nearTeammate: true,
                nearEngineer: false,
                tickSeconds: 2.0f);

            float withEng = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 60f,
                inLight: false,
                ownFlashlightOn: false,
                nearTeammate: true,
                nearEngineer: true,
                tickSeconds: 2.0f);

            // Engineer aura adds +0.75/s -> +1.5 over 2s
            Assert.AreEqual(withoutEng + 1.5f, withEng, 0.001f);
        }

        [Test]
        public void Sanity_LevelClassificationAndSpeedDebuffsMatchThresholds()
        {
            Assert.AreEqual(SanityLevel.Normal, sanityConfig.LevelFor(85f));
            Assert.AreEqual(SanityLevel.Uneasy, sanityConfig.LevelFor(70f));
            Assert.AreEqual(SanityLevel.Distressed, sanityConfig.LevelFor(40f));
            Assert.AreEqual(SanityLevel.Breaking, sanityConfig.LevelFor(15f));

            Assert.AreEqual(1.0f, sanityConfig.GetMoveSpeedMultiplier(85f), 0.001f);
            Assert.AreEqual(0.88f, sanityConfig.GetMoveSpeedMultiplier(40f), 0.001f);
            Assert.AreEqual(0.76f, sanityConfig.GetMoveSpeedMultiplier(10f), 0.001f);
            Assert.AreEqual(0.80f, sanityConfig.GetActionSpeedMultiplier(40f), 0.001f);
            Assert.AreEqual(0.65f, sanityConfig.GetActionSpeedMultiplier(10f), 0.001f);
        }

        [Test]
        public void Sanity_ShadeProximityDoublesDarknessDrainAndDrainsInLight()
        {
            float inDarkNearShade = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 80f,
                inLight: false,
                ownFlashlightOn: false,
                nearTeammate: false,
                nearEngineer: false,
                inDroneLight: false,
                nearShade: true,
                tickSeconds: 2.0f,
                out float darkDeltaPerSec);

            // Darkness 0.65/s * 2.0 = -1.30/s -> -2.60 over 2s
            Assert.AreEqual(-1.30f, darkDeltaPerSec, 0.001f);
            Assert.AreEqual(77.4f, inDarkNearShade, 0.001f);

            float inLightNearShade = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 50f,
                inLight: true,
                ownFlashlightOn: false,
                nearTeammate: false,
                nearEngineer: false,
                inDroneLight: false,
                nearShade: true,
                tickSeconds: 2.0f,
                out float lightDeltaPerSec);

            // Light recovery 1.0/s - Shade terror 0.85/s = +0.15/s -> +0.30 over 2s
            Assert.AreEqual(0.15f, lightDeltaPerSec, 0.001f);
            Assert.AreEqual(50.3f, inLightNearShade, 0.001f);
        }

        [Test]
        public void Sanity_DroneSpotlightAddsExtraRecoveryBonus()
        {
            float withDrone = SanitySystem.ApplyTick(
                sanityConfig,
                currentValue: 40f,
                inLight: true,
                ownFlashlightOn: false,
                nearTeammate: false,
                nearEngineer: false,
                inDroneLight: true,
                nearShade: false,
                tickSeconds: 2.0f,
                out float droneDeltaPerSec);

            // Light 1.0/s + Drone 0.60/s = +1.60/s -> +3.20 over 2s
            Assert.AreEqual(1.60f, droneDeltaPerSec, 0.001f);
            Assert.AreEqual(43.2f, withDrone, 0.001f);
        }

        [Test]
        public void RoleAssignment_ProducesUniqueRolesForOneTwoAndThreeSurvivors()
        {
            var rng = new System.Random(42);
            for (int count = 1; count <= 3; count++)
            {
                SurvivorRole[] assigned = RoleAssignmentUtility.AssignRandomRoles(count, rng);
                Assert.AreEqual(count, assigned.Length);
                var unique = new HashSet<SurvivorRole>(assigned);
                Assert.AreEqual(count, unique.Count);
            }
        }

        [Test]
        public void RoleAbilityValidator_EnforcesStrictRolePermissionsInMultiplayer()
        {
            Assert.IsTrue(RoleAbilityValidator.CanUseLogisticsAbility(SurvivorRole.Logistics, allowSoloAllRoles: false));
            Assert.IsFalse(RoleAbilityValidator.CanUseLogisticsAbility(SurvivorRole.Engineer, allowSoloAllRoles: false));
            Assert.IsTrue(RoleAbilityValidator.CanUseDroneAbility(SurvivorRole.DroneOperator, allowSoloAllRoles: false));
            Assert.IsFalse(RoleAbilityValidator.CanUseDroneAbility(SurvivorRole.Logistics, allowSoloAllRoles: false));
            Assert.IsTrue(RoleAbilityValidator.HasEngineerBonus(SurvivorRole.Engineer, allowSoloAllRoles: false));
            Assert.IsFalse(RoleAbilityValidator.HasEngineerBonus(SurvivorRole.DroneOperator, allowSoloAllRoles: false));
        }

        [Test]
        public void RoleAbilityValidator_AllowsAllAbilitiesWhenSoloAllRolesEnabled()
        {
            // Outside networked multiplayer, IsSoloAllRolesActive is true.
            Assert.IsTrue(RoleAbilityValidator.IsSoloAllRolesActive);
            Assert.IsTrue(RoleAbilityValidator.CanUseLogisticsAbility(SurvivorRole.Engineer, allowSoloAllRoles: true));
            Assert.IsTrue(RoleAbilityValidator.CanUseDroneAbility(SurvivorRole.Logistics, allowSoloAllRoles: true));
            Assert.IsTrue(RoleAbilityValidator.HasEngineerBonus(SurvivorRole.DroneOperator, allowSoloAllRoles: true));
        }

        [Test]
        public void ObjectiveSystem_CompletesReactorThenStartsEvacuationCountdown()
        {
            ObjectiveData lastPublished = default;
            float lastTimer = -1f;
            var system = new SimpleObjectiveSystem(
                obj => lastPublished = obj,
                t => lastTimer = t,
                null,
                evacuationDuration: 60f);

            system.Initialize();
            system.Begin(ObjectiveData.ActivateReactor());

            Assert.AreEqual(0, system.CurrentPhase);
            Assert.IsTrue(system.TryComplete());
            Assert.AreEqual(1, system.CurrentPhase);
            Assert.IsTrue(system.IsEvacuating);
            Assert.AreEqual(ObjectiveData.EvacuateObjectiveId, lastPublished.Id);
            Assert.AreEqual(60f, lastTimer, 0.001f);

            Assert.IsTrue(system.TryComplete());
            Assert.IsTrue(system.IsCompleted);
            Assert.IsFalse(system.IsEvacuating);
        }

        [Test]
        public void ObjectiveSystem_FailsObjectiveWhenEvacuationTimerExpires()
        {
            bool timedOut = false;
            var system = new SimpleObjectiveSystem(
                _ => { },
                _ => { },
                () => timedOut = true,
                evacuationDuration: 10f);

            system.Initialize();
            system.Begin(ObjectiveData.ActivateReactor());
            system.TryComplete(); // enters Evacuation with 10s countdown

            system.Tick(4f);
            Assert.IsFalse(timedOut);
            Assert.AreEqual(6f, system.RemainingTime, 0.001f);

            system.Tick(7f);
            Assert.IsTrue(timedOut);
            Assert.AreEqual(ObjectiveStatus.Failed, system.CurrentObjective.Status);
        }

        [Test]
        public void ObjectiveSystem_DynamicEvacuationDurationOverrideAppliesBeforeStart()
        {
            var system = new SimpleObjectiveSystem(_ => { }, _ => { }, null, evacuationDuration: 70f);
            system.SetEvacuationDuration(42f);
            system.Begin(ObjectiveData.ActivateReactor());
            system.TryComplete();

            Assert.AreEqual(42f, system.RemainingTime, 0.001f);
        }

        [Test]
        public void LightingController_TemporaryBlackoutSuppressesPointAtZeroTimeUntilExpiry()
        {
            Vector2 center = new Vector2(10f, 10f);
            LightingController.RegisterTemporaryBlackout(center, radius: 8f, durationSeconds: 5f, currentTimeOverride: 100f);

            Assert.IsTrue(LightingController.IsPointInTemporaryBlackout(new Vector2(12f, 10f), currentTimeOverride: 102f));
            Assert.IsFalse(LightingController.IsPointInTemporaryBlackout(new Vector2(25f, 10f), currentTimeOverride: 102f));
            Assert.IsFalse(LightingController.IsPointInTemporaryBlackout(new Vector2(12f, 10f), currentTimeOverride: 106f));
        }

        [Test]
        public void LightingController_ShadeExposureTracksTransitionsOnly()
        {
            int calls = 0;
            bool lastState = false;
            var controller = new LightingController(lightingConfig);
            controller.ShadeExposure.OnExposureChanged += exposed =>
            {
                calls++;
                lastState = exposed;
            };

            controller.ShadeExposure.ServerSetExposed(false); // same as initial false -> no event
            Assert.AreEqual(0, calls);

            controller.ShadeExposure.ServerSetExposed(true);
            controller.ShadeExposure.ServerSetExposed(true);
            Assert.AreEqual(1, calls);
            Assert.IsTrue(lastState);

            controller.ShadeExposure.ServerSetExposed(false);
            Assert.AreEqual(2, calls);
            Assert.IsFalse(lastState);
        }

        [Test]
        public void MatchScoreCalculator_ZeroActionSurvivor_GetsNoSurvivalTimeScore()
        {
            var afk = new MatchScoreCalculator.ParticipantInput
            {
                SlotIndex = 0,
                ClientId = 1,
                IsMonster = false,
                Escaped = false,
                SurvivorsWon = true,
                SurvivalSeconds = 400f,
                MachinesRepaired = 0,
                TeammatesRevived = 0,
                ControlAssists = 0,
                ActivatedReactor = false,
                DownedCount = 0
            };

            Assert.AreEqual(0, MatchScoreCalculator.ComputeSurvivorScore(in afk));
        }

        [Test]
        public void MatchScoreCalculator_ComputeAndRank_AssignsMvpToWinningTeamAndSpecialtyAwards()
        {
            var participants = new[]
            {
                new MatchScoreCalculator.ParticipantInput
                {
                    SlotIndex = 0, ClientId = 10, RoleCode = "Engineer", StatusCode = "Escaped",
                    IsMonster = false, Escaped = true, SurvivorsWon = true,
                    SurvivalSeconds = 320f, MachinesRepaired = 4, TeammatesRevived = 0, ControlAssists = 0
                },
                new MatchScoreCalculator.ParticipantInput
                {
                    SlotIndex = 1, ClientId = 11, RoleCode = "Logistics", StatusCode = "Escaped",
                    IsMonster = false, Escaped = true, SurvivorsWon = true,
                    SurvivalSeconds = 320f, MachinesRepaired = 1, TeammatesRevived = 2, ControlAssists = 2
                },
                new MatchScoreCalculator.ParticipantInput
                {
                    SlotIndex = 2, ClientId = 12, RoleCode = "DroneOperator", StatusCode = "Downed",
                    IsMonster = false, Escaped = false, SurvivorsWon = true,
                    SurvivalSeconds = 260f, MachinesRepaired = 1, TeammatesRevived = 0, ControlAssists = 3, DownedCount = 1
                },
                new MatchScoreCalculator.ParticipantInput
                {
                    SlotIndex = 3, ClientId = 13, RoleCode = "Shade", StatusCode = "Defeated",
                    IsMonster = true, SurvivorsWon = true,
                    ShadeHits = 6, ShadeDowns = 1, ShadeEliminations = 0
                }
            };

            var ranked = MatchScoreCalculator.ComputeAndRank(participants, survivorsWon: true);

            Assert.AreEqual(4, ranked.Count);
            Assert.IsTrue(ranked[0].IsMvp);
            Assert.AreEqual(MatchScoreCalculator.AwardMvp, ranked[0].AwardCode);
            Assert.AreEqual((ulong)10, ranked[0].Input.ClientId);

            var medic = ranked.Find(r => r.Input.ClientId == 11);
            Assert.AreEqual(MatchScoreCalculator.AwardMedic, medic.AwardCode);

            var protector = ranked.Find(r => r.Input.ClientId == 12);
            Assert.AreEqual(MatchScoreCalculator.AwardProtector, protector.AwardCode);

            var shade = ranked.Find(r => r.Input.ClientId == 13);
            Assert.AreEqual(MatchScoreCalculator.AwardHunter, shade.AwardCode);
        }

        [Test]
        public void MatchScoreCalculator_ShadeVictory_PicksShadeAsMvpOverWinningCarryAttempt()
        {
            var participants = new[]
            {
                new MatchScoreCalculator.ParticipantInput
                {
                    SlotIndex = 0, ClientId = 1, RoleCode = "Engineer", StatusCode = "Dead",
                    IsMonster = false, Escaped = false, SurvivorsWon = false,
                    SurvivalSeconds = 290f, MachinesRepaired = 3, DownedCount = 2
                },
                new MatchScoreCalculator.ParticipantInput
                {
                    SlotIndex = 3, ClientId = 4, RoleCode = "Shade", StatusCode = "Victory",
                    IsMonster = true, SurvivorsWon = false,
                    ShadeHits = 8, ShadeDowns = 4, ShadeEliminations = 1
                }
            };

            var ranked = MatchScoreCalculator.ComputeAndRank(participants, survivorsWon: false);
            Assert.IsTrue(ranked[0].IsMvp);
            Assert.IsTrue(ranked[0].Input.IsMonster);
            Assert.AreEqual(MatchScoreCalculator.AwardMvp, ranked[0].AwardCode);
        }

        [Test]
        public void MatchScoreCalculator_AfkSurvivorCannotWinMvpAndGetsNoSurvivalBonus()
        {
            var afkParticipant = new MatchScoreCalculator.ParticipantInput
            {
                SlotIndex = 0, ClientId = 1, RoleCode = "Engineer", StatusCode = "Escaped",
                IsMonster = false, Escaped = true, SurvivorsWon = true,
                SurvivalSeconds = 400f, MachinesRepaired = 1, IsAfk = true
            };
            var activeParticipant = new MatchScoreCalculator.ParticipantInput
            {
                SlotIndex = 1, ClientId = 2, RoleCode = "Logistics", StatusCode = "Escaped",
                IsMonster = false, Escaped = true, SurvivorsWon = true,
                SurvivalSeconds = 400f, MachinesRepaired = 1, IsAfk = false
            };

            Assert.AreEqual(750, MatchScoreCalculator.ComputeSurvivorScore(in afkParticipant));
            var ranked = MatchScoreCalculator.ComputeAndRank(new[] { afkParticipant, activeParticipant }, survivorsWon: true);
            Assert.AreEqual((ulong)2, ranked[0].Input.ClientId);
            Assert.IsTrue(ranked[0].IsMvp);
        }
    }
}
