using System;
using System.Reflection;
using HarmonyLib;
using RimAgent.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimAgent.UI
{
    /// <summary>
    /// Draws the character mod's full-body portrait above the bottom-left inspect card
    /// (MainTabWindow_Inspect) whenever a registered character pawn is selected.
    /// Automatically shifts to the right of any open inspect ITab so nothing is obscured.
    /// </summary>
    [HarmonyPatch(typeof(MainTabWindow_Inspect), nameof(MainTabWindow_Inspect.ExtraOnGUI))]
    internal static class InspectPortraitPatch
    {
        private static readonly FieldInfo OpenTabTypeField =
            AccessTools.Field(typeof(MainTabWindow_Inspect), "openTabType");
        private static readonly FieldInfo LastTabSizeField =
            AccessTools.Field(typeof(MainTabWindow_Inspect), "lastTabSize");

        public static void Prefix(MainTabWindow_Inspect __instance)
        {
            try
            {
                if (__instance == null) return;
                if (Event.current == null || Event.current.type != EventType.Repaint) return;
                if (Find.Selector == null) return;

                Thing selected = Find.Selector.SingleSelectedThing;
                Pawn pawn = selected as Pawn;
                if (pawn == null && selected is Corpse corpse)
                    pawn = corpse.InnerPawn;
                if (pawn == null) return;

                Texture2D tex = CharacterModRegistry.GetPortraitTexture(pawn, out AgentCharacterDef charDef);
                if (tex == null || tex.width <= 0 || tex.height <= 0) return;

                Rect paneRect = __instance.windowRect;
                if (paneRect.width <= 1f || paneRect.height <= 1f) return;

                Type openTab = OpenTabTypeField != null ? OpenTabTypeField.GetValue(__instance) as Type : null;
                float tabHeight = InspectPaneUtility.TabHeight;

                float aspect = (float)tex.width / tex.height;
                float maxHeight = Mathf.Clamp(Verse.UI.screenHeight * 0.44f, 250f, 440f);
                float drawHeight = maxHeight;
                float drawWidth = drawHeight * aspect;

                float drawX;
                float bottomY;

                if (openTab == null)
                {
                    // Stand cleanly directly above the inspect pane's tab strip
                    drawX = paneRect.x + 8f;
                    bottomY = paneRect.y - tabHeight + 2f;
                }
                else
                {
                    // Open ITab sits directly above the inspect card; shift portrait to the right of the ITab
                    Vector2 tabSize = LastTabSizeField != null ? (Vector2)LastTabSizeField.GetValue(__instance) : Vector2.zero;
                    float occupiedWidth = Mathf.Max(paneRect.width, tabSize.x);
                    drawX = paneRect.x + occupiedWidth + 8f;
                    bottomY = paneRect.y + 4f;
                }

                float availableHeight = bottomY - 10f;
                if (availableHeight < 120f) return;
                if (drawHeight > availableHeight)
                {
                    drawHeight = availableHeight;
                    drawWidth = drawHeight * aspect;
                }

                // Keep within screen right bound
                if (drawX + drawWidth > Verse.UI.screenWidth - 8f)
                {
                    drawX = Mathf.Max(8f, Verse.UI.screenWidth - drawWidth - 8f);
                }

                Rect drawRect = new Rect(drawX, bottomY - drawHeight, drawWidth, drawHeight);

                Color prevColor = GUI.color;
                GUI.color = pawn.Dead ? new Color(0.72f, 0.72f, 0.78f, 0.92f) : Color.white;
                GUI.DrawTexture(drawRect, tex, ScaleMode.ScaleToFit, alphaBlend: true);
                GUI.color = prevColor;
            }
            catch (Exception e)
            {
                Log.WarningOnce("[RimAgent] InspectPortraitPatch failed: " + e.Message, 9482716);
            }
        }
    }
}
