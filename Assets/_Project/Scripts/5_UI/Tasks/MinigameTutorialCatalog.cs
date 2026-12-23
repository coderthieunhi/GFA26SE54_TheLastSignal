using System;
using System.Collections.Generic;
using UnityEngine;
using TheLastSignal.Core;
using TheLastSignal.Entities.Environment;

namespace TheLastSignal.UI.Tasks
{
    /// <summary>
    /// Concise visual-first bilingual catalog and PlayerPrefs persistence for all 8 minigames.
    /// </summary>
    public static class MinigameTutorialCatalog
    {
        private const string LearnedKeyPrefix = "TheLastSignal.Tutorial.Learned.";
        private const string InMatchDisabledKey = "TheLastSignal.Tutorial.PreMatchPopupsDisabled";

        public readonly struct Entry
        {
            public readonly TaskMinigameType Type;
            public readonly string Code;
            public readonly string TitleVi;
            public readonly string TitleEn;
            public readonly string ShortDescVi;
            public readonly string ShortDescEn;
            public readonly string GoalVi;
            public readonly string GoalEn;
            public readonly string ControlsVi;
            public readonly string ControlsEn;
            public readonly string[] StepTitlesVi;
            public readonly string[] StepTitlesEn;
            public readonly string WarningVi;
            public readonly string WarningEn;
            public readonly Color AccentColor;

            public Entry(
                TaskMinigameType type,
                string code,
                string titleVi,
                string titleEn,
                string shortDescVi,
                string shortDescEn,
                string goalVi,
                string goalEn,
                string controlsVi,
                string controlsEn,
                string[] stepTitlesVi,
                string[] stepTitlesEn,
                string warningVi,
                string warningEn,
                Color accentColor)
            {
                Type = type;
                Code = code;
                TitleVi = titleVi;
                TitleEn = titleEn;
                ShortDescVi = shortDescVi;
                ShortDescEn = shortDescEn;
                GoalVi = goalVi;
                GoalEn = goalEn;
                ControlsVi = controlsVi;
                ControlsEn = controlsEn;
                StepTitlesVi = stepTitlesVi;
                StepTitlesEn = stepTitlesEn;
                WarningVi = warningVi;
                WarningEn = warningEn;
                AccentColor = accentColor;
            }

            public string LocalizedTitle => GameLocalization.Text(TitleVi, TitleEn);
            public string LocalizedShortDesc => GameLocalization.Text(ShortDescVi, ShortDescEn);
            public string LocalizedGoal => GameLocalization.Text(GoalVi, GoalEn);
            public string LocalizedControls => GameLocalization.Text(ControlsVi, ControlsEn);
            public string LocalizedWarning => GameLocalization.Text(WarningVi, WarningEn);

            public string GetStepTitle(int idx)
            {
                if (StepTitlesVi == null || idx < 0 || idx >= StepTitlesVi.Length) return string.Empty;
                return GameLocalization.Text(StepTitlesVi[idx], StepTitlesEn[idx]);
            }
        }

