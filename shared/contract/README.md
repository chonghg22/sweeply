# shared/contract

맥(`sweeply-mac` · `sweeply-cli`, Swift)과 Windows(`sweeply-windows`, 예정)가 **같이 지키는 약속**이다.
코드가 아니라 JSON이라 어느 언어에서도 읽을 수 있다.

| 파일 | 내용 |
| --- | --- |
| `mcp.json` | MCP 서버 이름, 지원 규격 버전, 시간 한도(스캔 30분 · 토큰 5분 · 확인 창 40초 · 취소 뒤 10초), 도구 8개의 이름 · 제목 · 입력 스키마 · 출력 스키마 · 주석(`readOnlyHint` 등). 읽기 전용 / 지우는 도구 묶음 |
| `safety-grades.json` | 안전 등급 `safe`(안전) · `caution`(주의) · `info_only`(안내). 기본 선택 · 지울 수 있음 · `allow_caution` 필요 여부 |
| `junk-categories.json` | 정크 분류 id · 이름 · 설명(한국어)과 그 분류를 쓰는 플랫폼(`platforms`) |
| `platforms/macos.json` | 맥에만 맞는 글: 서버 `instructions`, 도구 설명(`description`) |
| `platforms/windows.json` | Windows에만 맞는 글(`sweeply-mcp.exe`): 서버 `instructions`, 도구 설명 |

## 공통과 플랫폼별의 경계

- 도구 이름 · 인자 · 출력 모양 · 주석 · 등급 규칙은 **공통**이다. Windows도 바꾸지 않고 그대로 낸다.
- 도구 `description`과 `instructions`는 "macOS 확인 창", "~/Library"처럼 OS 이야기가 들어가므로 `platforms/<os>.json`에 따로 둔다.
- `scan_junk`의 `category` 인자 목록(`enum`)은 `junk-categories.json`에서 `platforms`에 그 OS가 있는 분류를 파일 순서대로 모은 것이다.
  Windows가 맥과 같은 분류(예: `browserCaches`)를 쓰면 그 항목의 `platforms`에 `"windows"`를 더하고 이름 · 설명을 그대로 쓴다.
  Windows에만 있는 분류는 새 항목(`"platforms": ["windows"]`)으로 더한다.

## 바꾸는 법

1. Swift 쪽(`sweeply-cli/Sources/SweeplyMCP/ToolDefinitions.swift`, `sweeply-core/Sources/SweeplyCore/JunkModels.swift` 등)과 이 JSON을 **같이** 고친다.
2. `swift test` — `ContractTests`(`sweeply-cli/Tests/SweeplyMCPTests/ContractTests.swift`)가 둘이 같은지 본다. 다르면 실패 메시지에 Swift 쪽 값이 나온다.
3. Windows: `sweeply-windows/src/Sweeply.Mcp/ToolDefinitions.cs`(도구 · 글), `Models.cs`(분류 이름 · 설명)를 같이 고치고
   `dotnet test` — `McpContractTests`(`sweeply-windows/tests/Sweeply.Mcp.Tests`)가 비교한다. `platforms/windows.json`은
   C#에서 다시 쓸 수 있다: `SWEEPLY_WRITE_CONTRACT=1 dotnet test --filter WriteWindowsContract`.

Swift · C# 실행 파일은 이 파일을 읽지 않는다. 시험만 소스 폴더에서 읽는다(맥 앱 · MCP 서버의 출력은 바뀌지 않는다).
