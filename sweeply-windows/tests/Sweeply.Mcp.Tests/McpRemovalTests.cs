using System.Text.Json.Nodes;
using Sweeply.Core;

namespace Sweeply.Mcp.Tests;

/// <summary>
/// 지우는 도구의 안전 흐름(맥 <c>RemovalTests</c> 이식): 항목 ID만 받음, 미리보기 → 일회용 토큰 → 확인 창 → Cleaner.
/// 모든 정리는 가짜 프로필(%TEMP%\sweeply-tests-*) 안에서만, 휴지통은 가짜.
/// </summary>
public class McpRemovalTests
{
    private static JsonObject Args(string scanId, params string[] ids) => new() { ["scan_id"] = scanId, ["item_ids"] = McpHarness.Ids(ids) };

    private static (JsonObject Preview, string Token) PreviewOf(McpHarness h, JsonObject args)
    {
        var p = McpHarness.S(h.Call("clean_junk", args.DeepClone().AsObject()));
        Assert.Equal("preview", p["status"]!.GetValue<string>());
        return (p, p["confirm_token"]!.GetValue<string>());
    }

    private static JsonObject WithToken(JsonObject args, string token)
    {
        var a = args.DeepClone().AsObject();
        a["confirm_token"] = token;
        return a;
    }

    [Fact]
    public void ApprovedCleanDeletesOnlyTheSelectedItemAfterTheDialog()
    {
        using var h = new McpHarness(ConfirmationOutcome.Approved);
        var (dump, npm, outside) = h.MakeJunk();
        var scan = h.ScanJunk();
        string scanId = scan["scan_id"]!.GetValue<string>();
        var args = Args(scanId, McpHarness.IdOf(scan, "crashDumps"));

        var (preview, token) = PreviewOf(h, args);
        Assert.True(File.Exists(dump), "미리보기는 아무것도 지우지 않는다");
        Assert.Empty(h.Confirmer.Requests);
        Assert.Equal("delete_permanently", preview["action"]!.GetValue<string>());

        var done = McpHarness.S(h.Call("clean_junk", WithToken(args, token)));
        Assert.Equal("done", done["status"]!.GetValue<string>());
        var request = Assert.Single(h.Confirmer.Requests);
        Assert.Equal("시험 클라이언트", request.ClientName);
        Assert.True(request.Permanent);
        Assert.Equal(TimeSpan.FromSeconds(40), request.Timeout);
        Assert.False(File.Exists(dump));
        Assert.True(File.Exists(npm), "고르지 않은 항목은 그대로");
        Assert.True(File.Exists(outside));
        Assert.True(File.Exists(h.Fp.P(@"Documents\보고서.docx")));

        // 같은 토큰은 다시 쓸 수 없고, 처리한 항목은 다시 고를 수 없다
        var again = h.Call("clean_junk", WithToken(args, token));
        Assert.True(McpHarness.IsError(again));
        var reuse = h.Call("clean_junk", args.DeepClone().AsObject());
        Assert.Contains("already processed", McpHarness.Text(reuse));
    }

    [Theory]
    [InlineData(ConfirmationOutcome.Cancelled, "user_cancelled")]
    [InlineData(ConfirmationOutcome.TimedOut, "timed_out")]
    public void CancelledOrTimedOutDialogRemovesNothingAndBlocksAnImmediateRetry(ConfirmationOutcome outcome, string reason)
    {
        using var h = new McpHarness(outcome);
        var (dump, _, _) = h.MakeJunk();
        var scan = h.ScanJunk();
        var args = Args(scan["scan_id"]!.GetValue<string>(), McpHarness.IdOf(scan, "crashDumps"));
        var (_, token) = PreviewOf(h, args);
        var r = McpHarness.S(h.Call("clean_junk", WithToken(args, token)));
        Assert.Equal("cancelled", r["status"]!.GetValue<string>());
        Assert.Equal(reason, r["reason"]!.GetValue<string>());
        Assert.True(File.Exists(dump));

        // 취소 뒤 10초 안의 재요청은 확인 창도 띄우지 않고 거부
        h.Confirmer.Outcome = ConfirmationOutcome.Approved;
        var (_, token2) = PreviewOf(h, args);
        var retry = h.Call("clean_junk", WithToken(args, token2));
        Assert.True(McpHarness.IsError(retry));
        Assert.Contains("just cancelled", McpHarness.Text(retry));
        Assert.Single(h.Confirmer.Requests);
        Assert.True(File.Exists(dump));

        // 10초가 지나면 다시 물을 수 있다(사람이 다시 눌러야 한다)
        h.Clock += TimeSpan.FromSeconds(11);
        var (_, token3) = PreviewOf(h, args);
        Assert.Equal("done", McpHarness.S(h.Call("clean_junk", WithToken(args, token3)))["status"]!.GetValue<string>());
        Assert.False(File.Exists(dump));
    }

