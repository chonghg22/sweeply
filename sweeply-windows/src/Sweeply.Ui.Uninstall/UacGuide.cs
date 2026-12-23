namespace Sweeply.Ui.Uninstall;

/// <summary>
/// UAC 창에서 무엇을 보고 '예'를 누를지. 도우미 exe는 아직 서명이 없어 게시자는 '알 수 없음'이고, 서명 없는 exe의 이름을
/// Windows가 파일 이름으로 보일지 파일 설명(<c>AssemblyTitle</c>)으로 보일지는 문서로 정해져 있지 않다 — 그래서 둘 다 알려 준다.
/// 이름은 실제 exe와 같아야 한다(시험 <c>UacGuideNamesMatchTheHelperExe</c>).
/// </summary>
internal static class UacGuide
{
    public const string FileName = "sweeply-elevate";
    public const string Description = "Sweeply 관리자 도우미";
    public const string HowToCheck =
        $"프로그램 이름이 ‘{FileName}’(또는 ‘{Description}’)인지 보고 예를 누르세요. 아직 코드 서명이 없어 게시자는 ‘알 수 없음’으로 보여요.";
}