        private static readonly Entry[] AllEntries =
        {
            new Entry(
                TaskMinigameType.WireBridging,
                "MG-01",
                "Nối Dây Điện",
                "Wire Bridging",
                "Nối 4 cặp dây cùng màu",
                "Connect 4 matching color pairs",
                "Kéo dây từ trái sang chốt cùng màu bên phải (4 cặp).",
                "Drag each left node to its matching color on the right.",
                "Kéo Chuột Trái (hoặc Click 2 đầu)",
                "Drag LMB (or Click pair)",
                new[] { "1. Chọn đầu trái", "2. Kéo sang cùng màu", "3. Đủ 4 dây = Xong" },
                new[] { "1. Pick Left", "2. Match Color", "3. Lock All 4" },
                "Nối sai màu gây chập điện & tiếng ồn!",
                "Wrong color sparks & alerts The Shade!",
                new Color(0.24f, 0.78f, 0.96f, 1f)),

            new Entry(
                TaskMinigameType.ValveBalancing,
                "MG-02",
                "Cân Bằng Van Áp Suất",
                "Valve Balancing",
                "Giữ kim trong vùng xanh",
                "Hold needle in green zone",
                "Xoay van giữ kim nằm trong vùng xanh tới khi đầy 100%.",
                "Turn valve to keep needle in green zone until 100%.",
                "Kéo bánh van hoặc giữ [A / D]",
                "Drag wheel or hold [A / D]",
                new[] { "1. Nhìn vùng xanh", "2. Giữ [A/D] cân áp", "3. Đầy 100% = Xong" },
                new[] { "1. Find Green", "2. Hold [A/D]", "3. Reach 100%" },
                "Vào vùng đỏ sẽ xì hơi gây tiếng động!",
                "Red zone vents steam & makes noise!",
                new Color(0.22f, 0.86f, 0.58f, 1f)),

            new Entry(
                TaskMinigameType.MemorySequence,
                "MG-03",
                "Ghi Nhớ Chuỗi Tín Hiệu",
                "Memory Sequence",
                "Lặp lại chuỗi ô sáng (5 vòng)",
                "Repeat flashing pattern (5 rounds)",
                "Xem màn hình trái nháy sáng rồi bấm lại đúng thứ tự bên phải.",
                "Watch left monitor, then repeat exact order on right keypad.",
                "Click ô hoặc bấm [1–9]",
                "Click tiles or keys [1–9]",
                new[] { "1. Xem mẫu nháy", "2. Bấm lại [1–9]", "3. Qua 5 vòng" },
                new[] { "1. Watch Flash", "2. Repeat [1–9]", "3. Clear 5 Rounds" },
                "Bấm sai sẽ phát lại vòng hiện tại.",
                "Wrong tile replays the current round.",
                new Color(0.38f, 0.68f, 1.00f, 1f)),

            new Entry(
                TaskMinigameType.WaveformTuning,
                "MG-04",
                "Đồng Bộ Sóng Tần Số",
                "Waveform Tuning",
                "Khớp sóng Xanh lên sóng Cam",
                "Align Cyan wave onto Amber",
                "Chỉnh [A/D] (Tần số) & [W/S] (Biên độ) khớp 2 sóng rồi giữ yên.",
                "Tune [A/D] Freq & [W/S] Amp until waves overlap, then hold.",
                "[A/D] Tần số • [W/S] Biên độ",
                "[A/D] Freq • [W/S] Amp",
                new[] { "1. [A/D] Khớp nhịp", "2. [W/S] Khớp cao", "3. Giữ yên khóa" },
                new[] { "1. [A/D] Freq", "2. [W/S] Height", "3. Hold Lock" },
                "Nhiễu radio giảm dần khi sóng sắp khớp.",
                "Static fades as waves align.",
                new Color(0.18f, 0.88f, 0.90f, 1f)),

            new Entry(
                TaskMinigameType.TimingCalibration,
                "MG-05",
                "Hiệu Chuẩn Xung Thời Gian",
                "Timing Calibration",
                "Bấm [Space] trúng vùng xanh",
                "Hit [Space] in green zone",
                "Bấm đúng khoảnh khắc kim quét qua vùng xanh lá (4 nhịp).",
                "Press right as the sweeping needle crosses the green zone.",
                "[SPACE] / [E] / Click",
                "[SPACE] / [E] / Click",
                new[] { "1. Canh nhịp kim", "2. Bấm ở vùng xanh", "3. Đủ 4 nhịp" },
                new[] { "1. Track Needle", "2. Hit Green", "3. Clear 4 Stages" },
                "Bấm trượt sẽ lùi 1 nhịp & gây tiếng ồn!",
                "Missing drops 1 stage & makes noise!",
                new Color(0.96f, 0.72f, 0.22f, 1f)),

            new Entry(
                TaskMinigameType.PowerGridRouting,
                "MG-06",
                "Điều Phối Lưới Điện 4x4",
                "Power Grid Routing",
                "Nối mạch [VÀO] → [RA], né [!]",
                "Route [IN] → [OUT], avoid [!]",
                "Xoay ống dẫn nối điện từ [VÀO] sang [RA], tránh chạm ô [!].",
                "Rotate tiles to connect [IN] to [OUT] without touching [!].",
                "Click Trái/Phải hoặc [WASD] + [Q/E]",
                "LMB/RMB or [WASD] + [Q/E]",
                new[] { "1. Xem điện [VÀO]", "2. Xoay nối [RA]", "3. Né ô đỏ [!]" },
                new[] { "1. Trace [IN]", "2. Route [OUT]", "3. Avoid [!]" },
                "Chạm ô [!] làm nhảy cầu dao khóa 2.5s!",
                "Energizing [!] trips breaker for 2.5s!",
                new Color(0.28f, 0.85f, 0.96f, 1f)),

            new Entry(
                TaskMinigameType.IsotopeDecryption,
                "MG-07",
                "Giải Mã Đồng Vị",
                "Isotope Decryption",
                "Đoán mã 4 đồng vị (5 lượt)",
                "Crack 4-isotope code (5 tries)",
                "Chọn 4 chất & đọc đèn: Xanh = Đúng chỗ, Vàng = Sai chỗ.",
                "Pick 4 & read pins: Green = Exact, Yellow = Wrong spot.",
                "Click / [1–6] • [Enter] gửi • [Backspace]",
                "Click / [1–6] • [Enter] • [Backspace]",
                new[] { "1. Chọn 4 & Gửi", "2. Đọc chốt màu", "3. Suy ra mã đúng" },
                new[] { "1. Pick 4 & Send", "2. Read Pins", "3. Crack Code" },
                "Hết 5 lượt sẽ khóa tạm 2.5s & đổi mã mới.",
                "5 failed tries lock panel for 2.5s.",
                new Color(0.75f, 0.42f, 1.00f, 1f)),

            new Entry(
                TaskMinigameType.CipherRingAlignment,
                "MG-08",
                "Xoay Vòng Mật Mã",
                "Cipher Ring Alignment",
                "Căn 3 khe vòng về tia 0°",
                "Align 3 rings to top 0° laser",
                "Xoay 3 vòng đưa khe khuyết thẳng hàng tia laser đỉnh (giữ 1.2s).",
                "Align all 3 ring notches to top laser (0°) and hold 1.2s.",
                "Kéo vòng hoặc [1/2/3] + [A/D] ([Shift] mịn)",
                "Drag or [1/2/3] + [A/D] ([Shift] fine)",
                new[] { "1. Chọn vòng [1/2/3]", "2. Chống trôi nhẹ & giữ [Shift]", "3. Căn 0° giữ 1.2s" },
                new[] { "1. Pick [1/2/3]", "2. Counter Drift w/ [Shift]", "3. Align 0° (1.2s)" },
                "Mỗi vòng xoay độc lập & có trôi nhẹ — giữ [Shift] để căn chính xác!",
                "Rings rotate independently with subtle drift — hold [Shift] for precision!",
                new Color(0.95f, 0.36f, 0.42f, 1f))
        };

