import Foundation

public struct LargeFile: Codable, Identifiable, Sendable, Hashable {
    /// 홈 기준 경로(`~/…`). 스캔 결과 안에서 유일하다.
    public let id: String
    public let path: String
    public let name: String
    public let size: Int64
    public let modified: Date?

    public var url: URL { URL(fileURLWithPath: path) }
}

public struct LargeFileScanResult: Codable, Sendable {
    public var scannedAt: Date
    public var minimumSize: Int64
    public var files: [LargeFile]
    /// 권한이 없어 읽지 못한 폴더(`~/…`)
    public var unreadable: [String]

    public init(scannedAt: Date, minimumSize: Int64, files: [LargeFile], unreadable: [String]) {
        self.scannedAt = scannedAt
        self.minimumSize = minimumSize
        self.files = files
        self.unreadable = unreadable
    }

    public func file(id: String) -> LargeFile? { files.first { $0.id == id } }

    /// 휴지통으로 옮긴 파일을 목록에서 뺀다.
    public mutating func remove(ids: Set<String>) { files.removeAll { ids.contains($0.id) } }
}

/// 홈 폴더에서 큰 파일을 찾는다. `~/Library`, 음악 · TV 보관함, 숨김 폴더 · 파일, 패키지(.app 등) 안은 보지 않는다.
public struct LargeFileScanner: Sendable {
    public let home: URL
    /// 살펴볼 폴더(기본은 홈 폴더). 홈 폴더 안이어야 휴지통 이동이 허용된다.
    public let root: URL
    public let minimumSize: Int64
    public let excluded: [URL]

    public init(home: URL, root: URL? = nil, minimumSize: Int64 = 100 * 1_000_000, excluded: [URL]? = nil) {
        self.home = home.standardizedFileURL
        self.root = (root ?? home).standardizedFileURL
        self.minimumSize = minimumSize
        self.excluded = excluded ?? LargeFileScanner.defaultExcluded(home: self.home)
    }

    /// 기본으로 빼는 폴더: `~/Library`, 음악 · TV 앱 보관함.
    /// 보관함 안의 파일을 따로 지우면 보관함이 깨지고, 보관함 폴더는 macOS 권한 확인에서 오래 멈출 수 있다.
    public static func defaultExcluded(home: URL) -> [URL] {
        ["Library", "Music/Music", "Music/iTunes", "Movies/TV"].map { home.appendingPathComponent($0) }
    }

    /// 살펴볼 폴더로 고른 곳이 빼는 폴더(`excluded`)이거나 숨김 폴더 · 패키지, 또는 그 안이다.
    public struct SkippedRootError: LocalizedError {
        public let folder: String
        public var errorDescription: String? {
            "\(folder): ~/Library, 음악 · TV 보관함, 숨김 폴더, 패키지(.app · 사진 보관함 등) 안에서는 큰 파일을 찾지 않아요."
        }
    }

    /// 열거할 때 빼는 규칙은 `root` 아래에만 걸리므로, `root` 자신과 그 위(홈까지)는 여기서 본다.
    private var isSkippedRoot: Bool {
        guard let realRoot = PathGuard.realPath(root.path), let realHome = PathGuard.realPath(home.path) else { return false }
        if excluded.compactMap({ PathGuard.realPath($0.path) }).contains(where: { realRoot == $0 || realRoot.hasPrefix($0 + "/") }) {
            return true
        }
        guard realRoot.hasPrefix(realHome + "/") else { return false }
        var folder = URL(fileURLWithPath: realHome, isDirectory: true)
        for name in realRoot.dropFirst(realHome.count).split(separator: "/") {
            folder.appendPathComponent(String(name), isDirectory: true)
            let v = try? folder.resourceValues(forKeys: [.isPackageKey, .isHiddenKey])
            if v?.isPackage == true || v?.isHidden == true { return true }
        }
        return false
    }

    public func scan(
        progress: @Sendable (ScanProgress) -> Void = { _ in },
        isCancelled: @Sendable () -> Bool = { false }
    ) throws -> LargeFileScanResult {
        try scan(progress: progress, isCancelled: isCancelled, onEvent: { _ in })
    }

    /// macOS가 처음 읽을 때 접근을 허용할지 묻는 홈 폴더(데스크탑 · 문서 · 다운로드).
    /// 이 폴더에 들어가면 사용자가 답할 때까지 스캔이 멈춘다.
    public static func permissionPromptFolders(home: URL) -> [URL] {
        ["Desktop", "Documents", "Downloads"].map { home.standardizedFileURL.appendingPathComponent($0, isDirectory: true) }
    }

