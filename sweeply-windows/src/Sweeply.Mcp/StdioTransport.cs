using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace Sweeply.Mcp;

/// <summary>
/// stdio 전송: 표준 입력에서 한 줄에 메시지 하나를 읽고, 표준 출력에 한 줄에 메시지 하나를 쓴다(UTF-8, BOM 없음).
/// 표준 출력에는 프로토콜 메시지만 쓴다. 기록은 표준 오류로.
/// <list type="bullet">
/// <item>도구 호출(<c>tools/call</c>)은 한 줄로 선 일꾼 하나에서 차례로 돈다(지우는 일이 겹치지 않게).
/// 그동안에도 <c>ping</c> · <c>tools/list</c> 같은 가벼운 요청과 취소 알림은 바로 처리한다.</item>
/// <item><c>notifications/cancelled</c>를 받으면 그 요청을 멈추고 답하지 않는다. 확인 창이 떠 있었다면 눌러도 지우지 않는다.</item>
/// <item>표준 입력이 닫히면 이미 받은 요청까지 마치고 나간다.</item>
/// </list>
/// </summary>
public sealed class StdioTransport(McpServer server, TextReader input, Stream output)
{
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<string, CancelFlag> _flags = new();
    private readonly BlockingCollection<Action> _work = [];

    private sealed class CancelFlag
    {
        private volatile bool _value;
        public bool IsCancelled => _value;
        public void Cancel() => _value = true;
    }

    public void Run()
    {
        var worker = new Thread(() =>
        {
            foreach (var job in _work.GetConsumingEnumerable()) job();
        })
        { IsBackground = false, Name = "sweeply-mcp tools" };
        worker.Start();
        try
        {
            while (input.ReadLine() is { } line)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                Receive(trimmed);
            }
        }
        finally
        {
            // 입력이 닫혔다: 이미 받은 요청까지 마치고 나간다
            _work.CompleteAdding();
            worker.Join();
        }
    }

    /// <summary>한 줄 처리. 무엇이 잘못돼도 그 줄만 오류로 답하고 읽기를 계속한다.</summary>
    internal void Receive(string line)
    {
        try { ReceiveCore(line); }
        catch (Exception e)
        {
            server.Log($"입력 처리 오류: {e.GetType().Name}");
            Write(McpServer.Error(null, -32603, $"Internal error: {e.GetType().Name}"));
        }
    }

    private void ReceiveCore(string line)
    {
        switch (server.Classify(line))
        {
            case McpServer.Invalid i:
                Write(i.Response);
                break;
            case McpServer.Notification n:
                if (n.Method == "notifications/cancelled" && (n.Params as JsonObject)?["requestId"] is { } requestId)
                {
                    if (_flags.TryGetValue(requestId.ToJsonString(), out var flag)) flag.Cancel();
                    server.Log($"취소 요청: {requestId.ToJsonString()}");
                }
                server.HandleNotification(n.Method, n.Params);
                break;
            case McpServer.Request r when r.Method != "tools/call":
                Write(server.HandleRequest(r.Id, r.Method, r.Params));
                break;
            case McpServer.Request r:
            {
                var flag = new CancelFlag();
                string key = r.Id.ToJsonString();
                _flags[key] = flag;
                _work.Add(() =>
                {
                    JsonObject? response = null;
                    try
                    {
                        if (!flag.IsCancelled) response = server.HandleRequest(r.Id, r.Method, r.Params, () => flag.IsCancelled);
                    }
                    catch (Exception e)
                    {
                        response = McpServer.Error(r.Id, -32603, $"Internal error: {e.Message}");
                    }
                    _flags.TryRemove(key, out _);
                    // 취소된 요청에는 더 보내지 않는다
                    if (response is not null && !flag.IsCancelled) Write(response);
                });
                break;
            }
        }
    }

    private void Write(JsonObject message)
    {
        byte[] data = Encoding.UTF8.GetBytes(message.Text() + "\n");
        lock (_writeLock)
        {
            try
            {
                output.Write(data);
                output.Flush();
            }
            catch (IOException)
            {
                // 받는 쪽이 닫혔다
            }
        }
    }
}
