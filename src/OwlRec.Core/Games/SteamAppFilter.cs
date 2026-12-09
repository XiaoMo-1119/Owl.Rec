using System.Buffers;
using System.Globalization;
using System.Text;

namespace OwlRec.Core.Games;

public static class SteamAppFilter
{
    private const uint AppInfoV27 = 0x07564427;
    private const uint AppInfoV28 = 0x07564428;
    private const uint AppInfoV29 = 0x07564429;

    private static readonly HashSet<string> ExcludedAppIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "228980",  // Steamworks Common Redistributables
        "1070560", // Steam Linux Runtime
        "1391110", // Steam Linux Runtime - Soldier
        "1628350", // Steam Linux Runtime - Sniper
        "250820",  // SteamVR
        "431960",  // Wallpaper Engine
        "365670",  // Blender
        "993090",  // Lossless Scaling
        "1905180", // OBS Studio
        "223850",  // 3DMark
        "1366800", // Crosshair X
        "629520",  // Soundpad
        "431730",  // Aseprite
        "388080",  // Borderless Gaming
        "1068820", // OVR Toolkit
        "400040",  // ShareX
        "1325860", // VTube Studio
        "274920",  // FaceRig
        "1364390", // Animaze
        "1493710", // Proton Experimental
        "1887720", // Proton 7.0
        "2180100", // Proton Hotfix
        "2348590", // Proton 8.0
        "2805730", // Proton 9.0
        "733580",  // SteamVR Media Player
        "280680",  // Krita (painting / illustration)
    };

    private static readonly HashSet<string> ExcludedAppTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application",
        "tool",
        "config",
        "music",
        "video",
        "hardware",
        "series",
        "dlc",
        "guide",
        "advertising",
    };

    private static readonly string[] ExcludedNameTokens =
    [
        "redistributable", "proton", "steam linux runtime", "steamvr", "dedicated server", "soundtrack",
        "artbook", "mod tools", "sdk", "driver booster", "wallpaper engine", "blender",
        "lossless scaling", "obs studio", "3dmark", "pcmark", "crosshair x", "soundpad", "aseprite",
        "borderless gaming", "ovr toolkit", "sharex", "vtube studio", "cpu-z", "benchmark",
        "authoring tools", "creation kit", "live2d", "facerig", "animaze",
        "krita", "clip studio", "photoshop", "inkscape", "paint.net", "medibang",
        "davinci resolve", "figma"
    ];

    public static bool IsExcludedProfile(string? gameId, string? displayName)
    {
        const string steamPrefix = "steam_";
        if (gameId?.StartsWith(steamPrefix, StringComparison.OrdinalIgnoreCase) == true)
            gameId = gameId[steamPrefix.Length..];

        return (gameId is not null && ExcludedAppIds.Contains(gameId)) || HasExcludedNameToken(displayName);
    }

    public static bool IsNonGameApp(
        string appId, string? name, string? installDir, IReadOnlyDictionary<string, string>? appTypes = null)
    {
        if (ExcludedAppIds.Contains(appId)) return true;
        if (appTypes is not null && appTypes.TryGetValue(appId, out var type) &&
            ExcludedAppTypes.Contains(type))
        {
            return true;
        }

        return HasExcludedNameToken(name) || HasExcludedNameToken(installDir);
    }

    public static Dictionary<string, string> ReadAppTypesFromAppInfoVdf(string vdfPath)
    {
        var appTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = new FileStream(vdfPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream);
            var fileEnd = stream.Length;
            if (fileEnd < 2 * sizeof(uint)) return appTypes;

            var magic = reader.ReadUInt32();
            if (magic is not (AppInfoV27 or AppInfoV28 or AppInfoV29)) return appTypes;
            reader.ReadUInt32(); // Universe

            var stringBuffer = new ArrayBufferWriter<byte>();
            var entriesEnd = fileEnd;
            List<string>? stringTable = null;
            if (magic == AppInfoV29)
            {
                if (fileEnd - stream.Position < sizeof(long)) return appTypes;
                entriesEnd = reader.ReadInt64();
                var entriesStart = stream.Position;
                if (entriesEnd < entriesStart || entriesEnd > fileEnd - sizeof(uint)) return appTypes;

                stream.Position = entriesEnd;
                stringTable = ReadStringTable(reader, fileEnd, stringBuffer);
                if (stringTable is null) return appTypes;
                stream.Position = entriesStart;
            }

            // Metadata following the size field, including the extra binary SHA-1 in v28 and v29.
            var headerBytes = magic == AppInfoV27 ? 40 : 60;
            while (entriesEnd - stream.Position >= sizeof(uint))
            {
                var appId = reader.ReadUInt32();
                if (appId == 0 || entriesEnd - stream.Position < sizeof(uint)) break;

                var size = reader.ReadUInt32();
                if (size > entriesEnd - stream.Position) break;

                var entryEnd = stream.Position + size;
                if (size > headerBytes)
                {
                    stream.Position += headerBytes;
                    var type = ReadAppType(reader, entryEnd, stringTable, stringBuffer);
                    if (!string.IsNullOrEmpty(type))
                        appTypes[appId.ToString(CultureInfo.InvariantCulture)] = type;
                }

                stream.Position = entryEnd;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (NotSupportedException) { }

        return appTypes;
    }

    public static Dictionary<string, string> ReadAppTypes(IEnumerable<string> libraryRoots)
    {
        var appTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var loadedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in libraryRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;

            string fullRoot;
            try
            {
                fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            }
            catch (ArgumentException) { continue; }
            catch (NotSupportedException) { continue; }
            catch (IOException) { continue; }

            if (!MergeCache(fullRoot) && Path.GetDirectoryName(fullRoot) is { } parent)
                MergeCache(parent);
        }

        return appTypes;

        bool MergeCache(string directory)
        {
            var path = Path.Combine(directory, "appcache", "appinfo.vdf");
            if (loadedPaths.Contains(path)) return true;

            var types = ReadAppTypesFromAppInfoVdf(path);
            if (types.Count == 0) return false;

            loadedPaths.Add(path);
            foreach (var (appId, type) in types)
                appTypes.TryAdd(appId, type);
            return true;
        }
    }

    private static bool HasExcludedNameToken(string? value) =>
        value is not null && ExcludedNameTokens.Any(token => value.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static List<string>? ReadStringTable(BinaryReader reader, long fileEnd, ArrayBufferWriter<byte> stringBuffer)
    {
        var count = reader.ReadUInt32();
        var stream = reader.BaseStream;
        if (count > fileEnd - stream.Position) return null;

        var strings = new List<string>();
        for (var index = 0u; index < count; index++)
        {
            var value = ReadCString(stream, fileEnd, stringBuffer);
            if (value is null) return null;
            strings.Add(value);
        }

        return strings;
    }

    private static string? ReadAppType(
        BinaryReader reader, long entryEnd, List<string>? stringTable, ArrayBufferWriter<byte> stringBuffer)
    {
        var stream = reader.BaseStream;
        var depth = 0;
        var appInfoDepth = 0;
        var commonDepth = -1;

        while (stream.Position < entryEnd)
        {
            var kind = reader.ReadByte();
            if (kind is 0x08 or 0x0B) // End of object
            {
                if (depth == 0) return null;
                if (depth == commonDepth) commonDepth = -1;
                if (depth == appInfoDepth) appInfoDepth = 0;
                depth--;
                continue;
            }

            string? key;
            if (stringTable is null)
            {
                key = ReadCString(stream, entryEnd, stringBuffer);
                if (key is null) return null;
            }
            else
            {
                if (entryEnd - stream.Position < sizeof(int)) return null;
                var index = reader.ReadInt32();
                if ((uint)index >= (uint)stringTable.Count) return null;
                key = stringTable[index];
            }

            if (kind == 0x00) // Object
            {
                if (depth == appInfoDepth && key.Equals("common", StringComparison.OrdinalIgnoreCase))
                    commonDepth = depth + 1;
                if (depth == 0 && key.Equals("appinfo", StringComparison.OrdinalIgnoreCase))
                    appInfoDepth = 1;
                depth++;
            }
            else if (kind == 0x01) // String
            {
                var isAppType = depth == commonDepth && key.Equals("type", StringComparison.OrdinalIgnoreCase);
                var value = ReadCString(stream, entryEnd, isAppType ? stringBuffer : null);
                if (value is null || isAppType) return value;
            }
            else
            {
                var remaining = entryEnd - stream.Position;
                var valueBytes = kind switch
                {
                    0x02 or 0x03 or 0x04 or 0x06 => sizeof(int), // Int32, float, pointer, color
                    0x07 or 0x0A => sizeof(long), // UInt64, Int64
                    0x05 when remaining >= sizeof(uint) => reader.ReadUInt32() * 2L, // UTF-16
                    0x09 when remaining >= sizeof(uint) => (long)reader.ReadUInt32(), // Binary blob
                    _ => -1L
                };
                if (valueBytes < 0 || valueBytes > entryEnd - stream.Position) return null;
                stream.Position += valueBytes;
            }
        }

        return null;
    }

    private static string? ReadCString(Stream stream, long end, ArrayBufferWriter<byte>? buffer)
    {
        buffer?.Clear();
        var remaining = end - stream.Position;
        while (remaining-- > 0)
        {
            var value = stream.ReadByte();
            if (value < 0) return null;
            if (value == 0) return buffer is null ? string.Empty : Encoding.UTF8.GetString(buffer.WrittenSpan);
            if (buffer is not null)
            {
                buffer.GetSpan(1)[0] = (byte)value;
                buffer.Advance(1);
            }
        }

        return null;
    }
}
