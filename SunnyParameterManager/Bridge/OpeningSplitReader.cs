using System.Globalization;
using Autodesk.Revit.DB;
using SunnyParameterManager.Core;

namespace SunnyParameterManager.Bridge;

internal static class OpeningSplitReader
{
    internal static OpeningHostSnapshot Read(Document doc, string modelName, OpeningSplitSettings settings)
    {
        var result = new OpeningHostSnapshot { HasSplitData = true };
        var role = OpeningHostAudit.ModelName(modelName).Role;
        if (role is not ("A" or "EX" or "S" or "SA")) return result;
        var position = doc.ActiveProjectLocation;
        ProjectPosition? origin = null;
        ProjectPosition? east = null;
        ProjectPosition? north = null;
        try
        {
            origin = position.GetProjectPosition(XYZ.Zero);
            east = position.GetProjectPosition(XYZ.BasisX);
            north = position.GetProjectPosition(XYZ.BasisY);
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException ex)
        {
            result.CoordinateIssue = "공유 좌표를 읽을 수 없음 · " + ex.Message;
        }

        OpeningPoint Shared(XYZ p) => origin == null || east == null || north == null ? new(p.X, p.Y, p.Z) : new(
            origin.EastWest + (east.EastWest - origin.EastWest) * p.X + (north.EastWest - origin.EastWest) * p.Y,
            origin.NorthSouth + (east.NorthSouth - origin.NorthSouth) * p.X + (north.NorthSouth - origin.NorthSouth) * p.Y,
            origin.Elevation + p.Z);

        var worksets = doc.GetWorksetTable();
        string Workset(Element e) => doc.IsWorkshared ? worksets.GetWorkset(e.WorksetId)?.Name ?? "" : "";
        string Name(Element e) => doc.GetElement(e.GetTypeId())?.Name ?? e.Name;
        bool IsStructural(Wall wall) => OpeningSplitSettings.IsWorkset(Workset(wall), settings.StructureWorkset) ||
            Name(wall).StartsWith("KAC-S-", StringComparison.OrdinalIgnoreCase);

        using var wallCollector = new FilteredElementCollector(doc);
        var walls = wallCollector.OfClass(typeof(Wall)).WhereElementIsNotElementType().Cast<Wall>()
            .Where(w => !w.ViewSpecific).ToList();
        var basic = walls.Where(w => w.WallType.Kind == WallKind.Basic).ToList();
        if (role == "S")
        {
            if (result.CoordinateIssue.Length == 0)
                foreach (var wall in basic) ReadStructure(wall);
            return result;
        }

        var parent = new Dictionary<ElementId, List<Wall>>();
        foreach (var wall in basic.Where(w => role != "SA" || IsStructural(w)))
        foreach (var id in wall.FindInserts(false, false, true, true))
        {
            if (!parent.TryGetValue(id, out var list)) parent[id] = list = [];
            list.Add(wall);
        }

        var savedWarnings = role == "SA" ? new Dictionary<ElementId, string>() :
            doc.GetWarnings().Where(w => w.GetFailureDefinitionId().Guid == BuiltInFailures.CutFailures.InstanceNotCuttingAnything.Guid)
                .SelectMany(w => w.GetFailingElements().Select(id => (id, w.GetDescriptionText())))
                .GroupBy(p => p.id).ToDictionary(g => g.Key, g => g.First().Item2);
        var referenceWalls = new HashSet<Wall>();
        using var doors = new FilteredElementCollector(doc);
        using var windows = new FilteredElementCollector(doc);
        var instances = doors.OfCategory(BuiltInCategory.OST_Doors).WhereElementIsNotElementType().OfType<FamilyInstance>()
            .Concat(windows.OfCategory(BuiltInCategory.OST_Windows).WhereElementIsNotElementType().OfType<FamilyInstance>())
            .Where(i => !i.ViewSpecific && i.SuperComponent == null);
        foreach (var instance in instances)
        {
            var host = instance.Host;
            var structural = host as Wall;
            if (structural == null && parent.TryGetValue(instance.Id, out var parents) && parents.Count == 1)
                structural = parents[0];
            if (role == "SA" && (structural == null || !IsStructural(structural) || !IsArchitectural(instance))) continue;
            var element = Info(instance, structural ?? host, instance.Symbol.FamilyName, instance.Symbol.Family.FamilyPlacementType.ToString());
            var hasHost = structural != null || HasFamilyHost(instance);
            if (savedWarnings.TryGetValue(instance.Id, out var warning)) result.Warnings.Add(new(element, warning));
            if (role != "SA" && !hasHost && instance.Symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted)
                result.WithoutHost.Add(element);
            var kind = instance.Category?.Id.Value == (long)BuiltInCategory.OST_Doors ? "Door" : "Window";
            var center = instance.Location is LocationPoint point ? point.Point : null;
            var axis = Axis(structural) ?? instance.FacingOrientation.CrossProduct(XYZ.BasisZ);
            var width = Dimension(instance, BuiltInParameter.FAMILY_ROUGH_WIDTH_PARAM, BuiltInParameter.FAMILY_WIDTH_PARAM);
            var height = Dimension(instance, BuiltInParameter.FAMILY_ROUGH_HEIGHT_PARAM, BuiltInParameter.FAMILY_HEIGHT_PARAM);
            result.Footprints.Add(Footprint(instance, element, kind, hasHost, center, axis, width, height,
                width > 0 && height > 0 ? "문·창 개구부/유형 치수" : "문·창 형상 외곽의 추정 치수"));
            if (role == "SA" && structural != null) referenceWalls.Add(structural);
        }

        foreach (var wall in walls.Where(w => w.WallType.Kind == WallKind.Curtain))
        {
            var hosts = parent.GetValueOrDefault(wall.Id) ?? [];
            var host = hosts.Count == 1 ? hosts[0] : null;
            if (role == "SA" && (host == null || !IsArchitectural(wall))) continue;
            var element = Info(wall, host, wall.WallType.FamilyName, "커튼월");
            if (savedWarnings.TryGetValue(wall.Id, out var warning)) result.Warnings.Add(new(element, warning));
            var line = (wall.Location as LocationCurve)?.Curve as Line;
            result.Footprints.Add(Footprint(wall, element, "CurtainWall", hosts.Count > 0,
                line?.Evaluate(0.5, true), line?.Direction, line?.Length ?? 0, 0, "커튼월 배치 폭과 형상 높이"));
            if (role == "SA" && host != null) referenceWalls.Add(host);
        }
        if (result.CoordinateIssue.Length == 0)
            foreach (var wall in referenceWalls) ReadStructure(wall);
        return result;

        bool IsArchitectural(Element e)
        {
            var name = Workset(e);
            return OpeningSplitSettings.IsWorkset(name, settings.ArchitectureWorkset) ||
                OpeningSplitSettings.IsWorkset(name, settings.ExteriorWorkset) ||
                !OpeningSplitSettings.IsWorkset(name, settings.StructureWorkset) &&
                !Name(e).StartsWith("KAC-S-", StringComparison.OrdinalIgnoreCase);
        }

        bool HasFamilyHost(FamilyInstance i)
        {
            if (i.Host is RevitLinkInstance link) return link.GetLinkDocument() != null;
            if (i.Host != null) return true;
            if (i.HostFace is not { } reference) return false;
            var referenceOwner = doc.GetElement(reference.ElementId);
            return referenceOwner is RevitLinkInstance linked
                ? linked.GetLinkDocument()?.GetElement(reference.LinkedElementId) != null
                : referenceOwner != null;
        }

        OpeningHostElement Info(Element e, Element? host, string family, string placement) =>
            new(Id(e.Id), e.UniqueId, e.Category?.Name ?? "", family, Name(e),
                e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() ?? "", doc.GetElement(e.LevelId)?.Name ?? "",
                Id(host?.Id), host == null ? "" : Name(host), placement, "", Workset(e), host?.UniqueId ?? "");

        OpeningFootprint Footprint(Element e, OpeningHostElement element, string kind, bool hasHost, XYZ? center, XYZ? axis,
            double width, double height, string basis)
        {
            if (axis == null || e.get_BoundingBox(null) is not { } box)
                return new(element, kind, hasHost, default, default, 0, 0, basis);
            var unit = (Shared(axis) - Shared(XYZ.Zero)).Flat();
            var length = unit.Length();
            if (length < 1e-6) return new(element, kind, hasHost, default, default, 0, 0, basis);
            unit *= 1 / length;
            var outline = Corners(box).Select(Shared).ToList();
            var min = outline.Min(p => p.Z);
            var max = outline.Max(p => p.Z);
            var midpoint = (outline[0] + outline[^1]) * 0.5;
            var xy = center == null ? midpoint : Shared(center);
            if (width <= 0) width = outline.Max(p => p.Dot(unit)) - outline.Min(p => p.Dot(unit));
            if (height <= 0) height = max - min;
            return new(element, kind, hasHost, new(xy.X, xy.Y, (min + max) / 2), unit, width, height, basis);
        }

        void ReadStructure(Wall wall)
        {
            if ((wall.Location as LocationCurve)?.Curve is not { IsBound: true } curve ||
                wall.get_BoundingBox(null) is not { } box) return;
            var start = Shared(curve.GetEndPoint(0));
            var end = Shared(curve.GetEndPoint(1));
            var outline = Corners(box).Select(Shared).ToList();
            var faces = new List<double>();
            if (curve is Line)
            {
                try
                {
                    foreach (var solid in Solids(wall.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }), Transform.Identity))
                    foreach (Face face in solid.Solid.Faces)
                    {
                        var mesh = face.Triangulate();
                        for (var i = 0; i < mesh.NumTriangles; i++)
                        {
                            var triangle = mesh.get_Triangle(i);
                            for (var j = 0; j < 3; j++)
                            {
                                var v = Shared(solid.Transform.OfPoint(triangle.get_Vertex(j)));
                                faces.Add(v.X);
                                faces.Add(v.Y);
                                faces.Add(v.Z);
                            }
                        }
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    faces.Clear();
                }
            }
            result.StructuralWalls.Add(new(Id(wall.Id), wall.UniqueId, Name(wall), Workset(wall), start, end,
                wall.Width, outline.Min(p => p.Z), outline.Max(p => p.Z), faces.ToArray()));
        }
    }

    private static XYZ? Axis(Wall? wall) => ((wall?.Location as LocationCurve)?.Curve as Line)?.Direction;

    private static double Dimension(FamilyInstance instance, params BuiltInParameter[] names)
    {
        foreach (var name in names)
        foreach (var owner in new Element[] { instance, instance.Symbol })
            if (owner.get_Parameter(name) is { StorageType: StorageType.Double } p && p.AsDouble() is > 0 and var value)
                return value;
        return 0;
    }

    private static IEnumerable<XYZ> Corners(BoundingBoxXYZ box)
    {
        foreach (var x in new[] { box.Min.X, box.Max.X })
        foreach (var y in new[] { box.Min.Y, box.Max.Y })
        foreach (var z in new[] { box.Min.Z, box.Max.Z })
            yield return box.Transform.OfPoint(new XYZ(x, y, z));
    }

    private static IEnumerable<(Solid Solid, Transform Transform)> Solids(GeometryElement? geometry, Transform transform)
    {
        if (geometry == null) yield break;
        foreach (var item in geometry)
        {
            if (item is Solid solid && solid.Faces.Size > 0 && solid.Volume > 1e-9) yield return (solid, transform);
            else if (item is GeometryInstance instance)
                foreach (var nested in Solids(instance.GetSymbolGeometry(), transform.Multiply(instance.Transform)))
                    yield return nested;
        }
    }

    private static string Id(ElementId? id) => id == null || id == ElementId.InvalidElementId
        ? "" : id.Value.ToString(CultureInfo.InvariantCulture);
}
