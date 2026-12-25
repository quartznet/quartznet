---
title: Convert binary job data
description: Convert job data and calendars that 3.x stored with BinaryFormatter to JSON, before you move to 4.x.
---

You need this page only if your 3.x configuration has `quartz.serializer.type = binary` or `UseBinarySerializer()`. 4.x refuses to start with that setting, and cannot read the data. Convert the data to JSON **while you still run 3.x**.

## 1. Read both formats

Give 3.x a serializer that reads both formats and writes JSON:

<!-- Not a compiled sample: this is Quartz 3.x code, with BinaryObjectSerializer, which 4.x does not have. -->

```csharp title="Quartz 3.x"
public sealed class MigratorSerializer : IObjectSerializer
{
    private readonly BinaryObjectSerializer binary = new();
    private readonly JsonObjectSerializer json = new();

    public void Initialize()
    {
        binary.Initialize();
        json.Initialize();
    }

    public byte[] Serialize<T>(T obj) where T : class => json.Serialize(obj);

    public T DeSerialize<T>(byte[] data) where T : class
    {
        try
        {
            return json.DeSerialize<T>(data)!;
        }
        catch (JsonReaderException)
        {
            T value = binary.DeSerialize<T>(data)!;
            if (value is JobDataMap map)
            {
                // Without this, 3.x does not write the map again.
                map[SchedulerConstants.ForceJobDataMapDirty] = "true";
            }

            return value;
        }
    }
}
```

`JsonObjectSerializer` is in the package `Quartz.Serialization.Json`. Turn the serializer on with `UseSerializer<MigratorSerializer>()`, on every server.

## 2. Write everything once

Do not wait for the scheduler to convert the data as it runs. It writes only what changes:

| Column | Written again |
|---|---|
| `QRTZ_BLOB_TRIGGERS.BLOB_DATA` | At each run |
| `QRTZ_TRIGGERS.JOB_DATA` | Only when the data changed |
| `QRTZ_JOB_DETAILS.JOB_DATA` | Only when you store the job again, or the job changes data it keeps |
| `QRTZ_CALENDARS.CALENDAR` | Never |

Write a small program that loads every job, trigger and calendar, and stores it again. Include paused triggers.

## 3. Check that nothing is left

A binary value starts with the byte `00`, a JSON value with `{`. This counts the binary values in SQL Server and MySQL:

```sql
SELECT 'JOB_DETAILS' AS SOURCE, COUNT(*) AS STILL_BINARY
  FROM QRTZ_JOB_DETAILS WHERE SUBSTRING(JOB_DATA, 1, 1) = 0x00
UNION ALL SELECT 'TRIGGERS', COUNT(*)
  FROM QRTZ_TRIGGERS WHERE SUBSTRING(JOB_DATA, 1, 1) = 0x00
UNION ALL SELECT 'CALENDARS', COUNT(*)
  FROM QRTZ_CALENDARS WHERE SUBSTRING(CALENDAR, 1, 1) = 0x00
UNION ALL SELECT 'BLOB_TRIGGERS', COUNT(*)
  FROM QRTZ_BLOB_TRIGGERS WHERE SUBSTRING(BLOB_DATA, 1, 1) = 0x00;
```

In other databases, use this condition for each column:

| Database | Condition |
|---|---|
| PostgreSQL | `GET_BYTE(JOB_DATA, 0) = 0` |
| Oracle | `DBMS_LOB.SUBSTR(JOB_DATA, 1, 1) = HEXTORAW('00')` |
| SQLite | `HEX(SUBSTR(JOB_DATA, 1, 1)) = '00'` |
| Firebird | `CAST(SUBSTRING(JOB_DATA FROM 1 FOR 1) AS VARCHAR(1) CHARACTER SET OCTETS) = x'00'` |

When every count is zero, [switch to JSON](serialization.md) and upgrade.

## If you are on 4.x already

Go back to 3.x and convert there, if you can. If not, 4.x can read job data and calendars with the same kind of serializer, but never `QRTZ_BLOB_TRIGGERS`:

- Add Microsoft's [compatibility package](https://learn.microsoft.com/en-us/dotnet/standard/serialization/binaryformatter-migration-guide/compatibility-package), `System.Runtime.Serialization.Formatters`, to your application. Set `EnableUnsafeBinaryFormatterSerialization` to `true` in the project file.
- In the serializer, use `BinaryFormatter` in place of `BinaryObjectSerializer`, and `NewtonsoftJsonObjectSerializer` in place of `JsonObjectSerializer`. The method is called `Deserialize`, and there is no `Initialize`.
- Declare your own types in job data with `AddJobDataValueType<T>()`. If not, they are read but not written.

:::caution[Remove it afterward]
`BinaryFormatter` is unsafe: whoever can write to your database can run code in your application. Remove the package and the setting when you are done.
:::

## Next

- [Serialization and trimming](serialization.md)
- [Upgrade a 3.x schema](schema/from-3x.md)
