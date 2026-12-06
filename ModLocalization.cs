using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Colossal;
using Colossal.Localization;
using Game.SceneFlow;
using Newtonsoft.Json;

namespace AutoSubwayLines
{
    public static class ModLocalization
    {
        public const string Prefix = "AutoSubwayLines.";
        public const string UIPrefix = "AutoSubwayLines.UI.";
        public const string StatusPrefix = "AutoSubwayLines.Status.";

        private static readonly string[] SupportedLocales =
        {
            "en-US", "de-DE", "es-ES", "fr-FR", "it-IT", "ja-JP",
            "ko-KR", "pl-PL", "pt-BR", "ru-RU", "zh-HANS", "zh-HANT"
        };

        private static readonly Dictionary<string, Dictionary<string, string>> LocaleCaches =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        private sealed class JsonLocaleSource : IDictionarySource
        {
            private readonly Dictionary<string, string> _entries;

            public JsonLocaleSource(Dictionary<string, string> entries)
            {
                _entries = entries ?? new Dictionary<string, string>();
            }

            public IEnumerable<KeyValuePair<string, string>> ReadEntries(
                IList<IDictionaryEntryError> errors,
                Dictionary<string, int> indexCounts)
            {
                return _entries;
            }

            public void Unload()
            {
            }
        }

        public static void LoadAll(LocalizationManager localizationManager, Setting setting)
        {
            if (localizationManager == null)
            {
                Mod.log.Warn("LocalizationManager was null; skipping locale registration.");
                return;
            }

            var assembly = Assembly.GetExecutingAssembly();
            foreach (string locale in SupportedLocales)
            {
                var raw = LoadLocaleJson(assembly, locale);
                if (raw == null || raw.Count == 0)
                    continue;

                var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kvp in raw)
                {
                    if (kvp.Key.StartsWith("Settings.", StringComparison.Ordinal) && setting != null)
                    {
                        string mappedKey = MapSettingsKey(setting, kvp.Key);
                        if (!string.IsNullOrEmpty(mappedKey))
                            mapped[mappedKey] = kvp.Value;
                    }
                    else
                    {
                        mapped[kvp.Key] = kvp.Value;
                    }
                }

                LocaleCaches[locale] = mapped;
                localizationManager.AddSource(locale, new JsonLocaleSource(mapped));
            }
        }

        private static string MapSettingsKey(Setting setting, string rawKey)
        {
            return rawKey switch
            {
                "Settings.Title" => setting.GetSettingsLocaleID(),
                "Settings.Tab.Main" => setting.GetOptionTabLocaleID(Setting.kSection),
                "Settings.Group.HowToUse" => setting.GetOptionGroupLocaleID(Setting.kHowToUseGroup),
                "Settings.Group.Version" => setting.GetOptionGroupLocaleID(Setting.kVersionGroup),
                "Settings.HowToUse.Label" => setting.GetOptionLabelLocaleID(nameof(Setting.HowToUseInfo)),
                "Settings.ModVersion.Label" => setting.GetOptionLabelLocaleID(nameof(Setting.ModVersionDisplay)),
                "Settings.ModVersion.Desc" => setting.GetOptionDescLocaleID(nameof(Setting.ModVersionDisplay)),
                _ => null
            };
        }

        private static Dictionary<string, string> LoadLocaleJson(Assembly assembly, string locale)
        {
            string resourceName = $"AutoSubwayLines.locales.{locale}.json";
            using Stream stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                if (locale == "en-US")
                    Mod.log.Warn($"Embedded locale resource not found: {resourceName}");
                return null;
            }

            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            return JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
        }

        public static string Translate(string key, string fallback = "")
        {
            if (string.IsNullOrEmpty(key))
                return fallback ?? string.Empty;

            var locManager = GameManager.instance?.localizationManager;
            if (locManager?.activeDictionary != null &&
                locManager.activeDictionary.TryGetValue(key, out string value) &&
                !string.IsNullOrEmpty(value))
            {
                return value;
            }

            string localeId = locManager?.activeLocaleId ?? "en-US";
            if (LocaleCaches.TryGetValue(localeId, out var cache) &&
                cache.TryGetValue(key, out string cached) &&
                !string.IsNullOrEmpty(cached))
            {
                return cached;
            }

            if (LocaleCaches.TryGetValue("en-US", out var enCache) &&
                enCache.TryGetValue(key, out string enValue) &&
                !string.IsNullOrEmpty(enValue))
            {
                return enValue;
            }

            return fallback ?? key;
        }

        public static string Format(string key, string fallback, params object[] args)
        {
            string template = Translate(key, fallback);
            if (args == null || args.Length == 0)
                return template;

            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                return fallback;
            }
        }
    }
}
