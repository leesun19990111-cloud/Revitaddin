using Autodesk.Revit.DB;
using SunnyParameterManager.Core;
using SunnyParameterManager.Bridge;

int count = 0;
void Check(bool ok, string text) { if (!ok) throw new Exception("FAIL " + text); Console.WriteLine("PASS " + text); count++; }
var doc = new Document(); var model = new ModelSnapshot { Path = "테스트.rvt" }; var reader = new ParameterReader(doc, model);
doc.ActiveProjectLocation!.Name = "현장 공유대지";
doc.ActiveProjectLocation.Position = new() { NorthSouth = -10, EastWest = 20, Elevation = 5, Angle = 14 * Math.PI / 180 };
doc.ProjectBasePoint!.get_Parameter(BuiltInParameter.BASEPOINT_NORTHSOUTH_PARAM)!.Value = "-10";
doc.ProjectBasePoint.get_Parameter(BuiltInParameter.BASEPOINT_EASTWEST_PARAM)!.Value = "20";
doc.ProjectBasePoint.get_Parameter(BuiltInParameter.BASEPOINT_ELEVATION_PARAM)!.Value = "5";
doc.ProjectBasePoint.get_Parameter(BuiltInParameter.BASEPOINT_ANGLETON_PARAM)!.Value = (346 * Math.PI / 180).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
doc.SurveyPoint!.get_Parameter(BuiltInParameter.BASEPOINT_NORTHSOUTH_PARAM)!.Value = "100";
doc.SurveyPoint.get_Parameter(BuiltInParameter.BASEPOINT_EASTWEST_PARAM)!.Value = "-200";
doc.SurveyPoint.get_Parameter(BuiltInParameter.BASEPOINT_ELEVATION_PARAM)!.Value = "3";
var pointRule = RulePlanner.Parse("{\"Version\":8,\"Name\":\"기준점 점검\",\"Rules\":[],\"ProjectBasePointAudit\":true}");
Check(reader.ReadAll(QueryPlan.FromRules(pointRule)).Count == 0 &&
    model.ProjectBasePointAudit is { FormatVersion: 3, SiteName: "현장 공유대지", Status: "확인", NorthSouthMillimeters: -3048, EastWestMillimeters: 6096, ElevationMillimeters: 1524, TrueNorthDegrees: 346,
        SurveyStatus: "확인", SurveyNorthSouthMillimeters: 30480, SurveyEastWestMillimeters: -60960, SurveyElevationMillimeters: 914 }, "프로젝트·측량 기준점 표시 좌표·mm·346도 조회");
doc.ProjectBasePoint.get_Parameter(BuiltInParameter.BASEPOINT_ANGLETON_PARAM)!.Value = (-14 * Math.PI / 180).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
Check(reader.ReadAll(QueryPlan.FromRules(pointRule)).Count == 0 &&
    model.ProjectBasePointAudit?.TrueNorthDegrees == 346, "음수 내부 각도도 화면 기준 0~360도로 표시");
doc.ProjectBasePoint.get_Parameter(BuiltInParameter.BASEPOINT_NORTHSOUTH_PARAM)!.Value =
    (100806150.91579382 / 304.8).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
doc.ProjectBasePoint.get_Parameter(BuiltInParameter.BASEPOINT_ANGLETON_PARAM)!.Value =
    (149.377615028738 * Math.PI / 180).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
Check(reader.ReadAll(QueryPlan.FromRules(pointRule)).Count == 0 &&
    model.ProjectBasePointAudit is { NorthSouthMillimeters: 100806151, TrueNorthDegrees: 149.38 },
    "실제 모델의 소수 mm·각도는 정수 mm·소수 둘째 자리로 통일");
doc.ProjectBasePoint = null;
Check(reader.ReadAll(QueryPlan.FromRules(pointRule)).Count == 0 &&
    model.ProjectBasePointAudit?.Status.Contains("찾을 수 없음") == true, "기준점 부재 모델도 상태 기록");
doc.ProjectBasePoint = new();
doc.SurveyPoint = null;
Check(reader.ReadAll(QueryPlan.FromRules(pointRule)).Count == 0 &&
    model.ProjectBasePointAudit is { Status: "확인", SurveyStatus: "측량 기준점 또는 활성 공유대지를 찾을 수 없음", SurveyNorthSouthMillimeters: null },
    "측량 기준점 부재 시 프로젝트 기준점 결과 보존");
