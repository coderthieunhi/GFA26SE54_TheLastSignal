using System;
using System.Collections.Generic;
using UnityEngine;

namespace TheLastSignal.Core.Scoring
{
    /// <summary>
    /// Pure C# authoritative performance scoring, tie-breaking, and MVP/Role Award resolution
    /// shared between Host/Server result serialization and Client End-of-Match UI rendering.
    /// Zero dependency on 2_Systems/ or scene MonoBehaviours (ARCHITECTURE_RULES.md compliant).
    /// </summary>
    public static class MatchScoreCalculator
    {
        public const string AwardNone = "NONE";
        public const string AwardMvp = "MVP";
        public const string AwardEngineer = "ENGINEER";
        public const string AwardMedic = "MEDIC";
        public const string AwardProtector = "PROTECTOR";
        public const string AwardHunter = "HUNTER";

        public struct ParticipantInput
        {
            public int SlotIndex;
            public ulong ClientId;
            public string RoleCode;
            public string StatusCode;
            public bool IsMonster;
            public bool Escaped;
            public bool SurvivorsWon;
            public float SurvivalSeconds;
            public int MachinesRepaired;
            public int TeammatesRevived;
            public int ControlAssists;
            public bool ActivatedReactor;
            public int DownedCount;
            public int ShadeHits;
            public int ShadeDowns;
            public int ShadeEliminations;
            public bool IsAfk;
        }

        public struct ScoredParticipant
        {
            public ParticipantInput Input;
            public int Score;
            public bool IsMvp;
            public string AwardCode;
            public string Grade;
        }

        public static int ComputeSurvivorScore(in ParticipantInput input)
        {
            int repairsScore = Mathf.Max(0, input.MachinesRepaired) * 350;
            int revivesScore = Mathf.Max(0, input.TeammatesRevived) * 300;
            int controlScore = Mathf.Clamp(input.ControlAssists, 0, 5) * 200;
            int reactorScore = input.ActivatedReactor ? 250 : 0;
            int escapeScore = input.Escaped ? 400 : 0;

            int activeActions = Mathf.Max(0, input.MachinesRepaired)
                + Mathf.Max(0, input.TeammatesRevived)
                + Mathf.Max(0, input.ControlAssists)
                + (input.ActivatedReactor ? 1 : 0);

            int survivalTimeScore = (!input.IsAfk && activeActions > 0)
                ? Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(0f, input.SurvivalSeconds)), 0, 400)
                : 0;

            int downPenalty = Mathf.Clamp(input.DownedCount, 0, 3) * 100;

