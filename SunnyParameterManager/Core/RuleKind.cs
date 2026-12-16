namespace SunnyParameterManager.Core;

// 숫자는 기존 룰셋 파일의 Version 값이다.
public enum RuleKind
{
    ParameterValues = 1,
    KacProperties = 2,
    ProjectInformation = 3,
    ModelCleanup = 4,
    PropertyDefinitions = 5,
    MaterialAudit = 6,
    TypeCodeFix = 7,
    BasePointAudit = 8,
    CentralRebuild = 9,
    ProjectParameterTransfer = 10,
    RoomUse = 11,
    RoomReview = 12,
    GuardhouseRooms = 13,
    TypePropertyReview = 14,
    ValueAudit = 15,
    LibraryCodeRename = 16,
    OpeningHostAudit = 17
}
