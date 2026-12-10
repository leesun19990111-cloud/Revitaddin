using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using SunnyParameterManager.Core;
using System.Globalization;

namespace SunnyParameterManager.Bridge;

internal sealed class LibraryNameWriter
{
    private readonly Dictionary<string, ValueEdit> _names;
    private readonly Document _doc;
    private readonly ModelSnapshot _model;

    public LibraryNameWriter(Document doc, ModelSnapshot model, IReadOnlyCollection<ValueEdit> edits)
    {
        _doc = doc;
        _model = model;
        _names = edits.Where(e => LibraryCodeRenames.IsNameKey(e.Original.ParameterKey))
            .ToDictionary(e => e.Original.OwnerId);
    }

    public static IEnumerable<ParameterRow> Read(Document doc, ModelSnapshot model)
    {
        using var families = new FilteredElementCollector(doc).OfClass(typeof(Family));
        using var types = new FilteredElementCollector(doc).WhereElementIsElementType();
        foreach (var element in families.Cast<Family>().Cast<Element>().Concat(types.Cast<ElementType>()
                     .Where(type => type.Category?.CategoryType == CategoryType.Model && type is not RevitLinkType)))
        {
            var family = element as Family;
            var type = element as ElementType;
            var category = family?.FamilyCategory ?? element.Category;
            var categoryKey = (category?.Id.Value ?? 0).ToString(CultureInfo.InvariantCulture);
            var block = family?.IsInPlace == true ? "내부편집 패밀리의 이름은 이 작업에서 변경할 수 없습니다." :
                type?.CanBeRenamed == false || type is FamilySymbol symbol && symbol.Family.IsInPlace ?
                    "이 유형은 이름을 바꿀 수 없습니다." : "";
            var name = element.Name ?? "";
            if (name.Length == 0) continue;
            yield return new ParameterRow
            {
                ModelPath = model.Path, ModelTitle = model.Title, OwnerId = element.UniqueId,
                ElementId = element.Id.Value.ToString(CultureInfo.InvariantCulture), Scope = "유형",
                Category = category?.Name ?? "", CategoryKey = categoryKey, Family = type?.FamilyName ?? name,
                TypeName = type?.Name ?? "", TypeOwnerId = type?.UniqueId ?? "",
                Name = family != null ? "패밀리명" : "유형명",
                ParameterKey = family != null ? LibraryCodeRenames.FamilyKey : LibraryCodeRenames.TypeKey,
                LibraryNameGroup = family != null ? "family" : type is FamilySymbol fs ? "symbol:" + fs.Family.UniqueId :
                    "system:" + categoryKey + ":" + element.GetType().FullName + ":" + type!.FamilyName,
                DataType = "sunny:library-name", Storage = "String", HasValue = true, Raw = name, Display = name,
                BlockReason = block
            };
        }
    }

    public IEnumerable<(Action Set, Action Verify)> Prepare()
    {
        if (_names.Count == 0) yield break;
        var profiles = _names.Values.Select(e => e.LibraryCodeRename == null ? ("", "") :
            (e.LibraryCodeRename.SourcePrefix, e.LibraryCodeRename.TargetCode)).Distinct().ToList();
        if (profiles.Count != 1 || profiles[0].Item1.Length == 0)
            throw new InvalidOperationException("라이브러리 코드 변경은 하나의 룰셋으로 다시 검토하세요.");
        var rows = Read(_doc, _model).ToList();
        var approved = LibraryCodeRenames.Plan(_names.Values.First().LibraryCodeRename!, rows, [])
            .Edits.ToDictionary(e => e.Original.OwnerId);
        foreach (var edit in _names.Values)
        {
            var original = edit.Original;
            var element = _doc.GetElement(original.OwnerId);
            if (element == null || !approved.TryGetValue(original.OwnerId, out var fresh) ||
                original.Key != fresh.Original.Key || original.ElementId != fresh.Original.ElementId ||
                original.Raw != fresh.Original.Raw || original.TypeKey != fresh.Original.TypeKey ||
                original.LibraryNameGroup != fresh.Original.LibraryNameGroup || edit.Mode != fresh.Mode || edit.Value != fresh.Value)
                throw new InvalidOperationException($"이름 변경 근거 또는 중복 여부가 달라졌습니다. 다시 조회하세요: {original.Raw}");
            if (_doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(_doc, element.Id) == CheckoutStatus.OwnedByOtherUser)
                throw new InvalidOperationException("다른 사용자가 이름 변경 대상을 소유하고 있습니다: " + original.Raw);
            yield return (
                () => { element.Name = edit.Value; },
                () =>
                {
                    var verified = _doc.GetElement(original.OwnerId);
                    if (verified == null || verified.Id != element.Id || verified.Name != edit.Value)
                        throw new InvalidOperationException("Revit에서 확정한 이름이 달라 이번 편집을 취소합니다: " + original.Raw);
                });
        }
    }

    public (string Family, string Type) ExpectedNames(ParameterRow row, string? requiredType)
    {
        if (_names.Count == 0 && requiredType == null) return (row.Family, row.TypeName);
        var type = string.IsNullOrEmpty(row.TypeOwnerId) ? null : _doc.GetElement(row.TypeOwnerId) as ElementType;
        var nameEdit = type == null ? null : _names.GetValueOrDefault(type.UniqueId);
        if (requiredType != null && nameEdit?.Value != requiredType)
            throw new InvalidOperationException("KAC 속성을 계산할 때 사용한 유형명 변경이 최종 적용 목록에 없습니다: " + row.TypeName);
        var familyEdit = type is FamilySymbol symbol ? _names.GetValueOrDefault(symbol.Family.UniqueId) : null;
        return (familyEdit?.Value ?? row.Family, nameEdit?.Value ?? row.TypeName);
    }
}