            return Mathf.Max(0, repairsScore + revivesScore + controlScore + reactorScore + escapeScore + survivalTimeScore - downPenalty);
        }

        public static int ComputeShadeScore(in ParticipantInput input, bool zeroSurvivorsEscaped)
        {
            int hitScore = Mathf.Max(0, input.ShadeHits) * 120;
            int downScore = Mathf.Max(0, input.ShadeDowns) * 280;
            int elimScore = Mathf.Max(0, input.ShadeEliminations) * 400;
            int victoryScore = !input.SurvivorsWon ? (zeroSurvivorsEscaped ? 900 : 600) : 0;
            return Mathf.Max(0, hitScore + downScore + elimScore + victoryScore);
        }

        public static string ComputeGrade(int score, bool isWinner)
        {
            if (isWinner && score >= 1800) return "S";
            if (score >= 1600) return "S";
            if (score >= 1200) return "A";
            if (score >= 750) return "B";
            return "C";
        }

        public static List<ScoredParticipant> ComputeAndRank(IReadOnlyList<ParticipantInput> participants, bool survivorsWon)
        {
            var results = new List<ScoredParticipant>();
            if (participants == null || participants.Count == 0)
            {
                return results;
            }

            bool zeroSurvivorsEscaped = true;
            for (int i = 0; i < participants.Count; i++)
            {
                if (!participants[i].IsMonster && participants[i].Escaped)
                {
                    zeroSurvivorsEscaped = false;
                    break;
                }
            }

            for (int i = 0; i < participants.Count; i++)
            {
                ParticipantInput p = participants[i];
                int score = p.IsMonster
                    ? ComputeShadeScore(in p, zeroSurvivorsEscaped)
                    : ComputeSurvivorScore(in p);
                bool isWinner = (survivorsWon && !p.IsMonster) || (!survivorsWon && p.IsMonster);

                results.Add(new ScoredParticipant
                {
                    Input = p,
                    Score = score,
                    IsMvp = false,
                    AwardCode = AwardNone,
                    Grade = ComputeGrade(score, isWinner)
                });
            }

            // Pick 1 MVP prioritizing the winning faction (fallback to all if none present)
            int mvpIndex = FindMvpIndex(results, survivorsWon, winningTeamOnly: true);
            if (mvpIndex < 0)
            {
                mvpIndex = FindMvpIndex(results, survivorsWon, winningTeamOnly: false);
            }

            if (mvpIndex >= 0 && results[mvpIndex].Score > 0)
            {
                ScoredParticipant mvp = results[mvpIndex];
                mvp.IsMvp = true;
                mvp.AwardCode = AwardMvp;
                results[mvpIndex] = mvp;
            }

            // Assign specialty awards to top non-MVP performers
            int bestEngIdx = -1;
            int bestEngVal = 1; // Minimum 2 repairs
            int bestMedIdx = -1;
            int bestMedVal = 0; // Minimum 1 revive
            int bestProtIdx = -1;
            int bestProtVal = 0; // Minimum 1 stun/UV assist

            for (int i = 0; i < results.Count; i++)
            {
                if (results[i].IsMvp) continue;
                ParticipantInput p = results[i].Input;
                if (p.IsMonster)
                {
                    if (p.ShadeHits >= 3 || p.ShadeDowns >= 1)
                    {
                        ScoredParticipant row = results[i];
                        row.AwardCode = AwardHunter;
                        results[i] = row;
                    }
                    continue;
                }

                if (p.MachinesRepaired > bestEngVal)
                {
                    bestEngVal = p.MachinesRepaired;
                    bestEngIdx = i;
                }
                if (p.TeammatesRevived > bestMedVal)
                {
                    bestMedVal = p.TeammatesRevived;
                    bestMedIdx = i;
                }
                if (p.ControlAssists > bestProtVal)
                {
                    bestProtVal = p.ControlAssists;
                    bestProtIdx = i;
                }
            }

            AssignSpecialtyAwardIfUnclaimed(results, bestEngIdx, AwardEngineer);
            AssignSpecialtyAwardIfUnclaimed(results, bestMedIdx, AwardMedic);
            AssignSpecialtyAwardIfUnclaimed(results, bestProtIdx, AwardProtector);

            // Final Leaderboard Rank: MVP first, then Score desc, then lower DownedCount, then SlotIndex asc
            results.Sort((a, b) =>
            {
                if (a.IsMvp != b.IsMvp) return a.IsMvp ? -1 : 1;
                int scoreCmp = b.Score.CompareTo(a.Score);
                if (scoreCmp != 0) return scoreCmp;
                int downCmp = a.Input.DownedCount.CompareTo(b.Input.DownedCount);
                if (downCmp != 0) return downCmp;
                return a.Input.SlotIndex.CompareTo(b.Input.SlotIndex);
            });

            return results;
        }

        private static void AssignSpecialtyAwardIfUnclaimed(List<ScoredParticipant> results, int idx, string award)
        {
            if (idx < 0 || idx >= results.Count) return;
            if (results[idx].IsMvp || !string.Equals(results[idx].AwardCode, AwardNone, StringComparison.Ordinal)) return;
            ScoredParticipant updated = results[idx];
            updated.AwardCode = award;
            results[idx] = updated;
        }

        private static int FindMvpIndex(List<ScoredParticipant> results, bool survivorsWon, bool winningTeamOnly)
        {
            int bestIdx = -1;
            for (int i = 0; i < results.Count; i++)
            {
                ParticipantInput p = results[i].Input;
                if (p.IsAfk) continue;
                bool isWinner = (survivorsWon && !p.IsMonster) || (!survivorsWon && p.IsMonster);
                if (winningTeamOnly && !isWinner) continue;

                if (bestIdx < 0 || IsBetterMvpCandidate(results[i], results[bestIdx]))
                {
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private static bool IsBetterMvpCandidate(in ScoredParticipant candidate, in ScoredParticipant currentBest)
        {
            if (candidate.Score != currentBest.Score) return candidate.Score > currentBest.Score;
            if (candidate.Input.Escaped != currentBest.Input.Escaped) return candidate.Input.Escaped;
            if (candidate.Input.DownedCount != currentBest.Input.DownedCount) return candidate.Input.DownedCount < currentBest.Input.DownedCount;

            int candContrib = candidate.Input.MachinesRepaired + candidate.Input.TeammatesRevived + candidate.Input.ControlAssists + candidate.Input.ShadeDowns;
            int bestContrib = currentBest.Input.MachinesRepaired + currentBest.Input.TeammatesRevived + currentBest.Input.ControlAssists + currentBest.Input.ShadeDowns;
            if (candContrib != bestContrib) return candContrib > bestContrib;

            return candidate.Input.SlotIndex < currentBest.Input.SlotIndex;
        }
    }
}
