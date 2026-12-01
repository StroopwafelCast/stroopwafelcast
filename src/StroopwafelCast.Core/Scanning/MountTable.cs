using System.Runtime.InteropServices;
using System.Text;

namespace StroopwafelCast.Core.Scanning;

/// <summary>
/// Which filesystem a folder is on, from <c>/proc/self/mountinfo</c> (Linux; in a container a bind mount shows the
/// host's type: <c>zfs</c>, <c>ext4</c>, <c>cifs</c>), and whether watching it can work. inotify only sees changes made
/// through this machine's kernel, so a network share (SMB, NFS, a gvfs/sshfs/rclone FUSE mount) never reports files
/// another computer copies onto its server. Local FUSE filesystems (mergerfs, Unraid's shfs, ntfs-3g) do.
/// </summary>
public static partial class MountTable
{
    private const string MountInfo = "/proc/self/mountinfo";

    private static readonly HashSet<string> Network = new(StringComparer.Ordinal)
    {
        "cifs", "smb3", "smbfs", "nfs", "nfs4", "9p", "ceph", "glusterfs", "afs", "ncpfs", "coda", "davfs", "lustre", "gpfs",
        "fuse.sshfs", "fuse.rclone", "fuse.gvfsd-fuse", "fuse.s3fs", "fuse.gcsfuse", "fuse.goofys", "fuse.davfs2", "fuse.smbnetfs",
        "fuse.curlftpfs", "fuse.glusterfs", "fuse.juicefs", "fuse.seaweedfs", "fuse.cephfs", "fuse.ceph-fuse",
    };

    /// <summary>The filesystem type of <paramref name="path"/>, or null when it can't be told (not Linux).</summary>
    public static string? TypeOf(string path) => Find(path)?.Type;

    /// <summary>The type of the deepest mount holding <paramref name="path"/>; a later mount on the same point covers an earlier one.</summary>
    public static string? TypeOf(string path, IEnumerable<string> mountInfoLines) => Find(path, mountInfoLines)?.Type;

