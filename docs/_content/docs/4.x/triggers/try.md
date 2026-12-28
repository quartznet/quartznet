---
title: Try a schedule
description: See what a cron expression means and when it runs next, with Quartz.NET itself in your browser.
layout: playground.html
---

Quartz.NET 4.x computes the result on your computer, with the parser your app uses. Nothing is sent to a server.

- **Quartz** has six or seven fields and starts with the seconds. **Unix** has five, as in a crontab. See [other cron dialects](../reference/cron-dialects.md).
- **`H`** needs the name of a trigger, so it cannot be tried here. See [Spread the load](cron.md#spread-the-load).
- **3.x** reads some expressions in another way. [Cron changes](../upgrade/cron.md) lists the differences.

## Next

- [Cron triggers](cron.md): common schedules, and how to use one
- [Cron expressions](../reference/cron.md): every character and rule
- [Time zones and daylight saving](time-zones.md)