    /// `scan(progress:isCancelled:)`과 같고, 찾는 대로 `onEvent`로 넘긴다.
    /// 화면이 스캔이 끝나기 전에 줄을 늘려 가는 데 쓴다. 결과는 콜백이 없을 때와 같다.
    public func scan(
        progress: @Sendable (ScanProgress) -> Void = { _ in },
        isCancelled: @Sendable () -> Bool = { false },
        onEvent: @Sendable (LargeFileScanEvent) -> Void
    ) throws -> LargeFileScanResult {
        if isSkippedRoot { throw SkippedRootError(folder: tildePath(root, home: home)) }
        let keys: [URLResourceKey] = [.isRegularFileKey, .isDirectoryKey, .isSymbolicLinkKey,
                                      .totalFileAllocatedSizeKey, .fileAllocatedSizeKey, .fileSizeKey,
                                      .contentModificationDateKey]
        // 디스크에 적힌 표기로 견준다(대소문자만 다른 폴더도 빼려고). 없는 폴더는 적힌 그대로 둔다.
        let excludedPaths = Set(excluded.map {
            URL(fileURLWithPath: PathGuard.realPath($0.path) ?? $0.path).standardizedFileURL.path
        })
        let unreadableBox = UnreadableBox()
        guard let enumerator = FileManager.default.enumerator(
            at: root, includingPropertiesForKeys: keys,
            options: [.skipsHiddenFiles, .skipsPackageDescendants],
            errorHandler: { url, _ in unreadableBox.add(url); return true }
        ) else {
            return LargeFileScanResult(scannedAt: Date(), minimumSize: minimumSize, files: [], unreadable: [tildePath(root, home: home)])
        }

        var files: [LargeFile] = []
        var count = 0
        var lastTopLevel = ""
        for case let url as URL in enumerator {
            count += 1
            if count % 500 == 0 {
                if isCancelled() { throw CancellationError() }
            }
            if count % 250 == 0 { onEvent(.checked(count)) }
            if count % 5000 == 0 {
                progress(ScanProgress(fraction: -1, message: "\(lastTopLevel) 살펴보는 중 · 파일 \(count.formatted())개 확인 · 큰 파일 \(files.count)개"))
            }
            guard let v = try? url.resourceValues(forKeys: Set(keys)) else { continue }
            if v.isDirectory == true {
                if excludedPaths.contains(url.standardizedFileURL.path) { enumerator.skipDescendants() }
                if enumerator.level == 1 {
                    lastTopLevel = tildePath(url, home: home)
                    if !excludedPaths.contains(url.standardizedFileURL.path) { onEvent(.enteringFolder(url.standardizedFileURL)) }
                    progress(ScanProgress(fraction: -1, message: "\(lastTopLevel) 살펴보는 중 · 파일 \(count.formatted())개 확인 · 큰 파일 \(files.count)개"))
                }
                continue
            }
            guard v.isRegularFile == true, v.isSymbolicLink != true else { continue }
            let size = Int64(SizeCalculator.fileSize(v))
            guard size >= minimumSize else { continue }
            let file = LargeFile(id: tildePath(url, home: home), path: url.path, name: url.lastPathComponent,
                                 size: size, modified: v.contentModificationDate)
            files.append(file)
            onEvent(.found(file))
        }
        files.sort { $0.size > $1.size }
        let unreadable = unreadableBox.urls.map { tildePath($0, home: home) }.sorted()
        return LargeFileScanResult(scannedAt: Date(), minimumSize: minimumSize, files: files, unreadable: unreadable)
    }
}

/// 큰 파일 스캔 중에 일어나는 일(화면 표시용)
public enum LargeFileScanEvent: Sendable, Equatable {
    /// 살펴볼 폴더 바로 아래의 폴더에 들어간다(빼는 폴더는 오지 않는다)
    case enteringFolder(URL)
    /// 기준보다 큰 파일을 찾았다
    case found(LargeFile)
    /// 지금까지 확인한 항목 수(250개마다). 오래 오지 않으면 스캔이 어딘가에서 기다리는 중이다.
    case checked(Int)
}

final class UnreadableBox: @unchecked Sendable {
    private let lock = NSLock()
    private var _urls: [URL] = []
    func add(_ url: URL) { lock.lock(); _urls.append(url); lock.unlock() }
    var urls: [URL] { lock.lock(); defer { lock.unlock() }; return _urls }
}