        public static IReadOnlyList<Entry> Entries => AllEntries;
        public static int TotalCount => AllEntries.Length;

        public static TaskMinigameType NormalizeType(TaskMinigameType type)
        {
            return type == TaskMinigameType.Automatic ? TaskMinigameType.WireBridging : type;
        }

        public static bool TryGetEntry(TaskMinigameType type, out Entry entry)
        {
            TaskMinigameType normalized = NormalizeType(type);
            for (int i = 0; i < AllEntries.Length; i++)
            {
                if (AllEntries[i].Type == normalized)
                {
                    entry = AllEntries[i];
                    return true;
                }
            }
            entry = AllEntries[0];
            return false;
        }

        public static int GetIndex(TaskMinigameType type)
        {
            TaskMinigameType normalized = NormalizeType(type);
            for (int i = 0; i < AllEntries.Length; i++)
            {
                if (AllEntries[i].Type == normalized) return i;
            }
            return 0;
        }

        public static TaskMinigameType GetNextMinigame(TaskMinigameType current)
        {
            int idx = GetIndex(current);
            return AllEntries[(idx + 1) % AllEntries.Length].Type;
        }

        public static TaskMinigameType GetFirstUnlearnedOrFirst()
        {
            for (int i = 0; i < AllEntries.Length; i++)
            {
                if (!IsMinigameLearned(AllEntries[i].Type))
                {
                    return AllEntries[i].Type;
                }
            }
            return AllEntries[0].Type;
        }

        public static bool IsMinigameLearned(TaskMinigameType type)
        {
            TaskMinigameType normalized = NormalizeType(type);
            return PlayerPrefs.GetInt(LearnedKeyPrefix + normalized, 0) == 1;
        }

        public static void SetMinigameLearned(TaskMinigameType type, bool learned)
        {
            TaskMinigameType normalized = NormalizeType(type);
            PlayerPrefs.SetInt(LearnedKeyPrefix + normalized, learned ? 1 : 0);
            PlayerPrefs.Save();
        }

        public static int GetLearnedCount()
        {
            int count = 0;
            for (int i = 0; i < AllEntries.Length; i++)
            {
                if (IsMinigameLearned(AllEntries[i].Type)) count++;
            }
            return count;
        }

        public static bool AreInMatchPopupsDisabled()
        {
            return PlayerPrefs.GetInt(InMatchDisabledKey, 0) == 1;
        }

        public static void SetInMatchPopupsDisabled(bool disabled)
        {
            PlayerPrefs.SetInt(InMatchDisabledKey, disabled ? 1 : 0);
            PlayerPrefs.Save();
        }

        public static void ResetAllProgress()
        {
            for (int i = 0; i < AllEntries.Length; i++)
            {
                PlayerPrefs.DeleteKey(LearnedKeyPrefix + AllEntries[i].Type);
            }
            PlayerPrefs.SetInt(InMatchDisabledKey, 0);
            PlayerPrefs.Save();
        }
    }
}
