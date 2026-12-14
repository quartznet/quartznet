#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using System;
using System.Collections;
using System.Data.Common;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Data.SqlClient;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Impl.Triggers;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <author>Marko Lahma (.NET)</author>
[TestFixture(typeof(BinaryObjectSerializer))]
[TestFixture(typeof(JsonObjectSerializer))]
[TestFixture(typeof(SystemTextJsonObjectSerializer))]
public class StdAdoDelegateTest
{
    private readonly IObjectSerializer serializer;

    public StdAdoDelegateTest(Type serializerType)
    {
        serializer = (IObjectSerializer) Activator.CreateInstance(serializerType);
        serializer.Initialize();
    }

    [Test]
    public void TestSerializeJobData()
    {
        bool binary = serializer.GetType() == typeof(BinaryObjectSerializer);

        var args = new DelegateInitializationArgs();
        args.TablePrefix = "QRTZ_";
        args.InstanceName = "TESTSCHED";
        args.InstanceId = "INSTANCE";
        args.DbProvider = new DbProvider(TestConstants.DefaultSqlServerProvider, "");
        args.TypeLoadHelper = new SimpleTypeLoadHelper();
        args.ObjectSerializer = serializer;

        var del = new StdAdoDelegate();
        del.Initialize(args);

        var jdm = new JobDataMap();
        del.SerializeJobData(jdm);

        jdm.Clear();
        jdm.Put("key", "value");
        jdm.Put("key2", null);
        del.SerializeJobData(jdm);

        jdm.Clear();
        jdm.Put("key1", "value");
        jdm.Put("key2", null);
        jdm.Put("key3", new NonSerializableTestClass());

        Action serializeApplicationType = () => del.SerializeJobData(jdm);

        if (binary)
        {
            serializeApplicationType.Should().Throw<SerializationException>(
                    "private types should not be serializable by binary serialization")
                .Which.Message.Should().Contain("key3");
        }
        else if (serializer is SystemTextJsonObjectSerializer)
        {
            // The read side has no polymorphic object deserialization, so a class of the application's
            // own could never come back as itself. Writing it would put a blob in JOB_DATA that the next
            // load of this job fails on, which is why the refusal happens here instead (#3495).
            serializeApplicationType.Should().Throw<Quartz.JsonSerializationException>(
                    "System.Text.Json refuses at write time a value it could not read back")
                .Which.Message.Should().Contain("CreateSerializerOptions",
                    "the failure has to name the way an application declares a type of its own");
        }
        else
        {
            serializeApplicationType.Should().NotThrow(
                "with binary serialization out of the picture, a private type is no obstacle to Newtonsoft");
        }
    }

    private class NonSerializableTestClass
    {
    }

    [Test]
    public async Task TestSelectBlobTriggerWithNoBlobContent()
    {
        var dbProvider = A.Fake<IDbProvider>();
        var connection = A.Fake<DbConnection>();
        var transaction = A.Fake<DbTransaction>();
        var command = (DbCommand) A.Fake<StubCommand>();
        var dbMetadata = new DbMetadata();
        A.CallTo(() => dbProvider.Metadata).Returns(dbMetadata);

        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        var dataReader = A.Fake<DbDataReader>();
        A.CallTo(command).Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(dataReader);

        A.CallTo(command).Where(x => x.Method.Name == "get_DbParameterCollection")
            .WithReturnType<DbParameterCollection>()
            .Returns(new StubParameterCollection());

        A.CallTo(() => command.CommandText).Returns("");

        A.CallTo(command).Where(x => x.Method.Name == "CreateDbParameter")
            .WithReturnType<DbParameter>()
            .Returns(new SqlParameter());

        var adoDelegate = new StdAdoDelegate();

        var delegateInitializationArgs = new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        };
        adoDelegate.Initialize(delegateInitializationArgs);

        var conn = new ConnectionAndTransactionHolder(connection, transaction);

