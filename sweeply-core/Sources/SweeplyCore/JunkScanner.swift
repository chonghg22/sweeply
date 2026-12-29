import Foundation

/// 정크 분류를 모두 스캔한다. 읽기만 한다.
public struct JunkScanner: Sendable {
    public let locations: UserLocations
    /// 사용자 캐시에서 빼는 폴더 이름(iCloud · 계정 관련, 자기 자신 등)
    public var excludedCacheNames: Set<String>
    let simctl: (any Simctl)?

    public static let defaultExcludedCacheNames: Set<String> = [
        "CloudKit", "com.apple.bird", "com.apple.cloudd", "com.apple.akd", "FamilyCircle",
        "com.apple.HomeKit", "com.apple.homed", "com.apple.containermanagerd", "com.apple.ap.adprivacyd",
        "com.apple.findmy.fmipcore", "com.apple.icloud.fmfd", "com.apple.nsurlsessiond",
        AppIdentity.bundleIdentifier,
    ]

    public init(locations: UserLocations, excludedCacheNames: Set<String> = JunkScanner.defaultExcludedCacheNames,
                simctl: (any Simctl)? = nil) {
        self.locations = locations
        self.excludedCacheNames = excludedCacheNames
        self.simctl = simctl ?? (locations.home == UserLocations.current.home ? SystemSimctl() : nil)
    }

    struct Candidate {
        var id: String
        var category: JunkCategory
        var name: String
        var displayURL: URL
        var safety: Safety
        var note: String?
        var targets: [URL]
        /// 크기를 잴 경로(보통 targets와 같다. Docker처럼 지우지 않는 항목은 따로 둔다)
        var measureURLs: [URL]
    }

    struct Definition {
        var key: String
        var name: String
        var paths: [URL]
        var safety: Safety
        var note: String?
    }

    // MARK: - 정의

    func browserDefinitions() -> [Definition] {
        let c = locations.caches
        let note = "브라우저를 닫은 뒤 정리하면 좋습니다. 방문 기록 · 쿠키 · 로그인은 지우지 않습니다."
        return [
            Definition(key: "chrome", name: "Chrome", paths: [c.appendingPathComponent("Google/Chrome"), c.appendingPathComponent("com.google.Chrome")], safety: .safe, note: note),
            Definition(key: "edge", name: "Edge", paths: [c.appendingPathComponent("Microsoft Edge"), c.appendingPathComponent("com.microsoft.edgemac")], safety: .safe, note: note),
            Definition(key: "firefox", name: "Firefox", paths: [c.appendingPathComponent("Firefox"), c.appendingPathComponent("org.mozilla.firefox")], safety: .safe, note: note),
            Definition(key: "safari", name: "Safari", paths: [c.appendingPathComponent("com.apple.Safari"), locations.safariContainerCaches], safety: .safe, note: note),
        ]
    }

    func developerDefinitions() -> [Definition] {
        let c = locations.caches
        return [
            Definition(key: "npm", name: "npm 캐시", paths: [locations.npmCache], safety: .caution, note: "npm 패키지를 다음 설치 때 다시 내려받습니다."),
            Definition(key: "homebrew", name: "Homebrew 내려받기", paths: [c.appendingPathComponent("Homebrew")], safety: .caution, note: "brew 설치 · 업그레이드 때 파일을 다시 내려받습니다."),
            Definition(key: "pip", name: "pip 캐시", paths: [c.appendingPathComponent("pip")], safety: .caution, note: "Python 패키지를 다시 내려받습니다."),
            Definition(key: "pnpm", name: "pnpm 캐시", paths: [c.appendingPathComponent("pnpm")], safety: .caution, note: "패키지 정보를 다시 내려받습니다."),
            Definition(key: "playwright", name: "Playwright 브라우저", paths: [c.appendingPathComponent("ms-playwright")], safety: .caution, note: "Playwright 시험용 브라우저를 다시 설치해야 합니다(npx playwright install)."),
            Definition(key: "gradle", name: "Gradle 캐시", paths: [locations.gradleCaches], safety: .caution, note: "Gradle 의존성을 다시 내려받아 다음 빌드가 느려집니다."),
            Definition(key: "xcode-deriveddata", name: "Xcode DerivedData", paths: [locations.xcodeDerivedData], safety: .safe, note: "다음 빌드 때 다시 만들어집니다."),
            Definition(key: "coresimulator", name: "시뮬레이터 캐시", paths: [locations.simulatorCaches], safety: .safe, note: "시뮬레이터가 필요할 때 다시 만듭니다."),
        ]
    }

