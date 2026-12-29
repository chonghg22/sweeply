import Foundation
import Testing
@testable import SweeplyCore

@Suite("정리 · 휴지통 이동 (임시 폴더에서만)")
struct CleanerTests {
    @Test func 고른_항목의_내용만_지우고_폴더는_남긴다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let result = try JunkScanner(locations: loc).scan()
        let cleaner = Cleaner(locations: loc, trasher: ForbiddenTrasher())
        let ids: Set<String> = ["userCaches:~/Library/Caches/com.example.app", "browserCaches:chrome", "logs:~/Library/Logs/loose.log"]
        let expectedFreed = ids.compactMap { result.item(id: $0)?.size }.reduce(0, +)

        let report = cleaner.clean(itemIDs: ids, in: result)

        #expect(report.skippedCount == 0)
        #expect(report.freedBytes == expectedFreed)
        #expect(!t.exists("home/Library/Caches/com.example.app/data.bin"))
        #expect(!t.exists("home/Library/Caches/com.example.app/sub"))
        #expect(t.exists("home/Library/Caches/com.example.app")) // 폴더 자체는 남는다
        #expect(!t.exists("home/Library/Caches/Google/Chrome/Default"))
        #expect(t.exists("home/Library/Caches/Google/Chrome-headless/tmp")) // 고르지 않은 것은 그대로
        #expect(!t.exists("home/Library/Logs/loose.log"))
        #expect(t.exists("home/Library/Logs/ExampleApp/today.log"))
        #expect(t.exists("home/Library/Caches/Homebrew/downloads/pkg.tar.gz"))
        #expect(t.exists("home/.Trash/old-photo.jpg"))
        #expect(t.exists("home/Documents/important.txt"))
    }

    @Test func 휴지통_비우기() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let result = try JunkScanner(locations: loc).scan()
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher()).clean(itemIDs: ["trash:~/.Trash"], in: result)
        #expect(report.processedCount == 1)
        #expect(!t.exists("home/.Trash/old-photo.jpg"))
        #expect(t.exists("home/.Trash"))
    }

    @Test func 모르는_ID와_안내_항목은_건너뛴다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let result = try JunkScanner(locations: loc).scan()
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["docker:data", "userCaches:~/Library/Caches/없는폴더"], in: result)
        #expect(report.processedCount == 0)
        #expect(report.skippedCount == 2)
        #expect(t.exists("home/Library/Containers/com.docker.docker/Data/vms/disk.raw"))
    }

    @Test func 조작된_스캔_결과의_바깥_경로는_지우지_않는다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let docs = t.url.appendingPathComponent("home/Documents/important.txt")
        let evil = JunkItem(id: "evil", category: .userCaches, name: "evil", displayPath: "~", safety: .safe, note: nil,
                            size: 1, fileCount: 1,
                            targets: [docs.path, loc.home.path, loc.caches.path, loc.library.path, "/", "/Applications",
                                      loc.caches.path + "/../../Documents/important.txt"])
        let result = JunkScanResult(scannedAt: Date(), items: [evil], unreadable: [])
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher()).clean(itemIDs: ["evil"], in: result)
        #expect(report.processedCount == 0)
        #expect(report.skippedCount == 7)
        #expect(t.exists("home/Documents/important.txt"))
        #expect(t.exists("home/Library/Caches/com.example.app/data.bin"))
    }

    @Test func 캐시_안의_심볼릭_링크는_링크만_지운다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let precious = try t.file("home/Documents/precious/photo.jpg", bytes: 5_000)
        try t.file("home/Library/Caches/com.linky.app/real.bin", bytes: 5_000)
        try t.symlink("home/Library/Caches/com.linky.app/to-docs", to: precious.deletingLastPathComponent())
        try t.symlink("home/Library/Caches/com.example.app/to-photo", to: precious)
        let result = try JunkScanner(locations: loc).scan()
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/com.linky.app", "userCaches:~/Library/Caches/com.example.app"], in: result)
        #expect(report.skippedCount == 0, "\(report.skipped)")
        #expect(!t.exists("home/Library/Caches/com.linky.app/to-docs"))
        #expect(!t.exists("home/Library/Caches/com.example.app/to-photo"))
        #expect(t.exists("home/Documents/precious/photo.jpg"))
        #expect(t.exists("home/Documents/precious"))
    }

    @Test func 지울_수_없는_항목은_건너뛰고_센다() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        try t.file("home/Library/Caches/com.locked.app/inner/file.bin", bytes: 5_000)
        let result = try JunkScanner(locations: loc).scan()
        // inner 폴더를 쓰기 금지로 잠근다 → inner 안의 파일을 지울 수 없다
        let inner = t.url.appendingPathComponent("home/Library/Caches/com.locked.app/inner")
        #expect(chmod(inner.path, 0o555) == 0)
        defer { _ = chmod(inner.path, 0o755) }
        let report = Cleaner(locations: loc, trasher: ForbiddenTrasher())
            .clean(itemIDs: ["userCaches:~/Library/Caches/com.locked.app", "userCaches:~/Library/Caches/com.example.app"], in: result)
        #expect(report.skippedCount == 1)
        #expect(report.skipped.first?.path == "~/Library/Caches/com.locked.app/inner")
        #expect(report.processedCount == 2)
        #expect(t.exists("home/Library/Caches/com.locked.app/inner/file.bin"))
    }

    @Test func 정크_삭제는_허용_루트_밖을_거부() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let cleaner = Cleaner(locations: loc, trasher: ForbiddenTrasher())
        let report = cleaner.remove([t.url.appendingPathComponent("home/Documents/important.txt"),
                                     loc.caches, loc.trash, loc.home], mode: .delete)
        #expect(report.processedCount == 0)
        #expect(report.skippedCount == 4)
        #expect(t.exists("home/Documents/important.txt"))
    }

    @Test func 휴지통_이동은_보호_폴더와_홈을_거부() throws {
        let t = try TempDir()
        let loc = try makeFakeHome(t)
        let trasher = FakeTrasher(trashDir: t.url.appendingPathComponent("FakeTrash"))
        let cleaner = Cleaner(locations: loc, trasher: trasher)
        let report = cleaner.remove([loc.home, loc.home.appendingPathComponent("Documents"), loc.library, loc.caches,
                                     t.url.appendingPathComponent("FakeTrash")], mode: .moveToTrash)
        #expect(report.processedCount == 0)
        #expect(report.skippedCount == 5)
        #expect(trasher.moved.isEmpty)
    }
}

