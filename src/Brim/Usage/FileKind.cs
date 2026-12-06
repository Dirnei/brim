using Brim.Sessions;

namespace Brim.Usage;

/// <summary>What a file is, as far as its extension tells. Decides its colour in the treemap.</summary>
internal enum FileKind
{
    Video,
    Images,
    Audio,
    Archives,
    Documents,
    Code,
    Programs,
    DiskImages,
    Other,
}

internal static class FileKinds
{
    public const int Count = 9;

    private static readonly string[] Names =
        ["Video", "Images", "Audio", "Archives", "Documents", "Code", "Programs and system", "Disk images", "Other"];

    /// <summary>Muted tints, chosen to stay apart from each other on a light ground. 0xAARRGGBB.</summary>
    private static readonly uint[] Colours =
    [
        0xFFC8553D, 0xFFE0A33A, 0xFF8E6BBF, 0xFF7A8B3C, 0xFF3F8FB5, 0xFF2FA58A, 0xFF6B7C93, 0xFFB5567E, 0xFFABAFB3,
    ];

    private static readonly Dictionary<string, FileKind> ByExtension = Build();
    private static readonly Dictionary<string, FileKind>.AlternateLookup<ReadOnlySpan<char>> Lookup =
        ByExtension.GetAlternateLookup<ReadOnlySpan<char>>();

    public static string NameOf(FileKind kind) => Names[(int)kind];

    public static uint ColourOf(FileKind kind) => Colours[(int)kind];

    /// <summary>The kind of a file, from the part of its name after the last dot.</summary>
    public static FileKind Of(ReadOnlySpan<char> fileName)
    {
        var dot = fileName.LastIndexOf('.');
        return dot > 0 && Lookup.TryGetValue(fileName[(dot + 1)..], out var kind) ? kind : FileKind.Other;
    }

    /// <summary>Space occupied by each kind of file below a directory, indexed by <see cref="FileKind"/>.</summary>
    public static long[] Sum(ScanTree tree, int root, CancellationToken cancellationToken = default)
    {
        var totals = new long[Count];
        var pending = new Stack<int>();
        pending.Push(root);
        var visited = 0;

        while (pending.TryPop(out var node))
        {
            if ((++visited & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (tree.IsDirectory(node))
            {
                foreach (var child in tree.Children(node))
                {
                    pending.Push(child);
                }
            }
            else
            {
                totals[(int)Of(tree.Name(node))] += tree.AllocatedBytes(node);
            }
        }

        return totals;
    }

    private static Dictionary<string, FileKind> Build()
    {
        var map = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        Add(FileKind.Video, "mp4 mkv avi mov wmv webm m4v mpg mpeg flv ts m2ts vob 3gp");
        Add(FileKind.Images, "jpg jpeg png gif bmp tif tiff webp heic raw cr2 nef arw dng psd svg ico avif");
        Add(FileKind.Audio, "mp3 flac wav ogg m4a aac wma opus aiff mid");
        Add(FileKind.Archives, "zip 7z rar tar gz bz2 xz zst cab msi msix appx nupkg jar pak");
        Add(FileKind.Documents, "pdf doc docx xls xlsx ppt pptx txt md rtf odt ods epub csv json xml yaml yml log html htm");
        Add(FileKind.Code, "cs c cpp h hpp js ts tsx jsx py rs go java kt swift php rb sql sh ps1 css scss razor csproj sln pdb obj lib o a map");
        Add(FileKind.Programs, "exe dll sys drv ocx so dylib mui winmd efi cat inf bin dat db sqlite etl edb mum manifest");
        Add(FileKind.DiskImages, "iso vhd vhdx vmdk vdi wim esd img dmg qcow2 swp tmp bak");
        return map;

        void Add(FileKind kind, string extensions)
        {
            foreach (var extension in extensions.Split(' '))
            {
                map[extension] = kind;
            }
        }
    }
}
