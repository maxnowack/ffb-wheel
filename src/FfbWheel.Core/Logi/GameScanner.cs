using System.Reflection.PortableExecutable;
using System.Text;

namespace FfbWheel.Logi;

/// <summary>What a game's program files reveal about how it talks to wheels.</summary>
public sealed record GameFileReport(
    string Path,
    IReadOnlyList<string> Imports,
    IReadOnlyList<string> Markers);

public sealed record GameScanResult(IReadOnlyList<GameFileReport> Files)
{
    /// <summary>Logitech SDK DLL names the game loads (by import or by name at runtime).</summary>
    public IReadOnlyList<string> LogitechDlls =>
        Files.SelectMany(f => f.Imports.Concat(f.Markers))
            .Where(name => name.StartsWith("logitech", StringComparison.OrdinalIgnoreCase)
                           && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>SDK function names inside the program itself: the SDK may be built in (static).</summary>
    public bool HasSdkFunctionNames => Files.Any(f => f.Markers.Contains(GameScanner.SdkFunctionMarker));

    public bool UsesDirectInput => Files.Any(f => f.Imports.Contains("dinput8.dll", StringComparer.OrdinalIgnoreCase)
                                                  || f.Markers.Contains("dinput8.dll", StringComparer.OrdinalIgnoreCase));

    public bool UsesXInput => Files.Any(f => f.Imports.Concat(f.Markers)
        .Any(n => n.StartsWith("xinput", StringComparison.OrdinalIgnoreCase)));
}

/// <summary>
/// Looks through a game folder for how the game accesses wheels, to decide whether the
/// replacement Logitech SDK DLL can work for it. Reads files only.
/// </summary>
public static class GameScanner
{
    public const string SdkFunctionMarker = "LogiSteeringInitialize";

    private static readonly string[] Markers =
    [
        "LogitechSteeringWheelEnginesWrapper.dll",
        "LogitechSteeringWheel.dll",
        "LogitechWheel.dll",
        "LogitechGSDK.dll",
        "LogitechGArxControlEnginesWrapper.dll",
        "LogitechLedEnginesWrapper.dll",
        SdkFunctionMarker,
        "dinput8.dll",
        "xinput1_3.dll",
        "xinput1_4.dll",
        "xinput9_1_0.dll",
    ];

    public static GameScanResult Scan(string folder, int maxDepth = 2)
    {
        var files = new List<GameFileReport>();
        foreach (var path in EnumerateBinaries(folder, maxDepth))
        {
            try
            {
                IReadOnlyList<string> imports;
                try
                {
                    imports = ReadImports(path);
                }
                catch (BadImageFormatException)
                {
                    imports = []; // packed or not a PE file; the text search still works
                }

                var markers = FindMarkers(path);
                if (imports.Count > 0 || markers.Count > 0)
                {
                    files.Add(new GameFileReport(path, imports, markers));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                // Not readable or not a program; skip.
            }
        }

        return new GameScanResult(files);
    }

    private static IEnumerable<string> EnumerateBinaries(string folder, int maxDepth)
    {
        var pending = new Queue<(string Dir, int Depth)>([(folder, 0)]);
        while (pending.TryDequeue(out var item))
        {
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(item.Dir).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (Directory.Exists(entry))
                {
                    if (item.Depth < maxDepth)
                    {
                        pending.Enqueue((entry, item.Depth + 1));
                    }
                }
                else if ((entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                          || entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                         // Our own DLLs name the Logitech DLLs too and say nothing about the game.
                         && !File.Exists(entry + FfbWheel.Setup.GameFiles.MarkerSuffix))
                {
                    yield return entry;
                }
            }
        }
    }

    /// <summary>
    /// Whether a program is 64-bit (x64 or ARM64), from the machine field of its PE header.
    /// Null if the file is not a Windows program.
    /// </summary>
    public static bool? Is64Bit(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[64];
            if (stream.Read(header) < 64 || header[0] != 'M' || header[1] != 'Z')
            {
                return null;
            }

            stream.Position = BitConverter.ToInt32(header[0x3C..]);
            Span<byte> pe = stackalloc byte[6];
            if (stream.Read(pe) < 6 || pe[0] != 'P' || pe[1] != 'E' || pe[2] != 0 || pe[3] != 0)
            {
                return null;
            }

            return BitConverter.ToUInt16(pe[4..]) switch
            {
                0x8664 or 0xAA64 => true, // x64, ARM64
                0x014C => false,          // x86
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>DLL names from the import and delay-import tables.</summary>
    public static IReadOnlyList<string> ReadImports(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var headers = pe.PEHeaders;
        if (headers.PEHeader is null)
        {
            return [];
        }

        var names = new List<string>();
        ReadDescriptors(pe, headers, headers.PEHeader.ImportTableDirectory, 20, 12, names);
        ReadDescriptors(pe, headers, headers.PEHeader.DelayImportTableDirectory, 32, 4, names);
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ReadDescriptors(
        PEReader pe, PEHeaders headers, DirectoryEntry directory, int size, int nameOffset, List<string> names)
    {
        if (directory.RelativeVirtualAddress == 0 || !TryGetSection(pe, headers, directory.RelativeVirtualAddress, out var table))
        {
            return;
        }

        for (var offset = 0; offset + size <= table.Length && names.Count < 1000; offset += size)
        {
            var nameRva = BitConverter.ToInt32(table.Slice(offset + nameOffset, 4));
            if (nameRva == 0)
            {
                break;
            }

            if (TryGetSection(pe, headers, nameRva, out var name))
            {
                var end = name.IndexOf((byte)0);
                names.Add(Encoding.ASCII.GetString(end < 0 ? name : name[..end]));
            }
        }
    }

    private static bool TryGetSection(PEReader pe, PEHeaders headers, int rva, out ReadOnlySpan<byte> data)
    {
        foreach (var section in headers.SectionHeaders)
        {
            if (rva >= section.VirtualAddress && rva < section.VirtualAddress + Math.Max(section.VirtualSize, section.SizeOfRawData))
            {
                var block = pe.GetSectionData(rva);
                data = block.Length > 0 ? block.GetContent().AsSpan() : default;
                return block.Length > 0;
            }
        }

        data = default;
        return false;
    }

    /// <summary>Marker names found anywhere in the file, as ASCII or UTF-16 text (case-insensitive).</summary>
    public static IReadOnlyList<string> FindMarkers(string path)
    {
        var patterns = Markers
            .SelectMany(m => new[]
            {
                (Marker: m, Bytes: Encoding.ASCII.GetBytes(m.ToLowerInvariant())),
                (Marker: m, Bytes: Encoding.Unicode.GetBytes(m.ToLowerInvariant())),
            })
            .ToList();
        var longest = patterns.Max(p => p.Bytes.Length);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var stream = File.OpenRead(path);
        var buffer = new byte[1 << 20];
        var carry = 0;
        int read;
        while ((read = stream.Read(buffer, carry, buffer.Length - carry)) > 0)
        {
            var length = carry + read;
            var window = buffer.AsSpan(0, length);
            for (var i = 0; i < length; i++)
            {
                // ASCII lower-casing in place is enough for these names.
                if (window[i] is >= (byte)'A' and <= (byte)'Z')
                {
                    window[i] += 32;
                }
            }

            foreach (var (marker, bytes) in patterns)
            {
                if (!found.Contains(marker) && window.IndexOf(bytes) >= 0)
                {
                    found.Add(marker);
                }
            }

            carry = Math.Min(longest, length);
            window[(length - carry)..].CopyTo(buffer);
        }

        return found.ToList();
    }
}