@Suite("큰 파일")
struct LargeFileTests {
    @Test func 기준_이상_파일만_찾고_Library_숨김_패키지는_뺀다() throws {
        let t = try TempDir()
        let home = try t.dir("home")
        try t.file("home/Downloads/movie.mov", bytes: 2_000_000)
        try t.file("home/Documents/deep/nested/disk.img", bytes: 3_000_000)
        try t.file("home/Documents/small.txt", bytes: 10_000)
        try t.file("home/Library/huge-cache.bin", bytes: 3_000_000)
        try t.file("home/Music/Music/Media.localized/song.m4a", bytes: 3_000_000)
        try t.file("home/Music/own-recording.wav", bytes: 1_500_000)
        try t.file("home/.hidden/big.bin", bytes: 3_000_000)
        try t.file("home/Documents/.secret-big.bin", bytes: 3_000_000)
        try t.file("home/Applications/Thing.app/Contents/Resources/big.dat", bytes: 3_000_000)
        try t.symlink("home/Documents/link-to-big", to: t.url.appendingPathComponent("home/Library/huge-cache.bin"))

        let result = try LargeFileScanner(home: home, minimumSize: 1_000_000).scan()
        let ids = result.files.map(\.id)
        #expect(ids == ["~/Documents/deep/nested/disk.img", "~/Downloads/movie.mov", "~/Music/own-recording.wav"]) // 큰 순
        #expect(result.files[0].size >= 3_000_000)
        #expect(result.files[0].modified != nil)

        let data = try JSONEncoder().encode(result)
        #expect(try JSONDecoder().decode(LargeFileScanResult.self, from: data).files == result.files)
    }

    /// 홈 전체를 볼 때 빼는 곳은 그 폴더를 바로 골라도 보지 않는다.
    @Test(arguments: ["Library", "Library/Mail", "Music/Music/Media", "Movies/Tool.app", "Movies/Tool.app/Contents",
                      ".Trash", ".hidden/sub"])
    func 빼는_폴더를_바로_고르면_거부한다(folder: String) throws {
        let t = try TempDir()
        let home = try t.dir("home")
        for rel in ["Library/Mail/big.db", "Music/Music/Media/big.m4a", "Movies/Tool.app/Contents/big.bin",
                    ".Trash/big.mov", ".hidden/sub/big.bin"] {
            try t.file("home/" + rel, bytes: 2_000_000)
        }
        #expect(throws: LargeFileScanner.SkippedRootError.self) {
            try LargeFileScanner(home: home, root: home.appendingPathComponent(folder), minimumSize: 1_000_000).scan()
        }
        // 그 위의 보통 폴더는 그대로 살펴본다
        #expect(try LargeFileScanner(home: home, root: home.appendingPathComponent("Movies"), minimumSize: 1_000_000).scan().files.isEmpty)
    }

    /// 대소문자를 구분하지 않는 볼륨에서 보관함 폴더의 표기만 다른 맥.
    @Test(arguments: ["", "Music"])
    func 표기만_다른_빼는_폴더도_훑지_않는다(folder: String) throws {
        let t = try TempDir()
        let home = try t.dir("home")
        try t.file("home/Music/itunes/song.m4a", bytes: 2_000_000)
        try t.file("home/Music/own.wav", bytes: 2_000_000)
        try #require(t.exists("home/Music/iTunes"), "대소문자를 구분하지 않는 볼륨이어야 한다")
        let root = folder.isEmpty ? home : home.appendingPathComponent(folder)
        #expect(try LargeFileScanner(home: home, root: root, minimumSize: 1_000_000).scan().files.map(\.id) == ["~/Music/own.wav"])
    }

    @Test func 고른_파일을_휴지통으로_옮긴다() throws {
        let t = try TempDir()
        let loc = UserLocations(home: try t.dir("home"), applicationFolders: [])
        try t.file("home/Downloads/movie.mov", bytes: 2_000_000)
        try t.file("home/Downloads/keep.mov", bytes: 2_000_000)
        let result = try LargeFileScanner(home: loc.home, minimumSize: 1_000_000).scan()
        let trasher = FakeTrasher(trashDir: t.url.appendingPathComponent("FakeTrash"))
        let report = Cleaner(locations: loc, trasher: trasher)
            .moveToTrash(fileIDs: ["~/Downloads/movie.mov", "~/Downloads/없는파일"], in: result)
        #expect(report.processedCount == 1)
        #expect(report.skippedCount == 1)
        #expect(report.freedBytes == 0)
        #expect(report.trashedBytes >= 2_000_000)
        #expect(!t.exists("home/Downloads/movie.mov"))
        #expect(t.exists("home/Downloads/keep.mov"))
        #expect(trasher.moved.map(\.lastPathComponent) == ["movie.mov"])
        let trashed = try FileManager.default.contentsOfDirectory(atPath: trasher.trashDir.path)
        #expect(trashed.count == 1 && trashed[0].hasSuffix("movie.mov"))
    }
}
