namespace Sweeply.Core;

/// <summary>PathGuard가 경로를 거부한 이유.</summary>
public enum PathRejection
{
    None = 0,
    NotAbsolute,
    NetworkPath,
    DevicePath,
    InvalidComponent,
    InvalidCharacter,
    AlternateDataStream,
    ReservedName,
    PathTooLong,
    NotFound,
    AccessDenied,
    InUse,
    AncestorReparsePoint,
    OutsideAllowedRoots,
    IsAllowedRoot,
    ProtectedPath,
    SystemArea,
    CloudSyncFolder,
    ExcludedArea,
    CloudFile,
    OtherVolume,
    NotFixedDrive,
    IdentityMismatch,
    Unverifiable,
    CaseSensitiveDirectory,
    HoldsProtected,
    ProtectionUnresolved,
}

public static class PathRejectionText
{
    public static string Describe(this PathRejection r) => r switch
    {
        PathRejection.None => "통과",
        PathRejection.NotAbsolute => "드라이브 문자로 시작하는 절대 경로가 아님",
        PathRejection.NetworkPath => "네트워크 경로(UNC)",
        PathRejection.DevicePath => "장치 경로",
        PathRejection.InvalidComponent => "경로에 '..' · '.' · 빈 성분 또는 끝의 점 · 공백이 있음",
        PathRejection.InvalidCharacter => "경로에 쓸 수 없는 문자가 있음",
        PathRejection.AlternateDataStream => "대체 데이터 스트림(:)",
        PathRejection.ReservedName => "예약된 이름(CON, NUL, COM1 …)",
        PathRejection.PathTooLong => "경로가 너무 김",
        PathRejection.NotFound => "항목이 없음",
        PathRejection.AccessDenied => "권한 없음",
        PathRejection.InUse => "사용 중",
        PathRejection.AncestorReparsePoint => "상위 폴더가 정션 · 링크임",
        PathRejection.OutsideAllowedRoots => "허용된 폴더 밖",
        PathRejection.IsAllowedRoot => "허용 루트 자체는 지울 수 없음",
        PathRejection.ProtectedPath => "보호된 폴더",
        PathRejection.SystemArea => "시스템 영역",
        PathRejection.CloudSyncFolder => "클라우드 동기화 폴더(OneDrive · Dropbox · Google Drive · iCloud · Box …)라 건너뜀",
        PathRejection.ExcludedArea => "이 작업에서 다루지 않는 영역",
        PathRejection.CloudFile => "클라우드 파일이라 열지 않음",
        PathRejection.OtherVolume => "다른 볼륨",
        PathRejection.NotFixedDrive => "고정 로컬 드라이브가 아님",
        PathRejection.IdentityMismatch => "검사한 항목과 실제 항목이 다름",
        PathRejection.CaseSensitiveDirectory => "대소문자를 구분하는 폴더의 경로는 이번 버전에서 지원하지 않음",
        PathRejection.HoldsProtected => "안에 보호된 폴더나 동기화 폴더가 있어 통째로 정리하지 않음",
        PathRejection.ProtectionUnresolved => "보호해야 할 폴더(동기화 폴더 · 알려진 폴더)의 실제 위치를 확인하지 못해 정리하지 않음",
        PathRejection.Unverifiable => "확인할 수 없음",
        _ => r.ToString(),
    };
}
