# SignPath 코드 서명 초안 (비활성)

이 폴더의 파일은 **아무것도 실행하지 않는다**(`.github/workflows/` 밖). SignPath Foundation 승인 뒤에 쓴다. 비밀값 · 조직 ID는 저장소에 넣지 않는다.

- `signing-steps.draft.yml`: `windows.yml`의 `[코드 서명 자리 1 · 2]`에 넣을 단계
- `helper.artifact-configuration.xml` · `app.artifact-configuration.xml`: SignPath 프로젝트에 등록할 artifact configuration(등록 전 SignPath 화면에서 검증)

켜기 전에 할 일:

1. SignPath에 만든 프로젝트 · 서명 정책 · artifact configuration의 slug를 초안과 맞춘다.
2. GitHub Actions 저장소 변수 `SIGNPATH_ORGANIZATION_ID`, 비밀 `SIGNPATH_API_TOKEN`(제출 권한만)을 등록한다.
3. PR에서는 서명 요청이 나가지 않게 조건을 둔다(초안의 `if`).
4. 서명한 파일로 뒤 단계(짝 확인 `--check-helper`, ZIP, `.sha256`)가 그대로 돌게 한다. 서명 뒤에 파일을 바꾸지 않는다.
5. 초안의 서명 확인 단계 두 개(`Get-AuthenticodeSignature`)를 함께 옮긴다. 서명 안 된 파일이 ZIP에 들어가지 않게 한다. 시험 인증서는 `Valid`가 아니므로 `release-signing` 정책 기준이다.
6. `windows.yml`의 `timeout-minutes: 20`을 `${{ github.event_name == 'workflow_dispatch' && 180 || 20 }}`로 바꾼다(승인 대기 최대 60분 × 2 + 빌드).

알아 둘 것:

- 서명 요청에 넘기는 `version`은 `0.4.0-preview.3+<커밋>` 꼴이다. `+`가 든 값을 SignPath가 그대로 비교하는지는 문서에 없어 첫 서명 때 확인한다. 안 되면 서명 빌드에 `-p:IncludeSourceRevisionInInformationalVersion=false`를 준다.
- 산출물 `Sweeply-windows-x64` · `sweeply-mcp-win-x64`는 서명 전에 올라가므로 서명되지 않은 파일이다. 서명본은 배포 ZIP(`Sweeply-windows-x64-preview`)만이다.
