import Foundation
import Testing
@testable import SweeplyMCP

@Suite("프로토콜")
struct ProtocolTests {
    // MARK: 이전 규격(initialize)

    @Test func 초기화_요청한_버전을_그대로() throws {
        let h = try FakeHome()
        for version in MCPServer.legacyVersions {
            let response = try h.initialize(version: version)
            #expect(response["result"]?["protocolVersion"]?.stringValue == version)
        }
    }

    @Test func 초기화_모르는_버전이면_지원하는_최신으로() throws {
        let h = try FakeHome()
        let response = try h.initialize(version: "2099-01-01")
        #expect(response["result"]?["protocolVersion"]?.stringValue == MCPServer.legacyVersions[0])
        let result = try #require(response["result"])
        #expect(result["serverInfo"]?["name"]?.stringValue == "sweeply")
        #expect(result["capabilities"]?["tools"] != nil)
        // 모델용 지침: 미리보기를 보여 주고 동의를 받을 것, 주의 항목은 명시적으로 원할 때만
        let instructions = try #require(result["instructions"]?.stringValue)
        #expect(instructions.contains("Show that preview to the user"))
        #expect(instructions.contains("explicit consent"))
        #expect(instructions.contains("allow_caution: true only"))
    }

    @Test func 초기화_버전이_없으면_인자_오류() throws {
        let h = try FakeHome()
        let response = try h.request("initialize", ["capabilities": [:]])
        #expect(response["error"]?["code"] == .int(-32602))
    }

    @Test func 초기화_전_요청은_거부하고_ping은_받는다() throws {
        let h = try FakeHome()
        #expect(try h.request("tools/list")["error"]?["code"] == .int(-32602))
        #expect(try h.request("ping")["result"] == [:])
        _ = try h.initialize()
        #expect(try h.request("tools/list")["result"]?["tools"]?.arrayValue?.count == 8)
    }

    @Test func 알림에는_답하지_않는다() throws {
        let h = try FakeHome()
        #expect(h.server.handleLine(#"{"jsonrpc":"2.0","method":"notifications/initialized"}"#) == nil)
        #expect(h.server.handleLine(#"{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":3}}"#) == nil)
        #expect(h.server.handleLine(#"{"jsonrpc":"2.0","method":"notifications/unknown"}"#) == nil)
        // 클라이언트가 보낸 응답도 무시한다
        #expect(h.server.handleLine(#"{"jsonrpc":"2.0","id":7,"result":{}}"#) == nil)
    }

    // MARK: 지금 규격(요청마다 _meta)

    @Test func 지금_규격_discover() throws {
        let h = try FakeHome()
        let result = try #require(try h.request("server/discover", modern: true)["result"])
        #expect(result["resultType"] == "complete")
        #expect(result["supportedVersions"]?.arrayValue?.first == "2026-07-28")
        #expect(result["capabilities"]?["tools"] != nil)
        #expect(result["ttlMs"]?.intValue != nil)
        #expect(result["cacheScope"] == "public")
        #expect(result["_meta"]?["io.modelcontextprotocol/serverInfo"]?["name"] == "sweeply")
        #expect(result["instructions"]?.stringValue?.isEmpty == false)
    }

    @Test func 지금_규격_초기화_없이_목록과_호출() throws {
        let h = try FakeHome()
        let list = try #require(try h.request("tools/list", modern: true)["result"])
        #expect(list["resultType"] == "complete")
        #expect(list["cacheScope"] == "public")
        #expect(list["tools"]?.arrayValue?.count == 8)
        let call = try h.call("get_disk_status", modern: true)
        #expect(call["isError"] == false)
        #expect(call["resultType"] == "complete")
    }

