using Content.Shared.Body;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Robust.Shared.Prototypes;

namespace Content.Client.Humanoid;

internal static class DemonHoofGauze
{
    private static readonly ProtoId<MarkingPrototype> LeftGauze = "GauzeLowerLegLeft";
    private static readonly ProtoId<MarkingPrototype> RightGauze = "GauzeLowerLegRight";
    private static readonly ProtoId<MarkingPrototype> LeftHoof = "DemonLFootHoofed";
    private static readonly ProtoId<MarkingPrototype> RightHoof = "DemonRFootHoofed";
    private static readonly ProtoId<MarkingPrototype> LeftFootDefault = "DemonLFootDefault";
    private static readonly ProtoId<MarkingPrototype> RightFootDefault = "DemonRFootDefault";
    private static readonly ProtoId<MarkingPrototype> LeftLegHoofed = "DemonLLegHoofed";
    private static readonly ProtoId<MarkingPrototype> RightLegHoofed = "DemonRLegHoofed";
    private static readonly ProtoId<OrganCategoryPrototype> LegLeftCategory = "LegLeft";
    private static readonly ProtoId<OrganCategoryPrototype> LegRightCategory = "LegRight";
    private static readonly ProtoId<OrganCategoryPrototype> FootLeftCategory = "FootLeft";
    private static readonly ProtoId<OrganCategoryPrototype> FootRightCategory = "FootRight";

    internal static HumanoidVisualLayers? GetConflictingShapeLayer(ProtoId<MarkingPrototype> marking)
    {
        if (marking == LeftGauze)
            return HumanoidVisualLayers.LFootShape;

        if (marking == RightGauze)
            return HumanoidVisualLayers.RFootShape;

        return null;
    }

    internal static bool IsHidden(ProtoId<MarkingPrototype> marking, IReadOnlyDictionary<HumanoidVisualLayers, List<Marking>> markings)
    {
        if (GetConflictingShapeLayer(marking) is not { } shapeLayer || !markings.TryGetValue(shapeLayer, out var shapes))
            return false;

        var hoof = shapeLayer == HumanoidVisualLayers.LFootShape ? LeftHoof : RightHoof;
        foreach (var shape in shapes)
        {
            if (shape.MarkingId == hoof)
                return true;
        }

        return false;
    }

    internal static ProtoId<OrganCategoryPrototype>? GetDependentFootCategory(ProtoId<OrganCategoryPrototype>? changedOrgan)
    {
        if (changedOrgan == LegLeftCategory)
            return FootLeftCategory;

        if (changedOrgan == LegRightCategory)
            return FootRightCategory;

        return null;
    }

    internal static bool IsLegDependentFoot(ProtoId<MarkingPrototype> markingId)
        => markingId == LeftHoof
            || markingId == RightHoof
            || markingId == LeftFootDefault
            || markingId == RightFootDefault;

    internal static bool HasLegDependentFoot(VisualOrganMarkingsComponent footMarkings)
    {
        foreach (var layer in footMarkings.Markings.Values)
        {
            foreach (var marking in layer)
            {
                if (IsLegDependentFoot(marking.MarkingId))
                    return true;
            }
        }

        return false;
    }

    internal static string? ResolveFootState(
        ProtoId<MarkingPrototype> markingId,
        Func<ProtoId<OrganCategoryPrototype>, VisualOrganMarkingsComponent?> getOrganMarkings)
    {
        if (markingId == LeftHoof)
            return HasLegShape(getOrganMarkings(LegLeftCategory), HumanoidVisualLayers.LLegShape, LeftLegHoofed)
                ? null
                : "l_foot_digi_straight";

        if (markingId == RightHoof)
            return HasLegShape(getOrganMarkings(LegRightCategory), HumanoidVisualLayers.RLegShape, RightLegHoofed)
                ? null
                : "r_foot_digi_straight";

        if (markingId == LeftFootDefault)
            return HasLegShape(getOrganMarkings(LegLeftCategory), HumanoidVisualLayers.LLegShape, LeftLegHoofed)
                ? "l_foot_digi_base"
                : null;

        if (markingId == RightFootDefault)
            return HasLegShape(getOrganMarkings(LegRightCategory), HumanoidVisualLayers.RLegShape, RightLegHoofed)
                ? "r_foot_digi_base"
                : null;

        return null;
    }

    private static bool HasLegShape(
        VisualOrganMarkingsComponent? legMarkings,
        HumanoidVisualLayers legLayer,
        ProtoId<MarkingPrototype> expected)
    {
        if (legMarkings == null || !legMarkings.Markings.TryGetValue(legLayer, out var shapes))
            return false;

        foreach (var shape in shapes)
        {
            if (shape.MarkingId == expected)
                return true;
        }

        return false;
    }
}
