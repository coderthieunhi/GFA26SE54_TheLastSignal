using System;
using UnityEngine;

namespace TheLastSignal.Systems.Monster
{
    /// <summary>
    /// Host-authoritative / Solo-authoritative finite state machine driving AI The Shade
    /// transitions across Lurk, Stalk, Attack, and Stun.
    /// </summary>
    public class MonsterFSM : IGameSystem
    {
        private readonly MonsterConfigSO config;

        public MonsterState CurrentState { get; private set; } = MonsterState.Lurk;
        public Vector2 LastKnownTargetPosition { get; private set; }
        public bool HasLastKnownTarget { get; private set; }
        public float SearchTimerRemaining { get; private set; }

        public event Action<MonsterState> OnStateChanged;

        private const float SearchMemorySeconds = 4.5f;

        public MonsterFSM(MonsterConfigSO config)
        {
            this.config = config;
        }

        /// <inheritdoc />
        public void Initialize()
        {
            HasLastKnownTarget = false;
            SearchTimerRemaining = 0f;
            SetState(MonsterState.Lurk);
        }

        /// <inheritdoc />
        public void Tick(float deltaTime)
        {
            if (SearchTimerRemaining > 0f)
            {
                SearchTimerRemaining = Mathf.Max(0f, SearchTimerRemaining - deltaTime);
                if (SearchTimerRemaining <= 0f)
                {
                    HasLastKnownTarget = false;
                }
            }
        }

        /// <inheritdoc />
        public void Shutdown()
        {
            HasLastKnownTarget = false;
            SearchTimerRemaining = 0f;
            SetState(MonsterState.Lurk);
        }

        /// <summary>
        /// Evaluates AI state transitions for the current frame from sensor inputs and combat state.
        /// </summary>
        public MonsterState Evaluate(
            bool isStunned,
            bool isExecutingAttack,
            bool hasValidTarget,
            Vector2 selfPos,
            Vector2 targetPos,
            bool canSeeTarget,
            bool canHearTarget,
            bool isEvacuation,
            float deltaTime,
            float overrideDetectRange = -1f)
        {
            if (isStunned)
            {
                SetState(MonsterState.Stun);
                return CurrentState;
            }

            if (isExecutingAttack)
            {
                if (hasValidTarget)
                {
                    LastKnownTargetPosition = targetPos;
                    HasLastKnownTarget = true;
                    SearchTimerRemaining = SearchMemorySeconds;
                }
                SetState(MonsterState.Attack);
                return CurrentState;
            }

            float detectRange = overrideDetectRange > 0f
                ? overrideDetectRange
                : (config != null ? config.LurkToStalkDetectionRange : 8.5f);
            if (isEvacuation)
            {
                detectRange += 2.0f;
            }

            float attackRange = config != null ? config.StalkToAttackRange : 1.75f;
            float distSqr = hasValidTarget ? (targetPos - selfPos).sqrMagnitude : float.MaxValue;

            bool detected = hasValidTarget && ((canSeeTarget && distSqr <= detectRange * detectRange) || canHearTarget);

            if (detected)
            {
                LastKnownTargetPosition = targetPos;
                HasLastKnownTarget = true;
                SearchTimerRemaining = SearchMemorySeconds;

                if (canSeeTarget && distSqr <= attackRange * attackRange)
                {
                    SetState(MonsterState.Attack);
                }
                else
                {
                    SetState(MonsterState.Stalk);
                }

                return CurrentState;
            }

            // Decay memory while investigating last known spot
            if (HasLastKnownTarget)
            {
                SearchTimerRemaining = Mathf.Max(0f, SearchTimerRemaining - deltaTime);
                if (SearchTimerRemaining <= 0f)
                {
                    HasLastKnownTarget = false;
                    SetState(MonsterState.Lurk);
                }
                else
                {
                    SetState(MonsterState.Stalk);
                }
            }
            else
            {
                SetState(MonsterState.Lurk);
            }

            return CurrentState;
        }

        public void SetLastKnownTarget(Vector2 position, float durationSeconds = SearchMemorySeconds)
        {
            LastKnownTargetPosition = position;
            HasLastKnownTarget = true;
            SearchTimerRemaining = Mathf.Max(SearchTimerRemaining, durationSeconds);
        }

        public void ClearLastKnownTarget()
        {
            HasLastKnownTarget = false;
            SearchTimerRemaining = 0f;
        }

        private void SetState(MonsterState next)
        {
            if (CurrentState == next) return;
            CurrentState = next;
            OnStateChanged?.Invoke(next);
        }
    }
}
