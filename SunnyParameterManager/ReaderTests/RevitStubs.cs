// 실제 ParameterReader 코드를 실행하기 위한 대역. 실제 RVT 적용 검증을 대신하지 않는다.
using SunnyParameterManager.Core;
namespace Autodesk.Revit.DB
{
 public enum CategoryType { Model, Annotation, Internal }
 public enum ViewType { Undefined, FloorPlan, CeilingPlan, Elevation, Section, Detail, DraftingView, Legend, Schedule, ThreeD, DrawingSheet, Internal, ProjectBrowser, SystemBrowser }
 public enum StorageType { String, Integer, Double, ElementId }
 public enum BuiltInParameter { ELEM_PARTITION_PARAM = -1002053, IFC_EXPORT_ELEMENT_TYPE_AS = -1019015, IFC_EXPORT_ELEMENT_AS = -1019014, ROOM_NAME = -1006900, ROOM_NUMBER = -1006901, ROOM_LEVEL_ID = -1006916, ROOM_OCCUPANCY = -1006907, SYMBOL_NAME_PARAM = -1002001, ALL_MODEL_TYPE_NAME = -1002002, BASEPOINT_NORTHSOUTH_PARAM = -1150191, BASEPOINT_EASTWEST_PARAM = -1150192, BASEPOINT_ELEVATION_PARAM = -1150193, BASEPOINT_ANGLETON_PARAM = -1150194, ALL_MODEL_MARK = -1001203 }
 public enum BuiltInCategory { OST_Rooms = -2000160, OST_LegendComponents = -2000575, OST_PreviewLegendComponents = -2000576,
  OST_ImportObjectStyles, OST_PointClouds, OST_StairsRailingBaluster, OST_DetailComponents,
  OST_StairsRuns, OST_StairsLandings, OST_StairsSupports, OST_RailingTopRail, OST_StructuralTruss,
  OST_MechanicalEquipment, OST_RasterImages, OST_SpecialityEquipment, OST_Stairs, OST_StructuralFraming,
  OST_Doors = -2000023, OST_Windows = -2000014 }
 public enum FamilyPlacementType { OneLevelBased, OneLevelBasedHosted, WorkPlaneBased }
 public enum WorksetKind { UserWorkset }
 public enum CheckoutStatus { NotOwned, OwnedByOtherUser }
 public static class WorksharingUtils { public static CheckoutStatus GetCheckoutStatus(Document doc, ElementId id) => doc.OtherOwner ? CheckoutStatus.OwnedByOtherUser : CheckoutStatus.NotOwned; }
 public static class GroupTypeId { public static ForgeTypeId IdentityData { get; } = new("identity"); }
 public static class UnitTypeId { public static ForgeTypeId Millimeters { get; } = new("mm"); public static ForgeTypeId Meters { get; } = new("m"); }
 public sealed record ElementId(long Value) { public static ElementId InvalidElementId { get; } = new(-1); }
 public sealed record ForgeTypeId(string TypeId) : IDisposable { public void Dispose() { } }
 public static class SpecTypeId
 {
  public static ForgeTypeId Length { get; } = new("length");
  public static ForgeTypeId Number { get; } = new("number");
  public static class Boolean { public static ForgeTypeId YesNo { get; } = new("bool"); }
  public static class Int { public static ForgeTypeId Integer { get; } = new("int"); }
  public static class Reference { public static ForgeTypeId Material { get; } = new("material"); }
  public static class String
  {
   public static ForgeTypeId Text { get; } = new("text");
   public static ForgeTypeId MultilineText { get; } = new("multiline");
   public static ForgeTypeId Url { get; } = new("url");
  }
 }
 public class Definition { public string Name { get; set; } = "뷰 구분-1"; public ForgeTypeId Spec { get; set; } = new("text"); public ForgeTypeId Group { get; set; } = new("other"); public ForgeTypeId GetDataType() => Spec; public ForgeTypeId GetGroupTypeId() => Group; }
 public class InternalDefinition : Definition { public bool VariesAcrossGroups { get; set; } }
 public sealed class Parameter
 {
  public ElementId Id { get; set; } = new(42); public Definition Definition { get; set; } = new();
  public StorageType StorageType { get; set; } = StorageType.String;
  public bool IsReadOnly { get; set; } public bool HasValue { get; set; } = true; public bool IsShared { get; set; }
  public Guid GUID { get; set; } = Guid.NewGuid(); public string Value { get; set; } = "기존"; public ElementId MaterialId { get; set; } = new(1);
  public bool FailRead { get; set; } public bool FailMemory { get; set; }
  public bool Set(string v) { if (IsReadOnly) throw new InvalidOperationException(); Value = v; return true; }
  public bool Set(int v) => Set(v.ToString());
  public string AsString() => FailMemory ? throw new OutOfMemoryException() : FailRead ? throw new InvalidOperationException("값 조회 실패") : Value; public string AsValueString() => Value; public int AsInteger() => int.TryParse(Value, out var n) ? n : 1; public double AsDouble() => double.TryParse(Value, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 1; public ElementId AsElementId() => MaterialId;
 }
 public sealed class Category { public CategoryType CategoryType { get; set; } = CategoryType.Model; public ElementId Id { get; set; } = new(1); public string Name { get; set; } = "모델"; public bool HasMaterialQuantities { get; set; } }
 public class Element
 {
  private static long _next;
  public ElementId Id { get; } = new(++_next); public string UniqueId { get; } = Guid.NewGuid().ToString();
  public virtual string Name { get; set; } = "대상"; public Category? Category { get; set; } = new();
  public object? Location { get; set; } = new();
  public bool ViewSpecific { get; set; }
  public Guid VersionGuid { get; set; } = Guid.NewGuid();
  public bool FailGroupRead { get; set; }
  private ElementId _groupId = ElementId.InvalidElementId;
  public ElementId GroupId { get => FailGroupRead ? throw new InvalidOperationException("그룹 조회 실패") : _groupId; set => _groupId = value; }
  public List<Parameter> Parameters { get; } = [new()]; public ElementId TypeId { get; set; } = ElementId.InvalidElementId;
  public List<ElementId> MaterialIds { get; } = []; public List<ElementId> PaintMaterialIds { get; } = [];
  public ICollection<ElementId> GetMaterialIds(bool returnPaintMaterials) => returnPaintMaterials ? PaintMaterialIds : MaterialIds;
  public ElementId GetTypeId() => TypeId;
  public ElementId LevelId { get; set; } = ElementId.InvalidElementId;
  public IList<Parameter> GetOrderedParameters() => Parameters;
  public WorksetId WorksetId { get; set; } = new(1);
  public IList<Parameter> GetParameters(string name) => Parameters.Where(p => p.Definition.Name == name).ToList();
  public Parameter? get_Parameter(BuiltInParameter id) => Parameters.SingleOrDefault(p => p.Id.Value == (long)id);
 }
 public class ElementType : Element { public string FamilyName { get; set; } = "패밀리"; public bool CanBeRenamed { get; set; } = true; }
 public class Group : Element { }
 public class Family : Element { public bool IsInPlace { get; set; } public Category? FamilyCategory => Category; public FamilyPlacementType FamilyPlacementType { get; set; } }
 public class FamilySymbol : ElementType { public Family Family { get; init; } = new(); }
 public class Wall : Element { }
 public class Reference { public ElementId ElementId { get; set; } = ElementId.InvalidElementId; }
 public class FamilyInstance : Element
 {
  public FamilySymbol Symbol { get; init; } = new();
  public Element? Host { get; set; }
  public Reference? HostFace { get; set; }
  public Element? SuperComponent { get; set; }
 }
 public sealed record FailureDefinitionId(Guid Guid);
 public static class BuiltInFailures
 {
  public static class CutFailures
  {
   public static FailureDefinitionId InstanceNotCuttingAnything { get; } = new(Guid.NewGuid());
  }
 }
 public sealed record FailureMessage(FailureDefinitionId Id, string Message, params ElementId[] Elements)
 {
  public FailureDefinitionId GetFailureDefinitionId() => Id;
  public string GetDescriptionText() => Message;
  public ICollection<ElementId> GetFailingElements() => Elements;
 }
 public class HostObjAttributes : ElementType { public CompoundStructure? Structure { get; set; } = new(); public CompoundStructure? GetCompoundStructure() => Structure; }
 public class CompoundStructure : IDisposable { public double Width { get; set; } = 1; public bool IsVerticallyCompound { get; set; } public bool Homogeneous { get; set; } = true; public int VariableLayerIndex { get; set; } = -1; public List<ElementId> LayerMaterials { get; } = []; public int LayerCount => LayerMaterials.Count; public ElementId GetMaterialId(int index) => LayerMaterials[index]; public bool IsVerticallyHomogeneous() => Homogeneous; public double GetWidth() => Width; public void Dispose() { } }
 public sealed class ProjectInfo : Element { }
 public sealed record XYZ(double X, double Y, double Z);
 public sealed class BasePoint : Element
 {
  public BasePoint()
  {
   Parameters.Clear();
   foreach (var id in new[] { BuiltInParameter.BASEPOINT_NORTHSOUTH_PARAM, BuiltInParameter.BASEPOINT_EASTWEST_PARAM,
       BuiltInParameter.BASEPOINT_ELEVATION_PARAM, BuiltInParameter.BASEPOINT_ANGLETON_PARAM })
    Parameters.Add(new Parameter { Id = new((long)id), StorageType = StorageType.Double, Value = "0" });
  }
  public XYZ Position { get; set; } = new(0, 0, 0);
  public static BasePoint? GetProjectBasePoint(Document doc) => doc.ProjectBasePoint;
  public static BasePoint? GetSurveyPoint(Document doc) => doc.SurveyPoint;
 }
 public sealed class ProjectPosition : IDisposable
 {
  public double NorthSouth { get; set; } public double EastWest { get; set; }
  public double Elevation { get; set; } public double Angle { get; set; }
  public void Dispose() { }
 }
 public sealed class ProjectLocation
 {
  public string Name { get; set; } = "내부";
  public ProjectPosition Position { get; set; } = new();
  public ProjectPosition GetProjectPosition(XYZ point) => Position;
 }
 public sealed class RevitLinkType : ElementType { }
 public sealed class RevitLinkInstance : Element { }
 public sealed class CADLinkType : ElementType { }
 public sealed class ImportInstance : Element { }
 public sealed class PointCloudType : ElementType { }
 public sealed class PointCloudInstance : Element { }
 public sealed class Material : Element { public ElementId AppearanceAssetId { get; set; } = ElementId.InvalidElementId; }
 public sealed class AppearanceAssetElement : Element { }
 public class SpatialElement : Element { }
 public class DatumPlane : Element { }
 public class Sketch : Element { }
 public class SketchPlane : Element { }
 public class FilterElement : Element { }
 public class ParameterElement : Element { }
 public class View : Element
 {
  public View() { Category = new() { CategoryType = CategoryType.Internal, Name = "뷰" }; }
  public bool IsTemplate { get; set; } public ViewType ViewType { get; set; } = ViewType.FloorPlan;
  public ElementId ViewTemplateId { get; set; } = ElementId.InvalidElementId;
  public List<ElementId> TemplateParameters { get; } = []; public List<ElementId> NonControlled { get; } = [];
  public bool FailTemplateRead { get; set; }
  public ICollection<ElementId> GetTemplateParameterIds() => FailTemplateRead ? throw new InvalidOperationException("대역 읽기 실패") : TemplateParameters;
  public ICollection<ElementId> GetNonControlledTemplateParameterIds() => NonControlled;
 }
 public sealed class ViewSheet : View { public string SheetNumber { get; set; } = "A-001"; public ViewSheet() { ViewType = ViewType.DrawingSheet; } }
 public sealed class Document
 {
  public List<Element> Elements { get; } = []; public ProjectInfo? ProjectInformation { get; set; } public bool IsWorkshared { get; set; }
  public BasePoint? ProjectBasePoint { get; set; } = new(); public BasePoint? SurveyPoint { get; set; } = new(); public ProjectLocation? ActiveProjectLocation { get; set; } = new();
  public bool OtherOwner { get; set; } public List<Workset> Worksets { get; } = [];
  public Element? GetElement(string id) => Elements.FirstOrDefault(e => e.UniqueId == id);
  public Element? GetElement(ElementId id) => Elements.FirstOrDefault(e => e.Id == id);
  public List<FailureMessage> Warnings { get; } = [];
  public IList<FailureMessage> GetWarnings() => Warnings;
  public Units GetUnits() => new(); public WorksetTable GetWorksetTable() => new(Worksets);
 }
 public sealed class FilteredElementCollector(Document doc) : IEnumerable<Element>, IDisposable
 {
  private IEnumerable<Element> _items = doc.Elements;
  public FilteredElementCollector WhereElementIsElementType() { _items = _items.Where(e => e is ElementType); return this; }
  public FilteredElementCollector WhereElementIsNotElementType() { _items = _items.Where(e => e is not ElementType); return this; }
  public FilteredElementCollector OfClass(Type type) { _items = _items.Where(e => type.IsInstanceOfType(e)); return this; }
 public FilteredElementCollector OfCategory(BuiltInCategory category) { _items = _items.Where(e => e.Category?.Id.Value == (int)category); return this; }
  public IEnumerator<Element> GetEnumerator() => _items.GetEnumerator(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
  public void Dispose() { }
 }
 public sealed class Units { public FormatOptions GetFormatOptions(ForgeTypeId id) => new(); }
 public sealed class FormatOptions { public ForgeTypeId GetUnitTypeId() => new("unit"); }
 public static class UnitUtils { public static bool IsMeasurableSpec(ForgeTypeId id) => false; public static double ConvertFromInternalUnits(double value, ForgeTypeId unit) => value * (unit == UnitTypeId.Meters ? 0.3048 : 304.8); }
 public sealed record WorksetId(int IntegerValue);
 public sealed class Workset { public string Name { get; set; } = "작업세트"; public Guid UniqueId { get; } = Guid.NewGuid(); public WorksetId Id { get; set; } = new(1); }
 public sealed class WorksetTable(List<Workset> items) { public Workset? GetWorkset(WorksetId id) => items.FirstOrDefault(w => w.Id == id) ?? new(); }
 public sealed class FilteredWorksetCollector(Document doc) : List<Workset>(doc.Worksets) { public FilteredWorksetCollector OfKind(WorksetKind kind) => this; }
}
namespace Autodesk.Revit.DB.Architecture
{
 public sealed class Room : Autodesk.Revit.DB.SpatialElement { public string Number { get; set; } = ""; }
}
namespace SunnyParameterManager.Bridge
{
 internal static class OuterMaterialReader { public static int Calls; public static MaterialEvidence Read(Autodesk.Revit.DB.Document doc, Autodesk.Revit.DB.ElementType type) { Calls++; return new() { Name = "KAC-철근콘크리트", Fingerprint = "test", Basis = "대역" }; } }
}
