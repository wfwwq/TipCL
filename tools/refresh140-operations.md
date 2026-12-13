# One-time v1.4.0 attachment exchange

Scope: wfwwq/TipCL release 479231063 only. Neither scripts nor workflows move a
tag, publish or edit release metadata, change a repository ref, or update feeds.
The tag stays on 697d8384; new launchers are built from 7cb038e6. The unchanged
old extension files are intentional compatibility downloads, not duplicate builds.

## Review before activation

1. Check out the successful, owner-triggered maintenance build. Verify the outer
   GitHub artifact ID, size and digest; its exact flat 32 entries; both catalogs;
   the new WPF checksum; and all 66 lines of SHA256SUMS, including the 35 retained
   historical entries. The aggregate excludes itself. Run the following without tokens:

   ```
   python3 -I -B tools/test-refresh140.py
   python3 -I -B tools/test-refresh140-swap.py
   python3 -I -B tools/refresh140.py verify extracted 49046725347 db32cc1a67dd5ce5a75f7952e85928fa54730279
   ```

2. Only the four controller files are added in the next commit. **That commit
   cannot activate the exchange.** Review it before the separate activation.
   Only a direct, unforced owner push adding exactly the marker to this reviewed
   commit on refresh-compact can open the gate. No dispatch, schedule
   or re-run. An absent approval is the safe default.
3. The approval JSON must contain exactly the fixed CONTROL fields plus the
   reviewed controller parent SHA, integer artifact ID and byte count, outer
   archiveSha256, aggregate sums and WPF executable wpf hashes. Never infer
   these from the latest artifact or a previously published preview. Every
   original release ID and digest in refresh140-original.json must still match.

## Bounded operation

The read-only job downloads the exact approved ZIP by artifact ID. Before any
write-enabled job, it checks its size, SHA-256, flat entries, 32 approved file
contents, launchers, embedded pins, both catalogs and aggregate. It downloads all 46
public originals by canonical URL and stores a separate immutable rollback
artifact, v140-rollback-479231063-RUN_ID, with a 30-day requested retention.
Archive its ID and ZIP digest independently before relying on it long term.
The second job receives no user credentials. It validates that backup again,
validates the approved build and main gates, and uses the repository token
only for the asset operation. Newly downloaded bundles are never executed
in the privileged job. There are no tag/release creation or deletion APIs.

GitHub does not provide a transactional multi-file replacement. Temporary
names can be visible; a canonical name can be unavailable briefly between two
renames. During the switch an old feed checksum may reject a new executable;
never weaken the updater to hide that interval. No existing bytes are deleted
until all canonical URLs have been downloaded anonymously and their hashes
checked. Only then are 10 superseded IDs removed: nine hosts and the old aggregate.
The converter, both generations of packages and catalogs, and BUILD-2a957e2e.txt
retain their IDs. No standalone checksum files are created.

## Failure and recovery

An ordinary exception triggers ID-aware compensation. Lost replies are
reconciled against the inventory. Recreated deleted originals have new asset
IDs, even when their names and contents match. The gate will then refuse a
second attempt with the old lock. A process kill, unknown concurrent edit,
service outage or lost write permission can prevent automatic rollback. Do
not cancel an active exchange or re-run a failed activation.

If interrupted, freeze further automation. Read the job's staging namespace,
asset-ID map and backup artifact ID. Compare the live names, sizes, digests
and IDs to the original lock, immutable backup and approved candidate. Verify
the backup with `python3 -I -B tools/refresh140.py original extracted-original`.
Have the repository owner review discrepancies before intervention. Prefer
restoring each original ID from its recorded .prior name. Re-upload missing
originals only from the validated backup. Never delete unknown assets or use
a wildcard. After recovery verify all 46 public hashes, not just the tag.

After success, independently verify the public 67-item inventory, canonical
launcher bytes and all 66 checksum entries. Only then submit the WPF feed
checksum and matching WindowsAsset140 regression constant as a separate
review. Do not change the shared legacy Avalonia feed. Existing 1.4.0 users
must re-download manually; see BUILD-7cb038e6.txt in the new attachment set.
