using StroopwafelCast.Core.Scanning;

namespace StroopwafelCast.Tests.Scanning;

/// <summary>Which filesystem a library folder is on, read from /proc/self/mountinfo lines.</summary>
public sealed class MountTableTests
{
    private static readonly string[] MountInfo =
    [
        "46 1 252:1 / / rw,relatime shared:1 - ext4 /dev/mapper/ubuntu--vg-ubuntu--lv rw",
        "120 34 0:55 / /run/user/1000/gvfs rw,nosuid,nodev,relatime shared:300 - fuse.gvfsd-fuse gvfsd-fuse rw,user_id=1000,group_id=1000",
        "130 46 0:60 / /mnt/nas rw,relatime shared:310 - cifs //192.168.1.10/media rw,vers=3.1.1",
        "131 46 0:61 / /mnt/tank/media rw,relatime - zfs tank/media rw,xattr,posixacl",
        "132 46 0:62 / /media/my\\040films rw - nfs4 nas:/films rw",
        "133 131 0:63 / /mnt/tank/media/pool rw master:7 propagate_from:2 - fuse.mergerfs a:b rw",
        // Mounted over an earlier mount on the same point: the later one is what's there.
        "140 46 0:70 / /mnt/usb rw - ext4 /dev/sdb1 rw",
        "141 46 0:71 / /mnt/usb rw - nfs nas:/usb rw",
    ];

    [Theory]
    [InlineData("/home/you/Videos", "ext4", false)]
    [InlineData("/run/user/1000/gvfs/smb-share:server=nas,share=media/Films", "fuse.gvfsd-fuse", true)]
    [InlineData("/mnt/nas/Video/Series", "cifs", true)]
    [InlineData("/mnt/nasty", "ext4", false)] // not under /mnt/nas
    [InlineData("/mnt/tank/media/films", "zfs", false)]
    [InlineData("/mnt/tank/media/pool/films", "fuse.mergerfs", false)] // local FUSE: changes go through this kernel
    [InlineData("/media/my films/Harbour Lights (1979)", "nfs4", true)]
    [InlineData("/mnt/usb", "nfs", true)]
    public void Finds_the_deepest_mount_and_whether_it_is_a_network_share(string path, string type, bool network)
    {
        var found = MountTable.TypeOf(path, MountInfo);
        Assert.Equal(type, found);
        Assert.Equal(network, MountTable.IsNetwork(found!));
    }

    [Fact]
    public void Gives_the_mount_point_device_and_source()
    {
        Assert.Equal(new Mount("/mnt/tank/media", "0:61", "zfs", "tank/media"), MountTable.Find("/mnt/tank/media/films/Harbour Lights", MountInfo));
        Assert.Equal(new Mount("/media/my films", "0:62", "nfs4", "nas:/films"), MountTable.Find("/media/my films", MountInfo));
        Assert.Equal("/", MountTable.Find("/home/you", MountInfo)!.MountPoint);
        Assert.Null(MountTable.Find("/x", []));
    }

    [Fact]
    public void Lists_the_disks_and_shares_people_keep_files_on()
    {
        string[] lines =
        [
            .. MountInfo,
            "22 46 0:21 / /proc rw - proc proc rw",
            "23 46 0:22 / /sys rw - sysfs sysfs rw",
            "24 46 0:5 / /dev rw - devtmpfs udev rw",
            "25 46 0:23 / /run rw - tmpfs tmpfs rw",
            "26 46 0:24 / /run/media/me/USB rw - exfat /dev/sdc1 rw",
            "27 46 7:1 / /snap/core/1 ro - squashfs /dev/loop1 ro",
            "28 46 8:1 / /boot/efi rw - vfat /dev/sda1 rw",
            "29 46 252:1 /etc/hosts /etc/hosts rw - ext4 /dev/root rw",
            "30 46 0:80 / /config rw - zfs tank/apps rw",
        ];
        Assert.Equal(
            ["/", "/run/user/1000/gvfs", "/mnt/nas", "/mnt/tank/media", "/media/my films", "/mnt/tank/media/pool", "/mnt/usb", "/run/media/me/USB", "/config"],
            MountTable.All(lines).Select(m => m.MountPoint));
        Assert.Equal("nfs", MountTable.All(lines).Single(m => m.MountPoint == "/mnt/usb").Type); // the later mount covers the earlier
    }

    [Fact]
    public void Reads_this_machine()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "reads /proc");
        Assert.NotNull(MountTable.TypeOf(Path.GetTempPath()));
    }
}
