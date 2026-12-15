# Guestbook and art-delivery disk storage

## Scope and security

New guestbook images and delivery attachments use `MediaDiskStorage`, the same
atomic disk-writing implementation used by ordinary admin media uploads. Ordinary
media retains its existing public root and metadata. Protected images use a
**separate private root** and metadata in `GUESTBOOK_IMAGES` / `ART_DELIVERY_ASSETS`,
not `MEDIA_ASSETS`. They therefore cannot be fetched via `/api/client/media/{id}`
or accidentally removed by ordinary media's unreferenced-file cleanup.

Keep existing feature image endpoints. Guestbook reads check message and parent
visibility; delivery reads check UID/claim code, ready/delivered status and removed
state. Admin authorization and `no-store` responses are unchanged. No browser/API
contract changes or Web deployment are required. Do not create an IIS virtual
directory, static-file mapping, CDN route, or public share for the private root.

Guestbook files remain compressed WebP and delivery files remain lossless PNG. IDs, URLs, moderation, audit,
delivery status and business timestamps are unchanged. External links are untouched.

## Deployment prerequisites (manual)

1. Back up the DB and existing media. Record/verify the backup recovery procedure.
2. Configure API `appsettings`:

   ```json
   { "Media": { "PrivateRootPath": "D:\\ToBeClarifyData\\PrivateMedia" } }
   ```

   This is an example, not an assumed existing server path. Choose an absolute
   persistent folder outside **all** IIS site roots and deployment/sync/purge targets,
   and outside `Media:RootPath`. The API rejects a private root inside its own content
   root or overlapping its public media root; the operator must additionally verify
   other IIS sites/virtual directories do not publish it. Grant the API app-pool and
   maintenance identity read/write permissions; do not grant anonymous HTTP access.
   Back up this directory together with the DB. Every API instance must see the same
   persistent files. Keep storage directories operator-owned; links/reparse points
   in file paths are rejected.
3. Check that the metadata columns from the [file storage migration](../db/migrations/20261020_03_private_image_files.sql)
   exist. For pre-migration databases, complete the original file export and
   verification with a compatible older release before installing this API.
4. For the [P3 migration](../db/migrations/20261216_03_retire_image_fallbacks_and_conflicts.sql),
   check that neither legacy blob column contains data and every legacy avatar
   has an active media ID and a readable thumbnail. Back up affected fields,
   deploy this API, and verify on the host before removing the columns.
   Recheck counts, hashes, public avatars and private images after DDL.

## Verify files on the production host

Run in the installed API directory with its settings and service identity.
The command exits without starting the HTTP listener or background workers.

```powershell
dotnet ToBeClarify.Api.dll --private-image-migration=verify
```

The verifier reads the stored path, length and SHA-256 for all guestbook images
and all delivery images, including hidden, detached and soft-removed images.
It checks the files without modifying them or the database. Compare the two
reported counts and byte totals with MariaDB. Missing or corrupt files and
incomplete metadata must be investigated before proceeding. Avoid concurrent
media changes during verification. The old copy and blob cleanup modes are retired.

## Failure, deletion and retention

Disk and DB cannot share a transaction. Write complete files atomically **before**
recording references; retain an unreferenced file on rollback/ambiguous commit,
rather than risk deleting a committed image. Temporary writes are removed on normal
failure (process crashes may leave `.tmp` files). Report candidates without deletion:

```powershell
dotnet ToBeClarify.Api.dll --private-image-migration=report-orphans
```

This report is not permission to delete, and may include active uploads. Schedule
cleanup only with a separate approved retention policy, upload/maintenance pause,
reference recheck and backup. Guestbook image removal detaches the message's ID and
keeps image metadata/file for retention; access then fails the association check.
Delivery soft removal retains its metadata/file and blocks reads. Hiding messages
does not delete files. There is intentionally no automatic private-file deletion.

## Rollback

Restore files together with their corresponding database metadata. Recreate
the old nullable columns from the pre-change schema and restore any archived
values before rolling back to an API that references those columns. A database
backup alone cannot recover image files.

## Manual production verification and encrypted P1 backup

Run **Verify private images** from main after the deployment succeeds. With
`backup_keys` empty it runs only the installed API's `verify` command. Compare
both image counts and byte totals with MariaDB. The job never clears database
columns, copies files into IIS, or uploads media to GitHub.

For the scoped delivery backup, a DBA can supply a comma-separated list of
lowercase hex SHA-256 digests of each selected UTF-8 relative STORAGE_PATH.
Deliveries must use the API's canonical delivery/GUID/hash.png layout.
Only selected images are copied. Each backup is encrypted with Windows DPAPI
(CurrentUser), read back, decrypted, and checked against the file digest.
The directory is `%LOCALAPPDATA%\ToBeClarify\PrivateBackups\<run-id>-<attempt>`
under the runner identity. A partial backup or missing totals must block cleanup.

Retain the runner profile and keys. For recovery under the same Windows account
on that host, look up the retained row's path digest, read its `<digest>.dpapi`
file, and call `ProtectedData.Unprotect(bytes, null, CurrentUser)`. Verify the
length and SHA-256 against the retained metadata before a separately approved
restore. This local safety copy does not replace independent disaster recovery
backups. Do not expose paths, private files or configuration in Actions logs.
