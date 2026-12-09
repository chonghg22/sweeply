using System.Globalization;
using System.Text.Json.Nodes;
using Sweeply.Core;

namespace Sweeply.Mcp;

/// <summary>도구 한 번 부를 때의 사정</summary>
internal sealed class CallContext
{
    /// <summary>요청한 AI 앱 이름(앱이 스스로 밝힌 이름. 확인 창에 보여 주기만 한다)</summary>
    public string? ClientName { get; init; }
    public Func<bool> IsCancelled { get; init; } = () => false;
}

/// <summary>도구 실행 결과</summary>
internal sealed record ToolOutput(JsonObject Structured, bool IsError = false)
{
    public static ToolOutput Error(string message) => new(new JsonObject { ["error"] = message }, true);
}

/// <summary>도구 구현(읽기 전용 다섯 개). 지우는 세 개는 <c>ToolKit.Removal.cs</c>. 스캔 결과 · 토큰은 <see cref="ScanStore"/>에 둔다.</summary>
internal sealed partial class ToolKit(McpEnvironment env)
{
    public McpEnvironment Env { get; } = env;
    public ScanStore Store { get; } = new();
    private readonly Lock _lock = new();
    private DateTimeOffset? _lastCancelledAt;

    public ToolOutput Call(string name, JsonNode? arguments, CallContext context)
    {
        try
        {
            return name switch
            {
                "get_disk_status" => DiskStatus(new Arguments(arguments)),
                "scan_junk" => ScanJunk(new Arguments(arguments, "category", "limit"), context),
                "find_large_files" => FindLargeFiles(new Arguments(arguments, "min_size_mb", "folder", "limit"), context),
                "list_apps" => ListApps(new Arguments(arguments, "query", "sort", "include_sizes", "limit")),
                "get_app_removal_plan" => AppRemovalPlan(new Arguments(arguments, "bundle_id", "name")),
                "clean_junk" => CleanJunk(new Arguments(arguments, "scan_id", "item_ids", "allow_caution", "confirm_token"), context),
                "move_files_to_trash" => MoveFiles(new Arguments(arguments, "scan_id", "file_ids", "confirm_token"), context),
                "uninstall_app" => UninstallApp(new Arguments(arguments, "plan_id", "item_ids", "allow_caution", "confirm_token")),
                _ => ToolOutput.Error($"Unknown tool: {name}"),
            };
        }
        catch (ToolFailure f)
        {
            return ToolOutput.Error(f.Message);
        }
        catch (OperationCanceledException)
        {
            return ToolOutput.Error("Cancelled.");
        }
        catch (Exception e)
        {
            return ToolOutput.Error($"Failed: {e.Message}");
        }
    }

    // ---- 공용 모양 ----

    public static void Bytes(JsonObject o, string key, long value)
    {
        o[$"{key}_bytes"] = value;
        o[key] = Format.Bytes(value);
    }

    private int ExpiresIn => (int)Env.ScanLifetime.TotalSeconds;

    public static string Grade(Safety s) => s switch
    {
        Safety.safe => "safe",
        Safety.caution => "caution",
        _ => "info_only",
    };

    public static string JunkGrade(JunkItem item) => item.IsRemovable ? Grade(item.Safety) : "info_only";

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    private static JsonObject GradeLegend() => new()
    {
        ["safe"] = "Rebuilt automatically when needed. Selected by default.",
        ["caution"] = "Something is lost (re-download, cannot undo). Requires allow_caution: true and the user's explicit request.",
        ["info_only"] = "Shown for information only. Cannot be removed with Sweeply.",
    };

    // ---- get_disk_status ----

