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

using Quartz.Util;

namespace Quartz.Tests.Unit.Util;

/// <summary>
/// Which job data a surface hides, and that hiding it changes nothing the scheduler holds (#4321).
/// </summary>
public class JobDataMaskTest
{
    [TestCase("*password*", "DbPassword", true)]
    [TestCase("*password*", "passwordHint", true)]
    [TestCase("*password*", "user", false)]
    [TestCase("password", "DbPassword", false)]
    [TestCase("password", "PASSWORD", true)]
    [TestCase("key?", "key1", true)]
    [TestCase("*", "anything", true)]
    [TestCase("*", SchedulerConstants.JobTimeout, false)]
    [TestCase("*", SchedulerConstants.TraceParent, false)]
    public void AKeyIsMaskedWhenAPatternMatchesTheWholeOfIt(string pattern, string key, bool masked)
    {
        JobDataMask.Create([pattern]).IsMasked(key).Should().Be(masked);
    }

    [Test]
    public void AMapIsCopiedOnlyWhenItHasSomethingToHide()
    {
        JobDataMap map = new() { ["password"] = "hunter2", ["retries"] = 3 };

        JobDataMask.None.Mask(map).Should().BeSameAs(map);
        JobDataMask.Create(["token"]).Mask(map).Should().BeSameAs(map);

        JobDataMap masked = JobDataMask.Create(["password"]).Mask(map);
        masked["password"].Should().Be(JobDataMask.MaskedText);
        masked["retries"].Should().Be(3);
        map["password"].Should().Be("hunter2", "the store may hold this very instance");
    }

    [Test]
    public void AValueOfAnyTypeIsHidden()
    {
        JobDataMap map = new() { ["pin"] = 1234, ["none"] = null };

        JobDataMap masked = JobDataMask.Create(["*"]).Mask(map);

        masked["pin"].Should().Be(JobDataMask.MaskedText);
        masked["none"].Should().Be(JobDataMask.MaskedText, "that nothing is set is for whoever may read the value");
    }

    [Test]
    public void ATriggerIsCopiedAndItsOwnMapIsLeftAlone()
    {
        ITrigger trigger = TriggerBuilder.Create().WithIdentity("nightly", "reports").ForJob("job").UsingJobData("token", "abc").Build();

        ITrigger masked = JobDataMask.Create(["token"]).Mask(trigger);

        masked.Should().NotBeSameAs(trigger);
        masked.Key.Should().Be(trigger.Key);
        masked.JobDataMap["token"].Should().Be(JobDataMask.MaskedText);
        trigger.JobDataMap["token"].Should().Be("abc");
        JobDataMask.Create(["password"]).Mask(trigger).Should().BeSameAs(trigger);
    }

    [TestCase("""{"user":"a","db":{"password":"x"}}""", """{"user":"a","db":{"password":"••••••"}}""")]
    [TestCase("""[{"password":{"value":"x"}},{"n":1.50}]""", """[{"password":"••••••"},{"n":1.50}]""")]
    [TestCase("""{ "user": "a" }""", """{ "user": "a" }""")]
    [TestCase("42", "42")]
    [TestCase("password=x", "••••••")]
    public void ATypedInputHasItsMatchingPropertiesHidden(string input, string shown)
    {
        JobDataMask mask = JobDataMask.Create(["password"]);

        mask.MaskInput(input).Should().Be(shown);
        mask.Mask(new JobDataMap { [SchedulerConstants.JobInput] = input })[SchedulerConstants.JobInput].Should().Be(shown);
        JobDataMask.None.MaskInput(input).Should().BeSameAs(input);
    }

    [TestCase("DbPassword", "••••••", true)]
    [TestCase("DbPassword", "hunter2", false)]
    [TestCase("DbPassword", null, false)]
    [TestCase("user", "••••••", false)]
    [TestCase(SchedulerConstants.JobInput, """{"password":"••••••"}""", true)]
    [TestCase(SchedulerConstants.JobInput, """{"db":[{"password":"\u2022\u2022\u2022\u2022\u2022\u2022"}]}""", true)]
    [TestCase(SchedulerConstants.JobInput, """{"password":"x"}""", false)]
    [TestCase(SchedulerConstants.JobInput, """{"note":"••••••"}""", false)]
    [TestCase(SchedulerConstants.JobInput, "••••••", true)]
    [TestCase(SchedulerConstants.JobInput, "\"••••••\"", true)]
    [TestCase(SchedulerConstants.JobInput, "password=x", false)]
    public void AMaskSentBackIsFoundWhereItWasGiven(string key, string value, bool found)
    {
        JobDataMap map = new() { ["region"] = "eu", [key] = value };

        JobDataMask.Create(["*password*"]).FindMaskedText(map).Should().Be(found ? key : null);
        JobDataMask.None.FindMaskedText(map).Should().BeNull("a surface that hides nothing gave no mask");
    }

    [TestCase("password", true)]
    [TestCase("note", false)]
    public void AMaskSentBackInAnInputWrittenAsAnObjectIsFound(string member, bool found)
    {
        JobDataMap map = new() { [SchedulerConstants.JobInput] = new Dictionary<string, string> { [member] = JobDataMask.MaskedText } };

        JobDataMask.Create(["*password*"]).FindMaskedText(map).Should().Be(found ? SchedulerConstants.JobInput : null);
    }

    [Test]
    public void ABlankPatternIsNotValid()
    {
        JobDataMask.AreValid([]).Should().BeTrue();
        JobDataMask.AreValid(["*token*"]).Should().BeTrue();
        JobDataMask.AreValid(["*token*", " "]).Should().BeFalse();
    }
}
