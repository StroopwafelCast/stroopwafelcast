using StroopwafelCast.Core.Data;
using StroopwafelCast.Core.Entities;
using StroopwafelCast.Core.Libraries;
using Microsoft.EntityFrameworkCore;

namespace StroopwafelCast.Core.Recordings;

/// <summary>
/// Recordings are items of one hidden library (<see cref="LibraryType.Recordings"/>), so the player, progress, played
/// state and Continue Watching work for them as for films. It's never listed, scanned, watched or matched with TMDB.
/// Each recordings folder is a <see cref="LibraryFolder"/> of it: choosing another folder adds one, so recordings
/// already made keep theirs. It's our own output folder, never a media folder.
/// </summary>
public static class RecordingLibrary
{
    public const string Name = "Recordings";

    /// <summary>The library's folder row for <paramref name="folder"/>, made (with the library) when missing.</summary>
    public static async Task<Guid> FolderIdAsync(StroopwafelCastDbContext db, string folder, CancellationToken ct)
    {
        var path = LibraryPaths.Normalize(Path.GetFullPath(folder));
        var library = await db.Libraries.Include(l => l.Folders).FirstOrDefaultAsync(l => l.Type == LibraryType.Recordings, ct);
        if (library is null)
        {
            library = new Library
            {
                Name = Name, Type = LibraryType.Recordings, WatchFolders = false, AutoCollections = false, PreferLocalArt = false, SortOrder = int.MaxValue,
            };
            db.Libraries.Add(library);
        }
        var row = library.Folders.FirstOrDefault(f => f.Path == path);
        if (row is null)
        {
            row = new LibraryFolder { Path = path, LibraryId = library.Id };
            library.Folders.Add(row);
        }
        await db.SaveChangesAsync(ct);
        return row.Id;
    }

    /// <summary>Every recordings folder there is (the current one and those older recordings are in).</summary>
    public static Task<List<string>> FoldersAsync(StroopwafelCastDbContext db, CancellationToken ct) =>
        db.LibraryFolders.AsNoTracking().Where(f => f.Library.Type == LibraryType.Recordings).Select(f => f.Path).ToListAsync(ct);

    /// <summary>
    /// Deletes a recorded recording: its file (only ever one in a recordings folder, never anything in a media folder,
    /// and its show's folder once empty) and its item; the row stays as history (<see cref="Recording.DeletedAt"/>).
    /// Saves. The error when the file couldn't be deleted (then nothing changes).
    /// </summary>
    public static async Task<string?> DeleteAsync(StroopwafelCastDbContext db, Recording recording, DateTime now, CancellationToken ct)
    {
        if (recording.LibraryFolderId is { } folderId && recording.RelativePath is { } relative
            && await db.LibraryFolders.AsNoTracking().Where(f => f.Id == folderId).Select(f => f.Path).FirstOrDefaultAsync(ct) is { } folder)
        {
            var path = Path.Combine(folder, relative);
            if (IsInside(path, await FoldersAsync(db, ct)))
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    var dir = Path.GetDirectoryName(path);
                    if (dir is not null && LibraryPaths.Normalize(dir) != LibraryPaths.Normalize(folder) && Directory.Exists(dir)
                        && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return ex.Message;
                }
            }
        }
        if (recording.ItemId is { } itemId) await db.Items.Where(i => i.Id == itemId).ExecuteDeleteAsync(ct);
        recording.ItemId = null;
        recording.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Whether <paramref name="path"/> is inside one of the recordings folders (deleting a recording only touches those).</summary>
    public static bool IsInside(string path, IEnumerable<string> folders)
    {
        var full = Path.GetFullPath(path);
        return folders.Any(f => full.StartsWith(LibraryPaths.Normalize(Path.GetFullPath(f)) + Path.DirectorySeparatorChar, StringComparison.Ordinal));
    }
}
