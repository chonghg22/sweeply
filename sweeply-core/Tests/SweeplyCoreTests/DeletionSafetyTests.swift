import Foundation
import Testing
@testable import SweeplyCore

/// 다른 사람의 맥에서 엉뚱한 것을 지울 수 있는 경우들. 모두 임시 폴더 안에서만 돈다.
@Suite("삭제 안전 (다른 맥의 특이한 구성)")
struct DeletionSafetyTests {
    /// `~/.cache`나 `~/Library/Logs`가 문서 폴더를 가리키는 링크인 맥.
    /// 링크로 된 정크 루트를 따라가면 문서 폴더 안을 "캐시"로 보고 지우게 된다.
    @Test func 링크로_된_정크_루트_안은_스캔도_정리도_하지_않는다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let fm = FileManager.default
        try fm.removeItem(at: loc.dotCache)
        try fm.removeItem(at: loc.logs)
        let projects = try t.dir("home/Documents/Projects")
        try t.file("home/Documents/Projects/app/src/main.swift")
        try t.file("home/Documents/Projects/site/index.html")
        let notes = try t.dir("home/Documents/Notes")
        try t.file("home/Documents/Notes/2025/diary.txt")
        try t.symlink("home/.cache", to: projects)
        try t.symlink("home/Library/Logs", to: notes)
        let before = snapshot(t.url.appendingPathComponent("home/Documents"))

        let result = try JunkScanner(locations: loc).scan()
        #expect(!result.items.contains { $0.id.hasPrefix("developerCaches:~/.cache") }, "\(result.items.map(\.id))")
        #expect(!result.items.contains { $0.category == .logs }, "\(result.items.map(\.id))")

        // 고를 수 있는 것을 모두 골라 정리해도 문서 폴더는 그대로다
        let cleaner = Cleaner(locations: loc, trasher: ForbiddenTrasher())
        _ = cleaner.clean(itemIDs: Set(result.items.filter(\.isRemovable).map(\.id)), in: result)
        #expect(snapshot(t.url.appendingPathComponent("home/Documents")) == before)

