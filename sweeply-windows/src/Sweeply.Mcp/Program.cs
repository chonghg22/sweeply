using System.Text;
using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>
/// sweeply-mcp — Sweeply MCP 도우미(stdio). AI 앱(Claude Desktop · Claude Code · Cursor)이 자식 프로세스로 띄운다.
/// <code>
/// sweeply-mcp                 MCP 서버(표준 입력 · 출력)
/// sweeply-mcp --version
/// sweeply-mcp --check         확인 창을 띄울 수 있는지(세션 · 공용 컨트롤 v6)만 알려 준다. 창은 띄우지 않는다.
/// </code>
/// 자동 승인 · 확인 창 건너뛰기 같은 옵션은 없다.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--version" or "-v":
                    Console.Out.WriteLine(McpServer.ServerVersion);
                    return 0;
                case "--check":
                    return Check();
                default:
                    Console.Error.WriteLine("사용법: sweeply-mcp [--version | --check]  (인자 없이 실행하면 stdio MCP 서버)");
                    return 2;
            }
        }
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = Console.OpenStandardOutput();
        var server = new McpServer(McpEnvironment.Real())
        {
            Log = text => Console.Error.WriteLine($"[sweeply-mcp] {text}"),
        };
        new StdioTransport(server, stdin, stdout).Run();
        return 0;
    }

    private static int Check()
    {
        Console.OutputEncoding = Encoding.UTF8;
        bool dialog = TaskDialogConfirmer.TaskDialogAvailable();
        string? session = InteractiveSession.UnavailableReason();
        Console.Out.WriteLine($"sweeply-mcp {McpServer.ServerVersion}");
        Console.Out.WriteLine($"TaskDialog(공용 컨트롤 v6): {(dialog ? "있음" : "없음")}");
        Console.Out.WriteLine($"확인 창을 띄울 수 있는 세션: {(session is null ? "예" : "아니오 — " + session)}");
        return dialog ? 0 : 1;
    }
}
