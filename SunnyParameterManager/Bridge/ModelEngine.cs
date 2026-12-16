using Autodesk.Revit.DB;
using SunnyParameterManager.Core;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using RevitApplication = Autodesk.Revit.ApplicationServices.Application;

namespace SunnyParameterManager.Bridge;

public sealed class ModelEngine(string folder, Action<Response> progress)
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    public Response Run(RevitApplication app, Request req)
    {
        Document? doc = null;
        Document? transferSourceDoc = null;
        Mutex? gate = null;
        bool locked = false, preserve = false;
        bool editingStarted = false;
        int restoredStairNames = 0;
        int restoredRoomNumbers = 0;
        int transferredDefinitions = 0;
        var result = new Response { Id = req.Id };
        var removingLinks = req.Operation == "링크 삭제";
        var transferring = req.Operation == "프로젝트 매개변수 전송";
        var removingDefinitions = req.Operation == "적용" && req.Edits.Any(e => e.DefinitionFix?.Action == SpecRulePlanner.ActionRemove);
        var modifying = req.Operation == "적용" || removingLinks || transferring;
        void Step(string stage) { result.Stage = stage; progress(new Response { Id = result.Id, Stage = stage, RecoveryPath = result.RecoveryPath, Applied = result.Applied, CentralSynchronized = result.CentralSynchronized, OwnershipReleased = result.OwnershipReleased }); }
        try
        {
            if (req.Operation is not ("조회" or "적용" or "링크 검사" or "링크 삭제" or "프로젝트 매개변수 전송")) throw new InvalidOperationException("지원하지 않는 작업입니다.");
            if (req.Query != null)
            {
                if (req.Operation != "조회") throw new InvalidOperationException("선택 조회 조건은 조회 요청에만 사용할 수 있습니다.");
                req.Query.Validate();
            }
            if (req.Operation == "적용" && (!req.Confirmed || req.Edits.Count == 0)) throw new InvalidOperationException("변경 확인이 없거나 변경 내용이 없습니다.");
            if (transferring && (!req.Confirmed || req.TransferSource?.Definitions == null || req.TransferTargetDefinitions == null || req.Edits.Count != 0 || req.Query != null))
                throw new InvalidOperationException("기준·대상 정의 조회와 최종 확인이 없거나 다른 변경이 섞였습니다.");
            if (removingLinks)
            {
                if (!req.Confirmed || req.LinkRemoval == null || req.Edits.Count != 0) throw new InvalidOperationException("링크 삭제 확인/검사 정보가 없거나 값 변경이 섞여 있습니다.");
                req.LinkRemoval.Validate(req.DependentsConfirmed);
                if (req.LinkRemoval.Model.Path != req.Path || req.LinkRemoval.Model.Identity != req.Identity || req.LinkRemoval.Model.CanonicalPath != req.CanonicalPath)
                    throw new InvalidOperationException("링크 삭제 검사와 요청 모델이 다릅니다.");
            }
            else if (req.LinkRemoval != null || req.Operation == "링크 검사" && req.Edits.Count > 0) throw new InvalidOperationException("다른 작업이 섞인 요청입니다.");
            var source = Canonical(req.Path);
            if (!source.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("RVT 파일만 선택하세요.");
            Step("파일 기본정보·저장 상태 확인");
            var auditQuery = req.Query?.ValueAudit;
            var openingAudit = req.Query?.IncludeOpeningHostAudit == true;
            if (openingAudit && req.Edits.Count != 0)
                throw new InvalidOperationException("호스트 절단 점검에는 모델 변경을 포함할 수 없습니다.");
            if (auditQuery != null)
            {
                if (req.Edits.Count != 0) throw new InvalidOperationException("값 검토 요청에 모델 변경이 포함되어 있습니다.");
                source = ValueAuditReader.ResolveSource(source, Step);
            }
            using var info = ReadFileInfo(source, Step);
            if (!info.IsSavedInCurrentVersion) throw new InvalidOperationException($"Revit 2026 형식만 처리합니다. 선택 파일: {info.Format}. 자동 업그레이드는 하지 않습니다.");
            if (info.IsInProgress) throw new InvalidOperationException("저장 중인 파일은 처리하지 않습니다.");
            var rebuildQuery = req.Query?.IncludeCentralRebuild == true;
            var rebuildKind = rebuildQuery ? CentralRebuildSourceKind(source, info) : "";
            var central = "";
            if (info.IsWorkshared && !openingAudit)
            {
                if (rebuildQuery) central = info.CentralPath ?? "";
                else
                {
                    Step("기록된 중앙파일 경로 확인");
                    try { central = Canonical(info.CentralPath); }
                    catch (IOException ex)
                    {
                        throw new InvalidOperationException("선택한 파일에 기록된 중앙모델 경로에 접근할 수 없습니다. 이동·이름 변경 또는 서버 연결을 확인하세요. " +
                            "이 파일을 다른 중앙으로 임의 재연결하거나 복사본을 중앙으로 간주하지 않았습니다. Revit에서 정상 중앙 연결을 확인한 파일을 다시 등록하세요.\n선택 파일: " + source +
                            "\n기록된 중앙 경로: " + info.CentralPath + "\n원본 오류: " + ex.Message, ex);
                    }
                }
            }
            if (req.Operation == "적용")
                foreach (var edit in req.Edits) SpaceRulePlanner.VerifySavedBuildingPlan(edit, central.Length > 0 ? central : source);
            var isCentral = rebuildQuery ? rebuildKind == "중앙" : info.IsWorkshared && string.Equals(source, central, StringComparison.OrdinalIgnoreCase);
            if (auditQuery != null && info.IsWorkshared && !isCentral)
                throw new InvalidOperationException("최신 중앙 원본을 확인할 수 없습니다. 실제 중앙 RVT를 선택하세요.");
            if (!rebuildQuery && !openingAudit && info.IsWorkshared && !isCentral && !string.Equals(info.Username, app.Username, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"다른 사용자의 로컬 파일입니다. 원래 중앙파일을 선택하세요.\n파일 사용자: {info.Username} / 현재 Revit 사용자: {app.Username}\n중앙 경로: {central}\n보관용 복사본·스캔 전 파일을 현재 중앙으로 추정하지 않습니다. 사용자 이름을 바꾸어 우회하지 마세요.");
            if (modifying && info.IsWorkshared && !isCentral && !req.LocalChangesConfirmed)
                throw new InvalidOperationException("기존 로컬의 미동기화 작업까지 중앙에 포함된다는 확인이 필요합니다.");
            if (modifying && !string.Equals(source, req.CanonicalPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("조회 이후 실제 파일 경로가 달라졌습니다.");
            var lockKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((!rebuildQuery && central.Length > 0 ? central : source).ToUpperInvariant())));
            gate = new Mutex(false, "Local\\SunnyParameterManager-" + lockKey);
            try { locked = gate.WaitOne(0); } catch (AbandonedMutexException) { locked = true; throw new InvalidOperationException("이 모델의 이전 작업이 비정상 종료됐습니다. 중앙 상태와 복구 기록을 확인한 뒤 다시 시도하세요."); }
            if (!locked) throw new InvalidOperationException("이 모델은 다른 매개변수 관리자 작업에서 사용 중입니다.");
            if (modifying && !isCentral)
            {
                Step("변경 전 파일 백업");
                var backupDir = Path.Combine(folder, "Backups", req.Id);
                Directory.CreateDirectory(backupDir);
                result.BackupPath = Path.Combine(backupDir, Path.GetFileName(source));
                File.Copy(source, result.BackupPath, false);
            }
            var openPath = source;
            if (isCentral && !rebuildQuery && auditQuery == null)
            {
                Step("작업용 로컬 준비");
                var localDir = Path.Combine(folder, "Locals", req.Id);
                Directory.CreateDirectory(localDir);
                openPath = Path.Combine(localDir, Path.GetFileName(source));
                WorksharingUtils.CreateNewLocal(ModelPathUtils.ConvertUserVisiblePathToModelPath(source), ModelPathUtils.ConvertUserVisiblePathToModelPath(openPath));
            }
            if ((removingLinks || removingDefinitions || transferring) && isCentral)
            {
                Step(removingLinks ? "링크 삭제 전 복구용 로컬 백업" : transferring ? "정의 전송 전 복구용 로컬 백업" : "매개변수 삭제 전 복구용 로컬 백업");
                var backupDir = Path.Combine(folder, "Backups", req.Id);
                Directory.CreateDirectory(backupDir);
                result.BackupPath = Path.Combine(backupDir, Path.GetFileName(openPath));
                File.Copy(openPath, result.BackupPath, false);
            }
            result.RecoveryPath = openPath;
            Step("모델 열기");
            bool detach = (rebuildQuery || auditQuery != null || openingAudit) && info.IsWorkshared;
            using var options = new OpenOptions { DetachFromCentralOption = detach
                ? DetachFromCentralOption.DetachAndPreserveWorksets : DetachFromCentralOption.DoNotDetach };
            if (info.IsWorkshared) options.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.OpenAllWorksets));
            doc = app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(openPath), options);
            Step("모델 식별 및 중앙 연결 확인");
            if (doc.IsFamilyDocument || doc.IsLinked || auditQuery == null && !openingAudit && doc.IsReadOnly || !detach && doc.IsDetached)
                throw new InvalidOperationException("일반 프로젝트 원본만 지원합니다. 패밀리·링크·분리·읽기 전용 문서는 처리하지 않습니다.");
            if (doc.IsWorkshared != info.IsWorkshared) throw new InvalidOperationException("파일의 작업공유 상태가 달라졌습니다.");
            if (detach && !doc.IsDetached)
                throw new InvalidOperationException("작업공유 파일을 작업세트 유지 상태로 분리해 열지 못했습니다.");
            if (!detach && doc.IsWorkshared && !string.Equals(Canonical(ModelPathUtils.ConvertModelPathToUserVisiblePath(doc.GetWorksharingCentralModelPath())), central, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("원래 중앙모델과 연결이 다릅니다.");
            // WorksharingCentralGUID는 Revit Server 전용이다. 파일 기반 중앙/로컬에 호출하면 예외가 난다.
            // 작업마다 새로 만드는 로컬의 경로 대신, 생성 식별자와 위에서 검증한 실제 중앙 경로를 결합한다.
            var creationId = doc.CreationGUID;
            if (creationId == Guid.Empty) throw new InvalidOperationException("모델 생성 식별자를 확인할 수 없습니다. 조회를 중단합니다.");
            var identity = rebuildQuery ? CentralRebuildPlanner.Identity(creationId, source) :
                "파일-v2/" + creationId.ToString("D") + "/" + (doc.IsWorkshared ? "중앙:" + central.ToUpperInvariant() : "일반");
            var metadata = new ModelSnapshot { Path = req.Path, CanonicalPath = source, Title = Path.GetFileNameWithoutExtension(source),
                CentralPath = central, Kind = rebuildQuery ? rebuildKind : isCentral ? "중앙" :
                    doc.IsWorkshared ? openingAudit ? "작업공유" : "로컬" : "일반", Identity = identity };
            if (req.Operation == "링크 검사")
            {
                Step("링크·가져오기와 삭제 영향 검사 — 원본 저장 안 함");
                result.LinkRemoval = LinkRemovalEngine.Preview(doc, metadata);
                result.Success = true;
                result.Message = $"링크·가져오기 {result.LinkRemoval.Targets.Count:N0}개, 삭제 영향 {result.LinkRemoval.Affected.Count:N0}개를 검사했습니다. 원본을 저장하지 않았습니다.";
            }
            else if (req.Operation == "조회")
            {
                if (rebuildQuery)
                {
                    Step("선택한 RVT 상태와 내용 지문 읽기 — 원본 저장 안 함");
                    metadata.Query = req.Query;
                    metadata.CentralRebuild = CentralRebuildPlanner.Capture(source, rebuildKind);
                    metadata.Notices.Add("작업세트를 유지한 채 선택한 파일을 분리해 같은 경로에 새 중앙으로 저장합니다. 기존 로컬은 새 중앙에 동기화할 수 없습니다.");
                    if (rebuildKind == "작업공유 사본") metadata.Notices.Add("기록된 기존 중앙은 변경하지 않습니다. 선택한 사본만 새 중앙으로 교체합니다.");
                }
                else if (auditQuery != null)
                {
                    Step("이름·속성·주석·링크 검사");
                    metadata.Query = req.Query;
                    metadata.ValueAudit = ValueAuditReader.Read(doc, source, auditQuery, Step);
                }
                else if (openingAudit)
                {
                    Step("절단 경고·호스트 참조 읽기");
                    metadata.Query = req.Query;
                    metadata.OpeningHosts = req.Query?.OpeningSplit is { } split
                        ? OpeningSplitReader.Read(doc, metadata.Title, split)
                        : OpeningHostReader.Read(doc, metadata.Title);
                }
                else
                {
                    Step("매개변수 읽기");
                    var reader = new ParameterReader(doc, metadata);
                    metadata.Rows = reader.ReadAll(req.Query);
                    metadata.Notices = reader.Notices;
                    var ownership = OwnershipConflicts(doc, metadata.Rows);
                    if (ownership.Length > 0) metadata.Notices.Add(ownership);
                    if (metadata.Kind == "로컬") metadata.Notices.Add("기존 로컬을 적용하면 이 파일에 저장된 미동기화 변경도 중앙에 포함됩니다.");
                }
                result.Snapshot = metadata;
                result.Success = true;
                result.Message = metadata.CentralRebuild != null ? "선택한 RVT를 새 중앙으로 만들 수 있는지 검토했습니다. 원본을 저장하지 않았습니다." :
                    metadata.ValueAudit is { } values ? $"값 검토 {values.Hits.Count:N0}건 · 확인 필요 {values.Issues.Count:N0}개 범위" :
                    metadata.OpeningHosts is { HasSplitData: true } splitHosts ? $"문·창·커튼월 {splitHosts.Footprints.Count:N0}개 · 구조벽 {splitHosts.StructuralWalls.Count:N0}개" :
                    metadata.OpeningHosts is { } hosts ? $"절단 경고 {hosts.Warnings.Count:N0}개 · 호스트 참조 없는 문·창 {hosts.WithoutHost.Count:N0}개 · SA 원본 후보 {hosts.OnStructuralWall.Count:N0}개" :
                    metadata.ProjectBasePointAudit is { } point ? $"프로젝트 기준점 점검: {point.Status}. 원본을 저장하지 않았습니다." :
                    metadata.TypePropertyReview is { } review ? $"대상 유형 {review.Types.Count:N0}개를 조회했습니다." :
                    metadata.MaterialAuditItems is { } audit ? $"재료 점검 {audit.Count:N0}건을 읽었습니다. 원본을 저장하지 않았습니다." :
                    $"{metadata.Rows.Count:N0}개 매개변수 값을 읽었습니다. 원본을 저장하지 않았습니다.";
            }
            else
            {
                if (identity != req.Identity) throw new InvalidOperationException("조회했던 모델과 다른 문서입니다. 다시 조회하세요.");
                if (req.Edits.Any(e => !string.Equals(e.Original.ModelPath, req.Path, StringComparison.OrdinalIgnoreCase)) || req.Edits.Select(e => e.Original.Key).Distinct().Count() != req.Edits.Count)
                    throw new InvalidOperationException("서로 다른 모델 또는 중복 변경이 한 요청에 포함되어 있습니다.");
                Step("변경 전 재검증");
                var ownership = OwnershipConflicts(doc, req.Edits.Select(e => e.Original));
                if (ownership.Length > 0) throw new InvalidOperationException(ownership);
                var reader = new ParameterReader(doc, metadata);
                List<WriteAction> writes;
                bool deletingRooms = req.Edits.Any(e => e.DeleteUnplacedRoom);
                if (deletingRooms && (transferring || removingLinks || req.Edits.Any(e => e.DefinitionFix != null || e.KacCleanup)))
                    throw new InvalidOperationException("미배치 룸 삭제와 다른 정리 작업을 같은 모델에 섞을 수 없습니다.");
                if (transferring)
                {
                    var expectedSource = req.TransferSource!;
                    var sourcePath = Canonical(expectedSource.Path);
                    if (!sourcePath.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(sourcePath, expectedSource.CanonicalPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(sourcePath, source, StringComparison.OrdinalIgnoreCase) || expectedSource.Identity == identity)
                        throw new InvalidOperationException("기준 파일의 경로·식별자가 검토 내용과 다릅니다.");
                    using var sourceInfo = ReadFileInfo(sourcePath, Step);
                    if (!sourceInfo.IsSavedInCurrentVersion || sourceInfo.IsInProgress)
                        throw new InvalidOperationException("기준 RVT가 Revit 2026 형식이 아니거나 저장 중입니다.");
                    if (sourceInfo.IsWorkshared && !string.Equals(sourcePath, Canonical(sourceInfo.CentralPath), StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(sourceInfo.Username, app.Username, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("다른 사용자의 로컬 파일을 기준으로 전송하지 않습니다.");
                    Step("기준 파일을 읽기 전용 작업 문서로 열기");
                    using var sourceOptions = new OpenOptions { DetachFromCentralOption = DetachFromCentralOption.DoNotDetach };
                    if (sourceInfo.IsWorkshared) sourceOptions.SetOpenWorksetsConfiguration(new WorksetConfiguration(WorksetConfigurationOption.CloseAllWorksets));
                    transferSourceDoc = app.OpenDocumentFile(ModelPathUtils.ConvertUserVisiblePathToModelPath(sourcePath), sourceOptions);
                    var sourceCentral = sourceInfo.IsWorkshared ? Canonical(sourceInfo.CentralPath) : "";
                    var sourceIdentity = "파일-v2/" + transferSourceDoc.CreationGUID.ToString("D") + "/" +
                        (transferSourceDoc.IsWorkshared ? "중앙:" + sourceCentral.ToUpperInvariant() : "일반");
                    if (sourceIdentity != expectedSource.Identity || transferSourceDoc.IsFamilyDocument || transferSourceDoc.IsLinked || transferSourceDoc.IsDetached ||
                        transferSourceDoc.IsWorkshared != sourceInfo.IsWorkshared ||
                        transferSourceDoc.IsWorkshared && !string.Equals(
                            Canonical(ModelPathUtils.ConvertModelPathToUserVisiblePath(transferSourceDoc.GetWorksharingCentralModelPath())),
                            sourceCentral, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("기준 파일이 조회했던 프로젝트와 다릅니다. 다시 조회하세요.");
                    var plan = ProjectParameterTransferWriter.Prepare(transferSourceDoc, doc, expectedSource, req.TransferTargetDefinitions!);
                    transferredDefinitions = plan.Count;
                    if (transferredDefinitions == 0) throw new InvalidOperationException("추가할 프로젝트 매개변수가 없습니다. 대상 파일을 다시 검토하세요.");
                    writes = [new(plan.Set, plan.Verify)];
                }
                else if (removingLinks)
                {
                    var removal = LinkRemovalEngine.Prepare(doc, metadata, req.LinkRemoval!, req.DependentsConfirmed);
                    writes = [new(removal.Delete, removal.Verify)];
                }
                else if (req.Edits.Any(e => e.DefinitionFix != null)) writes = DefinitionFixer.Prepare(app, doc, req.Edits);
                else if (req.Edits.Any(e => e.KacCleanup)) writes = CleanupWriter.Prepare(doc, metadata, req.Edits,
                    req.CleanupRules ?? throw new InvalidOperationException("유형 정리 룰셋이 적용 요청에 없습니다. 룰셋을 다시 불러와 검토하세요.")).Select(w => new WriteAction(w.Set, w.Verify)).ToList();
                else writes = PrepareAll(app, doc, metadata, reader, req.Edits);
                var stairNames = removingLinks || transferring ? [] : StairTypeNames.Capture(doc, req.Edits);
                var finishRoomNumbers = CaptureFinishRoomNumbers(doc, req.Edits);
                var roomNumbers = req.Edits.Where(e => e.GuardhouseRoomSources != null && e.Mode == "입력" &&
                    e.Original.Scope == "인스턴스" && e.Original.CategoryKey == RoomUsePlanner.RoomCategory &&
                    e.Original.ParameterKey == GuardhouseRoomRules.NumberKey && e.Value == "001")
                    .Select(e => doc.GetElement(e.Original.OwnerId)!.Id).ToHashSet();
                var roomWarnings = roomNumbers.Count == 0 ? null : new GuardhouseRoomNumberWarnings(roomNumbers);
                using var diagnostics = new TransactionDiagnostics(app, doc);
                using (var group = new TransactionGroup(doc, "Sunny 매개변수 관리자"))
                {
                    if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("편집 묶음을 시작할 수 없습니다.");
                    try
                    {
                        using var tx = new Transaction(doc, transferring ? "프로젝트 매개변수 정의 전송" : removingLinks ? "모든 링크·가져오기 완전 제거" : deletingRooms ? "초소 룸 값 변경 및 미배치 룸 삭제" : req.Edits.Any(e => e.DefinitionFix != null) ? "속성규격 매개변수 정의 정리" : "선택한 매개변수 값 변경");
                        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("편집을 시작할 수 없습니다.");
                        editingStarted = true;
                        var failureOptions = tx.GetFailureHandlingOptions().SetForcedModalHandling(true);
                        if (roomWarnings != null) failureOptions.SetFailuresPreprocessor(roomWarnings);
                        tx.SetFailureHandlingOptions(failureOptions);
                        Step(transferring ? "기준 파일의 프로젝트 매개변수 정의 복사 중" : removingLinks ? "승인한 링크·가져오기 삭제 중" : "값 적용 중");
                        foreach (var w in writes) w.Set();
                        var committed = tx.Commit();
                        if (committed != TransactionStatus.Committed) throw new InvalidOperationException("Revit이 변경을 확정하지 못했습니다: " + committed + "\n" + diagnostics.Details);
                        Step("확정 결과 재검증");
                        if (diagnostics.HasErrors)
                            throw new InvalidOperationException("작업 중 Revit 모델 오류가 발생하여 이번 묶음을 취소합니다. 오류 창에서 결합 해제·요소 삭제 등을 선택했더라도 이 작업으로 저장하지 않습니다.\n" + diagnostics.Details + "\n원본에서 문제 요소를 검토한 뒤 다시 조회하세요.");
                        restoredStairNames = StairTypeNames.Restore(doc, stairNames);
                        if (diagnostics.HasErrors) throw new InvalidOperationException("계단 유형 이름 보존 중 Revit 오류가 발생하여 이번 묶음을 취소합니다.\n" + diagnostics.Details);
                        restoredRoomNumbers = RestoreFinishRoomNumbers(doc, finishRoomNumbers);
                        if (diagnostics.HasErrors) throw new InvalidOperationException("기존 실번호 보존 중 Revit 오류가 발생하여 이번 묶음을 취소합니다.\n" + diagnostics.Details);
                        foreach (var w in writes) w.Verify();
                        if (group.Assimilate() != TransactionStatus.Committed) throw new InvalidOperationException("편집 묶음을 확정하지 못했습니다.");
                    }
                    catch { if (group.GetStatus() == TransactionStatus.Started) group.RollBack(); throw; }
                }
                // 여기 이후의 실패는 모델이 이미 바뀌었다. 문서를 버리거나 자동 재시도하지 않는다.
                preserve = true;
                Step("로컬 저장 중");
                doc.Save();
                if (doc.IsWorkshared)
                {
                    Step("중앙 동기화 중 — 중단 시 결과 확인 필요");
                    using var sync = new SynchronizeWithCentralOptions { SaveLocalBefore = true, SaveLocalAfter = true, Comment = "Sunny Parameter Manager " + req.Id };
                    using var relinquish = new RelinquishOptions(true);
                    sync.SetRelinquishOptions(relinquish);
                    using var transact = new TransactWithCentralOptions();
                    transact.SetLockCallback(new NoWait());
                    doc.SynchronizeWithCentral(transact, sync);
                    result.CentralSynchronized = true;
                    result.Applied = transferring ? transferredDefinitions : removingLinks ? req.LinkRemoval!.Affected.Count : writes.Count;
                    OwnershipRelease.Complete(doc, Step);
                    result.OwnershipReleased = true;
                }
                if (removingLinks)
                {
                    Step("저장·동기화 후 남은 링크 확인");
                    LinkRemovalEngine.CheckComplete(doc, metadata);
                }
                result.Applied = transferring ? transferredDefinitions : removingLinks ? req.LinkRemoval!.Affected.Count : writes.Count;
                result.Success = true;
                result.Message = doc.IsWorkshared ? "중앙 동기화 및 차용 요소·모든 작업세트 소유권 반환 호출이 완료되었습니다. 반환 후 검사에서 현재 사용자 소유권 잔존이 발견되지 않았습니다. 다른 사용자의 로컬은 최신 내용 가져오기가 필요합니다." : "파일 저장이 완료되었습니다.";
                if (roomWarnings is { Acknowledged: > 0 })
                    result.Message += $"\n초소 룸 중복 번호 경고 {roomWarnings.Acknowledged:N0}건을 자동 확인했습니다.";
                if (deletingRooms)
                    result.Message += $"\n미배치 룸 {req.Edits.Count(e => e.DeleteUnplacedRoom):N0}개를 모델에서 삭제했습니다.";
                if (restoredStairNames > 0) result.Message += $"\n매개변수 확정 중 재생성된 계단진행 유형 {restoredStairNames:N0}개의 이름을 승인한 이름으로 보존하고 재검증했습니다.";
                if (restoredRoomNumbers > 0) result.Message += $"\n마감만 변경한 룸에서 자동 재계산된 실번호 {restoredRoomNumbers:N0}개를 원래 값으로 복원하고 재검증했습니다.";
                if (removingLinks) result.Message = $"링크 정의·가져오기 완전 제거 및 승인한 종속 요소 삭제: 총 {result.Applied:N0}개. 외부 원본 파일은 변경하지 않았습니다.\n" + result.Message;
                if (transferring) result.Message = $"기준 모델의 프로젝트 매개변수 정의 {result.Applied:N0}개를 카테고리 연결과 함께 추가했습니다. 값은 복사하지 않았습니다.\n" + result.Message;
                Step(doc.IsWorkshared ? "중앙 동기화·소유권 반환 완료" : "저장 완료");
                preserve = false;
            }
            if (transferSourceDoc != null)
            {
                Step("기준 파일 닫기 — 저장하지 않음");
                if (!transferSourceDoc.Close(false)) { preserve = true; throw new InvalidOperationException("기준 파일을 닫지 못했습니다."); }
                transferSourceDoc = null;
            }
            Step("문서 닫기");
            if (!doc.Close(false)) { preserve = true; throw new InvalidOperationException("작업은 끝났지만 문서를 닫지 못했습니다."); }
            doc = null;
            result.Stage = "완료";
        }
        catch (Exception ex)
        {
            if (transferSourceDoc != null)
            {
                try { if (!transferSourceDoc.Close(false)) preserve = true; }
                catch { preserve = true; }
                transferSourceDoc = null;
            }
            // 저장 전 실패도 롤백 뒤 획득한 차용권이 남을 수 있다. 동기화 실패 문서는 여기서 반환하지 않는다.
            if (editingStarted && !preserve && doc?.IsWorkshared == true)
            {
                try { OwnershipRelease.Complete(doc, _ => { }); result.OwnershipReleased = true; }
                catch (Exception releaseError) { preserve = true; result.Message += "\n미저장 작업 취소 후 소유권 반환 확인 실패: " + releaseError.Message + "\n"; }
            }
            if (req.Operation == "조회" && ex is OutOfMemoryException)
            {
                result.Success = false; result.Snapshot = null; result.ReadRestartRequired = true;
            }
            result.Message = result.Message + (result.Success ? "\n후처리 안내: " : "") + (string.IsNullOrEmpty(result.Stage) ? "" : "[" + result.Stage + "] ") + ex.Message +
                (result.CentralSynchronized && !result.OwnershipReleased ? "\n중앙 동기화 자체는 완료되었습니다. 소유권 반환/잔존 확인이 끝나지 않았습니다. 변경을 다시 적용하지 마세요." : "") +
                (preserve ? "\n변경 또는 소유권 반환 상태를 확인해야 합니다. 작업용 Revit과 로컬을 보존합니다. 자동 재실행하지 마세요." : "");
            result.RequiresAttention = preserve;
            // 저장/동기화 성공 뒤 닫기만 실패한 경우 이미 성공한 변경을 실패로 거짓 보고하지 않는다.
            if (!preserve && doc != null)
            {
                try { if (!doc.Close(false)) result.RequiresAttention = true; }
                catch { result.RequiresAttention = true; }
            }
            if (!result.Success) result.Stage = result.CentralSynchronized && !result.OwnershipReleased ? "중앙 반영 완료 · 소유권 반환 확인 필요" : preserve ? "반영 결과 확인 필요" : "실패 — 이번 변경 미저장";
            // 수정 전 차단만 다음 모델 진행 후보다. 실제 빈 문서 여부는 Worker에서 다시 검사한다.
            result.CanContinueAfterPreflightFailure = (req.Operation == "적용" || transferring) && !editingStarted && !result.Success &&
                !result.RequiresAttention && !result.CentralSynchronized && result.Applied == 0 && ex is not OutOfMemoryException;
        }
        finally { if (locked) gate?.ReleaseMutex(); gate?.Dispose(); }
        return result;
    }

    internal sealed record WriteAction(Action Set, Action Verify);

    private static List<WriteAction> PrepareAll(RevitApplication app, Document doc, ModelSnapshot model, ParameterReader reader, IReadOnlyCollection<ValueEdit> edits)
    {
        var deleteOwners = edits.Where(e => e.DeleteUnplacedRoom).Select(e => e.Original.OwnerId).ToHashSet();
        if (edits.Count(e => deleteOwners.Contains(e.Original.OwnerId)) != deleteOwners.Count)
            throw new InvalidOperationException("삭제 예정인 룸의 중복 변경을 제외하고 다시 적용하세요.");
        var names = new LibraryNameWriter(doc, model, edits);
        var writes = names.Prepare().Select(w => new WriteAction(w.Set, w.Verify)).ToList(); var issues = new List<string>(); int count = 0;
        foreach (var edit in edits.Where(e => !LibraryCodeRenames.IsNameKey(e.Original.ParameterKey)))
        {
            try
            {
                writes.Add(edit.DeleteUnplacedRoom ? PrepareUnplacedRoomDelete(doc, edit) :
                    edit.AddParameter != null ? SharedParameterAdder.Prepare(app, doc, reader, edit) : Prepare(doc, reader, edit, names));
            }
            catch (InvalidOperationException ex)
            {
                count++;
                if (issues.Count < 12) issues.Add(ex.Message);
            }
        }
        if (count > 0) throw new InvalidOperationException($"적용 전 재검증에서 {count:N0}개 변경 항목을 보류했습니다. 이 모델에는 값을 쓰지 않았습니다.\n" +
            string.Join("\n\n", issues) + (count > issues.Count ? $"\n외 {count - issues.Count:N0}개 항목. 이 파일을 다시 조회하세요." : ""));
        return writes;
    }

    private static WriteAction PrepareUnplacedRoomDelete(Document doc, ValueEdit edit)
    {
        var expected = edit.Original;
        var owner = doc.GetElement(expected.OwnerId);
        if (!GuardhouseRoomRules.IsGuardhouseModel(expected.ModelPath) || !expected.RoomUnplaced ||
            edit.AddParameter != null || owner == null || owner.UniqueId != expected.OwnerId ||
            owner.Id.Value.ToString(Invariant) != expected.ElementId ||
            !ParameterReader.IsUnplacedRoom(owner) || owner.GroupId != ElementId.InvalidElementId)
            throw new InvalidOperationException($"룸 {expected.ElementId} · 삭제 대상의 식별 또는 미배치 상태가 조회 결과와 다릅니다. 다시 조회하세요.");

        var id = owner.Id;
        return new WriteAction(() =>
        {
            var deleted = doc.Delete(id);
            if (deleted.Count != 1 || !deleted.Contains(id))
                throw new InvalidOperationException($"룸 {id.Value} · Revit이 승인 범위와 다른 요소를 삭제하여 이번 모델의 변경을 취소합니다.");
        }, () =>
        {
            if (doc.GetElement(expected.OwnerId) != null)
                throw new InvalidOperationException($"룸 {id.Value} · 미배치 룸 삭제 결과를 확인하지 못했습니다.");
        });
    }

    internal static BasicFileInfo ReadFileInfo(string source, Action<string> step, Action<int>? wait = null)
    {
        // 원본 읽기만 제한적으로 재시도한다. 문서 열기·적용·저장·동기화는 반복하지 않는다.
        wait ??= Thread.Sleep;
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            BasicFileInfo? info = null;
            try
            {
                var before = new FileInfo(source); var size = before.Length; var time = before.LastWriteTimeUtc;
                info = BasicFileInfo.Extract(source);
                var after = new FileInfo(source);
                if (info.IsInProgress || size != after.Length || time != after.LastWriteTimeUtc)
                    throw new IOException("파일 저장 중이거나 기본정보를 읽는 동안 파일이 변경되었습니다.");
                return info;
            }
            catch (Exception ex) when (ex is IOException || ex is Autodesk.Revit.Exceptions.InvalidOperationException || ex is System.InvalidOperationException)
            {
                info?.Dispose(); last = ex;
                if (attempt < 3) { step($"파일 기본정보 읽기 재확인 ({attempt + 1}/3) — 원본 저장 안 함"); wait(500); }
            }
            catch { info?.Dispose(); throw; }
        }
        throw new InvalidOperationException("파일 기본정보를 3회 확인했지만 읽을 수 없었습니다. 파일 형식이 잘못됐다고 단정할 수 없습니다. " +
            "다른 작업자의 저장·동기화가 끝났는지, 서버 연결과 Revit 2026에서 정상 열리는지 확인한 뒤 이 파일만 다시 조회하세요. " +
            "형식 확인을 건너뛰거나 자동 업그레이드하지 않았습니다.\n파일: " + source + "\n원본 오류: " + last?.Message, last);
    }

    private static string OwnershipConflicts(Document doc, IEnumerable<ParameterRow> rows)
    {
        if (!doc.IsWorkshared) return "";
        int count = 0; var examples = new List<string>();
        foreach (var row in rows.DistinctBy(r => r.OwnerId))
        {
            var element = doc.GetElement(row.OwnerId);
            if (element == null || WorksharingUtils.GetCheckoutStatus(doc, element.Id, out var borrower) != CheckoutStatus.OwnedByOtherUser) continue;
            count++;
            if (examples.Count < 12) examples.Add($"소유 사용자: {(string.IsNullOrWhiteSpace(borrower) ? "확인 불가" : borrower)} / 요소 ID: {element.Id.Value} / {row.TargetName}");
        }
        return count == 0 ? "" : $"다른 사용자 소유로 감지된 대상 {count:N0}개가 있습니다. 강제로 변경하지 않습니다.\n" +
            string.Join("\n", examples) + (count > examples.Count ? $"\n외 {count - examples.Count:N0}개" : "") +
            "\n해당 사용자에게 중앙 동기화 및 차용 요소·작업세트 반환을 요청한 뒤 다시 조회하세요. 파일을 단순히 닫는 것만으로는 반환되지 않을 수 있습니다. " +
            "소유권 표시는 로컬 캐시 기준이므로 반환 후 새 조회로 재확인하며, 같은 계정의 다른 작업 중 로컬도 확인하세요.";
    }
    private static WriteAction Prepare(Document doc, ParameterReader reader, ValueEdit edit, LibraryNameWriter names)
    {
        var expected = edit.Original;
        if (edit.AddParameter != null) throw new InvalidOperationException("매개변수 추가 항목은 별도 검증 경로에서만 처리합니다.");
        var owner = doc.GetElement(expected.OwnerId) ?? throw new InvalidOperationException($"조회 당시 요소가 현재 모델에 없습니다. 삭제·교체 여부를 확인하고 다시 조회하세요: {expected.TypeName} / 요소 ID: {expected.ElementId} / 항목: {expected.Name}. 동명 요소에 대신 입력하지 않습니다.");
        var p = ParameterReader.Resolve(owner, expected.ParameterKey) ?? throw new InvalidOperationException("매개변수가 없거나 중복됩니다: " + expected.Name);
        var actual = reader.Read(owner, p);
        EditPlanner.CheckFresh(expected, actual);
        var expectedNames = names.ExpectedNames(expected, edit.ExpectedLibraryTypeName);
        if (edit.RoomUseSource != null) CheckRoomUseSource(owner, reader, edit.RoomUseSource);
        CheckRoomFinishSources(owner, reader, edit.RoomFinishSources);
        if (edit.GuardhouseRoomSources != null)
        {
            foreach (var source in edit.GuardhouseRoomSources)
            {
                var sourceParameter = ParameterReader.Resolve(owner, source.ParameterKey);
                var current = sourceParameter == null ? null : reader.Read(owner, sourceParameter);
                if (current == null || current.HasValue != source.HasValue || current.Raw != source.Raw || current.Display != source.Display)
                    throw new InvalidOperationException($"{expected.ElementId} / {source.Name}: 초소 룸 판정 근거가 바뀌었습니다. 다시 조회하고 검토하세요.");
            }
        }
        if (edit.MaterialSource != null) KacRulePlanner.CheckMaterial(edit, reader.ReadMaterial(owner, true));
        if (doc.IsWorkshared && WorksharingUtils.GetCheckoutStatus(doc, owner.Id) == CheckoutStatus.OwnedByOtherUser)
            throw new InvalidOperationException("다른 사용자가 소유하고 있습니다: " + expected.TypeName);
        if (edit.Mode is not ("입력" or "원시값")) throw new InvalidOperationException("알 수 없는 값 입력 형식입니다.");
        if (edit.Mode == "입력")
        {
            var error = EditPlanner.Validate(actual, edit.Value);
            if (error.Length > 0) throw new InvalidOperationException(actual.Name + ": " + error);
        }
        string raw;
        Action setter;
        if (actual.Editor == "선택")
        {
            if (edit.Mode != "입력") throw new InvalidOperationException("모델 간 참조 ID 직접 복사는 허용하지 않습니다.");
            var choice = actual.Choices.Single(c => c.Name == edit.Value);
            if (edit.ReferenceKey != choice.Key) throw new InvalidOperationException("조회 후 참조 대상이 달라졌습니다.");
            if (p.Id.Value == (long)BuiltInParameter.ELEM_PARTITION_PARAM)
            {
                var ws = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).Single(w => w.UniqueId.ToString("D") == choice.Key);
                raw = ws.Id.IntegerValue.ToString(Invariant); setter = () => Require(p.Set(ws.Id.IntegerValue));
            }
            else
            {
                var target = doc.GetElement(choice.Key) as Material ?? throw new InvalidOperationException("재료가 없어졌습니다.");
                raw = target.Id.Value.ToString(Invariant); setter = () => Require(p.Set(target.Id));
            }
        }
        else if (p.StorageType == StorageType.String)
        {
            raw = edit.Mode == "원시값" ? edit.RawValue : edit.Value; setter = () => Require(p.Set(raw));
        }
        else if (p.StorageType == StorageType.Integer)
        {
            var input = edit.Mode == "원시값" ? edit.RawValue : actual.Editor == "예/아니요" ? edit.Value == "예" ? "1" : "0" : edit.Value;
            var number = int.Parse(input, NumberStyles.Integer, Invariant);
            if (actual.Editor == "예/아니요" && number is not (0 or 1)) throw new InvalidOperationException("예/아니요 값은 0 또는 1이어야 합니다.");
            raw = number.ToString(Invariant); setter = () => Require(p.Set(number));
        }
        else if (p.StorageType == StorageType.Double)
        {
            double number;
            if (edit.Mode == "원시값" || actual.Editor == "숫자") number = double.Parse(edit.Mode == "원시값" ? edit.RawValue : edit.Value, Invariant);
            else if (!UnitFormatUtils.TryParse(doc.GetUnits(), p.Definition.GetDataType(), edit.Value, out number)) throw new InvalidOperationException("단위 숫자를 해석할 수 없습니다: " + edit.Value);
            if (!double.IsFinite(number)) throw new InvalidOperationException("유한한 숫자만 허용합니다.");
            raw = number.ToString("R", Invariant); setter = () => Require(p.Set(number));
        }
        else throw new InvalidOperationException("지원하지 않는 값입니다.");
        return new WriteAction(setter, () =>
        {
            var freshOwner = doc.GetElement(expected.OwnerId) ?? throw new InvalidOperationException("확정 후 대상 요소가 없어져 이번 묶음을 취소합니다. 요소 ID: " + expected.ElementId);
            var freshParameter = ParameterReader.Resolve(freshOwner, expected.ParameterKey) ?? throw new InvalidOperationException("확정 후 대상 매개변수가 없어졌습니다: " + expected.Name + " / 요소 ID: " + expected.ElementId);
            var verified = reader.Read(freshOwner, freshParameter);
            if (edit.RoomUseSource != null) CheckRoomUseSource(freshOwner, reader, edit.RoomUseSource);
            CheckRoomFinishSources(freshOwner, reader, edit.RoomFinishSources);
            EditPlanner.CheckGroupFresh(expected, verified);
            if (expected.TypeOwnerId != verified.TypeOwnerId || (edit.GuardhouseRoomSources != null && expected.TypeOwnerId.Length == 0
                ? expected.Scope != verified.Scope || expected.CategoryKey != verified.CategoryKey
                : expected.Scope != verified.Scope || expected.CategoryKey != verified.CategoryKey ||
                    expectedNames.Family != verified.Family || expectedNames.Type != verified.TypeName))
                throw new InvalidOperationException($"Revit 확정 후 요소의 유형 정보가 달라 이번 묶음을 취소합니다.\n요소 ID: {expected.ElementId} / 항목: {expected.Name}\n적용 전: {expected.Family} / {expected.TypeName} / 유형 식별자 {expected.TypeOwnerId}\n적용 후: {verified.Family} / {verified.TypeName} / 유형 식별자 {verified.TypeOwnerId}\n같은 작업을 반복하지 말고 원본 요소 확인 후 다시 조회하세요.");
            if (expected.OwnerId != verified.OwnerId || expected.ParameterKey != verified.ParameterKey || expected.DataType != verified.DataType || expected.Storage != verified.Storage)
                throw new InvalidOperationException("확정 후 대상 매개변수의 식별 정보가 달라 이번 묶음을 취소합니다: " + expected.Name + " / 요소 ID: " + expected.ElementId);
            // 같은 묶음의 다른 수동 편집이 재료를 바꾼 경우도 전체 롤백한다.
            if (edit.MaterialSource != null) KacRulePlanner.CheckMaterial(edit, reader.ReadMaterial(freshOwner, true));
            var check = ParameterReader.Raw(freshParameter);
            var same = freshParameter.StorageType == StorageType.Double ? Math.Abs(double.Parse(check, Invariant) - double.Parse(raw, Invariant)) <= Math.Max(1e-9, Math.Abs(double.Parse(raw, Invariant)) * 1e-10) : check == raw;
            if (!same) throw new InvalidOperationException("Revit 확정 후 값이 요청과 달라 이번 묶음을 취소합니다: " + expected.Name);
        });
    }

    private static void CheckRoomUseSource(Element owner, ParameterReader reader, ParameterRow source)
    {
        var parameter = ParameterReader.Resolve(owner, source.ParameterKey);
        var current = parameter == null ? null : reader.Read(owner, parameter);
        if (source.Scope != "인스턴스" || source.CategoryKey != RoomUsePlanner.RoomCategory || source.Name != "실명" ||
            current == null || current.OwnerId != source.OwnerId || current.CategoryKey != source.CategoryKey ||
            current.Name != source.Name || current.DataType != source.DataType || current.Storage != source.Storage ||
            current.HasValue != source.HasValue || current.Raw != source.Raw)
            throw new InvalidOperationException($"{source.ElementId} · 판정 기준 실명이 바뀌었습니다. 다시 조회하고 룰셋을 검토하세요.");
    }

    private sealed record FinishRoomNumber(string OwnerId, string ElementId, ElementId ParameterId, string Value);

    private static List<FinishRoomNumber> CaptureFinishRoomNumbers(Document doc, IReadOnlyList<ValueEdit> edits)
    {
        var numbers = new List<FinishRoomNumber>();
        foreach (var room in edits.Where(e => e.Original.CategoryKey == RoomUsePlanner.RoomCategory)
                     .GroupBy(e => e.Original.OwnerId))
        {
            if (room.Any(e => e.RoomFinishSources == null)) continue;
            var owner = doc.GetElement(room.Key);
            if (owner?.Category?.Id.Value != (long)BuiltInCategory.OST_Rooms) continue;
            foreach (var parameter in owner.GetParameters("실번호"))
                if (parameter.StorageType == StorageType.String)
                    numbers.Add(new(owner.UniqueId, owner.Id.Value.ToString(Invariant), parameter.Id, parameter.AsString() ?? ""));
        }
        return numbers;
    }

    private static int RestoreFinishRoomNumbers(Document doc, IReadOnlyList<FinishRoomNumber> before)
    {
        var changed = before.Where(n => (Find(n).AsString() ?? "") != n.Value).ToList();
        if (changed.Count == 0) return 0;

        // 별도 작업용 Revit에 설치된 Sunny Tools의 공개 설정을 복원 트랜잭션 동안에만 바꾼다.
        // 실행 중 메모리의 설정이며 사용자 설정 파일과 Revit 업데이터 등록을 바꾸지 않는다.
        var settingsType = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "WallSplitter")
            .Select(a => a.GetType("WallSplitter.ParamCombineSettings")).FirstOrDefault(t => t != null);
        var settings = settingsType?.GetProperty("Current")?.GetValue(null);
        var autoUpdate = settingsType?.GetProperty("AutoUpdate");
        var resetAutoUpdate = settings != null && autoUpdate?.CanWrite == true && autoUpdate.GetValue(settings) is true;
        try
        {
            if (resetAutoUpdate) autoUpdate!.SetValue(settings, false);
            using var tx = new Transaction(doc, "마감만 변경한 룸의 실번호 보존");
            if (tx.Start() != TransactionStatus.Started)
                throw new InvalidOperationException("기존 실번호 복원을 시작할 수 없습니다.");
            tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetForcedModalHandling(true));
            foreach (var number in changed)
            {
                var parameter = Find(number);
                if (parameter.IsReadOnly || !parameter.Set(number.Value))
                    throw new InvalidOperationException($"{number.ElementId} / 실번호: 기존 값을 복원할 수 없습니다.");
            }
            if (tx.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit에서 기존 실번호 복원을 확정하지 못했습니다.");
        }
        finally
        {
            if (resetAutoUpdate) autoUpdate!.SetValue(settings, true);
        }
        foreach (var number in before)
            if ((Find(number).AsString() ?? "") != number.Value)
                throw new InvalidOperationException($"{number.ElementId} / 실번호: 복원 후 기존 값과 달라 이번 마감 변경을 취소했습니다.");
        return changed.Count;

        Parameter Find(FinishRoomNumber number)
        {
            var owner = doc.GetElement(number.OwnerId);
            var parameter = owner?.GetParameters("실번호").SingleOrDefault(p => p.Id == number.ParameterId);
            return parameter?.StorageType == StorageType.String ? parameter :
                throw new InvalidOperationException($"{number.ElementId} / 실번호: 원래 매개변수를 찾을 수 없습니다.");
        }
    }

    private static void Require(bool ok) { if (!ok) throw new InvalidOperationException("Revit이 매개변수 값 변경을 거부했습니다."); }

    private static void CheckRoomFinishSources(Element owner, ParameterReader reader, ParameterRow[]? sources)
    {
        if (sources == null) return;
        foreach (var source in sources)
        {
            var parameter = ParameterReader.Resolve(owner, source.ParameterKey);
            var current = parameter == null ? null : reader.Read(owner, parameter);
            if (current == null || current.OwnerId != source.OwnerId || current.CategoryKey != RoomUsePlanner.RoomCategory ||
                current.Name != source.Name || current.ParameterKey != source.ParameterKey || current.RoomUnplaced ||
                current.Storage != source.Storage || current.DataType != source.DataType || current.HasValue != source.HasValue ||
                current.Raw != source.Raw || current.Display != source.Display)
                throw new InvalidOperationException($"{source.ElementId} / {source.Name}: 마감값을 결정한 근거가 바뀌었습니다. 조회 당시 '{source.ValueLabel}' → 현재 '{current?.ValueLabel ?? "(조회 불가)"}'. 다시 조회하세요.");
        }
    }
    private sealed class NoWait : ICentralLockedCallback { public bool ShouldWaitForLockAvailability() => false; }

    internal static string Canonical(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new IOException("파일을 찾을 수 없습니다: " + path);
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new StringBuilder(32768);
        var length = GetFinalPathNameByHandle(handle.DangerousGetHandle(), buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity) throw new IOException("실제 파일 경로를 확인할 수 없습니다.");
        var resolved = buffer.ToString();
        if (resolved.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase)) return "\\\\" + resolved[8..];
        return resolved.StartsWith("\\\\?\\", StringComparison.Ordinal) ? resolved[4..] : resolved;
    }

    internal static string CentralRebuildSourceKind(string source, BasicFileInfo info)
    {
        if (!info.IsWorkshared) throw new InvalidOperationException("중앙 재생성은 작업세트가 있는 RVT만 지원합니다. 작업공유가 없는 일반 RVT는 대상이 아닙니다.");
        if (string.IsNullOrWhiteSpace(info.CentralPath)) return "작업공유 사본";
        if (!Path.IsPathFullyQualified(info.CentralPath))
            throw new InvalidOperationException("파일 기반 RVT만 새 중앙으로 만들 수 있습니다. Revit Server·클라우드 연결은 지원하지 않습니다.");
        try { return string.Equals(source, Canonical(info.CentralPath), StringComparison.OrdinalIgnoreCase) ? "중앙" : "작업공유 사본"; }
        catch (IOException) { return "작업공유 사본"; }
        catch (UnauthorizedAccessException) { return "작업공유 사본"; }
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(IntPtr file, StringBuilder path, uint length, uint flags);
}