    [Fact]
    public void RecycleBinIsOptInAndShowsThePermanentWarningBeforeCancellation()
    {
        using var h = new McpHarness(ConfirmationOutcome.Cancelled);
        var (file, _, _) = h.MakeJunk();
        var tools = new ToolKit(new McpEnvironment
        {
            Locations = h.Fp.Locations,
            Cleaner = new Cleaner(h.Fp.Locations, h.Trasher),
            Confirmer = h.Confirmer,
        });
        var bin = new JunkItem
        {
            Id = @"recycleBin:C:\", Category = JunkCategory.recycleBin, Name = JunkScanner.RecycleBinName(@"C:\"),
            DisplayPath = @"C:\$Recycle.Bin", Safety = Safety.caution, Size = 2048, FileCount = 1,
            Note = JunkScanner.RecycleBinNote,
        };
        var other = new JunkItem
        {
            Id = "cache", Category = JunkCategory.crashDumps, Name = "Fixture", DisplayPath = file,
            Safety = Safety.caution, Size = 5000, FileCount = 1, Targets = [file], Root = Path.GetDirectoryName(file),
        };
        var now = tools.Env.Now();
        var scanned = new JunkScanResult { ScannedAt = now, Items = [other, bin] };
        var store = tools.Store.Add(StoredScan.Kinds.junk, "junk", "j", [other.Id, bin.Id], now, tools.Env.ScanLifetime, junk: scanned);
        Assert.True(bin.IsRemovable);
        Assert.False(bin.IsSelectedByDefault);

        var args = Args(store.Id, store.ServerIds[other.Id], store.ServerIds[bin.Id]);
        ToolOutput Call() => tools.Call("clean_junk", args, new CallContext());
        Assert.Contains("allow_caution: true", Call().Structured["error"]!.GetValue<string>());
        Assert.Empty(h.Confirmer.Requests);
        args["allow_caution"] = true;
        var preview = Call().Structured;
        Assert.Equal("preview", preview["status"]!.GetValue<string>());
        Assert.Equal("delete_permanently", preview["action"]!.GetValue<string>());
        Assert.Contains("영구 삭제", preview["warnings"]!.AsArray()[1]!.GetValue<string>());
        Assert.Empty(h.Confirmer.Requests);

        args["confirm_token"] = preview["confirm_token"]!.GetValue<string>();
        var cancelled = Call().Structured;
        Assert.Equal("cancelled", cancelled["status"]!.GetValue<string>());
        Assert.Equal("user_cancelled", cancelled["reason"]!.GetValue<string>());
        var request = Assert.Single(h.Confirmer.Requests);
        Assert.True(request.Permanent);
        Assert.StartsWith("휴지통 비우기", request.Lines[0].Name);
        Assert.Contains("영구 삭제", request.Warnings[0]);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void UnavailableDialogIsAlwaysARefusal()
    {
        using var h = new McpHarness(ConfirmationOutcome.Unavailable);
        var (dump, _, _) = h.MakeJunk();
        var scan = h.ScanJunk();
        var args = Args(scan["scan_id"]!.GetValue<string>(), McpHarness.IdOf(scan, "crashDumps"));
        var (_, token) = PreviewOf(h, args);
        var result = h.Call("clean_junk", WithToken(args, token));
        Assert.True(McpHarness.IsError(result));
        var s = McpHarness.S(result);
        Assert.Equal("refused", s["status"]!.GetValue<string>());
        Assert.Equal("confirmation_unavailable", s["reason"]!.GetValue<string>());
        Assert.True(File.Exists(dump));
    }

    /// <summary>확인자가 예외를 던져도 승인이 아니다(거부).</summary>
    [Fact]
    public void ConfirmerExceptionIsARefusal()
    {
        using var h = new McpHarness(ConfirmationOutcome.Approved);
        h.Confirmer.During = () => throw new InvalidOperationException("창 오류");
        var (dump, _, _) = h.MakeJunk();
        var scan = h.ScanJunk();
        var args = Args(scan["scan_id"]!.GetValue<string>(), McpHarness.IdOf(scan, "crashDumps"));
        var (_, token) = PreviewOf(h, args);
        var s = McpHarness.S(h.Call("clean_junk", WithToken(args, token)));
        Assert.Equal("refused", s["status"]!.GetValue<string>());
        Assert.True(File.Exists(dump));
    }

    [Fact]
    public void PathsForeignIdsAndUnknownScansAreRejectedBeforeAnything()
    {
        using var h = new McpHarness();
        var (dump, _, outside) = h.MakeJunk();
        var scan1 = h.ScanJunk();
        var scan2 = h.ScanJunk();
        string id1 = McpHarness.IdOf(scan1, "crashDumps");
        string scanId2 = scan2["scan_id"]!.GetValue<string>();

        foreach (var bad in new[] { dump, outside, @"C:\Windows\System32\drivers\etc\hosts", "%USERPROFILE%\\Documents", "../x", "j1" })
        {
            var r = h.Call("clean_junk", Args(scanId2, bad));
            Assert.True(McpHarness.IsError(r), bad);
            Assert.Contains("Rejected, nothing was removed", McpHarness.Text(r));
        }
        var foreign = h.Call("clean_junk", Args(scanId2, id1));
        Assert.Contains("belongs to a different scan", McpHarness.Text(foreign));
        Assert.Contains("Unknown or expired", McpHarness.Text(h.Call("clean_junk", Args("junk_0000", id1))));
        // 큰 파일 스캔 ID로 정크를 지울 수 없다
        var large = McpHarness.S(h.Call("find_large_files", new JsonObject { ["min_size_mb"] = 1 }));
        Assert.Contains("needs a result from scan_junk", McpHarness.Text(h.Call("clean_junk", Args(large["scan_id"]!.GetValue<string>(), "f1@x"))));
        // 경로 인자는 아예 없다
        var withPath = h.Call("clean_junk", new JsonObject { ["scan_id"] = scanId2, ["item_ids"] = McpHarness.Ids(id1), ["path"] = dump });
        Assert.Contains("Unknown argument(s): path", McpHarness.Text(withPath));
        Assert.Empty(h.Confirmer.Requests);
        Assert.True(File.Exists(dump) && File.Exists(outside));
    }

    [Fact]
    public void TokenIsBoundToTheSelectionSingleUseAndExpires()
    {
        using var h = new McpHarness();
        var (dump, npm, _) = h.MakeJunk();
        var scan = h.ScanJunk();
        string scanId = scan["scan_id"]!.GetValue<string>();
        string dumpId = McpHarness.IdOf(scan, "crashDumps");
        string npmId = McpHarness.IdOf(scan, "developerCaches");
        var args = Args(scanId, dumpId);
        var (_, token) = PreviewOf(h, args);

        // 다른 선택(항목 추가)에 쓰면 거부되고 토큰은 없어진다
        var other = WithToken(Args(scanId, dumpId, npmId), token);
        other["allow_caution"] = true;
        Assert.Contains("does not match", McpHarness.Text(h.Call("clean_junk", other)));
        Assert.Contains("unknown, expired or already used", McpHarness.Text(h.Call("clean_junk", WithToken(args, token))));

        // 5분이 지나면 끝난다
        var (_, token2) = PreviewOf(h, args);
        h.Clock += TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1);
        Assert.Contains("unknown, expired or already used", McpHarness.Text(h.Call("clean_junk", WithToken(args, token2))));
        // 30분이 지나면 스캔도 끝난다
        h.Clock += TimeSpan.FromMinutes(30);
        Assert.Contains("Unknown or expired", McpHarness.Text(h.Call("clean_junk", args.DeepClone().AsObject())));
        Assert.Empty(h.Confirmer.Requests);
        Assert.True(File.Exists(dump) && File.Exists(npm));
    }

