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

#nullable enable

namespace Quartz.Tests.Unit;

/// <summary>
/// One item of a run, as each factory builds it (#4520).
/// </summary>
public sealed class JobRunItemTest
{
    [Test]
    public void EachFactorySaysItsOwnResult()
    {
        JobRunItem.Succeeded("acme").Should().Be(new JobRunItem("acme", JobRunResult.Succeeded));
        JobRunItem.Skipped("acme", "no invoices").Should().Be(new JobRunItem("acme", JobRunResult.Skipped, "no invoices"));
        JobRunItem.Failed("acme", "timed out").Should().Be(new JobRunItem("acme", JobRunResult.Failed, "timed out"));

        JobRunItem item = JobRunItem.Failed("globex", "the ledger did not balance");
        item.Key.Should().Be("globex");
        item.Result.Should().Be(JobRunResult.Failed);
        item.Message.Should().Be("the ledger did not balance");
        JobRunItem.Succeeded("globex").Message.Should().BeNull("a message is the job's to give, and it gave none");
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" \t")]
    public void ABlankKeyIsRefused(string? key)
    {
        Action constructor = () => _ = new JobRunItem(key!, JobRunResult.Succeeded);
        Action factory = () => JobRunItem.Failed(key!);

        constructor.Should().Throw<ArgumentException>("an item nobody can name tells a reader nothing");
        factory.Should().Throw<ArgumentException>();
    }
}
