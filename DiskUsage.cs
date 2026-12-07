using System.IO;
using System.IO.Enumeration;

namespace Vigie;

/// <summary>Répartition de l'espace d'un lecteur par catégorie (parcours de tous les fichiers, en arrière-plan).</summary>
sealed class DiskUsage
{
    public static readonly string[] Names = { "Système", "Applications", "Jeux", "Vidéos", "Photos", "Musique", "Documents", "Autre" };
    public const int System = 0, Apps = 1, Games = 2, Videos = 3, Photos = 4, Music = 5, Docs = 6, Other = 7;

    public readonly long[] Bytes = new long[Names.Length];
    public long Scanned => Bytes.Sum();
    public volatile bool Done;

    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".mpg", ".mpeg", ".ts", ".m2ts" };
    static readonly HashSet<string> PhotoExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff", ".raw", ".cr2", ".nef", ".arw", ".dng", ".psd", ".svg" };
    static readonly HashSet<string> MusicExt = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".m4a", ".wma", ".opus", ".alac", ".aiff" };
    static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".txt", ".rtf", ".md", ".csv", ".epub" };
    static readonly HashSet<string> AppExt = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll", ".msi", ".sys", ".appx", ".msix" };
    static readonly string[] GameDirs = { @"\steamapps\", @"\Epic Games\", @"\Riot Games\", @"\XboxGames\", @"\GOG Galaxy\Games\", @"\Ubisoft Game Launcher\games\", @"\EA Games\", @"\Battle.net\" };
    static readonly string[] AppDirs = { @"\Program Files\", @"\Program Files (x86)\", @"\ProgramData\", @"\AppData\" };

    /// <summary>Catégorie d'un fichier : l'emplacement prime (Windows, jeux, programmes), puis l'extension.</summary>
    public static int Classify(string dir, string name)
    {
        var d = dir.EndsWith('\\') ? dir : dir + "\\";
        if (d.Length >= 3 && d.AsSpan(2).StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase)) return System;
        foreach (var g in GameDirs) if (d.Contains(g, StringComparison.OrdinalIgnoreCase)) return Games;
        foreach (var a in AppDirs) if (d.Contains(a, StringComparison.OrdinalIgnoreCase)) return Apps;
        var ext = Path.GetExtension(name);
        if (VideoExt.Contains(ext)) return Videos;
        if (PhotoExt.Contains(ext)) return Photos;
        if (MusicExt.Contains(ext)) return Music;
        if (DocExt.Contains(ext)) return Docs;
        if (AppExt.Contains(ext)) return Apps;
        return Other;
    }

    /// <summary>Parcourt les lecteurs donnés ; les dossiers inaccessibles sont ignorés (comptés plus tard comme système).</summary>
    public static DiskUsage Start(IEnumerable<string> roots)
    {
        var u = new DiskUsage();
        var list = roots.ToList();
        Task.Run(() =>
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false };
            foreach (var root in list)
            {
                // Les fichiers système de la racine (pagefile, hiberfil) sont lus à part : AttributesToSkip ne les filtre pas, mais ils sont classés Système
                var files = new FileSystemEnumerable<(int Cat, long Len)>(root,
                    (ref FileSystemEntry e) => (e.Directory.Length <= 3 && (e.Attributes & FileAttributes.System) != 0 ? System : Classify(e.Directory.ToString(), e.FileName.ToString()), e.Length), opts)
                { ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory };
                try { foreach (var (cat, len) in files) Interlocked.Add(ref u.Bytes[cat], len); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            u.Done = true;
        });
        return u;
    }
}