doc.SurveyPoint = new();
var type = new ElementType { Name = "공통 뷰 유형", Category = new() { CategoryType = CategoryType.Internal } }; doc.Elements.Add(type);
foreach (var kind in new[] { ViewType.FloorPlan, ViewType.CeilingPlan, ViewType.Elevation, ViewType.Section, ViewType.Detail, ViewType.DraftingView, ViewType.Legend, ViewType.Schedule, ViewType.ThreeD })
{
 var view = new View { Name = kind + " 실제 이름", ViewType = kind, TypeId = type.Id }; doc.Elements.Add(view);
 var row = reader.ReadAll().Single(r => r.OwnerId == view.UniqueId);
 Check(row.Scope == "뷰" && row.TargetName == view.Name && row.TypeName == type.Name && row.Editable, "실제 리더의 뷰 조회·실제 이름: " + kind);
}
var sheet = new ViewSheet { Name = "평면도 시트", SheetNumber = "A-101" }; doc.Elements.Add(sheet);
var sr = reader.ReadAll().Single(r => r.OwnerId == sheet.UniqueId);
Check(sr.Scope == "시트" && sr.TargetName == "A-101 · 평면도 시트", "시트 번호와 이름 표시");
sheet.Name = "수정한 시트";
Check(reader.Read(sheet, sheet.Parameters[0]).TypeKey == sr.TypeKey, "시트 이름 편집은 유형 변경으로 오인하지 않기");
var excluded = new[] { new View { IsTemplate = true }, new View { ViewType = ViewType.Internal }, new View { ViewType = ViewType.ProjectBrowser }, new View { ViewType = ViewType.SystemBrowser }, new View { ViewType = ViewType.Undefined } };
doc.Elements.AddRange(excluded); doc.Elements.Add(new RevitLinkInstance()); doc.Elements.Add(new RevitLinkType());
Check(reader.ReadAll().All(r => excluded.All(v => v.UniqueId != r.OwnerId)), "템플릿 자체·시스템 뷰 제외");
var normal = new Element { Name = "모델 요소" }; doc.Elements.Add(normal); doc.ProjectInformation = new ProjectInfo();
Check(reader.ReadAll().Any(r => r.OwnerId == normal.UniqueId && r.Scope == "인스턴스") && reader.ReadAll().Any(r => r.Scope == "프로젝트 정보"), "기존 모델·프로젝트 정보 유지");
Check(reader.ReadAll().All(r => doc.Elements.Where(e => e is RevitLinkInstance or RevitLinkType).All(e => e.UniqueId != r.OwnerId)), "링크 자체 수집 제외 유지");
var plan = doc.Elements.OfType<View>().First(); var p = plan.Parameters[0];
p.IsReadOnly = true; Check(!reader.Read(plan, p).Editable, "실제 읽기전용 보호"); p.IsReadOnly = false;
var template = excluded[0]; plan.ViewTemplateId = template.Id; template.TemplateParameters.Add(p.Id);
Check(reader.Read(plan, p).BlockReason.Contains("템플릿"), "템플릿 제어 매개변수 차단");
template.NonControlled.Add(p.Id); Check(reader.Read(plan, p).Editable, "템플릿 비제어 매개변수 편집 가능");
template.NonControlled.Clear(); template.TemplateParameters.Clear(); Check(reader.Read(plan, p).Editable, "템플릿 제어 목록 외 사용자 매개변수 편집 가능");
template.FailTemplateRead = true;
Check(reader.ReadAll().Single(r => r.OwnerId == plan.UniqueId).BlockReason.Contains("제어 여부"), "템플릿 조회 실패도 행을 숨기지 않고 읽기 전용 표시");
template.FailTemplateRead = false;
plan.ViewTemplateId = new(999999); Check(!reader.Read(plan, p).Editable, "확인 불가 템플릿은 안전하게 차단"); plan.ViewTemplateId = ElementId.InvalidElementId;
p.HasValue = false; p.Value = ""; Check(reader.Read(plan, p).ValueLabel == "(없음)" && reader.Read(plan, p).Editable, "빈 뷰 매개변수 표시와 입력 가능");
p.IsShared = true; Check(reader.Read(plan, p).ParameterKey == "guid:" + p.GUID.ToString("D"), "뷰 공유 매개변수 GUID 유지");
Check(ParameterReader.Resolve(plan, reader.Read(plan, p).ParameterKey) == p, "적용 시 같은 뷰의 실제 매개변수 연결");
// 선택하지 않은 값은 AsString/참조 목록/외측 재료조차 읽지 않아야 한다.
var slimDoc = new Document { ProjectInformation = new ProjectInfo() };
var slimType = new ElementType { Name = "KAC-S-CL1210_기둥" }; slimType.Parameters.Clear();
slimType.Parameters.Add(new() { Id = new(1), Definition = new() { Name = "업체명" } });
slimType.Parameters.Add(new() { Id = new(2), Definition = new() { Name = "불필요한 값" }, FailRead = true });
slimDoc.Elements.Add(slimType);
var slimModel = new ModelSnapshot { Path = "A", Title = "A" }; var slimReader = new ParameterReader(slimDoc, slimModel);
var select = new QueryPlan { Scopes = ["유형"], Names = ["업체명"] };
OuterMaterialReader.Calls = 0;
var slim = slimReader.ReadAll(select);
Check(slim.Count == 1 && slim[0].Name == "업체명", "미선택 값 읽기 오류에 접근하지 않고 한 항목만 조회");
Check(OuterMaterialReader.Calls == 0 && slim[0].OuterMaterial == null && slimModel.Catalogs.Count == 0, "일반 룰셋 불필요한 재료·참조 목록 조회 생략");
Check(slimModel.Query == select && slimModel.Owners.Count == 1 && !slimModel.Owners[0].Editable, "조회 범위·비편집 소유자 메타데이터 유지");
slimType.Parameters[0].FailRead = true;
bool failed = false; try { slimReader.ReadAll(select); } catch (InvalidOperationException) { failed = true; }
Check(failed, "선택 필드 조회 실패를 필드 부재로 넘기지 않기"); slimType.Parameters[0].FailRead = false;
slimType.Parameters[0].FailMemory = true;
failed = false; try { slimReader.ReadAll(select); } catch (OutOfMemoryException) { failed = true; }
Check(failed, "선택 조회 OOM도 정상 결과로 넘기지 않기"); slimType.Parameters[0].FailMemory = false;
slimType.Parameters[0].Definition.Name = "없음";
Check(slimReader.ReadAll(select).Count == 0 && slimModel.Owners.Single().OwnerId == slimType.UniqueId, "필드가 없는 유형도 식별 정보 보존");
select.Keys.Add("builtin:-1019015"); slimType.Parameters[0].Id = new(-1019015);
Check(slimReader.ReadAll(select).Single().ParameterKey == KacRulePlanner.IfcTypeKey, "언어와 다른 표시명이어도 실제 IFC 식별자로 조회");
select.IncludeOuterMaterial = true;
slim = slimReader.ReadAll(select);
Check(OuterMaterialReader.Calls == 1 && slimModel.Owners.Single().OuterMaterial?.Fingerprint == "test" && slim[0].OuterMaterial?.Name == "KAC-철근콘크리트", "KAC 외측 재료 근거 유형 캐시와 식별 행 보존");
slimDoc.ProjectInformation.Parameters[0].Definition.Name = "공항코드";
var piOnly = new QueryPlan { Scopes = ["프로젝트 정보"], Names = ["공항코드", "건축물번호"] };
Check(slimReader.ReadAll(piOnly).Single().Scope == "프로젝트 정보" && slimModel.Owners.Count == 1 && OuterMaterialReader.Calls == 1, "프로젝트 정보 전용은 모델 유형과 재료를 조회하지 않음");
var room = new Element { Name = "Revit 룸 이름 101", Category = new() { Id = new((int)BuiltInCategory.OST_Rooms), Name = "룸" } };
room.Parameters.Clear();
room.Parameters.Add(new() { Id = new((int)BuiltInParameter.ROOM_NAME), Definition = new() { Name = "이름", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "Revit 룸 이름" });
room.Parameters.Add(new() { Definition = new() { Name = "실명", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "기계실" });
room.Parameters.Add(new() { Definition = new() { Name = "용도", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "R" });
room.Parameters.Add(new() { Definition = new() { Name = "번호", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "101" });
room.Parameters.Add(new() { Definition = new() { Name = "기존 실번호", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "100" });
room.Parameters.Add(new() { Definition = new() { Name = "지상지하", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "지상" });
room.Parameters.Add(new() { Definition = new() { Name = "층", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "01" });
room.Parameters.Add(new() { Definition = new() { Name = "설명", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "기계실 설명" });
room.Parameters.Add(new() { Definition = new() { Name = "실내재료마감-천장", Spec = new("autodesk.spec:spec.string-2.0.0") }, Value = "천장 마감" });
room.Parameters.Add(new() { Definition = new() { Name = "불필요한 값" }, FailRead = true });
slimDoc.Elements.Add(room);
var roomQuery = new QueryPlan { Scopes = ["인스턴스"], Names = ["실명", "용도"], IncludeRoomUse = true };
var roomRows = slimReader.ReadAll(roomQuery);
Check(roomRows.Count == 2 && roomRows.All(r => r.OwnerId == room.UniqueId && r.ElementName == "Revit 룸 이름") &&
    slimModel.Owners.Single().OwnerId == room.UniqueId && slimModel.Owners.Single().ElementName == "Revit 룸 이름" &&
    slimModel.RoomIdentityVersion == 1,
    "Room 용도 판정은 실명·용도만 조회하고 Revit 이름 식별값 보존");
var reviewQuery = QueryPlan.FromRules(new RuleSet { Version = 12, Name = "룸 검토", RoomReview = true });
var reviewRows = slimReader.ReadAll(reviewQuery);
room.Location = null;
slimReader.ReadAll(reviewQuery);
Check(slimModel.RoomIdentityVersion == 3 && slimModel.Owners.Single().RoomUnplaced,
    "룸 검토 조회에 실제 미배치 상태와 최신 표식 저장");
room.Location = new();
slimReader.ReadAll(reviewQuery);
Check(!slimModel.Owners.Single().RoomUnplaced, "위치가 있는 룸은 미배치로 분류하지 않음");
Check(reviewRows.Count == 8 && reviewRows.Any(r => r.Name == "설명" && r.Raw == "기계실 설명") &&
    reviewRows.Any(r => r.Name == "실내재료마감-천장" && r.Raw == "천장 마감") &&
    reviewRows.All(r => r.OwnerId == room.UniqueId) && slimModel.Owners.Single().ElementName == "Revit 룸 이름",
    "읽기 전용 룸 검토는 20열의 실제 매개변수만 조회");
var inst = new Element { TypeId = slimType.Id }; inst.Parameters[0].Definition.Name = "업체명"; slimDoc.Elements.Add(inst);
var mixedQuery = new QueryPlan { Scopes = ["인스턴스", "프로젝트 정보"], Names = ["실명", "용도", "업체명", "공항코드"],
    IncludeRoomUse = true, IncludeOtherElements = true };
var mixedRows = slimReader.ReadAll(mixedQuery);
Check(mixedRows.Any(r => r.OwnerId == room.UniqueId && r.Name == "용도") &&
    mixedRows.Any(r => r.OwnerId == inst.UniqueId && r.Name == "업체명") &&
    mixedRows.Any(r => r.Scope == "프로젝트 정보" && r.Name == "공항코드"),
    "묶음 조회에서 룸·일반 요소·프로젝트 정보를 함께 읽음");
select.Scopes.Add("인스턴스");
Check(slimReader.ReadAll(select).Single(r => r.Scope == "인스턴스").TypeOwnerId == slimType.UniqueId, "선택 조회 실제 인스턴스→유형 연결 보존");
var viewOnly = new View(); viewOnly.Parameters[0].Definition.Name = "업체명"; slimDoc.Elements.Add(viewOnly);
Check(slimReader.ReadAll(select).All(r => r.Scope != "뷰"), "룰셋 범위 밖 뷰 제외·전체 조회는 기존 유지");
slimType.Parameters[1].FailRead = false;
Check(slimReader.ReadAll().Any(r => r.Scope == "뷰") && slimModel.Query == null && slimModel.Owners.Count == 0, "전체 조회 복귀 시 원래 뷰·전체 필드 복원");
var large = new Document();
for (int i = 0; i < 100; i++)
{
    var t = new ElementType { Name = "일반 유형" + i }; t.Parameters.Clear();
    for (int j = 0; j < 100; j++) t.Parameters.Add(new() { Id = new(j + 1), Definition = new() { Name = j == 0 ? "업체명" : "추가" + j } });
    large.Elements.Add(t);
}
var fullModel = new ModelSnapshot(); fullModel.Rows = new ParameterReader(large, fullModel).ReadAll();
var smallModel = new ModelSnapshot(); smallModel.Rows = new ParameterReader(large, smallModel).ReadAll(new() { Scopes = ["유형"], Names = ["업체명"] });
Check(fullModel.Rows.Count == 10000 && smallModel.Rows.Count == 100 && smallModel.Owners.Count == 100, "대량 대역에서 값 생성 10000→100·소유자 100 보존");
var fullBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(fullModel).Length;
var smallBytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(smallModel).Length;
Check(smallBytes < fullBytes / 20, $"대량 대역 전송량 감소 {fullBytes:N0}→{smallBytes:N0}바이트 (실제 RVT 속도 측정 아님)");
var generic = new RuleSet { Version = 1, Name = "동일 결과", Rules = [new() { Name = "업체", Match = new() { Scope = "유형", Type = "일반 유형", TypeMatch = "시작" }, Set = [new() { Name = "업체명", Storage = "String", DataType = "text", Value = "ND" }] }] };
var fullPlan = RulePlanner.Plan(generic, fullModel.Rows, [], false);
var slimPlan = RulePlanner.Plan(generic, smallModel.Owners.Concat(smallModel.Rows), [], false);
Check(fullPlan.Edits.Select(e => (e.Original.Key, e.Value)).SequenceEqual(slimPlan.Edits.Select(e => (e.Original.Key, e.Value))), "실제 리더 전체·선택 조회의 일반 룰셋 변경 목록 동일");
var kacRules = new RuleSet { Version = 2, Name = "KAC 검사", Kac = new() { ManufacturerInfo = "KAC-v1.0", Company = "ND", MaterialPolicy = "외측-상단-천장하단-단일재료", UnresolvedPolicy = "기존값유지-확인필요", InstanceFields = ["재료명", "업체명", "다음으로 IFC로 내보내기"], Classification = [new() { Code = "CL1210", Kbims = "E1", Procurement = "AEA110" }], Ifc = [new() { Prefix = "CL", Value = "IfcColumn", Source = "표" }] } };
slimType.Parameters.Clear();
foreach (var name in QueryPlan.FromRules(kacRules).Names)
    slimType.Parameters.Add(new() { Id = new(slimType.Parameters.Count + 10), Definition = new() { Name = name, Spec = new("autodesk.spec:spec.string-2.0.0") } });
inst.Parameters.Clear();
foreach (var name in kacRules.Kac.InstanceFields)
    inst.Parameters.Add(new() { Id = new(inst.Parameters.Count + 100), Definition = new() { Name = name, Spec = new("autodesk.spec:spec.string-2.0.0") } });
var fullKac = new ModelSnapshot { Path = "A", Title = "A" }; fullKac.Rows = new ParameterReader(slimDoc, fullKac).ReadAll();
var slimKac = new ModelSnapshot { Path = "A", Title = "A" }; slimKac.Rows = new ParameterReader(slimDoc, slimKac).ReadAll(QueryPlan.FromRules(kacRules));
fullPlan = RulePlanner.Plan(kacRules, fullKac.Rows, [], false);
slimPlan = RulePlanner.Plan(kacRules, slimKac.Owners.Concat(slimKac.Rows), [], false);
Check(fullPlan.Edits.Count == 9 && fullPlan.Edits.Select(e => (e.Original.Key, e.Value, e.MaterialSource?.Fingerprint)).SequenceEqual(slimPlan.Edits.Select(e => (e.Original.Key, e.Value, e.MaterialSource?.Fingerprint))), "KAC 전체·선택 조회 유형·인스턴스·재료 근거까지 동일");
slimType.Parameters.Clear();
slimKac = new() { Path = "A", Title = "A" }; slimKac.Rows = new ParameterReader(slimDoc, slimKac).ReadAll(QueryPlan.FromRules(kacRules));
slimPlan = RulePlanner.Plan(kacRules, slimKac.Owners.Concat(slimKac.Rows), [], false);
Check(slimPlan.Edits.Any(e => e.Original.Scope == "인스턴스" && e.Field == "재료명" && e.Value == "철근콘크리트"), "유형에 대상 매개변수 없어도 인스턴스 재료명 실제 유형으로 판단");
var auditDoc = new Document();
var standardMaterial = new Material { Name = "KAC-외장" }; var otherMaterial = new Material { Name = "임시 도장" };
auditDoc.Elements.AddRange([standardMaterial, otherMaterial]);
var auditType = new HostObjAttributes { Name = "KAC-A-WA1000" }; auditType.Parameters.Clear();
auditType.Structure!.LayerMaterials.Add(standardMaterial.Id);
auditType.Structure.LayerMaterials.Add(otherMaterial.Id);
auditDoc.Elements.Add(auditType);
var auditInstance = new Element { TypeId = auditType.Id }; auditInstance.Parameters.Clear();
auditInstance.Parameters.Add(new Parameter { Definition = new Definition { Name = "마감 재료", Spec = SpecTypeId.Reference.Material }, StorageType = StorageType.ElementId, MaterialId = otherMaterial.Id });
auditInstance.PaintMaterialIds.Add(otherMaterial.Id);
auditDoc.Elements.Add(auditInstance);
var anotherAuditInstance = new Element { TypeId = auditType.Id }; anotherAuditInstance.Parameters.Clear();
auditDoc.Elements.Add(anotherAuditInstance);
var unusedAuditType = new HostObjAttributes { Name = "KAC-A-WA9999" }; unusedAuditType.Parameters.Clear();
unusedAuditType.Structure!.LayerMaterials.Add(otherMaterial.Id);
auditDoc.Elements.Add(unusedAuditType);
var auditSnapshot = new ModelSnapshot { Path = "검사.rvt", Title = "검사" };
var auditRows = new ParameterReader(auditDoc, auditSnapshot).ReadAll(QueryPlan.FromRules(new RuleSet { Version = 6, Name = "재료", MaterialAudit = true }));
Check(auditRows.Count == 0 && auditSnapshot.MaterialAuditItems != null, "재료 점검은 일반 편집 행을 생성하지 않음");
Check(auditSnapshot.MaterialAuditItems!.Any(x => x.Issue == "인스턴스 재료 매개변수" && x.Slot == "마감 재료"), "인스턴스 재료 슬롯 식별");
Check(auditSnapshot.MaterialAuditItems!.Any(x => x.Issue == "인스턴스 재료 매개변수" && x.Slot == "마감 재료" && x.Material == "임시 도장"), "인스턴스 슬롯의 현재 재료명 표시");
Check(auditSnapshot.MaterialAuditItems!.Any(x => x.Issue == "KAC- 이외 재료" && x.Scope == "복합구조 층" && x.Material == "임시 도장"), "복합구조 비표준 재료 보고");
Check(auditSnapshot.MaterialAuditItems!.Any(x => x.Issue == "KAC- 이외 재료" && x.Scope == "복합구조 층" && x.ElementCount == 2 && x.ExampleElementId == auditInstance.Id.Value.ToString()), "유형 문제는 실제 배치 수와 배치 요소 ID 기록");
Check(auditSnapshot.MaterialAuditItems!.Any(x => x.Issue == "KAC- 이외 재료" && x.Scope == "페인트"), "페인트 비표준 재료 보고");
Check(auditSnapshot.MaterialAuditItems!.All(x => x.TypeName != unusedAuditType.Name), "배치되지 않은 유형 제외");
Check(auditSnapshot.MaterialAuditItems!.All(x => x.Material != "KAC-외장"), "정상 KAC 재료는 보고 제외");
CleanupTests.Run(Check);
OpeningHostReaderTests.Run(Check);
TypeCodeReaderTests.Run(Check);
GroupTests.Run(Check);
var typeReviewDoc = new Document { ProjectInformation = new ProjectInfo(), IsWorkshared = true };
typeReviewDoc.ProjectInformation.Parameters.Add(new Parameter { Definition = new() { Name = "공항코드" }, Value = "PUS" });
typeReviewDoc.Worksets.Add(new Workset { Name = "01_건축" });
var typeReviewType = new ElementType { Name = "KAC-A-WA1100" };
typeReviewType.Parameters.Add(new Parameter { Id = new((long)BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS), Definition = new() { Name = "Export Type to IFC As" }, Value = "IfcWall" });
var typeReviewInstance = new Element { TypeId = typeReviewType.Id };
typeReviewInstance.Parameters.Add(new Parameter { Definition = new() { Name = "IsExternal" }, Value = "0", StorageType = StorageType.Integer });
var nonKacPlaced = new ElementType { Name = "기본 벽" };
var annotationType = new ElementType { Name = "문자", Category = new() { CategoryType = CategoryType.Annotation } };
var linkType = new RevitLinkType { Name = "링크" };
typeReviewDoc.Elements.AddRange([typeReviewType, typeReviewInstance, nonKacPlaced,
    new Element { TypeId = nonKacPlaced.Id }, new Element { TypeId = nonKacPlaced.Id },
    new ElementType { Name = "미배치" }, annotationType, new Element { TypeId = annotationType.Id },
    linkType, new RevitLinkInstance { TypeId = linkType.Id }]);
var typeReview = TypePropertyReviewReader.Read(typeReviewDoc, new TypePropertyReviewQuery
{
    TypePrefixes = ["KAC-A-", "KAC-S-"], ProjectParameters = ["공항코드"], ElementParameters = ["IsExternal"],
    ReadIfc = true, ReadWorkset = true
});
Check(typeReview.FormatVersion == TypePropertyReviewSnapshot.CurrentFormatVersion && typeReview.ProjectValues["공항코드"].Text == "PUS" &&
    typeReview.Types.Count == 2, "배치 모델 유형만 새 조회 결과에 기록");
var additionalType = typeReview.Types.Single(t => t.Name == "기본 벽");
Check(additionalType.InstanceCount == 2 && additionalType.TypeValues.Count == 0 &&
    additionalType.InstanceValues.Keys.SequenceEqual(new[] { "작업세트" }), "규격 외 이름의 배치 수와 작업세트도 조회");
var audited = typeReview.Types.Single(t => t.Name == typeReviewType.Name);
Check(audited.TypeValues["다음으로 IFC로 내보내기"].Text == "IfcWall" && audited.InstanceValues["작업세트"].Single().Text == "01_건축" &&
    audited.InstanceValues["IsExternal"].Single().Text == "0", "IFC 식별자·배치 작업세트·IsExternal 0 현장 데이터 형식 조회");
typeReviewInstance.Parameters.Add(new Parameter { Definition = new() { Name = "작업세트" }, Value = "별도 문자열" });
var sameNames = TypePropertyReviewReader.Read(typeReviewDoc, new TypePropertyReviewQuery
{
    ElementParameters = ["작업세트"], ReadWorkset = true
}).Types.Single(t => t.Name == typeReviewType.Name);
Check(sameNames.InstanceValues["작업세트"].Single().Text == "01_건축" &&
    sameNames.InstanceValues[TypePropertyReviewQuery.NamedElementKey("작업세트")].Single().Text == "별도 문자열",
    "동명의 일반 매개변수와 실제 작업세트를 분리해서 조회");
var expandedReview = TypePropertyReviewReader.Read(typeReviewDoc, new TypePropertyReviewQuery
{
    IncludeUnplaced = true, ElementParameters = ["IsExternal"], ProjectParameters = ["공항코드"]
});
Check(expandedReview.Types.Any(t => t.Name == "미배치" && t.InstanceCount == 0) &&
    expandedReview.Types.Single(t => t.Name == "기본 벽").TypeValues.ContainsKey("IsExternal") &&
    !expandedReview.Types.Any(t => t.InstanceValues.ContainsKey("작업세트")), "설정으로 유형 접두어 전체·미배치·조회 필드 변경");
var exclusionDoc = new Document();
void AddReviewType(ElementType reviewType, Element placement)
{
    placement.TypeId = reviewType.Id;
    exclusionDoc.Elements.AddRange([reviewType, placement]);
}
AddReviewType(new CADLinkType { Name = "site.dwg" }, new Element());
AddReviewType(new ElementType { Name = "markup.dwf", FamilyName = "가져오기 기호", Category = new() { Name = "markup.dwf" } }, new Element());
AddReviewType(new ElementType { Name = "imported.dxf" }, new ImportInstance());
AddReviewType(new PointCloudType { Name = "scan.rcp" }, new Element());
AddReviewType(new ElementType { Name = "scan.rcs" }, new PointCloudInstance());
foreach (var category in new[] { BuiltInCategory.OST_StairsRailingBaluster, BuiltInCategory.OST_DetailComponents })
    AddReviewType(new ElementType { Name = category.ToString(), Category = new() { Id = new((long)category) } }, new Element());
AddReviewType(new ElementType { Name = "난간" }, new Element());
AddReviewType(new ElementType { Name = "일반 모델" }, new Element());
var exclusionQuery = new TypePropertyReviewQuery();
Check(TypePropertyReviewReader.Read(exclusionDoc, exclusionQuery).Types.Count == 9, "제외 옵션이 없는 기존 유형 검토 범위 유지");
exclusionQuery.ExcludedKinds = [TypePropertyReviewQuery.Imports, TypePropertyReviewQuery.Balusters,
    TypePropertyReviewQuery.PointClouds, TypePropertyReviewQuery.DetailItems];
Check(TypePropertyReviewReader.Read(exclusionDoc, exclusionQuery).Types.Select(item => item.Name).SequenceEqual(new[] { "난간", "일반 모델" }),
    "가져오기 유형·난간동자·점 구름·상세 항목 제외, 일반 난간과 모델 유형 유지");
var reviewExclusions = new[]
{
    BuiltInCategory.OST_StairsRuns, BuiltInCategory.OST_StairsLandings, BuiltInCategory.OST_StairsSupports,
    BuiltInCategory.OST_RailingTopRail, BuiltInCategory.OST_StructuralTruss, BuiltInCategory.OST_MechanicalEquipment,
    BuiltInCategory.OST_RasterImages, BuiltInCategory.OST_SpecialityEquipment
};
foreach (var category in reviewExclusions)
    AddReviewType(new ElementType { Name = category.ToString(), Category = new() { Name = "번역된 표시명", Id = new((long)category) } }, new Element());
AddReviewType(new ElementType { Name = "계단 본체", Category = new() { Id = new((long)BuiltInCategory.OST_Stairs) } }, new Element());
AddReviewType(new ElementType { Name = "구조 골조", Category = new() { Id = new((long)BuiltInCategory.OST_StructuralFraming) } }, new Element());
Check(TypePropertyReviewReader.Read(exclusionDoc, exclusionQuery).Types.Count == 12, "추가 제외를 지정하기 전에는 기본 조회 범위 사용");
exclusionQuery.ExcludedCategories = reviewExclusions.Select(category => category.ToString()).ToList();
exclusionQuery.SplitValueRows = true;
Check(TypePropertyReviewReader.Read(exclusionDoc, exclusionQuery).Types.Select(item => item.Name)
    .SequenceEqual(new[] { "난간", "일반 모델", "계단 본체", "구조 골조" }), "8개 카테고리를 ID로 제외하되 일반 난간·계단 본체·구조 골조 유지");
typeReviewInstance.Parameters.Add(new() { Definition = new() { Name = "층" }, Value = "지상1층" });
foreach (var (external, floor) in new[] { ("0", "지상1층"), ("1", "지상2층") })
{
    var placement = new Element { TypeId = typeReviewType.Id };
    placement.Parameters.Add(new() { Definition = new() { Name = "IsExternal" }, Value = external });
    placement.Parameters.Add(new() { Definition = new() { Name = "층" }, Value = floor });
    typeReviewDoc.Elements.Add(placement);
}
var grouped = TypePropertyReviewReader.Read(typeReviewDoc, new TypePropertyReviewQuery
{
    SplitValueRows = true, ElementParameters = ["IsExternal", "층"], ReadWorkset = true
}).Types.Single(t => t.Name == typeReviewType.Name);
Check(grouped.InstanceGroups.Select(group => (group.Count, group.Values["IsExternal"].Text, group.Values["층"].Text))
    .SequenceEqual(new[] { (2, (string?)"0", (string?)"지상1층"), (1, (string?)"1", (string?)"지상2층") }) &&
    grouped.InstanceValues.Count == 0, "실제 요소별 값 조합을 보존하고 같은 조합은 배치 수로 합산");
ValueAuditPlacementTests.Run(Check);
Console.WriteLine($"TOTAL {count} PASS · 실제 ParameterReader/CleanupWriter/ValueAuditPlacements의 API 대역 검사; RVT 저장 검증 아님");
