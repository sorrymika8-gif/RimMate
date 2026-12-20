using System;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimAgent.Core;
using RimAgent.Domain;
using Verse;

namespace RimAgent.Events
{
    [HarmonyPatch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
        new Type[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) })]
    public static class LetterInterceptor
    {
        private static readonly Regex XmlTagRegex = new Regex("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex RimMarkupOpen = new Regex(@"\(\*[A-Za-z0-9_]+(?:=[^)]*)?\)", RegexOptions.Compiled);
        private static readonly Regex RimMarkupClose = new Regex(@"\(/[A-Za-z0-9_]+\)", RegexOptions.Compiled);
        private static readonly Regex MultiSpace = new Regex(@"\s+", RegexOptions.Compiled);

        public static void Postfix(Letter let)
        {
            try
            {
                if (let == null || Current.Game == null) return;
                ColonySession session = RuntimeHost.ActiveColony;
                if (session == null) return;

                string label = CleanText(let.Label.RawText ?? let.Label.ToString());
                if (string.IsNullOrWhiteSpace(label)) return;

                string defName = let.def != null ? (let.def.defName ?? "") : "";
                var levels = AgentConfig.Current.LetterSeverities;
                string severity = levels != null && levels.TryGetValue(defName, out string value) ? value : "normal";
                string evType = severity == "urgent" ? "letter_threat" : severity == "high" ? "letter_negative" : "letter";

                string body = "";
                if (let is ChoiceLetter cl && cl.Text.RawText != null)
                {
                    body = CleanText(cl.Text.RawText);
                }

                string summary = "收到殖民地通知【" + label + "】" + (body.Length > 0 ? ("：" + body) : "");
                session.EmitEvent(evType, severity, summary, null, new { letterDef = defName, label, body });
            }
            catch (Exception e)
            {
                Log.Warning("[RimAgent] LetterInterceptor failed: " + e.Message);
            }
        }

        public static string CleanText(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string s = XmlTagRegex.Replace(input, "");
            s = RimMarkupOpen.Replace(s, "");
            s = RimMarkupClose.Replace(s, "");
            s = MultiSpace.Replace(s, " ").Trim();
            return s;
        }
    }
}
