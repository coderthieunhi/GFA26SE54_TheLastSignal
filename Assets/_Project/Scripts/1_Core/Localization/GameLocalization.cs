using System;
using UnityEngine;

namespace TheLastSignal.Core
{
    public enum GameLanguage
    {
        Vietnamese = 0,
        English = 1
    }

    /// <summary>
    /// Lightweight bilingual localization manager (Vietnamese / English) persisted via PlayerPrefs.
    /// UI panels and interactable prompts query Text(vi, en) or subscribe to OnLanguageChanged.
    /// </summary>
    public static class GameLocalization
    {
        private const string LanguagePrefKey = "TLS_Language_v2";

        private static bool initialized;
        private static GameLanguage currentLanguage = GameLanguage.English;

        public static event Action<GameLanguage> OnLanguageChanged;

        public static GameLanguage CurrentLanguage
        {
            get
            {
                EnsureInitialized();
                return currentLanguage;
            }
        }

        public static bool IsEnglish => CurrentLanguage == GameLanguage.English;

        public static void SetLanguage(GameLanguage language)
        {
            EnsureInitialized();
            if (currentLanguage == language) return;

            currentLanguage = language;
            PlayerPrefs.SetInt(LanguagePrefKey, (int)currentLanguage);
            PlayerPrefs.Save();
            OnLanguageChanged?.Invoke(currentLanguage);
        }

        public static string Text(string vietnamese, string english)
        {
            return IsEnglish ? english : vietnamese;
        }

        private static void EnsureInitialized()
        {
            if (initialized) return;
            initialized = true;
            int saved = PlayerPrefs.GetInt(LanguagePrefKey, (int)GameLanguage.English);
            currentLanguage = saved == (int)GameLanguage.Vietnamese
                ? GameLanguage.Vietnamese
                : GameLanguage.English;
        }
    }
}