    [Fact]
    public void CautionNeedsAllowCautionAndIsWarnedInTheDialog_InfoOnlyIsNeverRemoved()
    {
        using var h = new McpHarness();
        var (_, npm, _) = h.MakeJunk();
        string pnpm = h.Fp.Write(h.Fp.Local(@"pnpm\store\v3\files\00\abc"), new string('p', 3000));
        var scan = h.ScanJunk();
        string scanId = scan["scan_id"]!.GetValue<string>();
        string npmId = McpHarness.IdOf(scan, "developerCaches");
        string pnpmId = scan["items"]!.AsArray().First(i => i!["grade"]!.GetValue<string>() == "info_only")!["id"]!.GetValue<string>();

        Assert.Contains("allow_caution: true", McpHarness.Text(h.Call("clean_junk", Args(scanId, npmId))));
        var info = Args(scanId, pnpmId);
        info["allow_caution"] = true;
        Assert.Contains("info_only", McpHarness.Text(h.Call("clean_junk", info)));

        var args = Args(scanId, npmId);
        args["allow_caution"] = true;
        var (preview, token) = PreviewOf(h, args);
        Assert.Contains(preview["warnings"]!.AsArray(), w => w!.GetValue<string>().Contains("npm"));
        Assert.Equal("done", McpHarness.S(h.Call("clean_junk", WithToken(args, token)))["status"]!.GetValue<string>());
        var request = Assert.Single(h.Confirmer.Requests);
        Assert.Contains(request.Warnings, w => w.Contains("주의 항목이에요"));
        Assert.False(File.Exists(npm));
        Assert.True(File.Exists(pnpm));
    }