    static func isUpdaterLeftover(_ name: String) -> Bool {
        let lower = name.lowercased()
        return lower.hasSuffix("-updater") || lower.hasSuffix(".shipit")
    }

    // MARK: - 스캔

    public func scan(
        progress: @Sendable (ScanProgress) -> Void = { _ in },
        isCancelled: @Sendable () -> Bool = { false }
    ) throws -> JunkScanResult {
        try scan(progress: progress, isCancelled: isCancelled, onEvent: { _ in })
    }

    /// `scan(progress:isCancelled:)`과 같고, 진행 중에 무엇을 재는지 · 무엇을 찾았는지를 `onEvent`로 넘긴다.
    /// 화면이 찾는 대로 분류별 용량을 채우는 데 쓴다. 결과는 콜백이 없을 때와 같다.
    public func scan(
        progress: @Sendable (ScanProgress) -> Void = { _ in },
        isCancelled: @Sendable () -> Bool = { false },
        onEvent: @Sendable (JunkScanEvent) -> Void
    ) throws -> JunkScanResult {
        progress(ScanProgress(fraction: 0, message: "스캔할 폴더를 찾는 중"))
        var unreadable: [URL] = []
        let candidates = buildCandidates(unreadable: &unreadable)
        if isCancelled() { throw CancellationError() }

        var items: [JunkItem] = []
        for (index, candidate) in candidates.enumerated() {
            if isCancelled() { throw CancellationError() }
            progress(ScanProgress(fraction: Double(index) / Double(max(candidates.count, 1)),
                                  message: "\(candidate.category.title) · \(candidate.name)"))
            onEvent(.measuring(candidate.category, name: candidate.name,
                               fraction: Double(index) / Double(max(candidates.count, 1))))
            let m = SizeCalculator.measure(candidate.measureURLs, isCancelled: isCancelled)
            if isCancelled() { throw CancellationError() }
            if m.hadUnreadable, candidate.category == .docker || m.bytes == 0 {
                unreadable.append(candidate.displayURL)
            }
            guard m.bytes > 0 else { continue }
            let item = JunkItem(
                id: candidate.id,
                category: candidate.category,
                name: candidate.name,
                displayPath: tildePath(candidate.displayURL, home: locations.home),
                safety: candidate.safety,
                note: candidate.note,
                size: m.bytes,
                fileCount: m.fileCount,
                targets: candidate.targets.map(\.path)
            )
            items.append(item)
            onEvent(.found(item))
        }
        if !isCancelled(), let simctl, let inventory = try? SimulatorInventory(simctl: simctl) {
            for item in inventory.items {
                if isCancelled() { throw CancellationError() }
                onEvent(.measuring(.simulatorRuntimes, name: item.name, fraction: 0.99))
                items.append(item)
                onEvent(.found(item))
            }
        }
        if isCancelled() { throw CancellationError() }
        progress(ScanProgress(fraction: 1, message: "스캔 완료"))

        let order = Dictionary(uniqueKeysWithValues: JunkCategory.allCases.enumerated().map { ($1, $0) })
        items.sort { a, b in
            if a.category != b.category { return order[a.category]! < order[b.category]! }
            if a.size != b.size { return a.size > b.size }
            return a.name < b.name
        }
        let unreadablePaths = Array(Set(unreadable.map { tildePath($0, home: locations.home) })).sorted()
        return JunkScanResult(scannedAt: Date(), items: items, unreadable: unreadablePaths)
    }