    private ToolOutput DiskStatus(Arguments args)
    {
        string root = Path.GetPathRoot(Env.Locations.Profile) ?? throw new ToolFailure("Could not read disk space.");
        DriveInfo drive;
        try
        {
            drive = new DriveInfo(root);
            if (drive.TotalSize <= 0 || args is null) throw new IOException();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new ToolFailure("Could not read disk space.");
        }
        long total = drive.TotalSize, available = drive.AvailableFreeSpace, used = Math.Max(0, total - drive.TotalFreeSpace);
        double percent = total > 0 ? Math.Round(used * 1000.0 / total) / 10 : 0;
        var o = new JsonObject
        {
            ["summary"] = $"{Format.Bytes(available)} available of {Format.Bytes(total)} ({percent.ToString(CultureInfo.InvariantCulture)}% used).",
        };
        string label = "";
        try { label = drive.VolumeLabel; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        o["volume_name"] = label.Length > 0 ? $"{label} ({root.TrimEnd('\\')})" : root.TrimEnd('\\');
        Bytes(o, "total", total);
        Bytes(o, "used", used);
        Bytes(o, "available", available);
        o["used_percent"] = percent;
        return new(o);
    }

    // ---- scan_junk ----

    private ToolOutput ScanJunk(Arguments args, CallContext context)
    {
        JunkCategory? category = null;
        if (args.String("category") is { } key)
        {
            if (!Enum.TryParse<JunkCategory>(key, ignoreCase: false, out var c) || !Enum.IsDefined(c) || int.TryParse(key, out _))
                throw new ToolFailure($"category must be one of: {string.Join(", ", ToolDefinitions.CategoryIds)}");
            category = c;
        }
        int limit = args.Int("limit", 50, 1, 1000);

        var result = new JunkScanner(Env.Locations).Scan(context.IsCancelled);
        var scan = Store.Add(StoredScan.Kinds.junk, "junk", "j", result.Items.Select(i => i.Id).ToList(), Env.Now(), Env.ScanLifetime, junk: result);

        JsonObject ItemJson(JunkItem item) => new()
        {
            ["id"] = scan.ServerIds[item.Id],
            ["category"] = item.Category.ToString(),
            ["category_title"] = item.Category.Title(),
            ["name"] = item.Name,
            ["path"] = item.DisplayPath,
            ["size_bytes"] = item.Size,
            ["size"] = Format.Bytes(item.Size),
            ["file_count"] = item.FileCount,
            ["grade"] = JunkGrade(item),
            ["selected_by_default"] = item.IsSelectedByDefault,
            ["removable"] = item.IsRemovable,
            ["what_you_lose"] = item.Note ?? item.Category.Summary(),
        };

        var filtered = result.Items.Where(i => category is null || i.Category == category).ToList();
        var shown = filtered.OrderByDescending(i => i.Size).ThenBy(i => i.Name, StringComparer.Ordinal).Take(limit).ToList();
        var categories = new JsonArray();
        foreach (var c in Enum.GetValues<JunkCategory>())
        {
            var items = result.ItemsIn(c).ToList();
            if (items.Count == 0) continue;
            var o = new JsonObject
            {
                ["category"] = c.ToString(), ["title"] = c.Title(), ["description"] = c.Summary(), ["item_count"] = items.Count,
            };
            Bytes(o, "total", items.Sum(i => i.Size));
            Bytes(o, "safe", items.Where(i => i.Safety == Safety.safe && i.IsRemovable).Sum(i => i.Size));
            Bytes(o, "caution", items.Where(i => i.Safety == Safety.caution && i.IsRemovable).Sum(i => i.Size));
            categories.Add((JsonNode)o);
        }
        var defaults = result.Items.Where(i => i.IsSelectedByDefault).ToList();
        long removable = result.Items.Where(i => i.IsRemovable).Sum(i => i.Size);
        long defaultSize = defaults.Sum(i => i.Size);
        string summary = $"Found {Format.Bytes(removable)} of removable junk in {result.Items.Count(i => i.IsRemovable)} items; "
            + $"{Format.Bytes(defaultSize)} is graded safe and selected by default ({defaults.Count} items).";
        if (filtered.Count > shown.Count) summary += $" Showing the {shown.Count} largest of {filtered.Count} items; raise limit or use category to see more.";
        if (result.Unreadable.Count > 0) summary += " Some folders could not be read (they may need administrator rights); they are listed in skipped_unreadable.";

        var output = new JsonObject
        {
            ["scan_id"] = scan.Id,
            ["expires_in_seconds"] = ExpiresIn,
            ["summary"] = summary,
        };
        Bytes(output, "removable", removable);
        Bytes(output, "default_selection", defaultSize);
        output["default_item_ids"] = Strings(defaults.Select(i => scan.ServerIds[i.Id]));
        output["categories"] = categories;
        output["total_items"] = filtered.Count;
        output["returned_items"] = shown.Count;
        output["items"] = new JsonArray(shown.Select(i => (JsonNode?)ItemJson(i)).ToArray());
        output["grades"] = GradeLegend();
        output["skipped_unreadable"] = Strings(result.Unreadable);
        return new(output);
    }

    // ---- find_large_files ----

    /// <summary>
    /// 프로필 안의 폴더로 바꾼다. 받는 모양: 비움 · <c>~</c> · <c>~/Downloads</c> · <c>~\Downloads</c> · <c>%USERPROFILE%\Videos</c> ·
    /// <c>Downloads</c>(프로필 기준) · 프로필 안 절대 경로. <c>..</c> · 프로필 밖 · 없는 폴더는 거부(나머지 검사는 스캐너 · PathGuard).
    /// </summary>
    internal string ResolveFolder(string? input)
    {
        string profile = Env.Locations.Profile;
        if (string.IsNullOrWhiteSpace(input) || input is "~" or "~/" or "~\\" or "%USERPROFILE%" or "%USERPROFILE%\\") return profile;
        string p = input.Replace('/', '\\');
        if (p.StartsWith("~\\", StringComparison.Ordinal)) p = Path.Combine(profile, p[2..]);
        else if (p.StartsWith("%USERPROFILE%\\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(profile, p["%USERPROFILE%\\".Length..]);
        else if (!Path.IsPathFullyQualified(p))
        {
            if (p.StartsWith('\\') || (p.Length >= 2 && p[1] == ':')) throw new ToolFailure("folder must be a folder inside the user's profile folder.");
            p = Path.Combine(profile, p);
        }
        if (p.Split('\\').Any(part => part is ".." or ".")) throw new ToolFailure("folder must not contain '..'");
        if (!PathSyntax.TryNormalize(p, out var normalized, out var rej)) throw new ToolFailure($"folder is not a valid path: {rej.Describe()}");
        if (!PathSyntax.IsSameOrUnder(normalized, profile)) throw new ToolFailure("folder must be inside the user's profile folder (%USERPROFILE%).");
        if (!Directory.Exists(normalized)) throw new ToolFailure($"folder does not exist: {input}");
        return normalized;
    }

    private ToolOutput FindLargeFiles(Arguments args, CallContext context)
    {
        double mb = args.Number("min_size_mb", 100, 1, 1_000_000);
        string folder = ResolveFolder(args.String("folder"));
        int limit = args.Int("limit", 50, 1, 1000);
        long minimum = (long)(mb * 1_000_000);

        LargeFileScanResult result;
        try { result = new LargeFileScanner(Env.Locations, folder, minimum).Scan(context.IsCancelled); }
        catch (ArgumentException e) { throw new ToolFailure(e.Message); }
        var scan = Store.Add(StoredScan.Kinds.large_files, "files", "f", result.Files.Select(f => f.Id).ToList(), Env.Now(), Env.ScanLifetime, large: result);
        long total = result.Files.Sum(f => f.Size);
        var shown = result.Files.Take(limit).ToList();
        string summary = $"Found {result.Files.Count} files of at least {Format.Bytes(minimum)} in {result.Root}, {Format.Bytes(total)} in total.";
        if (result.Files.Count > shown.Count) summary += $" Showing the {shown.Count} largest; raise limit to see more.";
        if (result.Unreadable.Count > 0) summary += " Some folders could not be read.";
        if (result.Skipped.Count > 0) summary += $" {result.Skipped.Count} junctions, links or cloud sync folders were skipped.";
        var o = new JsonObject
        {
            ["scan_id"] = scan.Id,
            ["expires_in_seconds"] = ExpiresIn,
            ["summary"] = summary,
            ["folder"] = result.Root,
            ["min_size_bytes"] = minimum,
            ["total_files"] = result.Files.Count,
            ["returned_files"] = shown.Count,
        };
        Bytes(o, "total", total);
        o["files"] = new JsonArray(shown.Select(f => (JsonNode?)new JsonObject
        {
            ["id"] = scan.ServerIds[f.Id],
            ["name"] = f.Name,
            ["path"] = f.Id,
            ["size_bytes"] = f.Size,
            ["size"] = Format.Bytes(f.Size),
            ["modified"] = f.Modified?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
        }).ToArray());
        o["skipped_unreadable"] = Strings(result.Unreadable.Take(20));
        o["skipped"] = new JsonArray(result.Skipped.Take(20).Select(s => (JsonNode?)new JsonObject { ["path"] = s.Path, ["reason"] = s.Reason }).ToArray());
        return new(o);
    }

    // ---- list_apps ----

    internal static string UninstallText(UninstallKind k) => k switch
    {
        UninstallKind.executable => "uninstaller",
        UninstallKind.msiexec => "windows_installer",
        UninstallKind.msixPackage => "store_app",
        UninstallKind.manual => "manual",
        _ => "not_removable",
    };

    private List<AppEntry> InstalledApps()
    {
        var result = Env.Apps();
        return result.Apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private JsonObject AppJson(AppEntry a, bool includeSize)
    {
        var o = new JsonObject
        {
            ["name"] = a.Name,
            ["bundle_id"] = a.Id,
            ["version"] = a.Version,
            ["publisher"] = a.Publisher,
            ["source"] = a.Source.ToString(),
            ["path"] = a.InstallLocation is { Length: > 0 } loc ? Env.Locations.Display(loc) : null,
        };
        if (includeSize && a.EstimatedSize is { } size)
        {
            Bytes(o, "size", size);
            o["size_is_estimate"] = true;
        }
        o["uninstall"] = UninstallText(a.UninstallKind);
        if (a.UninstallNote is { } note) o["uninstall_note"] = note;
        return o;
    }

    private ToolOutput ListApps(Arguments args)
    {
        string? query = args.String("query", maxLength: 200);
        string sort = args.OneOf("sort", ["name", "size"], "name");
        bool includeSizes = args.Bool("include_sizes", true);
        int limit = args.Int("limit", 100, 1, 1000);
        if (sort == "size" && !includeSizes) throw new ToolFailure("sort: size needs include_sizes: true");

        var apps = InstalledApps();
        if (!string.IsNullOrEmpty(query))
            apps = apps.Where(a => a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || a.Id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (sort == "size") apps = apps.OrderByDescending(a => a.EstimatedSize ?? -1).ToList();
        var shown = apps.Take(limit).ToList();
        string summary = $"{apps.Count} apps{(string.IsNullOrEmpty(query) ? "" : $" matching \"{query}\"")}.";
        if (apps.Count > shown.Count) summary += $" Showing {shown.Count}; raise limit or use query to see more.";
        if (includeSizes) summary += " Sizes are the estimates apps registered with Windows and may be missing or inaccurate.";
        return new(new JsonObject
        {
            ["summary"] = summary,
            ["total_apps"] = apps.Count,
            ["returned_apps"] = shown.Count,
            ["apps"] = new JsonArray(shown.Select(a => (JsonNode?)AppJson(a, includeSizes)).ToArray()),
        });
    }

    // ---- get_app_removal_plan ----

    private ToolOutput AppRemovalPlan(Arguments args)
    {
        string? bundleId = args.String("bundle_id", maxLength: 300);
        string? name = args.String("name", maxLength: 300);
        if (bundleId is null && name is null) throw new ToolFailure("Give bundle_id or name (see list_apps).");
        var apps = InstalledApps();
        var matches = bundleId is not null
            ? apps.Where(a => string.Equals(a.Id, bundleId, StringComparison.OrdinalIgnoreCase)).ToList()
            : apps.Where(a => string.Equals(a.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (matches.Count == 0) throw new ToolFailure("No installed app matches. Call list_apps to see the installed apps.");
        if (matches.Count > 1)
            throw new ToolFailure("More than one app matches: " + string.Join("; ", matches.Select(a => $"{a.Name} ({a.Id})")) + ". Use bundle_id, or ask the user which one.");
        var app = matches[0];
        var scan = Store.Add(StoredScan.Kinds.app_plan, "plan", "a", [app.Id], Env.Now(), Env.ScanLifetime, plan: new AppPlan(app));
        long size = app.EstimatedSize ?? 0;
        bool removable = app.UninstallKind is UninstallKind.executable or UninstallKind.msiexec or UninstallKind.msixPackage;
        string how = app.UninstallKind switch
        {
            UninstallKind.executable or UninstallKind.msiexec => "the app's own uninstaller would run (it may ask for administrator rights itself)",
            UninstallKind.msixPackage => "the Store app would be removed for the current user",
            UninstallKind.manual => "it must be uninstalled manually: " + (app.UninstallNote ?? "its uninstall command needs a shell"),
            _ => "it cannot be removed: " + (app.UninstallNote ?? "Windows marks it as not removable"),
        };
        string summary = $"{app.Name}: {how}. uninstall_app is not available on Windows yet, so nothing can be removed through Sweeply; tell the user to uninstall it from Settings > Apps.";
        var o = new JsonObject
        {
            ["plan_id"] = scan.Id,
            ["expires_in_seconds"] = ExpiresIn,
            ["summary"] = summary,
            ["app"] = AppJson(app, includeSize: true),
        };
        Bytes(o, "total", size);
        o["default_item_ids"] = new JsonArray();
        var item = new JsonObject
        {
            ["id"] = scan.ServerIds[app.Id],
            ["kind"] = "app",
            ["match"] = "app",
            ["path"] = app.InstallLocation is { Length: > 0 } loc ? Env.Locations.Display(loc) : null,
        };
        Bytes(item, "size", size);
        item["grade"] = removable ? "safe" : "info_only";
        item["selected_by_default"] = false;
        item["removable"] = false;
        item["uninstall"] = UninstallText(app.UninstallKind);
        o["items"] = new JsonArray(item);
        o["uninstall_app_available"] = false;
        return new(o);
    }
}
