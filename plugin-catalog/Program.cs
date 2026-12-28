using System.Text.Json;
using System.Globalization;
using System.Text;

namespace Dtm.PluginCatalog;

// A path is neither a verified VST class nor permission to load code.
public sealed record Candidate(string Path, bool IsDirectory);
public sealed record ProbeRequest(Guid RequestId, Candidate Target, int ProtocolVersion);

// Design only. The CLI never invokes this interface. Any future broker must use a separate process.
public interface IProbeBroker
{
    Task<IReadOnlyList<PluginClass>> InspectAsync(ProbeRequest request, CancellationToken cancellation);
}
public sealed record PluginClass(string ClassId, string Name, string Category);

public static class Catalog
{
    public static IReadOnlyList<Candidate> List(IReadOnlyList<string> paths)
    {
        if (paths.Count is < 1 or > 64) throw new ArgumentException("指定数は1～64件です。");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<Candidate>();
        foreach (string path in paths)
        {
            // Reject device, UNC, alternate stream and ambiguous names before filesystem access.
            if (path.Length is < 9 or > 1024 || !char.IsAsciiLetter(path[0]) ||
                path[1] != ':' || path[2] != '\\' || path.Contains('/') ||
                path.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) ||
                !path.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("ローカルの .vst3 絶対パスを指定してください。");
            var parts = path[3..].Split('\\');
            foreach (var part in parts)
            {
                var stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (part.Length is 0 or > 255 || part[^1] is '.' or ' ' ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    stem is "CON" or "PRN" or "NUL" or "AUX" or "CONIN$" or "CONOUT$" ||
                    (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
                     "0123456789¹²³".Contains(stem[3])))
                    throw new ArgumentException("使用できないパス要素です。");
            }
            string current = path[..3];
            if (new DriveInfo(current).DriveType != DriveType.Fixed)
                throw new IOException("固定ドライブのみ対応します。");
            FileAttributes attributes = 0;
            foreach (var part in parts)
            {
                current = Path.Combine(current, part);
                attributes = File.GetAttributes(current);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device)) != 0)
                    throw new IOException("リンク・オフライン項目・デバイスは対象外です。");
            }
            if (!seen.Add(current)) throw new ArgumentException("重複した候補です。");
            entries.Add(new(current, attributes.HasFlag(FileAttributes.Directory)));
        }
        return entries.AsReadOnly();
    }
}

static class Program
{
    static int Main(string[] args)
    {
        try
        {
            int selected = 0;
            if (args.FirstOrDefault() == "--select")
            {
                if (args.Length < 3 || !int.TryParse(args[1], NumberStyles.None,
                    CultureInfo.InvariantCulture, out selected) || selected < 1 || selected > args.Length - 2)
                    throw new ArgumentException("候補番号を1から指定してください。");
                args = args[2..];
            }
            var entries = Catalog.List(args);
            Console.WriteLine(JsonSerializer.Serialize(new {
                status = "unverified", enabled = false,
                candidates = entries.Select((entry, i) => new {
                    number = i + 1, selected = selected == i + 1, path = entry.Path, isDirectory = entry.IsDirectory
                })
            }));
            return 0;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e is ArgumentException ? e.Message : "候補の場所または属性を確認できません。");
            return 2;
        }
    }
}