    [Fact]
    public void MoveFilesToTrashGoesThroughTheDialogAndTheRecycleBinOnly()
    {
        using var h = new McpHarness();
        string big = h.Fp.Write(h.Fp.P(@"Downloads\영상 원본.mp4"), new string('v', 2_000_000));
        string other = h.Fp.Write(h.Fp.P(@"Documents\big.iso"), new string('i', 2_000_000));
        string cloud = h.Fp.Write(h.Fp.P(@"OneDrive\cloud.bin"), new string('c', 2_000_000));
        var scan = McpHarness.S(h.Call("find_large_files", new JsonObject { ["min_size_mb"] = 1, ["folder"] = "~/Downloads" }));
        Assert.Equal(1, scan["total_files"]!.GetValue<int>());
        var file = scan["files"]![0]!;
        Assert.Equal(@"%USERPROFILE%\Downloads\영상 원본.mp4", file["path"]!.GetValue<string>());
        var args = new JsonObject { ["scan_id"] = scan["scan_id"]!.GetValue<string>(), ["file_ids"] = McpHarness.Ids(file["id"]!.GetValue<string>()) };
        var preview = McpHarness.S(h.Call("move_files_to_trash", args.DeepClone().AsObject()));
        Assert.Equal("move_to_recycle_bin", preview["action"]!.GetValue<string>());
        args["confirm_token"] = preview["confirm_token"]!.GetValue<string>();
        var done = McpHarness.S(h.Call("move_files_to_trash", args));
        Assert.Equal("done", done["status"]!.GetValue<string>());
        Assert.False(Assert.Single(h.Confirmer.Requests).Permanent);
        Assert.Equal(big, Assert.Single(h.Trasher.Moved));
        Assert.True(File.Exists(other) && File.Exists(cloud));

        // 프로필 밖 · 클라우드 폴더는 살펴보지도 않는다
        Assert.True(McpHarness.IsError(h.Call("find_large_files", new JsonObject { ["folder"] = h.Fp.Outside })));
        Assert.True(McpHarness.IsError(h.Call("find_large_files", new JsonObject { ["folder"] = "OneDrive" })));
        Assert.True(McpHarness.IsError(h.Call("find_large_files", new JsonObject { ["folder"] = @"..\..\outside" })));
    }

