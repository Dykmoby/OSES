#!/bin/sh
# OSES, one-off: the programs initramfs-split.sh needs. Installed by convert-card.sh as /etc/initramfs-tools/hooks/oses-split.
case "${1:-}" in prereqs) echo ""; exit 0 ;; esac
. /usr/share/initramfs-tools/hook-functions
for p in e2fsck resize2fs sfdisk blockdev; do
    copy_exec "/usr/sbin/$p" /sbin
done
# Under its own name: "mke2fs" here is busybox, which cannot make ext4.
copy_exec /usr/sbin/mke2fs /sbin/oses-mke2fs
copy_file config /etc/mke2fs.conf
for p in tee grep sed dd od tr sort tail date sleep sync; do copy_exec "/usr/bin/$p" /bin; done
exit 0
