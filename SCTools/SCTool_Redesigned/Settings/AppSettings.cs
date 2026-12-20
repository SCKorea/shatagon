using System;
using System.Collections.Generic;
using System.ComponentModel;
using Newtonsoft.Json;

namespace SCTool_Redesigned.Settings
{
    public class AppSettings
    {
        [JsonProperty]
        public string GameFolder { get; set; } = "";

        [JsonProperty]
        public string ToolLanguage { get; set; } = "";

        [JsonProperty]
        public string GameLanguage { get; set; } = "";

        [JsonProperty]
        public LocalizationSettings LIVE_Localization { get; } = new LocalizationSettings();

        [JsonProperty]
        public LocalizationSettings PTU_Localization { get; } = new LocalizationSettings();

        [JsonProperty, DefaultValue(false)]
        public bool Nightly { get; set; }

        [JsonProperty]
        public bool AcceptInstallWarning { get; set; }

        [JsonProperty]
        public string UUID { get; set; } = "";

        [JsonProperty]
        public bool Console { get; set; } = false;

        public LocalizationSettings GetLocalizationSettings()
        {
            return LIVE_Localization;
        }

        public bool GetAllowPreRelease(string mode, string repository)
        {
            var installation = GetLocalizationSettings().Installations.Find(item =>
                string.Equals(item.Mode, mode, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(item.Repository, repository, StringComparison.OrdinalIgnoreCase));
            return installation?.AllowPreRelease ?? Nightly;
        }

        public Dictionary<string, string> GetToolLanguages() => new Dictionary<string, string> {
            { "en-US", "English" },
            { "ko-KR", "한국어" }
        };

        public Dictionary<string, string> GetOfficialLanauages() => new Dictionary<string, string>
        {
            { "English", "English" },
            { "한국어", "korean_(south_korea)" },
            { "русский", "russian" },
            { "Український", "ukrainian" },
            { "Polskie", "polish_(poland)" },
            { "简体中文", "chinese_(simplified)" }
        };

        public List<LocalizationSource> GetGameLanguages() => LocalizationSource.DefaultList;
    }
}