    [Fact]
    public void UninstallAppIsRefusedUntilTheUninstallEngineArrives()
    {
        var app = new AppEntry { Id = "HKCU:TestApp", Name = "시험 앱", Source = AppSource.win32User, UninstallKind = UninstallKind.executable, EstimatedSize = 1000 };
        using var h = new McpHarness(ConfirmationOutcome.Approved, () => new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = [app] });
        var list = McpHarness.S(h.Call("list_apps", new JsonObject { ["query"] = "시험" }));
        Assert.Equal(1, list["total_apps"]!.GetValue<int>());
        var plan = McpHarness.S(h.Call("get_app_removal_plan", new JsonObject { ["bundle_id"] = "HKCU:TestApp" }));
        Assert.False(plan["uninstall_app_available"]!.GetValue<bool>());
        string itemId = plan["items"]![0]!["id"]!.GetValue<string>();
        foreach (var token in new string?[] { null, "ct_fake" })
        {
            var args = new JsonObject { ["plan_id"] = plan["plan_id"]!.GetValue<string>(), ["item_ids"] = McpHarness.Ids(itemId) };
            if (token is not null) args["confirm_token"] = token;
            var r = h.Call("uninstall_app", args);
            Assert.True(McpHarness.IsError(r));
            Assert.Equal("refused", McpHarness.S(r)["status"]!.GetValue<string>());
            Assert.Contains("not available on Windows yet", McpHarness.S(r)["summary"]!.GetValue<string>());
        }
        Assert.Empty(h.Confirmer.Requests);
    }

    [Fact]
    public void RequestCancelledWhileTheDialogIsOpenRemovesNothing()
    {
        using var h = new McpHarness(ConfirmationOutcome.Approved);
        var (dump, _, _) = h.MakeJunk();
        var scan = h.ScanJunk();
        var args = Args(scan["scan_id"]!.GetValue<string>(), McpHarness.IdOf(scan, "crashDumps"));
        var (_, token) = PreviewOf(h, args);
        bool cancelled = false;
        h.Confirmer.During = () => cancelled = true;
        var call = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 99, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = "clean_junk", ["arguments"] = WithToken(args, token) } };
        var r = h.Server.HandleRequest(call["id"]!, "tools/call", call["params"], () => cancelled);
        Assert.Equal("cancelled", r["result"]!["structuredContent"]!["status"]!.GetValue<string>());
        Assert.True(File.Exists(dump));
    }

    [Fact]
    public void ProtocolBasics()
    {
        using var h = new McpHarness();
        Assert.Equal(-32700, McpServer.Error(null, -32700, "x")["error"]!["code"]!.GetValue<int>());
        var bad = (JsonObject)JsonNode.Parse(h.Server.HandleLine("{not json")!)!;
        Assert.Equal(-32700, bad["error"]!["code"]!.GetValue<int>());
        Assert.Equal(-32601, h.Request("nope")["error"]!["code"]!.GetValue<int>());
        // 지금 규격(요청마다 _meta)
        var modern = (JsonObject)JsonNode.Parse(h.Server.HandleLine(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = "m1", ["method"] = "tools/list",
            ["params"] = new JsonObject { ["_meta"] = new JsonObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
            } },
        }.ToJsonString())!)!;
        Assert.Equal("complete", modern["result"]!["resultType"]!.GetValue<string>());
        Assert.Equal(8, modern["result"]!["tools"]!.AsArray().Count);
        // 확인 창 문구
        var req = new ConfirmationRequest
        {
            ClientName = ConfirmationRequest.DisplayName("Claude\u202E Desktop\n"), ActionTitle = "정크 정리", ConfirmLabel = "지우기", Permanent = true,
            Lines = [("a", "1 KB")], ItemCount = 1, TotalBytes = 1000, Timeout = TimeSpan.FromSeconds(40),
        };
        Assert.Equal("Claude Desktop", req.ClientName);
        Assert.Equal("Claude Desktop이 정리를 요청했어요", req.Heading);
        Assert.Contains("바로 삭제 — 되돌릴 수 없음", req.Body);
        Assert.Equal("직접 요청한 일이 아니면 취소를 누르세요. 32초 안에 누르지 않으면 취소돼요.", ConfirmationRequest.Countdown(32));
        Assert.Equal("Cursor가 정리를 요청했어요", (req with { ClientName = "Cursor" }).Heading);
        Assert.Equal("이름을 밝히지 않은 AI 앱", ConfirmationRequest.DisplayName(null));
    }
}