    /// 폴더 목록만 훑어 후보를 만든다(크기는 아직 재지 않는다).
    func buildCandidates(unreadable: inout [URL]) -> [Candidate] {
        var candidates: [Candidate] = []
        var claimed: [String] = [] // 다른 분류가 가져간 Caches 안 경로

        /// 정리 때 `PathGuard`가 받아들이는 루트인지: 진짜 폴더이고 경로 어디에도 심볼릭 링크가 없다.
        /// (예: `~/.cache`가 문서 폴더를 가리키는 링크이면 그 안을 캐시로 보여 주지 않는다.)
        func isUsableRoot(_ url: URL) -> Bool {
            DirectoryListing.isRealDirectory(url) && PathGuard.unlinkedRealPath(url.path) != nil
        }

        func idFor(_ category: JunkCategory, _ url: URL) -> String {
            "\(category.rawValue):\(tildePath(url, home: locations.home))"
        }

        /// 폴더의 내용(바로 아래 항목)을 지울 대상으로. 파일이면 그 파일.
        func contents(of url: URL, excluding: [String] = []) -> [URL]? {
            if !DirectoryListing.isRealDirectory(url) {
                var st = stat()
                return lstat(url.path, &st) == 0 ? [url] : nil
            }
            switch DirectoryListing.children(of: url) {
            case .missing: return nil
            case .unreadable:
                unreadable.append(url)
                return nil
            case .entries(let list):
                return list.filter { child in !excluding.contains(child.standardizedFileURL.path) }
            }
        }

        func addDefinitions(_ defs: [Definition], category: JunkCategory) {
            for def in defs {
                var targets: [URL] = []
                var found = false
                for path in def.paths {
                    guard isUsableRoot(path), let real = PathGuard.unlinkedRealPath(path.path) else { continue }
                    // 디스크에 적힌 표기로 적어 둔다. 대소문자만 다른 폴더(예: homebrew)가 사용자 캐시로 또 나오지 않게.
                    claimed.append(URL(fileURLWithPath: real).standardizedFileURL.path)
                    if let list = contents(of: path) {
                        found = true
                        targets += list
                    }
                }
                guard found else { continue }
                let display = def.paths.first { isUsableRoot($0) } ?? def.paths[0]
                candidates.append(Candidate(id: "\(category.rawValue):\(def.key)", category: category, name: def.name,
                                            displayURL: display, safety: def.safety, note: def.note,
                                            targets: targets, measureURLs: targets))
            }
        }

        // 1. 브라우저 캐시
        addDefinitions(browserDefinitions(), category: .browserCaches)

        // 2. 개발 도구 캐시
        addDefinitions(developerDefinitions(), category: .developerCaches)
        if !isUsableRoot(locations.dotCache) {
            // 없거나 링크 — 보지 않는다
        } else if case .entries(let list) = DirectoryListing.children(of: locations.dotCache) {
            for child in list where child.lastPathComponent != ".DS_Store" {
                guard let targets = contents(of: child), !targets.isEmpty else { continue }
                candidates.append(Candidate(id: idFor(.developerCaches, child), category: .developerCaches,
                                            name: "~/.cache/\(child.lastPathComponent)", displayURL: child,
                                            safety: .caution, note: "이 도구가 필요할 때 다시 내려받거나 만듭니다.",
                                            targets: targets, measureURLs: targets))
            }
        } else if case .unreadable = DirectoryListing.children(of: locations.dotCache) {
            unreadable.append(locations.dotCache)
        }

        // 3. Caches 목록
        var cacheChildren: [URL] = []
        switch isUsableRoot(locations.caches) ? DirectoryListing.children(of: locations.caches) : .missing {
        case .entries(let list): cacheChildren = list.filter { DirectoryListing.isRealDirectory($0) }
        case .unreadable: unreadable.append(locations.caches)
        case .missing: break
        }

        // 4. 앱 업데이트 잔여물
        for child in cacheChildren where JunkScanner.isUpdaterLeftover(child.lastPathComponent) {
            claimed.append(child.standardizedFileURL.path)
            guard let targets = contents(of: child), !targets.isEmpty else { continue }
            candidates.append(Candidate(id: idFor(.appUpdates, child), category: .appUpdates,
                                        name: child.lastPathComponent, displayURL: child, safety: .safe, note: nil,
                                        targets: targets, measureURLs: targets))
        }

        // 5. 사용자 캐시(남은 Caches 하위 폴더). 빼는 이름은 대소문자만 달라도 뺀다(더 조심하는 쪽).
        let excludedNames = Set(excludedCacheNames.map { $0.lowercased() })
        for child in cacheChildren {
            let path = child.standardizedFileURL.path
            let name = child.lastPathComponent
            if excludedNames.contains(name.lowercased()) { continue }
            if claimed.contains(path) { continue }
            // 하위 일부가 다른 분류에 들어갔으면(예: Google/Chrome) 그 부분을 뺀다
            let claimedInside = claimed.filter { $0.hasPrefix(path + "/") }
            guard let targets = contents(of: child, excluding: claimedInside), !targets.isEmpty else { continue }
            candidates.append(Candidate(id: idFor(.userCaches, child), category: .userCaches,
                                        name: name, displayURL: child, safety: .safe, note: nil,
                                        targets: targets, measureURLs: targets))
        }

        // 6. 로그
        if !isUsableRoot(locations.logs) {
            // 없거나 링크 — 보지 않는다
        } else if case .entries(let list) = DirectoryListing.children(of: locations.logs) {
            for child in list where child.lastPathComponent != ".DS_Store" {
                guard let targets = contents(of: child), !targets.isEmpty else { continue }
                candidates.append(Candidate(id: idFor(.logs, child), category: .logs, name: child.lastPathComponent,
                                            displayURL: child, safety: .safe, note: nil,
                                            targets: targets, measureURLs: targets))
            }
        } else if case .unreadable = DirectoryListing.children(of: locations.logs) {
            unreadable.append(locations.logs)
        }

        // 7. 휴지통
        switch isUsableRoot(locations.trash) ? DirectoryListing.children(of: locations.trash) : .missing {
        case .entries(let list):
            let targets = list.filter { $0.lastPathComponent != ".DS_Store" }
            if !targets.isEmpty {
                candidates.append(Candidate(id: "trash:\(tildePath(locations.trash, home: locations.home))", category: .trash,
                                            name: "휴지통 비우기", displayURL: locations.trash, safety: .caution,
                                            note: "휴지통의 파일을 영구히 지웁니다. 되돌릴 수 없습니다.",
                                            targets: targets, measureURLs: targets))
            }
        case .unreadable: unreadable.append(locations.trash)
        case .missing: break
        }

        // 8. Docker (보여 주기만)
        if DirectoryListing.isRealDirectory(locations.dockerData) {
            candidates.append(Candidate(id: "docker:data", category: .docker, name: "Docker Desktop 데이터",
                                        displayURL: locations.dockerData, safety: .infoOnly,
                                        note: "\(AppIdentity.displayName)는 지우지 않습니다. Docker Desktop의 정리 기능이나 'docker system prune'으로 정리하세요.",
                                        targets: [], measureURLs: [locations.dockerData]))
        }

        return candidates
    }
}