    @Test func 지원하지_않는_버전() throws {
        let h = try FakeHome()
        let line = #"{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"1900-01-01","io.modelcontextprotocol/clientCapabilities":{}}}}"#
        let response = try JSONValue.parse(try #require(h.server.handleLine(line)))
        #expect(response["error"]?["code"] == .int(-32022))
        #expect(response["error"]?["data"]?["requested"] == "1900-01-01")
        #expect(response["error"]?["data"]?["supported"]?.arrayValue?.contains("2026-07-28") == true)
    }

    @Test func 지금_규격_필수_meta가_없으면_인자_오류() throws {
        let h = try FakeHome()
        let line = #"{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28"}}}"#
        let response = try JSONValue.parse(try #require(h.server.handleLine(line)))
        #expect(response["error"]?["code"] == .int(-32602))
    }

    // MARK: 목록

    @Test func 도구_목록과_주석() throws {
        let h = try FakeHome()
        _ = try h.initialize()
        let tools = try #require(try h.request("tools/list")["result"]?["tools"]?.arrayValue)
        let names = tools.compactMap { $0["name"]?.stringValue }
        #expect(names == ["get_disk_status", "scan_junk", "find_large_files", "list_apps", "get_app_removal_plan",
                          "clean_junk", "move_files_to_trash", "uninstall_app"])
        for tool in tools {
            let name = tool["name"]!.stringValue!
            let annotations = try #require(tool["annotations"])
            #expect(tool["inputSchema"]?["type"] == "object")
            #expect(tool["outputSchema"]?["type"] == "object")
            #expect(tool["description"]?.stringValue?.isEmpty == false)
            if ToolDefinitions.readOnlyNames.contains(name) {
                #expect(annotations["readOnlyHint"] == true, "\(name)")
            } else {
                #expect(annotations["readOnlyHint"] == false, "\(name)")
                #expect(annotations["destructiveHint"] == true, "\(name)")
                // 지우는 도구는 경로 인자가 없다
                let properties = tool["inputSchema"]?["properties"]?.objectKeys ?? []
                #expect(!properties.contains { $0.contains("path") || $0 == "folder" }, "\(name)")
                #expect(properties.contains("confirm_token"))
            }
        }
        // 같은 목록을 늘 같은 순서로
        #expect(try h.request("tools/list")["result"]?["tools"] == .array(tools))
        // 페이지 표시를 주면 모르는 표시
        #expect(try h.request("tools/list", ["cursor": "abc"])["error"]?["code"] == .int(-32602))
    }

    // MARK: 오류

    @Test func 잘못된_메시지() throws {
        let h = try FakeHome()
        func error(_ line: String) throws -> Int64? {
            try JSONValue.parse(try #require(h.server.handleLine(line)))["error"]?["code"]?.intValue
        }
        #expect(try error("not json") == -32700)
        #expect(try error("[]") == -32600)
        #expect(try error(#"{"jsonrpc":"1.0","id":1,"method":"ping"}"#) == -32600)
        #expect(try error(#"{"jsonrpc":"2.0","id":null,"method":"ping"}"#) == -32600)
        #expect(try error(#"{"jsonrpc":"2.0","id":1}"#) == -32600)
        _ = try h.initialize()
        #expect(try error(#"{"jsonrpc":"2.0","id":1,"method":"resources/list"}"#) == -32601)
        #expect(try error(#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"rm_rf"}}"#) == -32602)
        #expect(try error(#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"arguments":{}}}"#) == -32602)
        #expect(try error(#"{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"scan_junk","arguments":[1]}}"#) == -32602)
        #expect(try error(#"{"jsonrpc":"2.0","id":"x","method":"tools/call","params":"oops"}"#) == -32602)
    }

    @Test func 도구_인자가_틀리면_도구_오류로() throws {
        let h = try FakeHome()
        _ = try h.initialize()
        // 규격: 입력 검사 오류는 모델이 고칠 수 있게 isError 결과로 돌려준다
        #expect(try h.errorText("scan_junk", ["limit": "many"]).contains("limit must be an integer"))
        #expect(try h.errorText("scan_junk", ["limit": 0]).contains("between"))
        #expect(try h.errorText("scan_junk", ["path": "/"]).contains("Unknown argument"))
        #expect(try h.errorText("scan_junk", ["category": "everything"]).contains("category must be one of"))
        #expect(try h.errorText("clean_junk", ["scan_id": "junk_x"]).contains("Missing required argument: item_ids"))
        #expect(try h.errorText("clean_junk", ["scan_id": "junk_x", "item_ids": [1]]).contains("only strings"))
        #expect(try h.errorText("clean_junk", ["scan_id": "junk_x", "item_ids": ["a"], "paths": ["/"]]).contains("Unknown argument"))
        #expect(try h.errorText("find_large_files", ["folder": "/"]).contains("inside the home folder"))
        #expect(try h.errorText("find_large_files", ["folder": "~/../.."]).contains(".."))
        #expect(try h.errorText("find_large_files", ["folder": "~/Library"]).contains("Library"))
        #expect(try h.errorText("find_large_files", ["folder": "~/library/caches"]).contains("Library"))
    }

    // MARK: JSON

    @Test func JSON_한_줄로_쓰고_다시_읽는다() throws {
        let value: JSONValue = ["a": "줄\n바꿈 \"따옴표\" \\ \u{1}", "b": [1, .double(2.5), true, .null], "c": ["d": [:]]]
        let line = value.serialized
        #expect(!line.contains("\n"))
        #expect(try JSONValue.parse(line) == value)
        #expect(value.objectKeys == ["a", "b", "c"])
    }
}