        // First result set has results, second has none
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).Returns(true).Once();
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).Returns(false);
        A.CallTo(() => dataReader[AdoConstants.ColumnTriggerType]).Returns(AdoConstants.TriggerTypeBlob);

        IOperableTrigger trigger = await adoDelegate.SelectTrigger(conn, new TriggerKey("test"));
        Assert.That(trigger, Is.Null);
    }

    /// <summary>
    /// A blob trigger whose trigger row is still there when its blob row is not, or holds no trigger, cannot be
    /// read, and the read says so, where it answered that there was no such trigger (#4603).
    /// </summary>
    [TestCase(false, TestName = "ABlobTriggerStillStoredWithoutItsBlobRowFailsTheRead")]
    [TestCase(true, TestName = "ABlobTriggerStillStoredWhoseBlobRowHoldsNoTriggerFailsTheRead")]
    public async Task ABlobTriggerStillStoredWithoutATriggerInItsBlobRowFailsTheRead(bool blobRowThere)
    {
        IDbProvider dbProvider = A.Fake<IDbProvider>();
        DbCommand command = A.Fake<StubCommand>();
        A.CallTo(() => dbProvider.Metadata).Returns(new DbMetadata());
        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        DbDataReader dataReader = A.Fake<DbDataReader>();
        A.CallTo(command).Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(dataReader);
        A.CallTo(command).Where(x => x.Method.Name == "get_DbParameterCollection")
            .WithReturnType<DbParameterCollection>()
            .Returns(new StubParameterCollection());
        A.CallTo(() => command.CommandText).Returns("");
        A.CallTo(command).Where(x => x.Method.Name == "CreateDbParameter")
            .WithReturnType<DbParameter>()
            .Returns(new SqlParameter());

        // A blob row that is there deserializes to no trigger.
        StdAdoDelegate adoDelegate = blobRowThere ? new BlobTriggerOverrideDelegate(blobTrigger: null) : new StdAdoDelegate();
        adoDelegate.Initialize(new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        });

        // The trigger row, the blob row or none, and the trigger row again when the read looks for it.
        A.CallTo(() => dataReader[AdoConstants.ColumnTriggerType]).Returns(AdoConstants.TriggerTypeBlob);
        A.CallTo(() => dataReader[AdoConstants.ColumnJobName]).Returns("testJob");
        A.CallTo(() => dataReader[AdoConstants.ColumnJobGroup]).Returns("DEFAULT");
        A.CallTo(() => dataReader[AdoConstants.ColumnDescription]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnCalendarName]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnMifireInstruction]).Returns(MisfireInstruction.SmartPolicy);
        A.CallTo(() => dataReader[AdoConstants.ColumnPriority]).Returns(5);
        A.CallTo(() => dataReader[AdoConstants.ColumnNextFireTime]).Returns(new DateTimeOffset(2024, 3, 31, 0, 30, 0, TimeSpan.Zero).UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnPreviousFireTime]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnStartTime]).Returns(new DateTimeOffset(2024, 3, 30, 0, 30, 0, TimeSpan.Zero).UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnEndTime]).Returns(DBNull.Value);
        A.CallTo(() => dataReader.IsDBNull(11)).Returns(true);
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).ReturnsNextFromSequence(true, blobRowThere, true);

        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), A.Fake<DbTransaction>());
        Func<Task> select = () => adoDelegate.SelectTrigger(conn, new TriggerKey("test"));

        (await select.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain("'DEFAULT.test'").And.Contain("BLOB").And.Contain("QRTZ_BLOB_TRIGGERS")
            .And.Contain("is missing or holds no trigger", "both read as no trigger, and the message is true of either");
    }

    [Test]
    public async Task TestSelectSimpleTriggerWithExceptionWithExtendedProps()
    {
        var dbProvider = A.Fake<IDbProvider>();
        var connection = A.Fake<DbConnection>();
        var transaction = A.Fake<DbTransaction>();
        var command = (DbCommand) A.Fake<StubCommand>();
        var dbMetadata = new DbMetadata();
        A.CallTo(() => dbProvider.Metadata).Returns(dbMetadata);

        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        var dataReader = A.Fake<DbDataReader>();

        A.CallTo(command).Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(Task.FromResult(dataReader));

        A.CallTo(command).Where(x => x.Method.Name == "get_DbParameterCollection")
            .WithReturnType<DbParameterCollection>()
            .Returns(new StubParameterCollection());

        A.CallTo(() => command.CommandText).Returns("");

        A.CallTo(command).Where(x => x.Method.Name == "CreateDbParameter")
            .WithReturnType<DbParameter>()
            .Returns(new SqlParameter());

        var persistenceDelegate = A.Fake<ITriggerPersistenceDelegate>();
        var exception = new InvalidOperationException();
        A.CallTo(() => persistenceDelegate.LoadExtendedTriggerProperties(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, CancellationToken.None)).Throws(exception);

        StdAdoDelegate adoDelegate = new TestStdAdoDelegate(persistenceDelegate);

        var delegateInitializationArgs = new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        };
        adoDelegate.Initialize(delegateInitializationArgs);

        // Mock basic trigger data
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).Returns(true);
        A.CallTo(() => dataReader[AdoConstants.ColumnTriggerType]).Returns(AdoConstants.TriggerTypeSimple);
        A.CallTo(() => dataReader[A<string>._]).Returns("1");

        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(connection, transaction);
        Func<Task> select = () => adoDelegate.SelectTrigger(conn, new TriggerKey("test"));

        // The trigger is still stored, so its type row is missing: the read names the trigger, and keeps the type's
        // own failure (#4603).
        InvalidOperationException thrown = (await select.Should().ThrowAsync<InvalidOperationException>()).Which;
        thrown.InnerException.Should().BeSameAs(exception);
        thrown.Message.Should().Contain("'DEFAULT.test'");

        A.CallTo(() => persistenceDelegate.LoadExtendedTriggerProperties(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, CancellationToken.None)).MustHaveHappened();
    }

    [Test]
    public async Task TestSelectJobDetail()
    {
        var connection = A.Fake<DbConnection>();
        var transaction = A.Fake<DbTransaction>();
        var conn = new ConnectionAndTransactionHolder(connection, transaction);

        var dataReader = A.Fake<DbDataReader>();
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None))
            .Returns(true)
            .Once();

        var jobName = $"TestJobName-{Guid.NewGuid()}";
        A.CallTo(() => dataReader[AdoConstants.ColumnJobName])
            .Returns(jobName);
        var jobGroup = $"TestGroup-{Guid.NewGuid()}";
        A.CallTo(() => dataReader[AdoConstants.ColumnJobGroup])
            .Returns(jobGroup);
        var jobDescription = $"TestDescription-{Guid.NewGuid()}";
        A.CallTo(() => dataReader[AdoConstants.ColumnDescription])
            .Returns(jobDescription);
        A.CallTo(() => dataReader[AdoConstants.ColumnJobClass])
            .Returns(typeof(TestJob).AssemblyQualifiedNameWithoutVersion());
        A.CallTo(() => dataReader[AdoConstants.ColumnRequestsRecovery])
            .Returns(true);
        A.CallTo(() => dataReader[AdoConstants.ColumnIsDurable])
            .Returns(true);
        A.CallTo(() => dataReader[AdoConstants.ColumnIsNonConcurrent])
            .Returns(true);
        A.CallTo(() => dataReader[AdoConstants.ColumnIsUpdateData])
            .Returns(true);

        var command = A.Fake<StubCommand>();

        A.CallTo(command)
            .Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(Task.FromResult(dataReader));

        var dbProvider = A.Fake<IDbProvider>();
        A.CallTo(() => dbProvider.CreateCommand())
            .Returns(command);

        var dbMetadata = new DbMetadata
        {
            BindByName = true,
            ParameterNamePrefix = "@"
        };
        dbMetadata.Init();
        A.CallTo(() => dbProvider.Metadata)
            .Returns(dbMetadata);

        var delegateInitializationArgs = new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        };

        var adoDelegate = new StdAdoDelegate();
        adoDelegate.Initialize(delegateInitializationArgs);

        var jobKey = new JobKey(jobName, jobGroup);

        var jobDetail = await adoDelegate.SelectJobDetail(
            conn,
            jobKey,
            new SimpleTypeLoadHelper(), // Irrelevant, not used actually by method implementation
            CancellationToken.None);

        Assert.IsNotNull(jobDetail);
        Assert.AreEqual(jobName, jobDetail.Key.Name);
        Assert.AreEqual(jobGroup, jobDetail.Key.Group);
        Assert.AreEqual(jobDescription, jobDetail.Description);
        Assert.AreEqual(typeof(TestJob), jobDetail.JobType);
        Assert.IsTrue(jobDetail.RequestsRecovery);
        Assert.IsTrue(jobDetail.Durable);
        Assert.IsTrue(jobDetail.ConcurrentExecutionDisallowed);

        var expectedCommandText = "SELECT "
                                  + "JOB_NAME,"
                                  + "JOB_GROUP,"
                                  + "DESCRIPTION,"
                                  + "JOB_CLASS_NAME,"
                                  + "IS_DURABLE,"
                                  + "REQUESTS_RECOVERY,"
                                  + "JOB_DATA,"
                                  + "IS_NONCONCURRENT,"
                                  + "IS_UPDATE_DATA "
                                  + "FROM QRTZ_JOB_DETAILS "
                                  + "WHERE SCHED_NAME = @schedulerName "
                                  + "AND JOB_NAME = @jobName "
                                  + "AND JOB_GROUP = @jobGroup";
        Assert.AreEqual(expectedCommandText, command.CommandText);
    }

    private class TestJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => throw new NotSupportedException();
    }

    [Test]
    public async Task TestSelectSimpleTriggerWithDeleteBeforeSelectExtendedProps()
    {
        var dbProvider = A.Fake<IDbProvider>();
        var connection = A.Fake<DbConnection>();
        var transaction = A.Fake<DbTransaction>();
        var command = (DbCommand) A.Fake<StubCommand>();
        var dbMetadata = new DbMetadata();
        A.CallTo(() => dbProvider.Metadata).Returns(dbMetadata);

        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        var dataReader = A.Fake<DbDataReader>();

        A.CallTo(command).Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(Task.FromResult(dataReader));

        A.CallTo(command).Where(x => x.Method.Name == "get_DbParameterCollection")
            .WithReturnType<DbParameterCollection>()
            .Returns(new StubParameterCollection());

        A.CallTo(() => command.CommandText).Returns("");

        A.CallTo(command).Where(x => x.Method.Name == "CreateDbParameter")
            .WithReturnType<DbParameter>()
            .Returns(new SqlParameter());

        var persistenceDelegate = A.Fake<ITriggerPersistenceDelegate>();
        var exception = new InvalidOperationException();
        A.CallTo(() => persistenceDelegate.LoadExtendedTriggerProperties(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, CancellationToken.None)).Throws(exception);

        StdAdoDelegate adoDelegate = new TestStdAdoDelegate(persistenceDelegate);

        var delegateInitializationArgs = new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        };
        adoDelegate.Initialize(delegateInitializationArgs);

        // First result set has results, second has none
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).Returns(true).Once();
        A.CallTo(() => dataReader[AdoConstants.ColumnTriggerType]).Returns(AdoConstants.TriggerTypeSimple);
        A.CallTo(() => dataReader[A<string>._]).Returns("1");

        var conn = new ConnectionAndTransactionHolder(connection, transaction);
        IOperableTrigger trigger = await adoDelegate.SelectTrigger(conn, new TriggerKey("test"));
        Assert.That(trigger, Is.Null);

        A.CallTo(() => persistenceDelegate.LoadExtendedTriggerProperties(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, CancellationToken.None)).MustHaveHappened();
    }

    [Test]
    public async Task TestSelectBlobTriggerPopulatesFireTimesFromDb()
    {
        var nextFireTime = new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var prevFireTime = new DateTimeOffset(2023, 12, 31, 12, 0, 0, TimeSpan.Zero);

        var dbProvider = A.Fake<IDbProvider>();
        var connection = A.Fake<DbConnection>();
        var transaction = A.Fake<DbTransaction>();
        var command = (DbCommand) A.Fake<StubCommand>();
        var dbMetadata = new DbMetadata();
        A.CallTo(() => dbProvider.Metadata).Returns(dbMetadata);
        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        var dataReader = A.Fake<DbDataReader>();
        A.CallTo(command).Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(Task.FromResult(dataReader));

        A.CallTo(command).Where(x => x.Method.Name == "get_DbParameterCollection")
            .WithReturnType<DbParameterCollection>()
            .Returns(new StubParameterCollection());

        A.CallTo(() => command.CommandText).Returns("");

        A.CallTo(command).Where(x => x.Method.Name == "CreateDbParameter")
            .WithReturnType<DbParameter>()
            .Returns(new SqlParameter());

        // Both reads succeed (first for TRIGGERS table, second for BLOB_TRIGGERS table)
        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).Returns(true);

        A.CallTo(() => dataReader[AdoConstants.ColumnTriggerType]).Returns(AdoConstants.TriggerTypeBlob);
        A.CallTo(() => dataReader[AdoConstants.ColumnJobName]).Returns("testJob");
        A.CallTo(() => dataReader[AdoConstants.ColumnJobGroup]).Returns("DEFAULT");
        A.CallTo(() => dataReader[AdoConstants.ColumnDescription]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnCalendarName]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnMifireInstruction]).Returns(2);
        A.CallTo(() => dataReader[AdoConstants.ColumnPriority]).Returns(5);
        A.CallTo(() => dataReader[AdoConstants.ColumnNextFireTime]).Returns(nextFireTime.UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnPreviousFireTime]).Returns(prevFireTime.UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnStartTime]).Returns(DateTimeOffset.UtcNow.UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnEndTime]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnMisfireOriginalFireTime]).Returns(DBNull.Value);
        // Return true for IsDBNull on job data map column so that the map is read as null
        A.CallTo(() => dataReader.IsDBNull(11)).Returns(true);

        // Create a blob trigger with no fire times set (simulating a freshly deserialized custom trigger)
        var blobTrigger = new SimpleTriggerImpl
        {
            Key = new TriggerKey("test", "DEFAULT"),
            JobKey = new JobKey("testJob", "DEFAULT"),
        };

        var adoDelegate = new BlobTriggerOverrideDelegate(blobTrigger);
        adoDelegate.Initialize(new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        });

        var conn = new ConnectionAndTransactionHolder(connection, transaction);
        IOperableTrigger trigger = await adoDelegate.SelectTrigger(conn, new TriggerKey("test"));

        Assert.That(trigger, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(trigger.GetNextFireTimeUtc(), Is.EqualTo(nextFireTime));
            Assert.That(trigger.GetPreviousFireTimeUtc(), Is.EqualTo(prevFireTime));
            Assert.That(trigger.MisfireInstruction, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task TestSelectBlobTriggerPopulatesMisfiredFromFireTimeUtcFromDb()
    {
        var nextFireTime = new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var misfireOrigFireTime = new DateTimeOffset(2024, 1, 1, 10, 0, 0, TimeSpan.Zero);

        var dbProvider = A.Fake<IDbProvider>();
        var connection = A.Fake<DbConnection>();
        var transaction = A.Fake<DbTransaction>();
        var command = (DbCommand) A.Fake<StubCommand>();
        var dbMetadata = new DbMetadata();
        A.CallTo(() => dbProvider.Metadata).Returns(dbMetadata);
        A.CallTo(() => dbProvider.CreateCommand()).Returns(command);

        var dataReader = A.Fake<DbDataReader>();
        A.CallTo(command).Where(x => x.Method.Name == "ExecuteDbDataReaderAsync")
            .WithReturnType<Task<DbDataReader>>()
            .Returns(Task.FromResult(dataReader));

        A.CallTo(command).Where(x => x.Method.Name == "get_DbParameterCollection")
            .WithReturnType<DbParameterCollection>()
            .Returns(new StubParameterCollection());

        A.CallTo(() => command.CommandText).Returns("");

        A.CallTo(command).Where(x => x.Method.Name == "CreateDbParameter")
            .WithReturnType<DbParameter>()
            .Returns(new SqlParameter());

        A.CallTo(() => dataReader.ReadAsync(CancellationToken.None)).Returns(true);

        A.CallTo(() => dataReader[AdoConstants.ColumnTriggerType]).Returns(AdoConstants.TriggerTypeBlob);
        A.CallTo(() => dataReader[AdoConstants.ColumnJobName]).Returns("testJob");
        A.CallTo(() => dataReader[AdoConstants.ColumnJobGroup]).Returns("DEFAULT");
        A.CallTo(() => dataReader[AdoConstants.ColumnDescription]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnCalendarName]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnMifireInstruction]).Returns(1);
        A.CallTo(() => dataReader[AdoConstants.ColumnPriority]).Returns(5);
        A.CallTo(() => dataReader[AdoConstants.ColumnNextFireTime]).Returns(nextFireTime.UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnPreviousFireTime]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnStartTime]).Returns(DateTimeOffset.UtcNow.UtcTicks);
        A.CallTo(() => dataReader[AdoConstants.ColumnEndTime]).Returns(DBNull.Value);
        A.CallTo(() => dataReader[AdoConstants.ColumnMisfireOriginalFireTime]).Returns(misfireOrigFireTime.UtcTicks);
        A.CallTo(() => dataReader.IsDBNull(11)).Returns(true);

        var blobTrigger = new SimpleTriggerImpl
        {
            Key = new TriggerKey("test", "DEFAULT"),
            JobKey = new JobKey("testJob", "DEFAULT"),
        };

        var adoDelegate = new BlobTriggerOverrideDelegate(blobTrigger, hasMisfireOrigColumn: true);
        adoDelegate.Initialize(new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "",
            DbProvider = dbProvider
        });

        var conn = new ConnectionAndTransactionHolder(connection, transaction);
        IOperableTrigger trigger = await adoDelegate.SelectTrigger(conn, new TriggerKey("test"));

        Assert.That(trigger, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(trigger.GetNextFireTimeUtc(), Is.EqualTo(nextFireTime));
            Assert.That(trigger.MisfireInstruction, Is.EqualTo(1));
            Assert.That(((AbstractTrigger) trigger).MisfiredFromFireTimeUtc, Is.EqualTo(misfireOrigFireTime));
        });
    }

    [Test]
    public void ShouldSupportAssemblyQualifiedTriggerPersistenceDelegates()
    {
        StdAdoDelegate adoDelegate = new TestStdAdoDelegate(new SimpleTriggerPersistenceDelegate());

        var delegateInitializationArgs = new DelegateInitializationArgs
        {
            TablePrefix = "QRTZ_",
            InstanceId = "TESTSCHED",
            InstanceName = "INSTANCE",
            TypeLoadHelper = new SimpleTypeLoadHelper(),
            UseProperties = false,
            InitString = "triggerPersistenceDelegateClasses=" + typeof(TestTriggerPersistenceDelegate).AssemblyQualifiedName + ";" + typeof(TestTriggerPersistenceDelegate).AssemblyQualifiedName,
            DbProvider = A.Fake<IDbProvider>()
        };
        adoDelegate.Initialize(delegateInitializationArgs);
    }

    private class TestStdAdoDelegate : StdAdoDelegate
    {
        private readonly ITriggerPersistenceDelegate testDelegate;

        public TestStdAdoDelegate(ITriggerPersistenceDelegate testDelegate)
        {
            this.testDelegate = testDelegate;
        }

        protected override ITriggerPersistenceDelegate FindTriggerPersistenceDelegate(string discriminator)
        {
            return testDelegate;
        }
    }

    /// <summary>
    /// Test subclass that bypasses actual blob deserialization to return a pre-built trigger,
    /// allowing tests to verify that SelectTrigger sets fire times from DB columns on blob triggers.
    /// </summary>
    private sealed class BlobTriggerOverrideDelegate : StdAdoDelegate
    {
        private readonly IOperableTrigger blobTrigger;

        public BlobTriggerOverrideDelegate(IOperableTrigger blobTrigger, bool hasMisfireOrigColumn = false)
        {
            this.blobTrigger = blobTrigger;
            if (hasMisfireOrigColumn)
            {
                typeof(StdAdoDelegate)
                    .GetProperty(nameof(HasMisfireOriginalFireTimeColumn))!
                    .SetValue(this, true);
            }
        }

#pragma warning disable CS8632
        protected override Task<T?> GetObjectFromBlob<T>(DbDataReader rs, int colIndex, CancellationToken cancellationToken = default) where T : class
        {
            if (typeof(T) == typeof(IOperableTrigger))
            {
                return Task.FromResult((T?) (object) blobTrigger);
            }
            return base.GetObjectFromBlob<T>(rs, colIndex, cancellationToken);
        }
#pragma warning restore CS8632
    }
}