/// 정크 스캔 중에 일어나는 일(화면 표시용)
public enum JunkScanEvent: Sendable, Equatable {
    /// 이 분류의 이 항목을 재기 시작한다. `fraction`은 0...1
    case measuring(JunkCategory, name: String, fraction: Double)
    /// 항목 하나를 다 쟀다(0바이트 항목은 오지 않는다)
    case found(JunkItem)
}

/// 앱 자신의 이름. 제품 이름이 박히는 곳을 여기로 모은다(앱 화면 · MCP 서버 · AI 연결 설정이 여기서 읽는다).
/// 이름을 바꿀 때는 여기와 `scripts/product.sh`를 고치고, 지금 이름을 `legacy`에 더한다.
public enum AppIdentity {
    /// 보이는 이름(앱 이름 · 화면 문구)
    public static let displayName = "Sweeply"
    /// 실행 파일 · MCP 서버 이름 · 파일 이름에 쓰는 소문자 이름
    public static let slug = "sweeply"
    public static let bundleIdentifier = "io.github.chonghg22.sweeply"
    /// AI 앱 설정에 넣는 MCP 서버 이름
    public static let mcpServerName = slug
    /// MCP 서버 실행 파일(앱 번들 안의 도우미)과 `~/.local/bin`의 링크 이름
    public static let mcpHelperName = "\(slug)-mcp"

    /// 예전 이름. 예전 버전이 남긴 흔적(AI 앱 설정의 항목, `~/.local/bin`의 링크)을 알아보고 옮기는 데만 쓴다.
    public struct Legacy: Sendable, Equatable {
        public let displayName: String
        public let bundleIdentifier: String
        public let mcpServerName: String
        public let mcpHelperName: String
    }

    /// 0.1.x: 쓱싹(Sseuksak)
    public static let legacy: [Legacy] = [
        Legacy(displayName: "쓱싹", bundleIdentifier: "io.github.sseuksak", mcpServerName: "sseuksak", mcpHelperName: "sseuksak-mcp"),
    ]
}
