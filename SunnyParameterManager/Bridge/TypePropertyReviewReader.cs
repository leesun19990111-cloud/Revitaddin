using Autodesk.Revit.DB;
using SunnyParameterManager.Core;
using System.Globalization;

namespace SunnyParameterManager.Bridge;

internal static class TypePropertyReviewReader
{
    internal static TypePropertyReviewSnapshot Read(Document doc, TypePropertyReviewQuery query)
    {
        var result = new TypePropertyReviewSnapshot
        {
            FormatVersion = TypePropertyReviewSnapshot.CurrentFormatVersion
        };
        var projectInfo = query.ProjectParameters.Count > 0 ? doc.ProjectInformation : null;
        foreach (var field in query.ProjectParameters) result.ProjectValues.Add(field, ReadNamed(projectInfo, field));
        var fields = query.ElementParameters.Select(name => (Name: name, Key: TypePropertyReviewQuery.NamedElementKey(name), Ifc: false)).ToList();
        if (query.ReadIfc) fields.Add((TypePropertyReviewQuery.IfcField, TypePropertyReviewQuery.IfcField, true));
        var excludeImports = query.ExcludedKinds.Contains(TypePropertyReviewQuery.Imports);
        var excludePointClouds = query.ExcludedKinds.Contains(TypePropertyReviewQuery.PointClouds);
        var excludedCategories = new HashSet<long>();
        if (excludeImports) excludedCategories.Add((long)BuiltInCategory.OST_ImportObjectStyles);
        if (excludePointClouds) excludedCategories.Add((long)BuiltInCategory.OST_PointClouds);
        if (query.ExcludedKinds.Contains(TypePropertyReviewQuery.Balusters)) excludedCategories.Add((long)BuiltInCategory.OST_StairsRailingBaluster);
        if (query.ExcludedKinds.Contains(TypePropertyReviewQuery.DetailItems)) excludedCategories.Add((long)BuiltInCategory.OST_DetailComponents);
        foreach (var name in query.ExcludedCategories)
        {
            if (!Enum.TryParse<BuiltInCategory>(name, out var category) || !Enum.IsDefined(category))
                throw new InvalidOperationException("이 Revit에서 유형속성검토 제외 카테고리를 찾을 수 없습니다 · " + name);
            excludedCategories.Add((long)category);
        }
        var entries = new Dictionary<ElementId, (ElementType Element, TypePropertyEntry Entry, bool ReadAttributes)>();
        foreach (var type in new FilteredElementCollector(doc).WhereElementIsElementType().OfType<ElementType>())
        {
            var category = type.Category;
            if (type is RevitLinkType || category?.CategoryType != CategoryType.Model ||
                excludedCategories.Contains(category.Id.Value)) continue;
            var family = type.FamilyName ?? "";
            // 가져온 파일명이 카테고리로 표시되는 경우도 있으므로 API 타입과 시스템 패밀리명을 함께 확인한다.
            if (excludeImports && (type is CADLinkType || family is "가져오기 기호" or "Import Symbol" or "Import Symbols") ||
                excludePointClouds && type is PointCloudType) continue;
            var entry = new TypePropertyEntry
            {
                Name = type.Name, Family = family, Category = category.Name,
                ElementId = type.Id.Value.ToString(CultureInfo.InvariantCulture)
            };
            entries.Add(type.Id, (type, entry, query.IncludesAttributes(entry.Name)));
        }
        if (entries.Count == 0) return result;
        var worksetTable = query.ReadWorkset && doc.IsWorkshared ? doc.GetWorksetTable() : null;
        var groupedValues = new Dictionary<ElementId, Dictionary<TypePropertyValue[], TypePropertyInstanceGroup>>();
        var valuesComparer = TypePropertyReview.SequenceComparer<TypePropertyValue>();
        foreach (var element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
        {
            var typeId = element.GetTypeId();
            if (!entries.TryGetValue(typeId, out var saved)) continue;
            if (excludeImports && element is ImportInstance || excludePointClouds && element is PointCloudInstance)
            {
                entries.Remove(typeId);
                groupedValues.Remove(typeId);
                continue;
            }
            if (excludedCategories.Count > 0 && element.Category is { } category && excludedCategories.Contains(category.Id.Value)) continue;
            var entry = saved.Entry;
            entry.InstanceCount++;
            if (query.SplitValueRows)
            {
                if (!groupedValues.TryGetValue(typeId, out var groups))
                    groupedValues.Add(typeId, groups = new(valuesComparer));
                var values = new TypePropertyValue[(query.ReadWorkset ? 1 : 0) + (saved.ReadAttributes ? fields.Count : 0)];
                var start = 0;
                if (query.ReadWorkset) values[start++] = new(worksetTable?.GetWorkset(element.WorksetId)?.Name);
                if (saved.ReadAttributes)
                    for (var i = 0; i < fields.Count; i++)
                        values[start + i] = ReadField(element, fields[i].Name, false, fields[i].Ifc);
                if (!groups.TryGetValue(values, out var group))
                {
                    group = new();
                    if (query.ReadWorkset) group.Values[TypePropertyReviewQuery.WorksetField] = values[0];
                    if (saved.ReadAttributes)
                        for (var i = 0; i < fields.Count; i++) group.Values[fields[i].Key] = values[start + i];
                    groups.Add(values, group);
                    entry.InstanceGroups.Add(group);
                }
                group.Count++;
                continue;
            }
            if (query.ReadWorkset)
            {
                if (!entry.InstanceValues.TryGetValue(TypePropertyReviewQuery.WorksetField, out var worksets))
                    entry.InstanceValues.Add(TypePropertyReviewQuery.WorksetField, worksets = []);
                worksets.Add(new TypePropertyValue(worksetTable?.GetWorkset(element.WorksetId)?.Name));
            }
            if (!saved.ReadAttributes) continue;
            foreach (var field in fields)
            {
                if (!entry.InstanceValues.TryGetValue(field.Key, out var values)) entry.InstanceValues.Add(field.Key, values = []);
                values.Add(ReadField(element, field.Name, false, field.Ifc));
            }
        }
        foreach (var saved in entries.Values)
        {
            if (saved.Entry.InstanceCount == 0 && !query.IncludeUnplaced) continue;
            if (saved.ReadAttributes)
                foreach (var field in fields)
                    saved.Entry.TypeValues.Add(field.Key, ReadField(saved.Element, field.Name, true, field.Ifc));
            result.Types.Add(saved.Entry);
        }
        return result;
    }

    private static TypePropertyValue ReadField(Element element, string field, bool type, bool readIfc)
    {
        if (readIfc)
        {
            var parameter = element.get_Parameter(type ? BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS : BuiltInParameter.IFC_EXPORT_ELEMENT_AS);
            if (parameter != null) return ReadValue(parameter);
        }
        return ReadNamed(element, field);
    }

    private static TypePropertyValue ReadNamed(Element? element, string field)
    {
        if (element == null) return new();
        var parameters = element.GetParameters(field);
        return parameters.Count switch
        {
            0 => new(),
            1 => ReadValue(parameters[0]),
            _ => new(Ambiguous: true)
        };
    }

    private static TypePropertyValue ReadValue(Parameter parameter)
    {
        if (!parameter.HasValue) return new("");
        var value = parameter.StorageType switch
        {
            StorageType.String => parameter.AsString(),
            StorageType.Integer => parameter.AsValueString() ?? parameter.AsInteger().ToString(CultureInfo.InvariantCulture),
            StorageType.Double => parameter.AsValueString() ?? parameter.AsDouble().ToString(CultureInfo.InvariantCulture),
            StorageType.ElementId => parameter.AsValueString() ?? (parameter.AsElementId() == ElementId.InvalidElementId ? "" :
                parameter.AsElementId().Value.ToString(CultureInfo.InvariantCulture)),
            _ => ""
        };
        return new((value ?? "").Trim());
    }
}
