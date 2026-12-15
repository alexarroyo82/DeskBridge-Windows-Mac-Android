#pragma once
#include <fcntl.h>
#include <sys/types.h>
#include <sys/stat.h>
#include <sys/mount.h>
#include <sys/acl.h>
#include <unistd.h>
#include <errno.h>

// Import the POSIX variadic entry point into Swift as a fixed signature.
static inline int db_openat(int directory, const char *name, int flags, mode_t mode) {
    return openat(directory, name, flags, mode);
}

// Temporary names and the final exclusive rename share this pinned namespace.
// Deny entries are common on a user's Desktop. An allow entry can also be
// inherited by a partial file, so fail closed on all such entries.
static inline int db_private_download_directory(int directory) {
    struct stat info;
    struct statfs volume;
    if (fstat(directory, &info) != 0 || !S_ISDIR(info.st_mode) ||
        info.st_uid != geteuid() || (info.st_mode & (S_IWGRP | S_IWOTH)) ||
        fstatfs(directory, &volume) != 0 || !(volume.f_flags & MNT_LOCAL) ||
        (volume.f_flags & MNT_IGNORE_OWNERSHIP)) return 0;

    acl_t acl = acl_get_fd_np(directory, ACL_TYPE_EXTENDED);
    if (acl == NULL) return errno == ENOENT;
    // Append a sentinel to this in-memory ACL copy so iterator failures cannot
    // masquerade as an empty or successfully exhausted permission list.
    acl_entry_t end;
    if (acl_create_entry(&acl, &end) != 0) { acl_free(acl); return 0; }
    acl_entry_t entry;
    int selector = ACL_FIRST_ENTRY;
    int safe = 0;
    while (acl_get_entry(acl, selector, &entry) == 0) {
        if (entry == end) { safe = 1; break; }
        acl_tag_t tag;
        if (acl_get_tag_type(entry, &tag) != 0 || tag != ACL_EXTENDED_DENY) break;
        selector = ACL_NEXT_ENTRY;
    }
    acl_free(acl);
    return safe;
}

static inline int db_owns_partial(int directory, const char *name, int file) {
    struct stat opened, named;
    return fstat(file, &opened) == 0 && opened.st_nlink == 1 &&
        fstatat(directory, name, &named, AT_SYMLINK_NOFOLLOW) == 0 &&
        S_ISREG(named.st_mode) && opened.st_dev == named.st_dev && opened.st_ino == named.st_ino;
}