        // 링크 경로를 직접 넣은(조작된) 결과도 거부한다
        let evil = JunkItem(id: "evil", category: .developerCaches, name: "evil", displayPath: "~/.cache", safety: .safe,
                            note: nil, size: 1, fileCount: 1,
                            targets: [loc.dotCache.appendingPathComponent("app").path,
                                      loc.logs.appendingPathComponent("2025").path])
        let report = cleaner.clean(itemIDs: ["evil"], in: JunkScanResult(scannedAt: Date(), items: [evil], unreadable: []))
        #expect(report.processedCount == 0)
        #expect(report.skippedCount == 2)
        #expect(snapshot(t.url.appendingPathComponent("home/Documents")) == before)
    }

    /// 캐시 폴더 안에 다른 볼륨(디스크 이미지 · 네트워크 드라이브)이 붙어 있는 맥.
    /// 폴더를 통째로 지우면 붙은 볼륨 안의 파일까지 지워진다.
    @Test func 캐시_안에_붙은_다른_볼륨은_지우지_않는다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        try t.file("home/Library/Caches/com.mount.app/inner/regular.bin", bytes: 5_000)
        // (가) 지울 폴더 깊은 곳에 붙은 볼륨
        let nested = try DiskImage(in: t, name: "nested", mountAt: "home/Library/Caches/com.mount.app/inner/mnt")
        defer { nested.detach() }
        try Data("볼륨 안의 파일".utf8).write(to: nested.mountPoint.appendingPathComponent("keep.txt"))
        // (나) 지울 항목 자체가 볼륨이 붙은 자리
        try t.dir("home/Library/Caches/com.mount2.app")
        let direct = try DiskImage(in: t, name: "direct", mountAt: "home/Library/Caches/com.mount2.app/mnt")
        defer { direct.detach() }
        try Data("볼륨 안의 파일".utf8).write(to: direct.mountPoint.appendingPathComponent("keep.txt"))
        #expect(DiskImage.device(of: nested.mountPoint) != DiskImage.device(of: loc.caches))

        let result = try JunkScanner(locations: loc).scan()
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/com.mount.app", "userCaches:~/Library/Caches/com.mount2.app"],
                   in: result)

        #expect(FileManager.default.fileExists(atPath: nested.mountPoint.appendingPathComponent("keep.txt").path))
        #expect(FileManager.default.fileExists(atPath: direct.mountPoint.appendingPathComponent("keep.txt").path))
        #expect(report.skippedCount == 2, "\(report.skipped)")
        #expect(report.skipped.allSatisfy { $0.reason.contains("다른 볼륨") }, "\(report.skipped)")
    }

    /// 스캔에 나온 폴더 자체가 볼륨이 붙은 자리인 맥. 지울 대상은 그 볼륨 안의 항목이라 부모와 볼륨이 같다.
    @Test func 캐시_폴더_자체에_붙은_다른_볼륨은_지우지_않는다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let image = try DiskImage(in: t, name: "whole", mountAt: "home/Library/Caches/com.mount.app")
        defer { image.detach() }
        let file = image.mountPoint.appendingPathComponent("keep.txt")
        let nested = image.mountPoint.appendingPathComponent("folder/keep.txt")
        let link = image.mountPoint.appendingPathComponent("link")
        try FileManager.default.createDirectory(at: nested.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data("볼륨 안의 파일".utf8).write(to: file)
        try Data("볼륨 안의 파일".utf8).write(to: nested)
        try FileManager.default.createSymbolicLink(at: link, withDestinationURL: file)

        let result = try JunkScanner(locations: loc).scan()
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/com.mount.app"], in: result)

        #expect(FileManager.default.fileExists(atPath: file.path))
        #expect(FileManager.default.fileExists(atPath: nested.path))
        #expect((try? FileManager.default.destinationOfSymbolicLink(atPath: link.path)) != nil)
        #expect(report.processedCount == 0)
        #expect(report.skipped.contains { $0.reason.contains("다른 볼륨") }, "\(report.skipped)")
    }

    /// 대소문자를 구분하지 않는 볼륨에서 폴더 이름의 표기만 다른 맥.
    /// "주의" 폴더가 "안전" 사용자 캐시로도 나오면 고르지 않아도 지워진다.
    @Test func 표기만_다른_주의_폴더가_안전_캐시로_또_나오지_않는다() throws {
        let t = try TempDir()
        try t.file("home/Library/Caches/homebrew/downloads/pkg.tar.gz", bytes: 30_000)
        try t.file("home/Library/Caches/google/chrome/blob", bytes: 30_000)
        try t.file("home/Library/Caches/google/other/blob", bytes: 30_000)
        try #require(t.exists("home/Library/Caches/Homebrew"), "대소문자를 구분하지 않는 볼륨이어야 한다")
        let result = try JunkScanner(locations: UserLocations(home: t.url.appendingPathComponent("home"), applicationFolders: [])).scan()

        #expect(result.item(id: "developerCaches:homebrew")?.safety == .caution)
        #expect(result.item(id: "userCaches:~/Library/Caches/homebrew") == nil, "\(result.items.map(\.id))")
        let google = try #require(result.item(id: "userCaches:~/Library/Caches/google"))
        #expect(google.targets.map { ($0 as NSString).lastPathComponent } == ["other"])
    }

    /// 빼는 캐시 폴더(iCloud · 계정 등)는 이름의 표기가 달라도 뺀다. 나오면 "안전"이라 기본으로 지워진다.
    @Test func 표기만_다른_빼는_캐시_폴더도_뺀다() throws {
        let t = try TempDir()
        try t.file("home/Library/Caches/cloudkit/db")
        try t.file("home/Library/Caches/com.apple.Bird/db")
        try t.file("home/Library/Caches/com.example.app/data.bin")
        let loc = UserLocations(home: t.url.appendingPathComponent("home"), applicationFolders: [])
        let result = try JunkScanner(locations: loc).scan()
        #expect(result.items.map(\.id) == ["userCaches:~/Library/Caches/com.example.app"])
    }

    /// Finder 별칭은 심볼릭 링크가 아니라 보통 파일이다. 별칭만 지우고 원본은 그대로 둔다.
    @Test func Finder_별칭은_별칭만_지우거나_옮긴다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let outside = try t.dir("outside/folder")
        try t.file("outside/folder/keep.txt")
        let bookmark = try outside.bookmarkData(options: .suitableForBookmarkFile, includingResourceValuesForKeys: nil, relativeTo: nil)
        let cached = loc.caches.appendingPathComponent("com.example.app/alias")
        let download = try t.dir("home/Downloads").appendingPathComponent("alias")
        for alias in [cached, download] {
            try URL.writeBookmarkData(bookmark, to: alias)
            try #require(try alias.resourceValues(forKeys: [.isAliasFileKey]).isAliasFile == true)
        }
        let before = snapshot(t.url.appendingPathComponent("outside"))

        let result = try JunkScanner(locations: loc).scan()
        let trasher = FakeTrasher(trashDir: t.url.appendingPathComponent("FakeTrash"))
        let cleaner = Cleaner(locations: loc, trasher: trasher)
        let report = cleaner.clean(itemIDs: ["userCaches:~/Library/Caches/com.example.app"], in: result)
        #expect(report.skippedCount == 0, "\(report.skipped)")
        #expect(cleaner.remove([download], mode: .moveToTrash).processedCount == 1)

        #expect(!t.exists("home/Library/Caches/com.example.app/alias"))
        #expect(!t.exists("home/Downloads/alias"))
        #expect(snapshot(t.url.appendingPathComponent("outside")) == before)
    }

    @Test func 스캔_뒤_폴더가_링크로_바뀌면_지우지_않는다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let result = try JunkScanner(locations: loc).scan()

        // 스캔과 정리 사이에 캐시 폴더가 문서 폴더를 가리키는 링크로 바뀐다.
        // 문서 폴더에 스캔 때와 같은 이름의 항목을 둔다.
        let docs = t.url.appendingPathComponent("home/Documents")
        try t.file("home/Documents/data.bin", bytes: 20_000)
        try t.file("home/Documents/sub/more.bin", bytes: 10_000)
        try FileManager.default.moveItem(at: loc.caches.appendingPathComponent("com.example.app"),
                                         to: t.url.appendingPathComponent("moved-aside"))
        try t.symlink("home/Library/Caches/com.example.app", to: docs)
        // 정리할 파일 하나는 문서 파일을 가리키는 링크로 바뀐다
        try FileManager.default.removeItem(at: loc.logs.appendingPathComponent("loose.log"))
        try t.symlink("home/Library/Logs/loose.log", to: docs.appendingPathComponent("important.txt"))
        let before = snapshot(docs)

        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/com.example.app", "logs:~/Library/Logs/loose.log"], in: result)

        #expect(snapshot(docs) == before)
        #expect(report.skippedCount == 2, "\(report.skipped)") // 링크 너머의 data.bin, sub
        #expect(!t.exists("home/Library/Logs/loose.log")) // 링크만 지웠다
    }

    @Test func 폴더_깊은_곳의_링크와_하드_링크는_바깥을_건드리지_않는다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let outside = try t.dir("outside")
        let marker = try t.file("outside/marker.txt", bytes: 3_000)
        try t.file("outside/dir/nested.txt")
        try t.symlink("home/Library/Caches/com.deep.app/a/b/to-outside", to: outside.appendingPathComponent("dir"))
        try t.symlink("home/Library/Caches/com.deep.app/a/to-marker", to: marker)
        try t.hardlink("home/Library/Caches/com.deep.app/a/hard.txt", to: marker)
        let before = snapshot(outside)

        let result = try JunkScanner(locations: loc).scan()
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/com.deep.app"], in: result)

        #expect(report.skippedCount == 0, "\(report.skipped)")
        #expect(!t.exists("home/Library/Caches/com.deep.app/a"))
        #expect(snapshot(outside) == before)
    }

    @Test func 휴지통_이동은_심볼릭_링크를_옮기지_않는다() throws {
        let t = try TempDir()
        let loc = UserLocations(home: try t.dir("home"), applicationFolders: [])
        let outside = try t.file("outside/movie.mov", bytes: 5_000)
        let link = try t.symlink("home/Downloads/movie-link.mov", to: outside)
        let trasher = FakeTrasher(trashDir: t.url.appendingPathComponent("FakeTrash"))
        let report = Cleaner(locations: loc, trasher: trasher).remove([link], mode: .moveToTrash)
        #expect(report.processedCount == 0)
        #expect(report.skippedCount == 1)
        #expect(trasher.moved.isEmpty)
        #expect(t.exists("home/Downloads/movie-link.mov"))
        #expect(t.exists("outside/movie.mov"))
    }

    @Test func 대소문자를_구분하는_볼륨에서_이름이_비슷한_폴더는_따로_다룬다() throws {
        let t = try TempDir()
        let image = try DiskImage(in: t, name: "cs", fileSystem: "Case-sensitive APFS", mountAt: "cs")
        defer { image.detach() }
        let home = image.mountPoint.appendingPathComponent("home")
        let fm = FileManager.default
        for (rel, text) in [("Library/Caches/Foo/a.bin", "큰 F"), ("Library/Caches/foo/b.bin", "작은 f"),
                            ("Documents/keep.txt", "문서"), ("documents/also-keep.txt", "다른 문서")] {
            let url = home.appendingPathComponent(rel)
            try fm.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try Data(text.utf8).write(to: url)
        }
        let loc = UserLocations(home: home, applicationFolders: [])
        let result = try JunkScanner(locations: loc).scan()
        #expect(result.item(id: "userCaches:~/Library/Caches/Foo") != nil)
        #expect(result.item(id: "userCaches:~/Library/Caches/foo") != nil)

        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/Foo"], in: result)
        #expect(report.processedCount == 1, "\(report.skipped)")
        #expect(!fm.fileExists(atPath: home.appendingPathComponent("Library/Caches/Foo/a.bin").path))
        #expect(fm.fileExists(atPath: home.appendingPathComponent("Library/Caches/foo/b.bin").path))

        // 대소문자만 다른 "documents"도 보호 폴더로 본다(더 조심하는 쪽)
        let trash = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .remove([home.appendingPathComponent("documents")], mode: .moveToTrash)
        #expect(trash.processedCount == 0)
        #expect(fm.fileExists(atPath: home.appendingPathComponent("documents/also-keep.txt").path))
    }
}
