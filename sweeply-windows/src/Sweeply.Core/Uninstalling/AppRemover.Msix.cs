namespace Sweeply.Core;

/// <summary>
/// 스토어(MSIX) 앱을 <b>현재 사용자에서만</b> 제거한다(<c>PackageManager.RemovePackageAsync(fullName)</c>, 옵션 없음 —
/// 모든 사용자 제거 · 프로비저닝 해제는 하지 않는다). 앱 데이터(<c>Packages\&lt;패밀리&gt;</c>)는 Windows가 함께 지운다.
/// <para>
/// <c>RemovePackageAsync</c>는 <c>BannedSymbols.txt</c>로 금지돼 있고, 이 파일 하나만 <c>.editorconfig</c>에서 예외다
/// (저장소 시험이 예외가 이 파일 하나뿐인지, 이 파일이 다른 금지 API를 부르지 않는지 확인한다).
/// </para>
/// </summary>
public static class MsixRemover
{
    /// <summary>성공하면 null, 실패하면 이유.</summary>
    public static async Task<string?> RemoveForCurrentUserAsync(string packageFullName, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(packageFullName) || packageFullName.IndexOfAny(['\\', '/', ':', '*', '?']) >= 0)
            return "패키지 이름이 올바르지 않음";
        // 제거 직전에 다시 확인: 지금 이 사용자에게 설치된 패키지이고, 시스템 · 제거 차단 패키지가 아님
        var errors = new List<string>();
        var current = AppInventory.ReadPackages(errors).FirstOrDefault(p => string.Equals(p.FullName, packageFullName, StringComparison.OrdinalIgnoreCase));
        if (current is null) return "이 사용자에게 설치된 패키지가 아님";
        if (current.IsFramework || current.IsResourcePackage) return "프레임워크 · 리소스 패키지는 제거하지 않음";
        if (current.NonRemovable) return "Windows가 제거를 막은 패키지";
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var result = await pm.RemovePackageAsync(current.FullName).AsTask(cancel).ConfigureAwait(false);
            return result.ExtendedErrorCode is null || result.ExtendedErrorCode.HResult == 0 ? null
                : $"Windows가 제거하지 못함: {result.ErrorText}";
        }
        catch (OperationCanceledException)
        {
            return "기다리기를 그만둠(Windows가 계속 제거할 수 있음)";
        }
        catch (Exception e)
        {
            return $"Windows가 제거하지 못함: {e.Message}";
        }
    }
}
