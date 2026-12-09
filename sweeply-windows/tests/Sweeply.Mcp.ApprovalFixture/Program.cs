using System.Text;
using Sweeply.Core;
using Sweeply.Mcp;

if (args.Length != 1) return 2;
string root = Path.GetFullPath(args[0]);
string temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
if (!string.Equals(Path.GetDirectoryName(root), temp, StringComparison.OrdinalIgnoreCase)
    || !Path.GetFileName(root).StartsWith("sweeply-preview-mcp-", StringComparison.Ordinal)
    || !Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
    return 2;

var locations = UserLocations.Fake(root);
var env = new McpEnvironment
{
    Locations = locations,
    Cleaner = new Cleaner(locations),
    Confirmer = new TaskDialogConfirmer(),
    Apps = () => new AppInventoryResult { ScannedAt = DateTimeOffset.Now, Apps = [] },
};
using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
using var output = Console.OpenStandardOutput();
new StdioTransport(new McpServer(env), input, output).Run();
return 0;
