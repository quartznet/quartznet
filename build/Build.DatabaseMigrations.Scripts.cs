using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// The migration definitions themselves: which index set each version expects, and the content of
/// every generated script. See <c>Build.DatabaseMigrations.cs</c> for the dialect-specific emitters.
/// </summary>
partial class Build
{
    /// <param name="Name">The index name, with the default prefix.</param>
    /// <param name="Table">The table it is on, with the default prefix.</param>
    /// <param name="Columns">The columns, with any direction.</param>
    /// <param name="AddedBy">
    /// The release whose migration added the index to a table that was already there, as on
    /// <see cref="SchemaColumn" />: the migration that created the table leaves it out.
    /// </param>
    sealed record IndexDef(string Name, string Table, string Columns, string AddedBy = null);

    static readonly IndexDef[] MySqlOracleFirebird3X =
    [
        new("IDX_QRTZ_J_REQ_RECOVERY", TableJobs, "SCHED_NAME, REQUESTS_RECOVERY"),
        new("IDX_QRTZ_J_GRP", TableJobs, "SCHED_NAME, JOB_GROUP"),
        new("IDX_QRTZ_T_J", TableTriggers, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
        new("IDX_QRTZ_T_JG", TableTriggers, "SCHED_NAME, JOB_GROUP"),
        new("IDX_QRTZ_T_C", TableTriggers, "SCHED_NAME, CALENDAR_NAME"),
        new("IDX_QRTZ_T_N_STATE", TableTriggers, "SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP, TRIGGER_STATE"),
        new("IDX_QRTZ_T_N_G_STATE", TableTriggers, "SCHED_NAME, TRIGGER_GROUP, TRIGGER_STATE"),
        new("IDX_QRTZ_T_NEXT_FIRE_TIME", TableTriggers, "SCHED_NAME, NEXT_FIRE_TIME"),
        new("IDX_QRTZ_T_NFT_ST", TableTriggers, "SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME"),
        new("IDX_QRTZ_T_NFT_ST_MISFIRE", TableTriggers, "SCHED_NAME, MISFIRE_INSTR, NEXT_FIRE_TIME, TRIGGER_STATE"),
        new("IDX_QRTZ_T_NFT_ST_MISFIRE_GRP", TableTriggers, "SCHED_NAME, MISFIRE_INSTR, NEXT_FIRE_TIME, TRIGGER_GROUP, TRIGGER_STATE"),
        new("IDX_QRTZ_FT_INST_JOB_REQ_RCVRY", TableFired, "SCHED_NAME, INSTANCE_NAME, REQUESTS_RECOVERY"),
        new("IDX_QRTZ_FT_J_G", TableFired, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
        new("IDX_QRTZ_FT_JG", TableFired, "SCHED_NAME, JOB_GROUP"),
        new("IDX_QRTZ_FT_T_G", TableFired, "SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP"),
        new("IDX_QRTZ_FT_TG", TableFired, "SCHED_NAME, TRIGGER_GROUP"),
    ];

    /// <summary>The index set the current 3.x <c>tables_&lt;dialect&gt;.sql</c> creates.</summary>
    static readonly Dictionary<string, IndexDef[]> Indexes3X = new()
    {
        ["sqlServer"] =
        [
            new("IDX_QRTZ_T_G_J", TableTriggers, "SCHED_NAME, JOB_GROUP, JOB_NAME"),
            new("IDX_QRTZ_T_C", TableTriggers, "SCHED_NAME, CALENDAR_NAME"),
            new("IDX_QRTZ_T_N_G_STATE", TableTriggers, "SCHED_NAME, TRIGGER_GROUP, TRIGGER_STATE"),
            new("IDX_QRTZ_T_N_STATE", TableTriggers, "SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP, TRIGGER_STATE"),
            new("IDX_QRTZ_T_NEXT_FIRE_TIME", TableTriggers, "SCHED_NAME, NEXT_FIRE_TIME"),
            new("IDX_QRTZ_T_NFT_ST", TableTriggers, "SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME"),
            new("IDX_QRTZ_T_NFT_ST_MISFIRE", TableTriggers, "SCHED_NAME, MISFIRE_INSTR, NEXT_FIRE_TIME, TRIGGER_STATE"),
            new("IDX_QRTZ_T_NFT_ST_MISFIRE_GRP", TableTriggers, "SCHED_NAME, MISFIRE_INSTR, NEXT_FIRE_TIME, TRIGGER_GROUP, TRIGGER_STATE"),
            new("IDX_QRTZ_FT_INST_JOB_REQ_RCVRY", TableFired, "SCHED_NAME, INSTANCE_NAME, REQUESTS_RECOVERY"),
            new("IDX_QRTZ_FT_G_J", TableFired, "SCHED_NAME, JOB_GROUP, JOB_NAME"),
            new("IDX_QRTZ_FT_G_T", TableFired, "SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME"),
        ],
        ["postgres"] =
        [
            new("IDX_QRTZ_J_REQ_RECOVERY", TableJobs, "SCHED_NAME, REQUESTS_RECOVERY"),
            new("IDX_QRTZ_J_G_N", TableJobs, "SCHED_NAME, JOB_GROUP, JOB_NAME"),
            new("IDX_QRTZ_T_J", TableTriggers, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
            new("IDX_QRTZ_T_C", TableTriggers, "SCHED_NAME, CALENDAR_NAME"),
            new("IDX_QRTZ_T_G_N", TableTriggers, "SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME"),
            new("IDX_QRTZ_T_NEXT_FIRE_TIME", TableTriggers, "SCHED_NAME, NEXT_FIRE_TIME"),
            new("IDX_QRTZ_T_NFT_ST", TableTriggers, "SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME"),
            new("IDX_QRTZ_FT_INST_JOB_REQ_RCVRY", TableFired, "SCHED_NAME, INSTANCE_NAME, REQUESTS_RECOVERY"),
            new("IDX_QRTZ_FT_J_G", TableFired, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
            new("IDX_QRTZ_FT_T_G", TableFired, "SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP"),
        ],
        ["sqlite"] =
        [
            new("IDX_QRTZ_J_REQ_RECOVERY", TableJobs, "SCHED_NAME, REQUESTS_RECOVERY"),
            new("IDX_QRTZ_J_G_N", TableJobs, "SCHED_NAME, JOB_GROUP, JOB_NAME"),
            new("IDX_QRTZ_T_J", TableTriggers, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
            new("IDX_QRTZ_T_C", TableTriggers, "SCHED_NAME, CALENDAR_NAME"),
            new("IDX_QRTZ_T_G_N", TableTriggers, "SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME"),
            new("IDX_QRTZ_T_NEXT_FIRE_TIME", TableTriggers, "SCHED_NAME, NEXT_FIRE_TIME"),
            new("IDX_QRTZ_T_NFT_ST", TableTriggers, "SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME"),
            new("IDX_QRTZ_FT_INST_JOB_REQ_RCVRY", TableFired, "SCHED_NAME, INSTANCE_NAME, REQUESTS_RECOVERY"),
            new("IDX_QRTZ_FT_J_G", TableFired, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
            new("IDX_QRTZ_FT_T_G", TableFired, "SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP"),
        ],
        // MySQL, Oracle and Firebird share one 3.x shape.
        ["mysql_innodb"] = MySqlOracleFirebird3X,
        ["oracle"] = MySqlOracleFirebird3X,
        ["firebird"] = MySqlOracleFirebird3X,
    };

    /// <summary>
    /// The 4.x index set, before the one per-dialect difference <see cref="Target4X" /> applies: the
    /// acquisition index, which Firebird keeps at three columns because it can express nothing wider.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>IDX_QRTZ_T_NFT_ST</c> is the one acquisition runs on, and its last two columns are there
    /// for a plan rather than for a predicate (#3510). Acquisition orders by
    /// <c>NEXT_FIRE_TIME ASC, PRIORITY DESC</c>, so an index whose two directions match is one the
    /// engine can take the first entry of instead of reading every candidate and sorting it —
    /// measured on SQL Server at 5,000 due triggers, 21.6 ms and 20,395 logical reads become 0.6 ms
    /// and 8. <c>MISFIRE_INSTR</c> then keeps that ordered seek from looking up a backlogged row it
    /// is only going to reject: it makes the statement's <c>MISFIRE_INSTR</c>/<c>NEXT_FIRE_TIME</c>
    /// disjunction index-resident, which is 20,401 reads down to 84 against a 5,000-row backlog.
    /// The <c>ORDER BY</c> is unchanged; this is DDL alone.
    /// </para>
    /// <para>
    /// There is no misfire index here, and the absence is the decision.
    /// <c>IDX_QRTZ_T_NFT_ST_MISFIRE</c> led with <c>MISFIRE_INSTR</c> — the column both misfire
    /// statements compare with <c>&lt;&gt; -1</c>, which no btree can seek past — while the two
    /// statements filter on <c>SCHED_NAME</c> and <c>TRIGGER_STATE</c> by equality and
    /// <c>NEXT_FIRE_TIME</c> by range, which is exactly what the acquisition index leads with since
    /// #3510 reshaped it. PostgreSQL and SQLite never created it; on the four dialects that did, no
    /// optimizer picked it once the acquisition index had that shape — measured plan by plan on SQL
    /// Server, MySQL, Oracle and Firebird in #3608 and #3656. MySQL's apparent use of it was
    /// <c>MySQLDelegate</c>'s own <c>FORCE INDEX</c> hint, which #3655 pointed at the acquisition
    /// index. It is therefore write cost with no reader, and the 4.0 script's optional index section
    /// drops it — <see cref="AllLegacyIndexes" /> is what puts it in that section's drop list, after
    /// the creates that bring the acquisition index to its 4.x shape.
    /// </para>
    /// </remarks>
    static readonly IndexDef[] Target4XAll =
    [
        new("IDX_QRTZ_J_G_N", TableJobs, "SCHED_NAME, JOB_GROUP, JOB_NAME"),
        new("IDX_QRTZ_T_J", TableTriggers, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
        new("IDX_QRTZ_T_G_N", TableTriggers, "SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME"),
        new("IDX_QRTZ_T_C", TableTriggers, "SCHED_NAME, CALENDAR_NAME"),
        new("IDX_QRTZ_T_NFT_ST", TableTriggers, "SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME ASC, PRIORITY DESC, MISFIRE_INSTR"),
        new("IDX_QRTZ_FT_INST_JOB_REQ_RCVRY", TableFired, "SCHED_NAME, INSTANCE_NAME, REQUESTS_RECOVERY"),
        new("IDX_QRTZ_FT_J_G", TableFired, "SCHED_NAME, JOB_NAME, JOB_GROUP"),
        new("IDX_QRTZ_FT_T_G", TableFired, "SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP"),
    ];

    /// <summary>The acquisition index as it ships on 3.x, which is the shape Firebird keeps.</summary>
    const string AcquisitionIndexColumns3X = "SCHED_NAME, TRIGGER_STATE, NEXT_FIRE_TIME";

    static IndexDef[] Target4X(string dialect) => Target4XAll
        // Firebird's indexes are ascending or descending as a whole, with no per-column direction, so
        // it cannot express NEXT_FIRE_TIME ASC, PRIORITY DESC -- CREATE INDEX rejects the ASC token
        // outright, and a COMPUTED BY column standing in for the negated priority cannot be indexed
        // either. MISFIRE_INSTR is there to keep an ordered seek from looking a backlogged row up, and
        // without the ordered seek it is only a wider entry, so Firebird keeps the index it ships with.
        .Select(i => i.Name == "IDX_QRTZ_T_NFT_ST" && dialect == "firebird"
            ? i with { Columns = AcquisitionIndexColumns3X }
            : i)
        .ToArray();

    /// <summary>Every index name Quartz has ever created, plus PostgreSQL's older single-column ones.</summary>
    static readonly (string Name, string Table)[] AllLegacyIndexes =
    [
        ("IDX_QRTZ_J_GRP", TableJobs), ("IDX_QRTZ_J_REQ_RECOVERY", TableJobs),
        ("IDX_QRTZ_T_G_J", TableTriggers), ("IDX_QRTZ_T_JG", TableTriggers), ("IDX_QRTZ_T_G", TableTriggers),
        ("IDX_QRTZ_T_STATE", TableTriggers), ("IDX_QRTZ_T_N_STATE", TableTriggers), ("IDX_QRTZ_T_N_G_STATE", TableTriggers),
        ("IDX_QRTZ_T_NEXT_FIRE_TIME", TableTriggers), ("IDX_QRTZ_T_NFT_MISFIRE", TableTriggers),
        ("IDX_QRTZ_T_NFT_ST_MISFIRE_GRP", TableTriggers), ("IDX_QRTZ_T_NFT_ST_MISFIRE", TableTriggers),
        ("IDX_QRTZ_FT_G_J", TableFired), ("IDX_QRTZ_FT_G_T", TableFired), ("IDX_QRTZ_FT_JG", TableFired),
        ("IDX_QRTZ_FT_TG", TableFired), ("IDX_QRTZ_FT_TRIG_INST_NAME", TableFired),
        ("IDX_QRTZ_FT_TRIG_NM_GP", TableFired), ("IDX_QRTZ_FT_TRIG_NAME", TableFired),
        ("IDX_QRTZ_FT_TRIG_GROUP", TableFired), ("IDX_QRTZ_FT_JOB_NAME", TableFired),
        ("IDX_QRTZ_FT_JOB_GROUP", TableFired), ("IDX_QRTZ_FT_JOB_REQ_RECOVERY", TableFired),
    ];

    /// <summary>
    /// The 3.16-era index shapes, for the dialect that has any: PostgreSQL's 3.16 indexes omitted
    /// <c>sched_name</c>, and <c>idx_qrtz_t_nft_st</c> had its two columns the wrong way round.
    /// </summary>
    static readonly Dictionary<string, IndexDef[]> Historical316 = new()
    {
        ["postgres"] =
        [
            new("IDX_QRTZ_J_REQ_RECOVERY", TableJobs, "REQUESTS_RECOVERY"),
            new("IDX_QRTZ_T_NEXT_FIRE_TIME", TableTriggers, "NEXT_FIRE_TIME"),
            new("IDX_QRTZ_T_NFT_ST", TableTriggers, "NEXT_FIRE_TIME, TRIGGER_STATE"),
        ],
    };

    /// <summary>
    /// The indexes in <paramref name="target" /> whose name a database may already carry over a
    /// different column list, and which therefore have to be dropped before they are created.
    /// </summary>
    /// <remarks>
    /// Every <c>CREATE INDEX</c> here is guarded, and a guard keyed on the name alone cannot tell a
    /// right-shaped index from a wrong-shaped one: <c>CREATE INDEX IF NOT EXISTS</c> finds the name
    /// taken and silently keeps the old columns. Both index sets a database may be arriving from are
    /// consulted — what the current 3.x script creates, and what 3.16 created before it — because a
    /// shape that moved between 3.x and 4.x is as invisible to the guard as one that moved in 3.16.
    /// </remarks>
    static IEnumerable<(string Name, string Table)> ReshapedIndexes(string dialect, IndexDef[] target)
    {
        List<IndexDef> history = [];

        if (Indexes3X.TryGetValue(dialect, out IndexDef[] shipped3X))
        {
            history.AddRange(shipped3X);
        }

        if (Historical316.TryGetValue(dialect, out IndexDef[] historical))
        {
            history.AddRange(historical);
        }

        foreach (IndexDef t in target)
        {
            if (history.Any(h => h.Name == t.Name && TightColumns(h.Columns) != TightColumns(t.Columns)))
            {
                yield return (t.Name, t.Table);
            }
        }
    }

    const string MySqlBlobDuplicateDrop = """
        -- === Drop the auto-named duplicate index on QRTZ_BLOB_TRIGGERS ================
        -- The 3.x table was declared with an inline INDEX on the primary key's own columns, which
        -- InnoDB stores as a second copy of the primary key. It has no portable name -- InnoDB names
        -- it after its first column -- so look it up rather than guessing.
        SET @dupIndex = (SELECT INDEX_NAME FROM INFORMATION_SCHEMA.STATISTICS
                         WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'QRTZ_BLOB_TRIGGERS'
                           AND INDEX_NAME <> 'PRIMARY' LIMIT 1);
        SET @preparedStatement = IF(@dupIndex IS NULL,
          'SELECT 1',
          CONCAT('DROP INDEX `', @dupIndex, '` ON QRTZ_BLOB_TRIGGERS'));
        PREPARE stmt FROM @preparedStatement;
        EXECUTE stmt;
        DEALLOCATE PREPARE stmt;
        """;

    static readonly string[] MySqlBlobNote =
    [
        "",
        "MySQL only: QRTZ_BLOB_TRIGGERS was created with an inline INDEX on",
        "(SCHED_NAME, TRIGGER_NAME, TRIGGER_GROUP), an exact duplicate of that table's primary key.",
        "The primary key already satisfies InnoDB's index requirement for the foreign key, so the",
        "extra copy is pure write overhead. InnoDB auto-names it, usually SCHED_NAME, so the script",
        "below looks the name up in INFORMATION_SCHEMA rather than guessing it.",
    ];

    /// <summary>
    /// Converges the index set onto <paramref name="target"/>: create everything it expects, then
    /// drop every legacy name that is not in it. Every statement is guarded, so this is idempotent
    /// and safe on a partially-migrated schema.
    /// </summary>
    static string Converge(string dialect, IndexDef[] target)
    {
        HashSet<string> keep = target.Select(t => t.Name).ToHashSet();
        List<string> o = [];

        (string Name, string Table)[] changed = ReshapedIndexes(dialect, target).ToArray();
        if (changed.Length > 0)
        {
            o.AddRange([
                "-- === Drop the indexes whose columns changed but whose name did not ============",
                "-- These have to go first: CREATE INDEX IF NOT EXISTS below would find the name",
                "-- already taken and silently keep the old, wrong column order.",
                ""]);
            o.AddRange(changed.Select(c => DropIndex(dialect, c.Name, c.Table) + "\n"));
        }

        o.AddRange(["-- === Create the indexes this version expects ===================================", ""]);
        o.AddRange(target.Select(t => CreateIndex(dialect, t.Name, t.Table, t.Columns) + "\n"));

        o.AddRange([
            "-- === Drop the ones it no longer uses ==========================================",
            "-- Guarded, so each is a no-op when that index is not present.",
            ""]);
        o.AddRange(AllLegacyIndexes.Where(l => !keep.Contains(l.Name))
            .Select(l => DropIndex(dialect, l.Name, l.Table) + "\n"));

        if (dialect == "mysql_innodb")
        {
            o.AddRange(["", MySqlBlobDuplicateDrop]);
        }

        return string.Join("\n", o).TrimEnd();
    }

    /// <summary>Every generated script, as a repo-relative path under database/migrations and its content.</summary>
    static List<(string Path, string Content)> BuildMigrationScripts()
    {
        List<(string, string)> files = [];

        foreach (string d in Dialects)
        {
            // --- 2.2: SCHED_TIME on QRTZ_FIRED_TRIGGERS ---
            files.Add(($"2.2/schema_20_to_22_upgrade_{d}.sql",
                Header(d, "2.0 to 2.2", null, null,
                    ["REQUIRED when upgrading from 2.0/2.1 to 2.2 or later with AdoJobStore."],
                    [
                        "Adds SCHED_TIME to QRTZ_FIRED_TRIGGERS so recovery jobs see both the scheduled and",
                        "the actual fire time (#113).",
                        "",
                        "The column is NOT NULL with no default, so the ALTER fails on a table that already",
                        "holds rows. QRTZ_FIRED_TRIGGERS only ever holds in-flight entries, so stop the",
                        "scheduler and clear it first:",
                        "",
                        "  DELETE FROM QRTZ_FIRED_TRIGGERS;",
                    ],
                    sqliteNotIdempotent: true)
                + "\n\n" + AddColumn(d, TableFired, "SCHED_TIME", SchedTime[d])));

            // --- 2.6: TIME_ZONE_ID on the two trigger property tables ---
            files.Add(($"2.6/schema_25_to_26_upgrade_{d}.sql",
                Header(d, "2.5 to 2.6", null, null,
                    ["REQUIRED when upgrading from 2.5 or earlier to 2.6 or later with AdoJobStore."],
                    [
                        "Adds TIME_ZONE_ID to QRTZ_SIMPROP_TRIGGERS and QRTZ_CRON_TRIGGERS so a trigger's",
                        "time zone survives a restart (#136). Both tables need it (#1985).",
                    ],
                    sqliteNotIdempotent: true)
                + "\n\n" + AddColumn(d, "QRTZ_SIMPROP_TRIGGERS", "TIME_ZONE_ID", TimeZoneId[d])
                + "\n\n" + AddColumn(d, "QRTZ_CRON_TRIGGERS", "TIME_ZONE_ID", TimeZoneId[d])));

            // --- 3.17: MISFIRE_ORIG_FIRE_TIME ---
            files.Add(($"3.17/add_misfire_orig_fire_time_{d}.sql",
                Header(d, "add MISFIRE_ORIG_FIRE_TIME", "3.17.0", "#2899",
                    [
                        "3.x  OPTIONAL. Without it AdoJobStore keeps working, but ScheduledFireTimeUtc",
                        "     equals FireTimeUtc for misfired triggers (the pre-3.17 behavior). The job",
                        "     store probes at startup and logs a warning when the column is absent.",
                        "     RAMJobStore is unaffected.",
                        .. RequiredOn4X(d),
                    ],
                    [
                        "Stores the original scheduled fire time before misfire handling overwrites it, which",
                        "is what makes ScheduledFireTimeUtc correct for misfired triggers under the \"fire",
                        "now\" misfire policies (FireOnceNow, FireNow, etc.).",
                    ],
                    sqliteNotIdempotent: true)
                + "\n\n" + AddColumn(d, TableTriggers, "MISFIRE_ORIG_FIRE_TIME", MisfireOrigFireTime[d])));

            // --- 3.18: EXECUTION_GROUP on both tables ---
            files.Add(($"3.18/add_execution_group_{d}.sql",
                Header(d, "add EXECUTION_GROUP", "3.18.0", "#3004",
                    [
                        "3.x  OPTIONAL. Without it execution groups still work, but the per-node limit is",
                        "     applied by in-memory filtering after acquisition rather than in the acquire",
                        "     query. The job store probes at startup.",
                        .. RequiredOn4X(d),
                    ],
                    [
                        "Carries the execution group tag that per-node thread limits are enforced against.",
                        "Both tables must be altered together.",
                    ],
                    sqliteNotIdempotent: true)
                + "\n\n" + AddColumn(d, TableTriggers, "EXECUTION_GROUP", ExecutionGroup[d])
                + "\n\n" + AddColumn(d, TableFired, "EXECUTION_GROUP", ExecutionGroup[d])));

            // --- 3.19: PREFERRED_NODE and PREFERRED_NODE_AUTO ---
            files.Add(($"3.19/add_preferred_node_{d}.sql",
                Header(d, "add PREFERRED_NODE and PREFERRED_NODE_AUTO", "3.19.0", "#3013, #3144",
                    [
                        "3.x  OPTIONAL. Without the columns node affinity is unavailable; the scheduler",
                        "     logs a warning at startup and otherwise behaves exactly as before 3.19.",
                        .. RequiredOn4X(d),
                    ],
                    [
                        "These back node affinity (pinning a trigger to a preferred cluster node).",
                        "",
                        "PREFERRED_NODE holds the target node's instance id verbatim, or the \"*\" sentinel",
                        "requesting auto-pin. PREFERRED_NODE_AUTO records whether that pin was claimed",
                        "automatically by the node that first fired the trigger -- auto-claimed pins are",
                        "released back to \"*\" when their node dies, explicit pins are preserved.",
                        "",
                        "BOTH COLUMNS MUST BE ADDED TOGETHER. Quartz probes for both and only enables node",
                        "affinity when both are present, so adding just one leaves the feature off.",
                        "",
                        "The 3.x and 4.x representations are identical, so no data migration is needed.",
                    ],
                    sqliteNotIdempotent: true)
                + "\n\n" + AddColumn(d, TableTriggers, "PREFERRED_NODE", PreferredNode[d])
                + "\n\n" + AddColumn(d, TableTriggers, "PREFERRED_NODE_AUTO", PreferredNodeAuto[d])));

            // --- 3.20: align the index set with what 3.x tables_<dialect>.sql creates ---
            List<string> indexExtra =
            [
                "Brings an existing database's index set in line with what the current",
                $"database/tables/tables_{d}.sql creates. A database created from the current",
                "script already matches and needs nothing from this file.",
                "",
                "Every Quartz statement filters SCHED_NAME first, so every index here leads with it.",
                "Indexes that are a leftmost prefix of a wider one, or that no statement can drive a",
                "scan from, are dropped.",
            ];

            if (d == "postgres")
            {
                indexExtra.AddRange([
                    "",
                    "On a busy database use CREATE INDEX CONCURRENTLY / DROP INDEX CONCURRENTLY instead;",
                    "neither can run inside a transaction block, so run those statements one at a time.",
                ]);
            }

            if (d == "mysql_innodb")
            {
                indexExtra.AddRange(MySqlBlobNote);
            }

            files.Add(($"3.20/index_alignment_{d}.sql",
                Header(d, "align indexes with the 3.x schema", "3.20.0", "#3203",
                    [
                        "3.x  OPTIONAL, performance only. Nothing stops working if it is not applied, but",
                        "     several of these indexes could not serve a single-scheduler lookup at all.",
                        "",
                        $"4.x  Superseded. ../4.0/schema_30_to_40_indexes_{d}.sql converges the same index",
                        "     set onto the 4.x shape -- run that instead when upgrading to 4.x.",
                    ],
                    indexExtra)
                + "\n\n" + Converge(d, Indexes3X[d])));

            // --- 4.0: the columns and the table, and then the index set as a file of its own ---
            files.Add(($"4.0/schema_30_to_40_upgrade_{d}.sql", Build40Script(d)));
            files.Add(($"4.0/schema_30_to_40_indexes_{d}.sql", Build40IndexScript(d)));

            // --- 4.2: the continuation columns ---
            files.Add(($"4.2/add_continuations_{d}.sql",
                Header(d, "add the continuation columns", "4.2.0", "#3805",
                    [
                        "4.2  REQUIRED. A 4.2 node reads and writes these three columns on every trigger",
                        "     it stores, so it refuses to start against a database without them.",
                        "",
                        "     Safe to run while 4.0 and 4.1 nodes are still up: the columns are nullable",
                        "     with no default, so every existing row is already valid, and those nodes",
                        "     never read them. What a 4.0 or 4.1 node cannot do is settle a continuation,",
                        "     so migrate, roll every node, and only then start scheduling them.",
                        "",
                        "3.x  Not applicable. Upgrading from 3.x means running",
                        $"     ../4.0/schema_30_to_40_upgrade_{d}.sql first; this file is what 4.2 adds",
                        "     on top of it.",
                    ],
                    [
                        "A continuation is a trigger that waits, in the store, for another trigger's",
                        "firing to end. It is held in the new TRIGGER_STATE value 'AWAITING' and is never",
                        "acquired while it is there; the parent's completion settles it inside the",
                        "parent's own transaction, so whichever node ran the parent is the node that",
                        "releases it and a crash cannot lose one.",
                        "",
                        "CONTINUES_TRIGGER_NAME and CONTINUES_TRIGGER_GROUP name the trigger waited for;",
                        "they carry the same declaration as TRIGGER_NAME and TRIGGER_GROUP, made",
                        "nullable, because what they hold is a trigger key.",
                        "",
                        "CONTINUATION_CONDITION is the integer of the ContinuationCondition flags that",
                        "release the wait: 1 OnSuccess, 2 OnFailure, 4 OnCancellation, 8 OnVeto, and",
                        "15 OnAnyOutcome. A row that names a parent but has no condition reads as 15.",
                        "",
                        "No index is added. The settlement lookup filters SCHED_NAME and TRIGGER_STATE by",
                        "equality, which is what IDX_QRTZ_T_NFT_ST already leads with, and 'AWAITING' is a",
                        "small partition even of a schedule that uses continuations heavily. Measure",
                        "before adding one.",
                        "",
                        "ALL THREE COLUMNS MUST BE ADDED TOGETHER.",
                    ],
                    sqliteNotIdempotent: true)
                + "\n\n" + AddColumn(d, TableTriggers, "CONTINUES_TRIGGER_NAME", ContinuesTriggerName[d])
                + "\n\n" + AddColumn(d, TableTriggers, "CONTINUES_TRIGGER_GROUP", ContinuesTriggerGroup[d])
                + "\n\n" + AddColumn(d, TableTriggers, "CONTINUATION_CONDITION", ContinuationCondition[d])));

            // --- 4.2: the execution history tables, which only UseExecutionHistory() needs ---
            files.Add(($"4.2/add_execution_history_{d}.sql", Build42ExecutionHistoryScript(d)));

            // --- 4.3: a running firing's progress, which every 4.3 node reads and writes ---
            files.Add(($"4.3/add_fire_progress_{d}.sql", Build43FireProgressScript(d)));

            // --- 4.3: the captured log of an execution, on the table only UseExecutionHistory() reads ---
            files.Add(($"4.3/add_execution_log_{d}.sql", Build43ExecutionLogScript(d)));

            // --- 4.3: a trigger's overlap policy, which every 4.3 node reads when it fires one ---
            files.Add(($"4.3/add_overlap_policy_{d}.sql", Build43OverlapPolicyScript(d)));

            // --- 4.3: why a firing was missed, on the table only UseExecutionHistory() reads ---
            files.Add(($"4.3/add_misfire_reason_{d}.sql", Build43MisfireReasonScript(d)));

            // --- 4.3: why a trigger or a group is paused, which every 4.3 node writes when it pauses one ---
            files.Add(($"4.3/add_pause_reason_{d}.sql", Build43PauseReasonScript(d)));

            // --- 4.4: what a run reported, a job-key index and each job's rollup, which only UseExecutionHistory() needs ---
            files.Add(($"4.4/add_execution_outcome_{d}.sql", Build44ExecutionOutcomeScript(d)));

            // --- 4.6: the indexes a lookup by firing and by trigger read, on the optional history table ---
            files.Add(($"4.6/add_execution_history_lookup_indexes_{d}.sql", Build46LookupIndexScript(d)));

            // --- 4.6: the Quartz version each node stamps at check-in, which decides whether a firing round may take no lock ---
            files.Add(($"4.6/add_scheduler_version_{d}.sql", Build46SchedulerVersionScript(d)));

            // --- 4.6: an interrupt requested from another node, on the firing's own row ---
            files.Add(($"4.6/add_fired_trigger_interrupt_{d}.sql", Build46FiredTriggerInterruptScript(d)));

            // --- 4.6: a trigger's own misfire threshold, which the misfire scan and acquisition compare against ---
            files.Add(($"4.6/add_trigger_misfire_threshold_{d}.sql", Build46TriggerMisfireThresholdScript(d)));

            // --- 4.7: whether a simple trigger measures its interval from completion, which a firing round reads ---
            files.Add(($"4.7/add_trigger_fixed_delay_{d}.sql", Build47TriggerFixedDelayScript(d)));

            // --- 4.9: each trigger's rollup, beside each job's, which only UseExecutionHistory() needs ---
            files.Add(($"4.9/add_trigger_status_{d}.sql", Build49TriggerStatusScript(d)));

            // --- 4.9: the occurrence and the attempt a firing serves, on its own row ---
            files.Add(($"4.9/add_fired_trigger_occurrence_{d}.sql", Build49FiredTriggerOccurrenceScript(d)));

            // --- 4.9: when a run was due, how late it started and why it ran, which only UseExecutionHistory() needs ---
            files.Add(($"4.9/add_execution_due_delay_origin_{d}.sql", Build49ExecutionHistoryScript(d)));

            // --- 4.9: the index a read of one trigger's misfires seeks on, on the optional misfire-history table ---
            files.Add(($"4.9/add_misfire_history_trigger_index_{d}.sql", Build49MisfireHistoryTriggerIndexScript(d)));

            // --- 4.10: who asked for a manual or backfill run, which only UseExecutionHistory() needs ---
            files.Add(($"4.10/add_execution_requested_by_{d}.sql", Build410ExecutionHistoryScript(d)));

            // --- 4.10: what a run achieved for each item it worked through, which only UseExecutionHistory() needs ---
            files.Add(($"4.10/add_execution_items_{d}.sql", Build410ExecutionItemsScript(d)));
        }

        return files;
    }

    /// <summary>
    /// Each trigger's rollup of its own firings, beside each job's, which only a store keeping its execution
    /// history in the database reads and writes (#4243).
    /// </summary>
    /// <remarks>
    /// A table alone, and the table as created, so it needs no history table to exist first and can be run
    /// beside 4.9's other migrations in any order.
    /// </remarks>
    static string Build49TriggerStatusScript(string dialect)
    {
        List<string> extra =
        [
            "QRTZ_TRIGGER_STATUS keeps one row per trigger, with QRTZ_JOB_STATUS's columns: its first",
            "and last firing, the last run's result, summary, run time and node, when it last",
            "succeeded and last failed, and three counters. The store writes it with each history",
            "row, in the same transaction, after the job's row, from every firing of the trigger's",
            "own key but one after which the trigger is finalized: a one-off, the last firing of a",
            "series, a manual run, a backfill and a recovery leave no row.",
            "",
            "It has no foreign key: a 4.8 node deleting a trigger must not trip on a row it has",
            "never heard of. The history's sweep deletes the row of a trigger that is gone once its",
            "last run is older than the longest retention. The primary key is its only index.",
        ];

        if (dialect == "oracle")
        {
            extra.AddRange([
                "",
                "Oracle only: LAST_SUMMARY and LAST_FAILURE_MESSAGE are VARCHAR2(4000), four times the",
                "1,000 characters they hold, because VARCHAR2 counts bytes.",
            ]);
        }

        string header = Header(dialect, "add QRTZ_TRIGGER_STATUS", "4.9.0", "#4243",
            [
                "4.9  OPTIONAL. Only UsePersistentStore(s => s.UseExecutionHistory()) reads or writes",
                "     it, and a store configured so refuses to start without it. No other scheduler",
                "     touches it.",
                "",
                "     Safe under a mixed cluster: a 4.8 node never touches it, so it counts only 4.9",
                "     nodes' firings until every node is 4.9.",
                "",
                "4.4  A database without QRTZ_JOB_STATUS also needs",
                $"     ../4.4/add_execution_outcome_{dialect}.sql to keep its history in the database.",
                "",
                "3.x  Not applicable.",
            ],
            extra);

        return header
            + "\n\n" + CreateTable(dialect, TableTriggerStatus, HistoryTableBody(dialect, TableTriggerStatus));
    }

    /// <summary>
    /// The occurrence a firing serves and which attempt at it this is, on the firing's own row, so a
    /// recovery of a retry or a misfire catch-up serves the occurrence and keeps the attempt, for
    /// firings a 4.9 node recorded (#4272).
    /// </summary>
    static string Build49FiredTriggerOccurrenceScript(string dialect)
    {
        string header = Header(dialect, "add the fired trigger occurrence columns", "4.9.0", "#4272",
            [
                "4.9  REQUIRED. A 4.9 node writes these columns when a firing starts, and reads them",
                "     when it recovers one, so it refuses to start against a database without them.",
                "",
                "     Safe to run while 4.8 nodes are still up: the columns are nullable with no default,",
                "     so every existing row is already valid, and a 4.8 node never names them. A firing",
                "     a 4.8 node runs recovers at the time its attempt was due with attempt 0, as it",
                "     always has.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.9 adds on top of them.",
            ],
            [
                "OCCURRENCE_TIME is the occurrence the firing serves, in ticks like SCHED_TIME: a",
                "misfire's original fire time, else the previous fire time the fire set or left alone.",
                "RETRY_ATTEMPT is which attempt at that occurrence the firing is. A firing writes",
                "both when it starts; a reservation leaves both NULL. SCHED_TIME keeps meaning when",
                "the attempt was due.",
                "",
                "A recovery starts its trigger at OCCURRENCE_TIME, or SCHED_TIME when it is NULL, and",
                "restores RETRY_ATTEMPT, or 0 when it is NULL, because a 4.8 node writes neither.",
                "",
                "No index is added. The columns are read with the rest of the row, which recovery",
                "already reads, and never searched on.",
                "",
                "BOTH COLUMNS MUST BE ADDED TOGETHER.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableFired, "OCCURRENCE_TIME", ModelColumn(dialect, TableFired, "OCCURRENCE_TIME"))
            + "\n\n" + AddColumn(dialect, TableFired, "RETRY_ATTEMPT", ModelColumn(dialect, TableFired, "RETRY_ATTEMPT"));
    }

    /// <summary>
    /// When a run was due, how late it started and why it ran, on the optional history table (#4333).
    /// </summary>
    /// <remarks>
    /// The columns are whatever the model marks as 4.9's, rather than a list written out a second time
    /// here, so the migrated table is the one a fresh install creates — as the 4.4 script reads its own.
    /// </remarks>
    static string Build49ExecutionHistoryScript(string dialect)
    {
        const string version = "4.9";

        (string Table, SchemaColumn Column)[] columns =
        [
            .. ExecutionHistoryTables.SelectMany(t => t.Columns
                .Where(c => c.AddedBy == version)
                .Select(c => ("QRTZ_" + t.Name, c))),
        ];

        List<string> extra =
        [
            "On QRTZ_EXECUTION_HISTORY, when a run was due, how late it started and why it ran:",
            "  DUE_TIME        when the run was due: the occurrence it serves, so a backfill is due",
            "                  when its slot was, and a retry when its occurrence was",
            "  START_DELAY     how late the run's job started, in ticks: from when the attempt was due",
            "                  until the job was called, the same number",
            "                  quartz.job.execution.start_delay records",
            "  ORIGIN          why it ran, the integer of FiringOrigin: 0 schedule, 1 manual, 2 backfill",
            "  EXCEPTION_TYPE  the full name of the type of what the job threw, cut to 200 characters",
            "All four are nullable with no default. A row a 4.8 node wrote leaves them NULL, and the",
            "History page shows a dash for a due time and a delay it does not have, no badge for an",
            "origin it does not have, and the message alone for a failure whose type it does not have.",
        ];

        string header = Header(dialect, "add the execution due time, start delay, origin and exception type columns", "4.9.0", "#4333",
            [
                "4.9  OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that",
                $"     ran ../4.2/add_execution_history_{dialect}.sql or was created by 4.2 or later.",
                "     A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes",
                "     these columns with every history row, so it refuses to start without them. No",
                "     other scheduler reads the table.",
                "",
                "     Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the first",
                "     statement alters that table, and fails when the table is not there.",
                "",
                "     Safe under a mixed cluster: a 4.8 node's history rows name their own columns and",
                "     leave these NULL, and a 4.8 node never reads them.",
                "",
                "3.x  Not applicable.",
            ],
            extra,
            sqliteNotIdempotent: true);

        return header + "\n\n"
               + string.Join("\n\n", columns.Select(
                   c => AddColumn(dialect, c.Table, c.Column.Name, ModelColumn(dialect, c.Table, c.Column.Name))));
    }

    /// <summary>
    /// Who asked for a manual or backfill run, on the optional history table (#4504).
    /// </summary>
    /// <remarks>
    /// The column is read from the model, so the migrated table is the one a fresh install creates. Named rather
    /// than selected by <see cref="SchemaColumn.AddedBy" />, because 4.10 adds the item columns in a script of their
    /// own (<see cref="Build410ExecutionItemsScript" />).
    /// </remarks>
    static string Build410ExecutionHistoryScript(string dialect) =>
        Build410ExecutionHistoryColumnsScript(dialect, ["REQUESTED_BY"], RequestedByHeader(dialect));

    /// <summary>
    /// What a run achieved for each item it worked through, on the optional history table (#4520).
    /// </summary>
    /// <remarks>
    /// The columns are read from the model, so the migrated table is the one a fresh install creates.
    /// </remarks>
    static string Build410ExecutionItemsScript(string dialect)
    {
        List<string> extra =
        [
            "On QRTZ_EXECUTION_HISTORY, what a run achieved for each thing it worked through, from",
            "JobRunReport.Items:",
            "  ITEMS              the items as a JSON array, failed ones first, of at most 16 KB of",
            "                     ASCII; read by the single-entry read only. A large object, as",
            "                     METRICS is.",
            "  ITEM_COUNT         how many items the run reported, every one, listed or not.",
            "  FAILED_ITEM_COUNT  how many of them failed. The History page's \"with failed items\"",
            "                     filter reads FAILED_ITEM_COUNT > 0.",
            "Nullable with no default. A run that reported no items, and a row a 4.9 node wrote, leave",
            "them NULL, and the History page shows no item count.",
        ];

        string header = Header(dialect, "add the execution item columns", "4.10.0", "#4520",
            [
                "4.10 OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that",
                $"     ran ../4.2/add_execution_history_{dialect}.sql or was created by 4.2 or later.",
                "     A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes",
                "     these columns with every history row, so it refuses to start without them. No",
                "     other scheduler reads the table. Run it beside",
                $"     add_execution_requested_by_{dialect}.sql, in either order.",
                "",
                "     Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the statements",
                "     alter that table, and fail when the table is not there.",
                "",
                "     Safe under a mixed cluster: a 4.9 node's history rows name their own columns and",
                "     leave these NULL, and a 4.9 node never reads them. A 4.9 node or dashboard reading",
                "     a 4.10 row still sees its result, and a summary that names the failed items.",
                "",
                "3.x  Not applicable.",
            ],
            extra,
            sqliteNotIdempotent: true);

        return Build410ExecutionHistoryColumnsScript(dialect, ["ITEMS", "ITEM_COUNT", "FAILED_ITEM_COUNT"], header);
    }

    /// <summary>
    /// The columns 4.10 adds to the optional history table, named, in the order the model declares them, after
    /// <paramref name="header" />.
    /// </summary>
    static string Build410ExecutionHistoryColumnsScript(string dialect, string[] names, string header)
    {
        (string Table, SchemaColumn Column)[] columns =
        [
            .. ExecutionHistoryTables.SelectMany(t => t.Columns
                .Where(c => c.AddedBy == "4.10" && names.Contains(c.Name))
                .Select(c => ("QRTZ_" + t.Name, c))),
        ];

        if (columns.Length != names.Length)
        {
            throw new InvalidOperationException(
                $"The schema model has no 4.10 column named {string.Join(" or ", names.Where(n => columns.All(c => c.Column.Name != n)))}.");
        }

        return header + "\n\n"
               + string.Join("\n\n", columns.Select(
                   c => AddColumn(dialect, c.Table, c.Column.Name, ModelColumn(dialect, c.Table, c.Column.Name))));
    }

    /// <summary>
    /// The header of <see cref="Build410ExecutionHistoryScript" />.
    /// </summary>
    static string RequestedByHeader(string dialect)
    {
        List<string> extra =
        [
            "On QRTZ_EXECUTION_HISTORY, who asked for a manual or backfill run:",
            "  REQUESTED_BY  TriggerJobOptions.RequestedBy or BackfillOptions.RequestedBy, or the",
            "                caller the HTTP API, MCP or the dashboard recorded: a user name or an",
            "                application's own audit entry id, cut to 200 characters. The width and",
            "                type of PAUSED_BY, which records the same fact for a pause.",
            "Nullable with no default. A scheduled run names nobody, a row a 4.9 node wrote leaves it",
            "NULL, and the History page shows a dash for a requester it does not have.",
        ];

        return Header(dialect, "add the execution requested-by column", "4.10.0", "#4504",
            [
                "4.10 OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that",
                $"     ran ../4.2/add_execution_history_{dialect}.sql or was created by 4.2 or later.",
                "     A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes",
                "     this column with every history row, so it refuses to start without it. No",
                "     other scheduler reads the table.",
                "",
                "     Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the statement",
                "     alters that table, and fails when the table is not there.",
                "",
                "     Safe under a mixed cluster: a 4.9 node's history rows name their own columns and",
                "     leave this NULL, and a 4.9 node never reads it. The requester itself rides on the",
                "     manual trigger's job data, so a run a 4.10 node asked for and a 4.9 node fired",
                "     runs, recorded without a requester.",
                "",
                "3.x  Not applicable.",
            ],
            extra,
            sqliteNotIdempotent: true);
    }

    /// <summary>
    /// The index a read of one trigger's misfires seeks on, on the optional misfire-history table: the twin of the
    /// trigger index 4.6 added to the execution history.
    /// </summary>
    /// <remarks>
    /// Whatever the model marks as 4.9's among the history indexes, as the 4.6 script reads its own, and guarded on
    /// the table as that one is, through <see cref="CreateIndexIfTableExists" />.
    /// </remarks>
    static string Build49MisfireHistoryTriggerIndexScript(string dialect)
    {
        const string version = "4.9";

        IndexDef[] indexes = [.. ExecutionHistoryIndexes.Where(i => i.AddedBy == version)];

        List<string> extra =
        [
            "IDX_QRTZ_MH_TRIG_TIME is (SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, MISFIRE_TIME), the twin of",
            "IDX_QRTZ_EH_TRIG_TIME: MisfireHistoryQuery.Trigger, read newest first, with or without the",
            "trigger's backfills. Without it a page of one trigger's misfires reads the scheduler's",
            "misfires by time until the page is full, and its count reads every one of them.",
            "",
            "The misfire history is bounded by its retention, and the index costs one more write per",
            "recorded misfire. On a large table, SQL Server builds it offline, so writes to the table",
            "wait until it is built, unless you add WITH (ONLINE = ON) on an edition that has it;",
            "MySQL builds it in place and lets writes through.",
        ];

        string[] onAMissingTable = dialect == "sqlite"
            ?
            [
                "     SQLite cannot check for a table before it creates an index: run this only on a",
                "     database that has QRTZ_MISFIRE_HISTORY. On one without it the statement fails,",
                "     and nothing is changed.",
            ]
            :
            [
                "     Safe on a database without QRTZ_MISFIRE_HISTORY: the statement checks for the",
                "     table, and for the index, before it creates anything, and changes nothing there.",
            ];

        string header = Header(dialect, "add the misfire history trigger index", "4.9.0", MisfireHistoryTriggerIndexPullRequest,
            [
                "4.9  OPTIONAL, and RECOMMENDED with UsePersistentStore(s => s.UseExecutionHistory()).",
                "     Such a store runs without it, and it turns a read of one trigger's misfires from",
                "     a walk of the scheduler's into a seek. The History page reads a trigger's misfires",
                "     with its backfills, and without the index that read is slower than 4.8's.",
                "",
                .. onAMissingTable,
                "",
                "     Safe under a mixed cluster: an index changes a statement's plan, never its result.",
                "",
                "3.x  Not applicable.",
            ],
            extra);

        return header + "\n\n"
               + "-- === The index a read of one trigger's misfires seeks on ===\n\n"
               + string.Join("\n\n", indexes.Select(i => CreateIndexIfTableExists(dialect, i.Name, i.Table, i.Columns)));
    }

    /// <summary>The pull request that added <c>IDX_QRTZ_MH_TRIG_TIME</c>, which its migration's header names.</summary>
    const string MisfireHistoryTriggerIndexPullRequest = "#4479";

    /// <summary>
    /// The column that says a simple trigger measures its interval from the previous run's completion,
    /// which a 4.7 node's firing round reads to decide whether to take the lock and whose firing it holds
    /// until the completion gives it its next fire time (#4140).
    /// </summary>
    static string Build47TriggerFixedDelayScript(string dialect)
    {
        string header = Header(dialect, "add the trigger fixed-delay column", "4.7.0", "#4140",
            [
                "4.7  REQUIRED. A 4.7 node reads and writes this column on every trigger it stores,",
                "     and its firing rounds read it, so it refuses to start against a database",
                "     without it.",
                "",
                "     Safe to run while 4.6 nodes are still up: the column is nullable with no default,",
                "     so every existing row is already valid, and a 4.6 node never names it. What a",
                "     4.6 node cannot do is measure from completion -- it fires such a trigger at a",
                "     fixed rate, beside a running firing of it -- so migrate, roll every node, and only",
                "     then make a trigger measure from completion.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1, and every later required migration.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.7 adds on top of them.",
            ],
            [
                "FIXED_DELAY says a simple trigger measures its interval from the previous run's",
                "completion rather than from its scheduled time. NULL is a fixed rate, which is what",
                "every row a node older than 4.7 writes reads as. A 4.6 node that updates a row",
                "leaves the column as it found it, because it never names it.",
                "",
                "No index is added. Acquisition reads it as a residual beside NEXT_FIRE_TIME, and",
                "nothing searches on it.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableTriggers, "FIXED_DELAY", ModelColumn(dialect, TableTriggers, "FIXED_DELAY"));
    }

    /// <summary>
    /// The column an interrupt requested from another node is recorded in, on the firing's own row, for
    /// the node running it to read at its check-in (#4071).
    /// </summary>
    static string Build46FiredTriggerInterruptScript(string dialect)
    {
        string header = Header(dialect, "add the fired trigger interrupt column", "4.6.0", "#4071",
            [
                "4.6  REQUIRED. A 4.6 node writes this column when an interrupt is asked of a firing",
                "     another node runs, and reads it for its own firings at every check-in, so it",
                "     refuses to start against a database without it.",
                "",
                "     Safe to run while 4.5 nodes are still up: the column is nullable with no default,",
                "     so every existing row is already valid, and a 4.5 node never names it. A request",
                "     for a firing a 4.5 node runs is recorded and never answered; a 4.6 node says so",
                "     once per such node. Roll every node before relying on a cluster-wide interrupt.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1, and every later required migration.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.6 adds on top of them.",
            ],
            [
                "INTERRUPT_REQUESTED_TIME is when an interrupt of the firing was requested from a node",
                "other than the one running it, in ticks like FIRED_TIME. NULL is a firing nobody asked",
                "to interrupt. The row is deleted when the firing completes, as it always was, so a",
                "request never outlives its firing.",
                "",
                "The node running the firing reads the requests on its own rows at every check-in and",
                "cancels each job's token, as a local interrupt does: a request lands within one",
                "check-in interval.",
                "",
                "No index is added. The read filters SCHED_NAME and INSTANCE_NAME, which",
                "IDX_QRTZ_FT_INST_JOB_REQ_RCVRY already leads with, and one node's rows are the firings",
                "it holds: at most its thread count plus one acquisition batch.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableFired, "INTERRUPT_REQUESTED_TIME", ModelColumn(dialect, TableFired, "INTERRUPT_REQUESTED_TIME"));
    }

    /// <summary>
    /// The column a trigger's own misfire threshold is stored in, which a 4.6 node's misfire scan and
    /// acquisition read in place of the store's threshold for that trigger (#4070).
    /// </summary>
    static string Build46TriggerMisfireThresholdScript(string dialect)
    {
        string header = Header(dialect, "add the trigger misfire threshold column", "4.6.0", "#4070",
            [
                "4.6  REQUIRED. A 4.6 node reads and writes this column on every trigger it stores,",
                "     and its misfire scan and acquisition compare against it, so it refuses to start",
                "     against a database without it.",
                "",
                "     Safe to run while 4.5 nodes are still up: the column is nullable with no default,",
                "     so every existing row is already valid, and a 4.5 node never names it. What a",
                "     4.5 node cannot do is honour a threshold -- it judges every trigger by the store's",
                "     MisfireThreshold -- so migrate, roll every node, and only then give a trigger a",
                "     threshold of its own.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1, and every later required migration.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.6 adds on top of them.",
            ],
            [
                "MISFIRE_THRESHOLD is the trigger's own misfire threshold in milliseconds: how late it",
                "may fire before its misfire instruction applies. NULL is the store's MisfireThreshold,",
                "which is what every row a node older than 4.6 writes reads as. A 4.5 node that updates",
                "a row leaves the column as it found it, because it never names it.",
                "",
                "No index is added. The misfire scan and acquisition range over IDX_QRTZ_T_NFT_ST on",
                "NEXT_FIRE_TIME as before, and read this column as a residual beside it.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableTriggers, "MISFIRE_THRESHOLD", ModelColumn(dialect, TableTriggers, "MISFIRE_THRESHOLD"));
    }

    /// <summary>
    /// The column a 4.6 node stamps its Quartz version in at every check-in, which is how a node knows
    /// whether every live peer can be trusted with a firing round that takes no <c>TRIGGER_ACCESS</c>
    /// lock (#4067).
    /// </summary>
    static string Build46SchedulerVersionScript(string dialect)
    {
        string header = Header(dialect, "add the scheduler version column", "4.6.0", "#4067",
            [
                "4.6  REQUIRED. A 4.6 node writes this column at every check-in and reads it for every",
                "     live node, so it refuses to start against a database without it.",
                "",
                "     Safe to run while 4.5 nodes are still up: the column is nullable with no default,",
                "     so every existing row is already valid, and a 4.5 node never names it. A 4.5",
                "     node's row therefore reads NULL, which a 4.6 node reads as 'older than 4.6'.",
                "",
                "     Run it, then roll every node to 4.6. A 4.6 node keeps taking TRIGGER_ACCESS for",
                "     every firing round while any live row reads NULL or a version below 4.6, and goes",
                "     lock-free on its next check-in after the last such row ages out. Nothing has to be",
                "     configured for the rollout; the column is what coordinates it.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1, and every later required migration.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.6 adds on top of them.",
            ],
            [
                "QUARTZ_VERSION is the Quartz version the node runs, as major.minor.patch ('4.6.0'),",
                "written with LAST_CHECKIN_TIME at every check-in. NULL is a node older than 4.6, or a",
                "row an older node inserted. A node's first check-in recovers and deletes its own stale",
                "row before it writes a fresh one, so a node downgraded under the same instance id never",
                "keeps a newer stamp.",
                "",
                "A 4.6 node fires a round of triggers whose jobs allow concurrent execution without the",
                "cluster's TRIGGER_ACCESS lock only while every live row -- one not past its check-in",
                "failure threshold -- carries 4.6 or later. The lock is what kept a 4.5 node's misfire",
                "and edit writes from landing over such a round, and a 4.6 node cannot guard writes it",
                "does not make.",
                "",
                "No index is added. The column is read with the rest of the row, which the check-in",
                "already reads, and never searched on.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableSchedulerState, "QUARTZ_VERSION", ModelColumn(dialect, TableSchedulerState, "QUARTZ_VERSION"));
    }

    /// <summary>
    /// A column's declaration as a migration's <c>ADD</c> spells it, read off the schema model so the
    /// migrated column is the one a fresh install and provisioning create.
    /// </summary>
    /// <remarks>
    /// SQL Server brackets the name, as its fresh-install script does; PostgreSQL's emitter lowercases
    /// the whole declaration itself.
    /// </remarks>
    static string ModelColumn(string dialect, string table, string column)
    {
        SchemaColumn definition = SchemaTables
            .Single(t => "QRTZ_" + t.Name == table)
            .Columns
            .Single(c => c.Name == column);

        string type = definition.Definition[dialect];
        return dialect == "sqlServer" ? $"[{column}] {type}" : $"{column} {type}";
    }

    /// <summary>
    /// The two columns a running firing's progress is kept in, on the table every node already writes
    /// its firings to.
    /// </summary>
    static string Build43FireProgressScript(string dialect)
    {
        List<string> extra =
        [
            "PROGRESS is the percentage, 0 to 100, a running job last passed to",
            "IJobExecutionContext.ReportProgress; PROGRESS_MESSAGE is the message it passed with it,",
            "truncated to 250 characters. The scheduler writes them at most once a second per firing",
            "and only when they change, by ENTRY_ID -- the row belongs to the node writing it, so no",
            "lock is taken. The row is deleted when the firing completes, as it always was.",
            "",
            "No index is added. The write is by primary key, and the read is the fire-instance listing,",
            "which already reads this table.",
            "",
            "BOTH COLUMNS MUST BE ADDED TOGETHER.",
        ];

        if (dialect == "oracle")
        {
            extra.AddRange([
                "",
                "Oracle only: PROGRESS_MESSAGE is VARCHAR2(1000) rather than 250 wide, because VARCHAR2",
                "counts bytes and 250 characters of UTF-8 can take up to 1,000 of them.",
            ]);
        }

        string header = Header(dialect, "add the fire progress columns", "4.3.0", "#3874",
            [
                "4.3  REQUIRED. A 4.3 node writes these two columns when a running job reports its",
                "     progress and reads them whenever it lists what is executing, so it refuses to",
                "     start against a database without them.",
                "",
                "     Safe to run while 4.2 nodes are still up: the columns are nullable with no",
                "     default, so every existing row is already valid, and a 4.2 node never names them.",
                "     A firing a 4.2 node runs reads as one that has reported no progress.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.3 adds on top of them.",
            ],
            extra,
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableFired, "PROGRESS", ModelColumn(dialect, TableFired, "PROGRESS"))
            + "\n\n" + AddColumn(dialect, TableFired, "PROGRESS_MESSAGE", ModelColumn(dialect, TableFired, "PROGRESS_MESSAGE"));
    }

    /// <summary>
    /// The column an execution's captured log lines are kept in, on the optional history table.
    /// </summary>
    /// <remarks>
    /// A file of its own rather than a section of <see cref="Build43FireProgressScript" />, because the
    /// table it alters is optional and an <c>ALTER TABLE</c> of a table that is not there fails on every
    /// dialect — guarded or not.
    /// </remarks>
    static string Build43ExecutionLogScript(string dialect)
    {
        string header = Header(dialect, "add the execution log column", "4.3.0", "#3874",
            [
                "4.3  OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that",
                $"     ran ../4.2/add_execution_history_{dialect}.sql or was created by 4.2 or later.",
                "     A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes",
                "     this column with every history row, so it refuses to start without it. No other",
                "     scheduler reads that table.",
                "",
                "     Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the statement",
                "     alters that table, and fails when the table is not there.",
                "",
                "     Safe under a mixed cluster: a 4.2 node's history rows name their own columns and",
                "     leave this one NULL, which reads as nothing captured.",
                "",
                "3.x  Not applicable.",
            ],
            [
                "EXECUTION_LOG holds the log lines a job wrote while it ran, captured by",
                "UseExecutionLogCapture() and bounded by ExecutionLogCaptureOptions -- 200 lines and",
                "16 KB by default. It is NULL for an execution that logged nothing and for every",
                "execution of a scheduler that does not capture.",
                "",
                "The history listing never selects it; only the read of one entry does, so a page of",
                "history costs what it did before.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableExecutionHistory, "EXECUTION_LOG", ModelColumn(dialect, TableExecutionHistory, "EXECUTION_LOG"));
    }

    /// <summary>
    /// The column a trigger's overlap policy is kept in, on the table every node reads a trigger from.
    /// </summary>
    static string Build43OverlapPolicyScript(string dialect)
    {
        string header = Header(dialect, "add the overlap policy column", "4.3.0", "#3875",
            [
                "4.3  REQUIRED. A 4.3 node reads and writes this column on every trigger it stores, so",
                "     it refuses to start against a database without it.",
                "",
                "     Safe to run while 4.2 nodes are still up: the column is nullable with no default,",
                "     so every existing row is already valid, and a 4.2 node never names it. What a 4.2",
                "     node cannot do is honour a policy -- it fires every trigger as Default does -- so",
                "     migrate, roll every node, and only then give a trigger an overlap policy.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.3 adds on top of them.",
            ],
            [
                "OVERLAP_POLICY is the integer of the trigger's OverlapPolicy: what happens when a",
                "firing comes due while an earlier firing of the same trigger is still running.",
                "NULL and 0 are Default, 1 Skip, 2 BufferOne, 3 CancelPrevious, 4 AllowAll. The store",
                "adds 16 to CancelPrevious (19) while a firing that started under another policy may",
                "still be running, and clears it once none is.",
                "",
                "No index is added. The column is read with the rest of the trigger's row, never",
                "searched on.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableTriggers, "OVERLAP_POLICY", ModelColumn(dialect, TableTriggers, "OVERLAP_POLICY"));
    }

    /// <summary>
    /// The column that says why a firing was missed, on the optional misfire-history table.
    /// </summary>
    /// <remarks>
    /// A file of its own rather than a section of <see cref="Build43OverlapPolicyScript" />, for the
    /// reason <see cref="Build43ExecutionLogScript" /> is one: the table it alters is optional.
    /// </remarks>
    static string Build43MisfireReasonScript(string dialect)
    {
        string header = Header(dialect, "add the misfire reason column", "4.3.0", "#3875",
            [
                "4.3  OPTIONAL, and only for a database that has QRTZ_MISFIRE_HISTORY -- one that",
                $"     ran ../4.2/add_execution_history_{dialect}.sql or was created by 4.2 or later.",
                "     A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes",
                "     this column with every misfire row, so it refuses to start without it. No other",
                "     scheduler reads that table.",
                "",
                "     Do NOT run it against a database without QRTZ_MISFIRE_HISTORY: the statement",
                "     alters that table, and fails when the table is not there.",
                "",
                "     Safe under a mixed cluster: a 4.2 node's misfire rows name their own columns and",
                "     leave this one NULL, which reads as a misfire.",
                "",
                "3.x  Not applicable.",
            ],
            [
                "REASON is the integer of MisfireReason: NULL and 0 are Missed -- the scheduler could",
                "not fire the trigger in time and applied its misfire instruction -- and 1 is Overlap:",
                "the trigger's OverlapPolicy.Skip dropped the firing because the previous one was still",
                "running.",
            ],
            sqliteNotIdempotent: true);

        return header
            + "\n\n" + AddColumn(dialect, TableMisfireHistory, "REASON", ModelColumn(dialect, TableMisfireHistory, "REASON"));
    }

    /// <summary>
    /// The three columns a pause is recorded in, on the trigger table and on both paused-group tables.
    /// </summary>
    /// <remarks>
    /// One file for the three tables: every node reads and writes all of them, so a database needs the
    /// nine columns together, and none of the tables is optional.
    /// </remarks>
    static string Build43PauseReasonScript(string dialect)
    {
        List<string> extra =
        [
            "PAUSE_REASON is why the trigger or group was paused, as the caller said it, cut to 250",
            "characters. PAUSED_BY is who asked, cut to 200: a user name, or 'quartz:retries-exhausted'",
            "when the scheduler paused a trigger whose retries ran out. PAUSED_AT is when, in ticks,",
            "as every other instant in this schema is stored.",
            "",
            "A 4.3 node writes all three on every pause, a pause without a reason included, and clears",
            "them on a trigger it resumes. A group's row is deleted when the group is resumed, so it",
            "takes its columns with it.",
            "",
            "No index is added. The columns are read with the row they are on, never searched on.",
            "",
            "ALL NINE COLUMNS MUST BE ADDED TOGETHER.",
        ];

        if (dialect == "oracle")
        {
            extra.AddRange([
                "",
                "Oracle only: PAUSE_REASON is VARCHAR2(1000) and PAUSED_BY VARCHAR2(800), four times",
                "as wide as the characters they hold, because VARCHAR2 counts bytes and a character of",
                "UTF-8 can take up to four of them.",
            ]);
        }

        string header = Header(dialect, "add the pause reason columns", "4.3.0", "#3879",
            [
                "4.3  REQUIRED. A 4.3 node writes these columns whenever it pauses a trigger or a group,",
                "     so it refuses to start against a database without them.",
                "",
                "     Safe to run while 4.2 nodes are still up: the columns are nullable with no default,",
                "     so every existing row is already valid, and a 4.2 node never names them. A pause a",
                "     4.2 node makes leaves them NULL, which reads as a pause that gave no reason. A 4.2",
                "     node's resume leaves a trigger's columns behind, so a 4.3 node reports them only",
                "     while the trigger is paused -- migrate, and roll every node.",
                "",
                $"4.1  Run ../4.2/add_continuations_{dialect}.sql first on a database created by",
                "     4.0 or 4.1.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql and every later migration first;",
                "     this file is what 4.3 adds on top of them.",
            ],
            extra,
            sqliteNotIdempotent: true);

        List<string> sections = [];
        (string Table, string Title)[] tables =
        [
            (TableTriggers, "1. QRTZ_TRIGGERS"),
            (TablePausedTriggerGroups, "2. QRTZ_PAUSED_TRIGGER_GRPS"),
            (TablePausedJobGroups, "3. QRTZ_PAUSED_JOB_GRPS"),
        ];

        foreach ((string table, string title) in tables)
        {
            sections.Add($"-- === {title} ===\n\n" + string.Join("\n\n",
                new[] { "PAUSE_REASON", "PAUSED_BY", "PAUSED_AT" }.Select(
                    column => AddColumn(dialect, table, column, ModelColumn(dialect, table, column)))));
        }

        return header + "\n\n" + string.Join("\n\n", sections);
    }

    /// <summary>
    /// The two optional execution-history tables and their indexes.
    /// </summary>
    /// <remarks>
    /// Their shape comes out of the schema model in <c>Build.DatabaseSchema.cs</c> rather than being
    /// written out a second time here, so the tables this migration creates are byte for byte the
    /// tables a fresh install and <c>SchemaProvisioning.CreateIfMissing</c> create.
    /// </remarks>
    static string Build42ExecutionHistoryScript(string dialect)
    {
        List<string> extra =
        [
            "QRTZ_EXECUTION_HISTORY records what a scheduler ran: which node ran it, which job and",
            "trigger, when it fired, how long it took, whether it threw and what it said. RUN_TIME is",
            "in ticks (100 ns), the unit every instant in this schema is already stored in.",
            "",
            "QRTZ_MISFIRE_HISTORY records what it missed: the trigger, the node that noticed, when it",
            "was noticed and the firing that was missed. Nothing ran, so there is no duration and no",
            "outcome -- which is why this is a second table rather than a kind column that would leave",
            "half of every row null.",
            "",
            "Neither table has a foreign key. A history row outlives the trigger and the job it names,",
            "which is the whole point of keeping one, and nothing else in the schema references these",
            "tables -- so creating them changes nothing about how the rest of the store behaves.",
            "",
            "ENTRY_ID is written by the store, exactly as QRTZ_FIRED_TRIGGERS.ENTRY_ID is: no dialect",
            "here spells an identity column the same way, and nothing reads the number.",
            "",
            "The store keeps both tables trimmed itself, to ExecutionHistoryOptions.Retention (24 hours",
            "by default) and MaxEntriesPerScheduler (2,000). The two indexes on each table are what the",
            "sweep and the dashboard's node filter read; a search by job or trigger name is a scan.",
        ];

        if (dialect == "mysql_innodb")
        {
            extra.AddRange([
                "",
                "MySQL only: the indexes are declared inside CREATE TABLE. MySQL has no",
                "CREATE INDEX IF NOT EXISTS, and the guarded form the rest of these scripts use needs a",
                "user variable -- which is fine in a client but would double-create here if the table",
                "were already present.",
            ]);
        }

        string header = Header(dialect, "add the execution history tables", "4.2.0", "#3771",
            [
                "4.2  OPTIONAL. Only a store configured with",
                "     UsePersistentStore(s => s.UseExecutionHistory()) reads or writes these two",
                "     tables, and such a store refuses to start without them. Every other scheduler",
                "     ignores them, so running this file changes nothing until the history is turned",
                "     on -- and not running it costs nothing while it is off.",
                "",
                "     Safe under a mixed cluster, in either direction: a 4.0 or 4.1 node cannot see",
                "     these tables at all, and a 4.2 node without UseExecutionHistory() neither writes",
                "     nor reads them. Nodes that do write share one history, which is the point.",
                "",
                "3.x  Not applicable. Upgrading from 3.x means running",
                $"     ../4.0/schema_30_to_40_upgrade_{dialect}.sql first; this file is what 4.2 adds",
                "     on top of it.",
            ],
            extra);

        List<string> sections =
        [
            "-- === 1. QRTZ_EXECUTION_HISTORY ===\n\n"
                + CreateTable(dialect, TableExecutionHistory, HistoryTableBody(dialect, TableExecutionHistory)),

            "-- === 2. QRTZ_MISFIRE_HISTORY ===\n\n"
                + CreateTable(dialect, TableMisfireHistory, HistoryTableBody(dialect, TableMisfireHistory)),
        ];

        // MySQL carries its indexes inside the CREATE TABLE above, for the reason the header gives.
        if (dialect != "mysql_innodb")
        {
            sections.Add("-- === 3. The indexes the history reads ===\n"
                + "-- (SCHED_NAME, <time>) serves both the age query and the retention sweep;\n"
                + "-- (SCHED_NAME, INSTANCE_NAME) serves the node filter.\n\n"
                + string.Join("\n\n", ExecutionHistoryIndexes.Where(i => i.AddedBy is null).Select(
                    i => CreateIndex(dialect, i.Name, i.Table, i.Columns))));
        }

        return header + "\n\n" + string.Join("\n\n", sections);
    }

    /// <summary>
    /// One history table's column and constraint lines as 4.2 shipped them, read off the schema model
    /// with the table-prefix placeholders resolved to the default prefix these scripts are written for.
    /// </summary>
    /// <remarks>
    /// A column or index a later release added is left out: the 4.2 script is released, a reader may
    /// already have run it, and the later object arrives through that release's own migration.
    /// Rendering the current table here would make running the two in order fail on SQLite, which
    /// cannot guard an <c>ADD COLUMN</c>, and would change a released script under MySQL, which
    /// declares its indexes inside the table.
    /// </remarks>
    static string[] HistoryTableBody(string dialect, string table)
    {
        SchemaTable definition = ExecutionHistoryTables.Single(t => "QRTZ_" + t.Name == table);

        return TableBody(dialect, definition, asCreated: true)
            .Select(line => line.Replace("{0}", "QRTZ_").Replace("{1}", "QRTZ_"))
            // PostgreSQL's generated script lowercases every line of a table body, and this has to be
            // the same text: an identifier it folds anyway, read by a person either way.
            .Select(line => dialect == "postgres" ? line.ToLowerInvariant() : line)
            .ToArray();
    }

    /// <summary>
    /// What a run reported, the index a job's own history reads, and each job's rollup: everything
    /// 4.4 adds, all of it on or beside the optional history tables.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The columns and the index are whatever the model marks as 4.4's, rather than a list written out
    /// a second time here, so the migrated table is the one a fresh install creates.
    /// </para>
    /// <para>
    /// Columns first, then the index, then the table. The first statement alters
    /// <c>QRTZ_EXECUTION_HISTORY</c>, so a database without it fails before anything is created.
    /// </para>
    /// </remarks>
    static string Build44ExecutionOutcomeScript(string dialect)
    {
        const string version = "4.4";

        (string Table, SchemaColumn Column)[] columns =
        [
            .. ExecutionHistoryTables.SelectMany(t => t.Columns
                .Where(c => c.AddedBy == version)
                .Select(c => ("QRTZ_" + t.Name, c))),
        ];

        IndexDef[] indexes = [.. ExecutionHistoryIndexes.Where(i => i.AddedBy == version)];

        List<string> extra =
        [
            "On QRTZ_EXECUTION_HISTORY, what the run reported through IJobExecutionContext.Result:",
            "  RESULT            the integer of JobRunResult",
            "  SUMMARY           one line, cut to 1,000 characters as ERROR_MESSAGE is",
            "  METRICS           the reported values, as JSON",
            "  MANUAL            whether IScheduler.TriggerJob fired it",
            "  FIRE_INSTANCE_ID  the firing's id, linking the row to its span and log scope",
            "and what the run was given, kept only with ExecutionHistoryOptions.RecordInput:",
            "  JOB_INPUT            the run's input, the string stored under QRTZ_JOB_INPUT",
            "  JOB_INPUT_TOO_LARGE  whether the input was over MaxInputBytes, and so not kept",
            "All seven are nullable with no default. A row a 4.3 node wrote leaves them NULL, and its",
            "outcome is read from SUCCEEDED as before.",
            "",
            "FIRE_INSTANCE_ID is neither unique nor indexed. A fire instance id is not durable across",
            "a restart, and the history write is never retried, so there is nothing to deduplicate.",
            "",
            "IDX_QRTZ_EH_JOB_TIME serves a read of one job's history by time. The table is bounded",
            "by ExecutionHistoryOptions, so the index builds in moments.",
            "",
            "QRTZ_JOB_STATUS keeps one row per job: its first and last firing, the last run's result,",
            "summary, run time and node, when it last succeeded and last failed, and three counters.",
            "The store writes it with each history row, so it outlives the history's retention. It",
            "has no foreign key: a 4.3 node deleting a job must not trip on a row it has never heard",
            "of.",
        ];

        if (dialect == "oracle")
        {
            extra.AddRange([
                "",
                "Oracle only: SUMMARY, LAST_SUMMARY and LAST_FAILURE_MESSAGE are VARCHAR2(4000), four",
                "times the 1,000 characters they hold, because VARCHAR2 counts bytes.",
            ]);
        }

        string header = Header(dialect, "add the execution outcome columns and QRTZ_JOB_STATUS", "4.4.0", "#3958",
            [
                "4.4  OPTIONAL, and only for a database that has QRTZ_EXECUTION_HISTORY -- one that",
                $"     ran ../4.2/add_execution_history_{dialect}.sql or was created by 4.2 or later.",
                "     A store configured with UsePersistentStore(s => s.UseExecutionHistory()) writes",
                "     these columns with every history row and keeps QRTZ_JOB_STATUS, so it refuses to",
                "     start without them. No other scheduler reads either table.",
                "",
                "     Do NOT run it against a database without QRTZ_EXECUTION_HISTORY: the first",
                "     statement alters that table, and fails when the table is not there.",
                "",
                $"     A 4.2 database also needs ../4.3/add_execution_log_{dialect}.sql and",
                $"     ../4.3/add_misfire_reason_{dialect}.sql.",
                "",
                "     Safe under a mixed cluster: a 4.3 node's history rows name their own columns and",
                "     leave these NULL, and a 4.3 node never touches QRTZ_JOB_STATUS. The rollup counts",
                "     only what 4.4 nodes ran until every node is 4.4.",
                "",
                "3.x  Not applicable.",
            ],
            extra,
            sqliteNotIdempotent: true);

        List<string> sections =
        [
            "-- === 1. The outcome columns on QRTZ_EXECUTION_HISTORY ===\n\n"
                + string.Join("\n\n", columns.Select(
                    c => AddColumn(dialect, c.Table, c.Column.Name, ModelColumn(dialect, c.Table, c.Column.Name)))),

            "-- === 2. The index a job's own history reads ===\n\n"
                + string.Join("\n\n", indexes.Select(i => CreateIndex(dialect, i.Name, i.Table, i.Columns))),

            "-- === 3. QRTZ_JOB_STATUS ===\n\n"
                + CreateTable(dialect, TableJobStatus, HistoryTableBody(dialect, TableJobStatus)),
        ];

        return header + "\n\n" + string.Join("\n\n", sections);
    }

    /// <summary>
    /// The two indexes a read of one firing's outcome and of one trigger's history seek on, on the optional
    /// execution-history table.
    /// </summary>
    /// <remarks>
    /// Whatever the model marks as 4.6's, as the 4.4 script reads its own. Each statement checks for the
    /// table as well as the index, through <see cref="CreateIndexIfTableExists" />, so the script changes
    /// nothing on a database that keeps no history, where the 4.4 script would fail; SQLite alone cannot.
    /// </remarks>
    static string Build46LookupIndexScript(string dialect)
    {
        const string version = "4.6";

        IndexDef[] indexes = [.. ExecutionHistoryIndexes.Where(i => i.AddedBy == version)];

        List<string> extra =
        [
            "IDX_QRTZ_EH_FIRE_INST is (SCHED_NAME, FIRE_INSTANCE_ID): the read a caller holding a",
            "firing's id makes for its outcome, ExecutionHistoryQuery.FireInstanceId. Without it that",
            "read scans every row of the scheduler the age bound keeps.",
            "",
            "IDX_QRTZ_EH_TRIG_TIME is (SCHED_NAME, TRIGGER_GROUP, TRIGGER_NAME, FIRED_TIME), the twin of",
            "IDX_QRTZ_EH_JOB_TIME: ExecutionHistoryQuery.Trigger, read newest first. Without it a page",
            "of a trigger that fires rarely reads the scheduler's rows until it is full.",
            "",
            "The history is bounded by ExecutionHistoryOptions, so both build in moments. Each costs one",
            "more index write per recorded run.",
        ];

        string[] onAMissingTable = dialect == "sqlite"
            ?
            [
                "     SQLite cannot check for a table before it creates an index: run this only on a",
                "     database that has QRTZ_EXECUTION_HISTORY. On one without it the first statement",
                "     fails, and nothing is changed.",
            ]
            :
            [
                "     Safe on a database without QRTZ_EXECUTION_HISTORY: each statement checks for the",
                "     table, and for the index, before it creates anything, and changes nothing there.",
            ];

        string header = Header(dialect, "add the execution history lookup indexes", "4.6.0", "#4072",
            [
                "4.6  OPTIONAL, performance only. A store configured with",
                "     UsePersistentStore(s => s.UseExecutionHistory()) runs without them; they turn a",
                "     read of one firing's outcome, or of one trigger's history, from a scan into a seek.",
                "",
                .. onAMissingTable,
                "",
                $"     A history created before 4.4 needs ../4.4/add_execution_outcome_{dialect}.sql first:",
                "     FIRE_INSTANCE_ID is one of its columns.",
                "",
                "     Safe under a mixed cluster: an index changes a statement's plan, never its result.",
                "",
                "3.x  Not applicable.",
            ],
            extra);

        return header + "\n\n"
               + "-- === The indexes a lookup by firing and by trigger read ===\n\n"
               + string.Join("\n\n", indexes.Select(i => CreateIndexIfTableExists(dialect, i.Name, i.Table, i.Columns)));
    }

    static string Build40Script(string dialect)
    {
        // Every dialect but SQLite guards its ADD COLUMN, so its script can land on a database that
        // already took some of the optional 3.x migrations. SQLite has no conditional DDL, so saying
        // the same thing there was a lie -- it fails on the first column that is already present
        // (#3322). Sections 1-4 are the unguarded ones; section 5 is guarded on every dialect.
        string[] supersedes = dialect == "sqlite"
            ?
            [
                "This script supersedes the optional per-feature migrations in ../3.17, ../3.18 and",
                "../3.19 -- it applies everything they do, and it assumes none of them were applied.",
                "Run it exactly once, against a database that took none of the optional 3.x column",
                $"migrations. (../3.20's index alignment is superseded by schema_30_to_40_indexes_{dialect}.sql,",
                "beside this file.)",
                "",
                "On a partially-migrated database take the stepped route instead -- run the",
                "per-feature files you are still missing -- or check PRAGMA table_info(<table>) and",
                "apply only the sections whose columns are absent.",
            ]
            :
            [
                "This script supersedes the optional per-feature migrations in ../3.17, ../3.18 and",
                "../3.19 -- it applies everything they do. If you already ran some of them, run this",
                "anyway: every statement checks first, so it is safe on a partially-migrated database.",
                $"(../3.20's index alignment is superseded by schema_30_to_40_indexes_{dialect}.sql,",
                "beside this file.)",
            ];

        List<string> extra =
        [
            .. supersedes,
            "",
            "Sections, in order:",
            "  1. MISFIRE_ORIG_FIRE_TIME column                REQUIRED",
            "  2. EXECUTION_GROUP columns                      REQUIRED",
            "  3. PREFERRED_NODE / PREFERRED_NODE_AUTO         REQUIRED",
            "  4. RETRY_POLICY / RETRY_ATTEMPT                 REQUIRED",
            "  5. QRTZ_PAUSED_JOB_GRPS table                   REQUIRED",
            "",
            "Every section in this file is safe to run while 3.x nodes are still up, which is why the",
            "index set is not in it. That is a second file in this folder --",
            $"schema_30_to_40_indexes_{dialect}.sql -- and it is NOT safe to run during a mixed window:",
            "it drops IDX_QRTZ_T_NFT_ST_MISFIRE, which 3.x drives its misfire sweep from and 4.x does",
            "not read at all (#3656). Run this file now; run that one once the last 3.x node has shut",
            "down, or straight afterwards on an upgrade with nothing running.",
            "",
            "Sections 4 and 5 have no 3.x counterpart at all, so nothing you ran on 3.x can have",
            "applied them.",
            "",
            "RETRY_POLICY holds a trigger's retry policy and RETRY_ATTEMPT how many retries of the",
            "occurrence being executed have already been made. Both are nullable with no default, so",
            "every existing row reads as \"no retry policy\" and no data migration is needed (#3520).",
            "",
            "3.x pauses a job group without recording it anywhere, so a paused job group could not be",
            "listed or asked about; 4.x keeps the group names in QRTZ_PAUSED_JOB_GRPS, which is what",
            "makes JobGroup.Paused answer truthfully and what carries the pause across a restart",
            "(#3336).",
        ];

        if (dialect == "mysql_innodb")
        {
            extra.AddRange(MySqlBlobNote);
        }

        string header = Header(dialect, "3.x to 4.0", null, null,
            [
                "MANDATORY. This is the one migration you cannot skip.",
                "",
                "Quartz.NET 3.x probes for MISFIRE_ORIG_FIRE_TIME, EXECUTION_GROUP, PREFERRED_NODE",
                "and PREFERRED_NODE_AUTO at startup and degrades gracefully when they are absent.",
                "4.x removed those probes and assumes all four exist, so a 3.x database that never",
                "ran the optional migrations will fail against 4.x until this script has run.",
                "",
                "4.x also adds columns and a table 3.x never had -- RETRY_POLICY and RETRY_ATTEMPT",
                "on QRTZ_TRIGGERS, and the whole QRTZ_PAUSED_JOB_GRPS table -- and validates its",
                "schema at startup, so this script is required even for a 3.x database that took",
                "every optional migration going.",
            ],
            extra,
            sqliteNotIdempotent: true);

        string[] sections =
        [
            "-- === 1. MISFIRE_ORIG_FIRE_TIME on QRTZ_TRIGGERS ===\n"
                + "-- REQUIRED for 4.x. Optional in 3.17, so it may already be present.\n\n"
                + AddColumn(dialect, TableTriggers, "MISFIRE_ORIG_FIRE_TIME", MisfireOrigFireTime[dialect]),

            "-- === 2. EXECUTION_GROUP on QRTZ_TRIGGERS and QRTZ_FIRED_TRIGGERS ===\n"
                + "-- REQUIRED for 4.x. Optional in 3.18, so it may already be present.\n\n"
                + AddColumn(dialect, TableTriggers, "EXECUTION_GROUP", ExecutionGroup[dialect])
                + "\n\n" + AddColumn(dialect, TableFired, "EXECUTION_GROUP", ExecutionGroup[dialect]),

            "-- === 3. PREFERRED_NODE and PREFERRED_NODE_AUTO on QRTZ_TRIGGERS ===\n"
                + "-- REQUIRED for 4.x. Optional in 3.19, so it may already be present.\n\n"
                + AddColumn(dialect, TableTriggers, "PREFERRED_NODE", PreferredNode[dialect])
                + "\n\n" + AddColumn(dialect, TableTriggers, "PREFERRED_NODE_AUTO", PreferredNodeAuto[dialect]),

            "-- === 4. RETRY_POLICY and RETRY_ATTEMPT on QRTZ_TRIGGERS ===\n"
                + "-- REQUIRED for 4.x, and new in it -- 3.x has no equivalent, so on a database coming\n"
                + "-- from 3.x both columns are always absent. Nullable with no default: an existing row\n"
                + "-- reads as \"no retry policy\".\n\n"
                + AddColumn(dialect, TableTriggers, "RETRY_POLICY", RetryPolicy[dialect])
                + "\n\n" + AddColumn(dialect, TableTriggers, "RETRY_ATTEMPT", RetryAttempt[dialect]),

            "-- === 5. QRTZ_PAUSED_JOB_GRPS ===\n"
                + "-- REQUIRED for 4.x, and new in it -- 3.x has no equivalent. One row per paused job\n"
                + "-- group, mirroring QRTZ_PAUSED_TRIGGER_GRPS. Guarded on every dialect, SQLite\n"
                + "-- included: CREATE TABLE IF NOT EXISTS is conditional DDL SQLite does have.\n\n"
                + CreateTable(dialect, TablePausedJobGroups, PausedJobGroupsTable[dialect]),
        ];

        return header + "\n\n" + string.Join("\n\n", sections);
    }

    /// <summary>
    /// The second half of the 3.x-to-4.0 upgrade: the index set, in a file of its own.
    /// </summary>
    /// <remarks>
    /// It is a separate file because it is run at a different moment. Four pages told a reader to run
    /// "sections 1 to 5" of one file and defer the sixth until the last 3.x node had gone, and nothing
    /// -- not the pages, not the script -- said how: there was no second half to run, only a comment
    /// line to hand-edit around, and one sentence on the same page said to run the file whole. Two
    /// files make the advice something a reader can carry out: run the upgrade now, run this when the
    /// window closes. Both are directly runnable, both are guarded, and this one has nothing but
    /// index DDL in it, so it is re-runnable on every dialect including SQLite.
    /// </remarks>
    static string Build40IndexScript(string dialect)
    {
        List<string> extra =
        [
            $"Run schema_30_to_40_upgrade_{dialect}.sql first. That one is mandatory and this one is",
            "not, and it is the one that is safe to run while 3.x nodes are still up.",
            "",
            "WHEN TO RUN THIS: once the last 3.x node has shut down, or straight after the upgrade file",
            "on an offline upgrade. Among the drops is IDX_QRTZ_T_NFT_ST_MISFIRE, which 3.x drives its",
            "misfire sweep from and 4.x does not read at all (#3656). A 3.x node keeps working without",
            "it -- it scans where it used to seek, which on a large schedule is the difference between a",
            "misfire sweep that finishes and one that times out.",
            "",
            "What it does: creates the indexes 4.x's statements are written for, reshapes",
            "IDX_QRTZ_T_NFT_ST to carry the order acquisition reads in, and drops the ones no 4.x",
            "statement can drive a scan from. The end state is the index set database/tables/ creates",
            "for a fresh 4.x install.",
            "",
            "Run it top to bottom. The creates come before the drops on purpose: IDX_QRTZ_T_NFT_ST is",
            "brought to its 4.x shape before IDX_QRTZ_T_NFT_ST_MISFIRE is dropped, so no schema is ever",
            "left with neither index.",
        ];

        if (dialect == "postgres")
        {
            extra.AddRange([
                "",
                "On a busy database use CREATE INDEX CONCURRENTLY / DROP INDEX CONCURRENTLY instead;",
                "neither can run inside a transaction block, so run those statements one at a time.",
            ]);
        }

        if (dialect == "mysql_innodb")
        {
            extra.AddRange(MySqlBlobNote);
        }

        string header = Header(dialect, "3.x to 4.0, index set", null, null,
            [
                "OPTIONAL: 4.x runs unchanged either way. The creates matter once a schema holds a",
                "non-trivial number of triggers; the drops only reclaim write cost and storage.",
                "",
                "NOT to be run while any 3.x node is still up -- see below.",
            ],
            extra);

        return header + "\n\n" + Converge(dialect, Target4X(dialect));
    }
}
