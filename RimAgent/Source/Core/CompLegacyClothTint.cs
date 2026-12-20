using RimWorld;
using Verse;

namespace RimAgent.Core
{
    // Earlier versions let the ingredient colour tint the artwork of these outfits.
    public sealed class CompLegacyClothTint : ThingComp
    {
        public override void PostExposeData()
        {
            base.PostExposeData();
            if (Scribe.mode != LoadSaveMode.PostLoadInit || !AgentConfig.Current.RestoreLegacyClothTint) return;

            var tint = parent.GetComp<CompColorable>();
            if (tint == null || !tint.Active) return;
            if (!GenColor.IndistinguishableFrom(tint.Color, ThingDefOf.Cloth.graphicData.color)) return;

            // Disable clears DesiredColor too. Keep any pending dye order.
            var pendingDye = tint.DesiredColor;
            tint.Disable();
            tint.DesiredColor = pendingDye;
        }
    }
}