public abstract class StubCommand : DbCommand
{
    protected StubCommand()
    {
        CommandText = "";
    }

    public override string CommandText { get; set; }
}

public class StubParameterCollection : DbParameterCollection
{
    public override int Add(object value)
    {
        return -1;
    }

    public override bool Contains(object value)
    {
        return false;
    }

    public override void Clear()
    {
    }

    public override int IndexOf(object value)
    {
        return -1;
    }

    public override void Insert(int index, object value)
    {
    }

    public override void Remove(object value)
    {
    }

    public override void RemoveAt(int index)
    {
    }

    public override void RemoveAt(string parameterName)
    {
    }

    protected override void SetParameter(int index, DbParameter value)
    {
    }

    protected override void SetParameter(string parameterName, DbParameter value)
    {
    }

    public override int Count => throw new NotImplementedException();

    public override object SyncRoot => throw new NotImplementedException();

#if NETFRAMEWORK
    public override bool IsFixedSize => throw new NotImplementedException();

    public override bool IsReadOnly => throw new NotImplementedException();

    public override bool IsSynchronized => throw new NotImplementedException();
#endif

    public override int IndexOf(string parameterName)
    {
        throw new NotImplementedException();
    }

    public override IEnumerator GetEnumerator()
    {
        throw new NotImplementedException();
    }

    protected override DbParameter GetParameter(int index)
    {
        throw new NotImplementedException();
    }

    protected override DbParameter GetParameter(string parameterName)
    {
        throw new NotImplementedException();
    }

    public override bool Contains(string value)
    {
        return false;
    }

    public override void CopyTo(Array array, int index)
    {
    }

    public override void AddRange(Array values)
    {
    }
}

internal class TestTriggerPersistenceDelegate : SimpleTriggerPersistenceDelegate
{
}