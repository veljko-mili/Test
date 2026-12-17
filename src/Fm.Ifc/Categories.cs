namespace Fm.Ifc;

/// <summary>Readable category names for IFC element types (close to Revit category names).</summary>
public static class Categories
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["IFCWALL"] = "Walls", ["IFCWALLSTANDARDCASE"] = "Walls", ["IFCCURTAINWALL"] = "Curtain walls",
        ["IFCSLAB"] = "Floors / slabs", ["IFCROOF"] = "Roofs", ["IFCDOOR"] = "Doors", ["IFCWINDOW"] = "Windows",
        ["IFCCOLUMN"] = "Columns", ["IFCBEAM"] = "Beams", ["IFCMEMBER"] = "Members", ["IFCPLATE"] = "Panels",
        ["IFCSTAIR"] = "Stairs", ["IFCSTAIRFLIGHT"] = "Stair flights", ["IFCRAMP"] = "Ramps",
        ["IFCRAILING"] = "Railings", ["IFCCOVERING"] = "Coverings / ceilings", ["IFCFOOTING"] = "Foundations", ["IFCPILE"] = "Piles",
        ["IFCFURNISHINGELEMENT"] = "Furniture", ["IFCFURNITURE"] = "Furniture", ["IFCSPACE"] = "Rooms",
        ["IFCBUILDINGELEMENTPROXY"] = "Generic models", ["IFCSITE"] = "Site",
        ["IFCFLOWTERMINAL"] = "MEP terminals", ["IFCFLOWSEGMENT"] = "MEP segments",
        ["IFCFLOWFITTING"] = "Fittings", ["IFCFLOWCONTROLLER"] = "Valves / controllers",
        ["IFCFLOWMOVINGDEVICE"] = "Pumps / fans", ["IFCENERGYCONVERSIONDEVICE"] = "HVAC equipment",
        ["IFCDISTRIBUTIONCONTROLELEMENT"] = "Sensors / controls",
        ["IFCDUCTSEGMENT"] = "Ducts", ["IFCDUCTFITTING"] = "Duct fittings", ["IFCAIRTERMINAL"] = "Air terminals",
        ["IFCPIPESEGMENT"] = "Pipes", ["IFCPIPEFITTING"] = "Pipe fittings", ["IFCVALVE"] = "Valves",
        ["IFCPUMP"] = "Pumps", ["IFCFAN"] = "Fans", ["IFCSANITARYTERMINAL"] = "Plumbing fixtures",
        ["IFCLIGHTFIXTURE"] = "Lighting fixtures", ["IFCLAMP"] = "Lighting fixtures",
        ["IFCCABLECARRIERSEGMENT"] = "Cable trays", ["IFCCABLESEGMENT"] = "Cables",
        ["IFCELECTRICAPPLIANCE"] = "Electrical equipment", ["IFCOUTLET"] = "Outlets", ["IFCSWITCHINGDEVICE"] = "Switches",
        ["IFCDISTRIBUTIONBOARD"] = "Distribution boards", ["IFCELECTRICDISTRIBUTIONBOARD"] = "Distribution boards",
        ["IFCUNITARYEQUIPMENT"] = "HVAC units", ["IFCCHILLER"] = "Chillers", ["IFCBOILER"] = "Boilers",
        ["IFCAIRTOAIRHEATRECOVERY"] = "Heat recovery units", ["IFCTRANSPORTELEMENT"] = "Lifts / transport",
        ["IFCSHADINGDEVICE"] = "Shading devices",
    };

    public static string Of(string ifcTypeUpper) =>
        Names.TryGetValue(ifcTypeUpper, out var n) ? n
        : ifcTypeUpper.StartsWith("IFC", StringComparison.OrdinalIgnoreCase) && ifcTypeUpper.Length > 3
            ? "Ifc" + char.ToUpperInvariant(ifcTypeUpper[3]) + ifcTypeUpper[4..].ToLowerInvariant()
            : ifcTypeUpper;
}
