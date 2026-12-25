---
title: Run 3.x and 4.x side by side
description: How to replace the servers of a 3.x cluster one by one, and what to avoid until the last one is gone.
---

You can move a cluster from 3.x to 4.x without stopping it. No release is tested in this combination, so keep the time short. If you can stop the cluster for the upgrade, do that instead.

## Steps

1. Update the servers to the latest 3.x release.
2. If you used the binary serializer, [convert the data](binary-job-data.md) now. 4.x cannot read it.
3. Run [the 4.0 upgrade script](schema/from-3x.md), and the mandatory scripts of [the later releases](schema/4x-releases.md) up to your version. 3.x keeps working on the new columns.
4. Replace the servers one by one. Use the same `InstanceName`, table prefix and JSON serializer as before.
5. After the last 3.x server has stopped, run [the 4.0 index script](schema/from-3x.md#the-index-script).

## Until the last 3.x server is gone

| Do not | Because |
|---|---|
| Add or change a [calendar](../triggers/calendars.md) from 4.x | 3.x cannot read it, logs errors and starts jobs late |
| Store a `Dictionary<string, string>` in job data from 4.x, with Newtonsoft.Json | 3.x cannot read it. Store it as a string |
| Change a trigger with a [retry policy](../jobs/retries.md) from 3.x | The policy is lost |
| Rely on retries | A run that fails on a 3.x server is not retried |
| Rely on [limits for the whole cluster](../operations/cluster-limits.md), or on job types a server refuses | 3.x does not know them |
| Pause or resume a job group from both versions | Only 4.x remembers paused job groups. Use one version, and check the result |

If 3.x logs `Couldn't retrieve calendar`, write the calendar again from a 3.x server.

Other new features also need every server on the new version. [Schema changes in 4.x releases](schema/4x-releases.md) lists them.

## Go back to 3.x

3.x starts on the upgraded database. Do this first:

- If you ran the index script, run `3.20/index_alignment_<db>.sql` for the old indexes.
- Write the calendars again from 3.x if 4.x changed them.

## Next

- [Upgrade a 3.x database](database.md)
- [Rolling updates](../operations/rolling-updates.md): from one 4.x release to the next