    /// <summary>The mount holding <paramref name="path"/> (symlinks resolved), or null when it can't be told (not Linux).</summary>
    public static Mount? Find(string path)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(MountInfo)) return null;
        return Find(RealPath(path), File.ReadLines(MountInfo));
    }

    /// <summary>The deepest mount holding <paramref name="path"/>; a later mount on the same point covers an earlier one.</summary>
    public static Mount? Find(string path, IEnumerable<string> mountInfoLines)
    {
        Mount? found = null;
        foreach (var line in mountInfoLines)
        {
            // "36 35 98:0 /root /mnt rw,noatime master:1 - ext3 /dev/root rw": the device is field 3, the mount point
            // field 5; the type and the source follow " - ".
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-", 6);
            if (fields.Length < 5 || separator < 0 || separator + 1 >= fields.Length) continue;
            var mountPoint = Unescape(fields[4]);
            if (!Contains(mountPoint, path) || mountPoint.Length < (found?.MountPoint.Length ?? -1)) continue;
            found = new Mount(mountPoint, fields[2], fields[separator + 1],
                separator + 2 < fields.Length ? Unescape(fields[separator + 2]) : "");
        }
        return found;
    }

    public static bool IsNetwork(string type) => Network.Contains(type);

    /// <summary>Filesystems that hold no files of anyone's (the kernel's own, a container's layers, snaps).</summary>
    private static readonly HashSet<string> Pseudo = new(StringComparer.Ordinal)
    {
        "proc", "sysfs", "devtmpfs", "devpts", "tmpfs", "ramfs", "cgroup", "cgroup2", "pstore", "bpf", "tracefs", "debugfs",
        "securityfs", "configfs", "fusectl", "mqueue", "hugetlbfs", "autofs", "binfmt_misc", "efivarfs", "nsfs", "selinuxfs",
        "squashfs", "overlay", "rpc_pipefs", "nfsd", "fuse.portal", "fuse.snapfuse", "fuse.lxcfs", "fuse.doc", "devfs",
    };

    private static readonly string[] SystemRoots = ["/proc", "/sys", "/dev", "/run", "/boot", "/snap", "/etc", "/var/lib/docker", "/var/snap"];

    /// <summary>
    /// The mounted disks and shares people keep files on (the folder picker's places): not the kernel's own filesystems,
    /// nothing under <c>/proc</c>, <c>/sys</c>, <c>/dev</c>, <c>/run</c> (except removable disks in <c>/run/media</c> and
    /// GNOME's shares), <c>/boot</c> and the like; each mount point once, in the table's order.
    /// </summary>
    public static IReadOnlyList<Mount> All()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists(MountInfo)) return [];
        try
        {
            return All(File.ReadLines(MountInfo));
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <inheritdoc cref="All()"/>
    public static IReadOnlyList<Mount> All(IEnumerable<string> mountInfoLines)
    {
        var mounts = new List<Mount>();
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in mountInfoLines)
        {
            var fields = line.Split(' ');
            var separator = Array.IndexOf(fields, "-", 6);
            if (fields.Length < 5 || separator < 0 || separator + 1 >= fields.Length) continue;
            var mountPoint = Unescape(fields[4]);
            var type = fields[separator + 1];
            if (Pseudo.Contains(type) || !Kept(mountPoint, type)) continue;
            var mount = new Mount(mountPoint, fields[2], type, separator + 2 < fields.Length ? Unescape(fields[separator + 2]) : "");
            // A later mount on the same point covers the earlier one.
            if (at.TryGetValue(mountPoint, out var index)) mounts[index] = mount;
            else
            {
                at[mountPoint] = mounts.Count;
                mounts.Add(mount);
            }
        }
        return mounts;
    }

    private static bool Kept(string mountPoint, string type)
    {
        if (type == "fuse.gvfsd-fuse") return true; // /run/user/1000/gvfs: its folders are the shares
        if (Contains("/run/media", mountPoint) && mountPoint != "/run/media") return true;
        return !SystemRoots.Any(root => Contains(root, mountPoint));
    }

    private static bool Contains(string mountPoint, string path) =>
        mountPoint == "/"
        || path == mountPoint
        || (path.StartsWith(mountPoint, StringComparison.Ordinal) && path.Length > mountPoint.Length && path[mountPoint.Length] == '/');

    /// <summary>mountinfo escapes space, tab, newline and backslash as octal (<c>\040</c>); everything else is as is.</summary>
    private static string Unescape(string field)
    {
        if (!field.Contains('\\')) return field;
        var text = new StringBuilder(field.Length);
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && i + 3 < field.Length && IsOctal(field[i + 1]) && IsOctal(field[i + 2]) && IsOctal(field[i + 3]))
            {
                text.Append((char)(((field[i + 1] - '0') << 6) | ((field[i + 2] - '0') << 3) | (field[i + 3] - '0')));
                i += 3;
            }
            else
            {
                text.Append(field[i]);
            }
        }
        return text.ToString();

        static bool IsOctal(char c) => c is >= '0' and <= '7';
    }

    /// <summary>The path with every symlink resolved (a library at /media/films → /mnt/tank/films is on tank's filesystem).</summary>
    private static string RealPath(string path)
    {
        try
        {
            var resolved = realpath(path, IntPtr.Zero);
            if (resolved == IntPtr.Zero) return path;
            try
            {
                return Marshal.PtrToStringUTF8(resolved) ?? path;
            }
            finally
            {
                free(resolved);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return path;
        }
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr realpath(string path, IntPtr resolved);

    [LibraryImport("libc")]
    private static partial void free(IntPtr pointer);
}

/// <summary>
/// A mounted filesystem: where (<c>MountPoint</c>), which (<c>Device</c>, <c>major:minor</c>: the same for every bind
/// mount of one filesystem), its <c>Type</c> and what's mounted (<c>Source</c>: <c>/dev/sdb1</c>, <c>//nas/home</c>).
/// </summary>
public sealed record Mount(string MountPoint, string Device, string Type, string Source);
