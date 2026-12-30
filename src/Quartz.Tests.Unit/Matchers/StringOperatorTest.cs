// ReSharper disable SuspiciousTypeConversion.Global


namespace Quartz.Tests.Unit.Matchers;

[TestFixture]
public class StringOperatorTest
{
    [Test]
    public void Anything_ShouldBeSingleton()
    {
#pragma warning disable NUnit2009
        Assert.That(StringOperator.Anything, Is.SameAs(StringOperator.Anything));
#pragma warning restore NUnit2009
    }

    [Test]
    public void Anything_Evaluate()
    {
        Anything_Evaluate(StringOperator.Anything);
    }

    private static void Anything_Evaluate(StringOperator op)
    {
        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.True);
            Assert.That(op.Evaluate(null, "Quartz"), Is.True);
            Assert.That(op.Evaluate("Quartz", null), Is.True);
            Assert.That(op.Evaluate("Quartz", "Quartz"), Is.True);
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.True);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.True);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.True);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.True);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.True);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.True);
        });
    }

    [Test]
    public void Anything_Equals_Object()
    {
        var op = StringOperator.Anything;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals((object)op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Equality));
            Assert.That(op, Is.Not.EqualTo(null));
            Assert.That(op.Equals("xxx"), Is.False);
        });
    }

    [Test]
    public void Anything_Equals_StringOperator()
    {
        var op = StringOperator.Anything;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals(op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Equality));
            Assert.That(op, Is.Not.EqualTo(null));
        });
    }

    [Test]
    public void Contains_ShouldBeSingleton()
    {
#pragma warning disable NUnit2009
        Assert.That(StringOperator.Contains, Is.SameAs(StringOperator.Contains));
#pragma warning restore NUnit2009
    }

    [Test]
    public void Contains_Evaluate()
    {
        Contains_Evaluate(StringOperator.Contains);
    }

    private static void Contains_Evaluate(StringOperator op)
    {
        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.False);
            Assert.That(op.Evaluate(null, "Quartz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Quartz"), Is.True);
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate(null, string.Empty), Is.False);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.True);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.True);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.True);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.False);
        });
    }

    [Test]
    public void Contains_Evaluate_ValueIsNotNullAndCompareToIsNull()
    {
        var op = StringOperator.Contains;

        try
        {
            op.Evaluate("Quartz", null);
            Assert.Fail();
        }
        catch (ArgumentNullException ex)
        {
            Assert.That(ex.ParamName, Is.EqualTo("value"));
        }
    }

    [Test]
    public void Contains_Equals_Object()
    {
        var op = StringOperator.Contains;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals((object)op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op, Is.Not.EqualTo(null));
            Assert.That(op.Equals("xxx"), Is.False);
        });
    }

    [Test]
    public void Contains_Equals_StringOperator()
    {
        var op = StringOperator.Contains;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals(op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op.Equals(null), Is.False);
        });
    }

    [Test]
    public void Custom_Equals_Object()
    {
        var op = new NothingOperator();

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals((object)op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op, Is.Not.EqualTo(null));
            Assert.That(op.Equals("xxx"), Is.False);
        });
    }

    [Test]
    public void Custom_Equals_StringOperator()
    {
        var op = new NothingOperator();

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals(op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op.Equals(null), Is.False);
        });
    }

    [Test]
    public void EndsWith_ShouldBeSingleton()
    {
#pragma warning disable NUnit2009
        Assert.That(StringOperator.EndsWith, Is.SameAs(StringOperator.EndsWith));
#pragma warning restore NUnit2009
    }

    [Test]
    public void EndsWith_Evaluate()
    {
        var op = StringOperator.EndsWith;

        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.False);
            Assert.That(op.Evaluate(null, "Quartz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Quartz"), Is.True);
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate(null, string.Empty), Is.False);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.True);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.False);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.False);
        });
    }

    private static void EndsWith_Evaluate(StringOperator op)
    {
        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.False);
            Assert.That(op.Evaluate(null, "Quartz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Quartz"), Is.True);
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate(null, string.Empty), Is.False);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.True);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.False);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.False);
        });
    }

    [Test]
    public void EndsWith_Evaluate_ValueIsNotNullAndCompareToIsNull()
    {
        var op = StringOperator.EndsWith;

        try
        {
            op.Evaluate("Quartz", null);
            Assert.Fail();
        }
        catch (ArgumentNullException ex)
        {
            Assert.That(ex.ParamName, Is.EqualTo("value"));
        }
    }

    [Test]
    public void EndsWith_Equals_Object()
    {
        var op = StringOperator.EndsWith;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals((object)op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op, Is.Not.EqualTo(null));
            Assert.That(op.Equals("xxx"), Is.False);
        });
    }

    [Test]
    public void EndsWith_Equals_StringOperator()
    {
        var op = StringOperator.EndsWith;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals(op), Is.True);
            Assert.That(op.Equals(StringOperator.Anything), Is.False);
            Assert.That(op.Equals(null), Is.False);
        });
    }

    [Test]
    public void Equality_ShouldBeSingleton()
    {
#pragma warning disable NUnit2009
        Assert.That(StringOperator.Equality, Is.SameAs(StringOperator.Equality));
#pragma warning restore NUnit2009
    }

    [Test]
    public void Equality_Evaluate()
    {
        Equality_Evaluate(StringOperator.Equality);
    }

    private static void Equality_Evaluate(StringOperator op)
    {
        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.True);
            Assert.That(op.Evaluate(null, "Quartz"), Is.False);
            Assert.That(op.Evaluate("Quartz", null), Is.False);
            Assert.That(op.Evaluate("Quartz", "Quartz"), Is.True);
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate(null, string.Empty), Is.False);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.False);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.False);
        });
    }

    [Test]
    public void Equality_Equals_Object()
    {
        var op = StringOperator.Equality;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals((object)op), Is.True);
            Assert.That(op.Equals((object)StringOperator.Anything), Is.False);
            Assert.That(op.Equals((object)null), Is.False);
            Assert.That(op.Equals("xxx"), Is.False);
        });
    }

    [Test]
    public void Equality_Equals_StringOperator()
    {
        var op = StringOperator.Equality;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals(op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op.Equals(null), Is.False);
        });
    }

    [Test]
    public void StartsWith_ShouldBeSingleton()
    {
#pragma warning disable NUnit2009
        Assert.That(StringOperator.StartsWith, Is.SameAs(StringOperator.StartsWith));
#pragma warning restore NUnit2009
    }

    [Test]
    public void StartsWith_Evaluate()
    {
        var op = StringOperator.StartsWith;

        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.False);
            Assert.That(op.Evaluate(null, "Quartz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Quartz"));
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate(null, string.Empty), Is.False);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.True);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.False);
        });
    }

    private static void StartsWith_Evaluate(StringOperator op)
    {
        Assert.Multiple(() =>
        {
            Assert.That(op.Evaluate(null, null), Is.False);
            Assert.That(op.Evaluate(null, "Quartz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Quartz"), Is.True);
            Assert.That(op.Evaluate("aa", new string('a', 2)), Is.True);
            Assert.That(op.Evaluate(null, string.Empty), Is.False);
            Assert.That(op.Evaluate("Quartz", "QuartZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tz"), Is.False);
            Assert.That(op.Evaluate("Quartz", "tZ"), Is.False);
            Assert.That(op.Evaluate("Quartz", "ua"), Is.False);
            Assert.That(op.Evaluate("Quartz", "Qu"), Is.True);
            Assert.That(op.Evaluate("Quartz", "QU"), Is.False);
        });
    }

    [Test]
    public void StartsWith_Evaluate_ValueIsNotNullAndCompareToIsNull()
    {
        var op = StringOperator.StartsWith;

        try
        {
            op.Evaluate("Quartz", null);
            Assert.Fail();
        }
        catch (ArgumentNullException ex)
        {
            Assert.That(ex.ParamName, Is.EqualTo("value"));
        }
    }

    [Test]
    public void StartsWith_Equals_Object()
    {
        var op = StringOperator.StartsWith;

        Assert.Multiple(() =>
        {
            Assert.That(op.Equals((object)op), Is.True);
            Assert.That(op.Equals((object)StringOperator.Anything), Is.False);
            Assert.That(op.Equals((object)null), Is.False);
            Assert.That(op.Equals("xxx"), Is.False);
        });
    }

    [Test]
    public void StartsWith_Equals_StringOperator()
    {
        var op = StringOperator.StartsWith;
        Assert.Multiple(() =>
        {

            Assert.That(op.Equals(op), Is.True);
            Assert.That(op, Is.Not.EqualTo(StringOperator.Anything));
            Assert.That(op.Equals(null), Is.False);
        });
    }

    /// <summary>
    /// The limit the type's own documentation now states: matching in memory calls
    /// <see cref="StringOperator.Evaluate" />, and matching in a database turns the operator into a SQL
    /// <c>LIKE</c> pattern, which is only defined for the five that ship. A custom operator therefore
    /// passes every unit test written against <c>RAMJobStore</c> and fails on the persistent store, at
    /// query time.
    /// </summary>
    [Test]
    public void ACustomOperatorMatchesInMemoryAndIsRefusedByAPersistentStore()
    {
        StringOperator custom = new NothingOperator();

        custom.Evaluate("anything", "anything").Should().BeFalse(
            "in-memory matching is this method and nothing else, so a custom operator works there");

        Action translate = () => new TranslatingDelegate().Translate(custom, "group");

        translate.Should().Throw<ArgumentOutOfRangeException>(
            "no persistent store can guess what LIKE pattern an operator of somebody's own means")
            .WithMessage("*SQL*");
    }

    [TestCaseSource(nameof(ComparisonsIgnoringCase))]
    public void AnOperatorCanIgnoreCase(StringOperator op, string value, string compareTo, bool expected)
    {
        op.EvaluateIgnoringCase(value, compareTo).Should().Be(expected);
    }

    private static IEnumerable<object[]> ComparisonsIgnoringCase()
    {
        yield return [StringOperator.Equality, "Quartz", "qUARTZ", true];
        yield return [StringOperator.Equality, "Quartz", "quart", false];
        yield return [StringOperator.StartsWith, "Quartz", "QU", true];
        yield return [StringOperator.StartsWith, "Quartz", "UA", false];
        yield return [StringOperator.EndsWith, "Quartz", "TZ", true];
        yield return [StringOperator.EndsWith, "Quartz", "RT", false];
        yield return [StringOperator.Contains, "Quartz", "ART", true];
        yield return [StringOperator.Contains, "Quartz", "ATR", false];
        yield return [StringOperator.Anything, "Quartz", "x", true];
        yield return [new SecondLetterOperator(), "Quartz", "U", true];
        yield return [new SecondLetterOperator(), "Quartz", "Q", false];
    }

    /// <summary>An application's own operator, which knows nothing of ignoring case.</summary>
    private sealed class SecondLetterOperator : StringOperator
    {
        public override string Name => "SecondLetter";

        public override bool Evaluate(string value, string compareTo)
        {
            return value[1] == compareTo[0];
        }
    }

    /// <summary>
    /// Reaches the protected translation the ADO stores use, which is where the refusal lives.
    /// </summary>
    private sealed class TranslatingDelegate : Quartz.Impl.AdoJobStore.StdAdoDelegate
    {
        public string Translate(StringOperator compareWith, string compareToValue) => ToSqlLikeClause(compareWith, compareToValue);
    }

    private sealed class NothingOperator : StringOperator
    {
        public override string Name => "Nothing";

        public override bool Evaluate(string value, string compareTo)
        {
            return false;
        }
    }
}
