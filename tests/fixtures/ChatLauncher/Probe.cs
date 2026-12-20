using System;
using System.IO;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimAgentTests.ChatLauncher
{
    // A separate test-only mod. Exercise normal startup, including AutoOpenChat.
    [StaticConstructorOnStartup]
    internal static class Entry
    {
        static Entry()
        {
            if (!GenCommandLine.CommandLineArgPassed("quicktest") ||
                !GenCommandLine.CommandLineArgPassed("rimagent-ui-probe")) return;
            if (GenCommandLine.CommandLineArgPassed("rimagent-test"))
            {
                Probe.Write("FAIL normal chat startup requires omitting -rimagent-test");
                return;
            }
            try
            {
                Probe.Chat = AccessTools.TypeByName("RimAgent.UI.ChatRoomWindow");
                Probe.Write("Started " + Probe.Chat.Module.ModuleVersionId);
                var harmony = new Harmony("rimagent.tests.chatlauncher");
                harmony.Patch(AccessTools.Method(Probe.Chat, "DoWindowContents"),
                    postfix: new HarmonyMethod(typeof(Probe), nameof(Probe.Drawn)));
                foreach (var method in AccessTools.GetDeclaredMethods(typeof(WidgetRow)))
                    if (method.Name == "ButtonText" && method.ReturnType == typeof(bool))
                        harmony.Patch(method, postfix: new HarmonyMethod(typeof(Probe), nameof(Probe.ButtonDrawn)));
                harmony.Patch(AccessTools.Method(typeof(Root), "Update"),
                    postfix: new HarmonyMethod(typeof(Probe), nameof(Probe.Tick)));
            }
            catch (Exception e) { Probe.Write("FAIL startup " + e); }
        }
    }

    internal static class Probe
    {
        internal static Type Chat;
        private static int phase, wait = 90;
        private static Window drawn;
        private static bool buttonDrawn, buttonActivated;

        internal static void Write(string value) => File.AppendAllText(
            Path.Combine(GenFilePaths.SaveDataFolderPath, "chat-launcher.txt"), value + "\n");

        public static void Drawn(Window __instance)
        {
            if (Event.current?.type == EventType.Repaint) drawn = __instance;
        }

        public static void ButtonDrawn(object[] __args, ref bool __result)
        {
            if ((phase != 1 && phase != 2) || Event.current?.type != EventType.Repaint) return;
            if (__args.Length < 2 || !(__args[1] is string tip) || !tip.Contains("RimAgent")) return;
            if (!(__args[0] is string text) || !(text == "聊天" || text.StartsWith("聊天 "))) return;
            buttonDrawn = true;
            if (phase == 2 && !buttonActivated)
            {
                // Simulate the native widget returning a click, exercising the production callback.
                buttonActivated = true;
                __result = true;
            }
        }

        private static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            Write("PASS " + name);
        }

        private static void Visible(Window win, string name)
        {
            Check(win != null && win.IsOpen && win == drawn, name + " rendered");
            var rect = win.windowRect;
            var center = rect.center;
            Check(rect.width > 100 && rect.height > 100 && center.x >= 0 && center.y >= 0 &&
                center.x < UI.screenWidth && center.y < UI.screenHeight &&
                Find.WindowStack.GetWindowAt(center) == win, name + " on-screen and receives clicks " + rect);
        }

        public static void Tick()
        {
            if (phase < 0 || Current.ProgramState != ProgramState.Playing ||
                Find.CurrentMap == null || Find.WindowStack == null || LongEventHandler.AnyEventNowOrWaiting) return;
            try
            {
                Window win = null;
                foreach (var candidate in Find.WindowStack.Windows)
                {
                    if (candidate.GetType() != Chat) continue;
                    if (win != null) throw new InvalidOperationException("duplicate chat windows");
                    win = candidate;
                }
                if (phase == 1 && win != null) throw new InvalidOperationException("reopened after close");
                if (--wait > 0) return;
                switch (phase++)
                {
                    case 0:
                        if (GenCommandLine.CommandLineArgPassed("rimagent-expect-closed"))
                            Check(win == null && drawn == null, "explicit opt-out");
                        else
                        {
                            Visible(win, "automatic open");
                            win.Close(false);
                        }
                        drawn = null;
                        wait = 45;
                        break;
                    case 1:
                        Check(win == null && drawn == null, "stays closed for 45 frames");
                        Check(buttonDrawn, "chat launcher button painted on the controls row");
                        wait = 30;
                        break;
                    case 2:
                        Check(buttonActivated, "launcher button activation simulated");
                        Visible(win, "launcher reopen");
                        win.Close(false);
                        drawn = null;
                        wait = 15;
                        break;
                    case 3:
                        Check(win == null, "launcher window closed");
                        AccessTools.Method(Chat, "Toggle").Invoke(null, null);
                        wait = 30;
                        break;
                    case 4:
                        Visible(win, "manual toggle");
                        Write("ALL PASS");
                        phase = -1;
                        break;
                }
            }
            catch (Exception e) { phase = -1; Write("FAIL " + e); }
        }
    }
}
